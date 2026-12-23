using System.Diagnostics;
using System.Text;
using Claims.Infrastructure.Persistence;
using Claims.Infrastructure.Telemetry;
using Claims.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Claims.Infrastructure.Messaging;

/// <summary>
/// Moves committed outbox rows to RabbitMQ with publisher confirms. Delivery is at least once: a crash after
/// the broker confirms but before the commit sends the message again, and consumers discard the repeat by id.
/// </summary>
public sealed class OutboxPublisher(ClaimsDbContext db, RabbitMqConnection connection, TimeProvider clock, ClaimsTelemetry telemetry, ILogger<OutboxPublisher> logger)
    : IPeriodicJob
{
    public const int BatchSize = 50;
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        // Measured before connecting, so the backlog metric keeps rising while the broker is down.
        await ReportBacklogAsync(cancellationToken);

        var broker = await connection.GetAsync(cancellationToken);
        await using var channel = await broker.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            cancellationToken);

        // Keep going while batches are full, so a backlog drains at broker speed and not at one batch per tick.
        int count;
        var total = 0;
        do
        {
            count = await PublishBatchAsync(channel, cancellationToken);
            total += count;
        }
        while (count == BatchSize);

        return total;
    }

    /// <summary>1 s, 2 s, 4 s and so on, up to five minutes. Messages are never dropped.</summary>
    public static TimeSpan Backoff(int attempts) =>
        TimeSpan.FromSeconds(Math.Min(MaxBackoff.TotalSeconds, Math.Pow(2, Math.Min(attempts, 20) - 1)));

    private async Task<int> PublishBatchAsync(IChannel channel, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = clock.GetUtcNow();

        // SKIP LOCKED lets several workers drain the table together without sending the same row twice.
        var batch = await db.Outbox
            .FromSql($"SELECT * FROM claims.outbox_messages WHERE published_at IS NULL AND next_attempt_at <= {now} ORDER BY id LIMIT {BatchSize} FOR UPDATE SKIP LOCKED")
            .ToListAsync(cancellationToken);

        foreach (var message in batch)
        {
            await PublishAsync(channel, message, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return batch.Count;
    }

    private async Task PublishAsync(IChannel channel, OutboxMessage message, CancellationToken cancellationToken)
    {
        ActivityContext.TryParse(message.TraceParent, null, out var parent);
        using var activity = ClaimsTelemetry.ActivitySource.StartActivity($"{message.RoutingKey} publish", ActivityKind.Producer, parent);
        var properties = new BasicProperties
        {
            MessageId = message.Id.ToString(),
            CorrelationId = message.CorrelationId,
            Type = message.RoutingKey,
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent,
            Headers = new Dictionary<string, object?> { ["traceparent"] = activity?.Id ?? message.TraceParent },
        };

        message.Attempts++;
        try
        {
            // With confirmation tracking on, this completes only after the broker has taken responsibility.
            await channel.BasicPublishAsync(Topology.EventsExchange, message.RoutingKey, mandatory: false, properties, Encoding.UTF8.GetBytes(message.Payload), cancellationToken);
            message.PublishedAt = clock.GetUtcNow();
            message.LastError = null;
            telemetry.Published(succeeded: true);
        }
        catch (PublishException exception)
        {
            message.NextAttemptAt = clock.GetUtcNow() + Backoff(message.Attempts);
            message.LastError = "The broker rejected the message.";
            telemetry.Published(succeeded: false);
            logger.LogWarning(exception, "Outbox message {MessageId} was rejected on attempt {Attempt}", message.Id, message.Attempts);
        }
    }

    private async Task ReportBacklogAsync(CancellationToken cancellationToken)
    {
        var pending = db.Outbox.Where(m => m.PublishedAt == null);
        var count = await pending.LongCountAsync(cancellationToken);
        var oldest = await pending.MinAsync(m => (DateTimeOffset?)m.OccurredAt, cancellationToken);
        telemetry.OutboxBacklog(count, oldest is null ? TimeSpan.Zero : clock.GetUtcNow() - oldest.Value);
    }
}

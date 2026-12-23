using Claims.Application.Messaging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Claims.Infrastructure.Messaging;

public sealed class RabbitMqOptions
{
    public const string Section = "RabbitMq";

    public Uri Uri { get; set; } = null!;

    public ushort Prefetch { get; set; } = 10;

    /// <summary>Overrides <see cref="DefaultRetryDelays"/> when it has values.</summary>
    public TimeSpan[]? RetryDelays { get; set; }

    /// <summary>Wait before each redelivery. When the list runs out, the message goes to the dead-letter queue.</summary>
    public static IReadOnlyList<TimeSpan> DefaultRetryDelays { get; } = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

    // The configuration binder appends to a non-empty default list, so defaults are applied here instead.
    public IReadOnlyList<TimeSpan> EffectiveRetryDelays => RetryDelays is { Length: > 0 } ? RetryDelays : DefaultRetryDelays;
}

/// <summary>One long-lived connection per process, opened on first use and reopened if it closes for good.</summary>
public sealed class RabbitMqConnection(IOptions<RabbitMqOptions> options) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;

    public bool IsOpen => _connection is { IsOpen: true };

    public async Task<IConnection> GetAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true } open)
        {
            return open;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsOpen: true })
            {
                return _connection;
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
                _connection = null;
            }

            var factory = new ConnectionFactory { Uri = options.Value.Uri, ClientProvidedName = "claims-processing-api" };
            _connection = await factory.CreateConnectionAsync(cancellationToken);
            await using var channel = await _connection.CreateChannelAsync(cancellationToken: cancellationToken);
            await Topology.DeclareAsync(channel, options.Value, cancellationToken);
            return _connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }

        _gate.Dispose();
    }
}

/// <summary>
/// Exchange and queue layout. Declaring is idempotent, so publishers and consumers both do it and can start in any order.
/// </summary>
public static class Topology
{
    public const string EventsExchange = "claims.events";
    public const string DeadLetterExchange = "claims.dead-letter";
    public const string SettlementQueue = "claims.settlement";
    public const string SettlementDeadLetterQueue = "claims.settlement.dlq";

    public static string RetryQueue(TimeSpan delay) => FormattableString.Invariant($"{SettlementQueue}.retry.{(long)delay.TotalMilliseconds}ms");

    public static async Task DeclareAsync(IChannel channel, RabbitMqOptions options, CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(EventsExchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: cancellationToken);
        await channel.ExchangeDeclareAsync(DeadLetterExchange, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: cancellationToken);

        await DeclareQueueAsync(channel, SettlementDeadLetterQueue, [], cancellationToken);
        await channel.QueueBindAsync(SettlementDeadLetterQueue, DeadLetterExchange, SettlementQueue, cancellationToken: cancellationToken);

        await DeclareQueueAsync(
            channel,
            SettlementQueue,
            new() { ["x-dead-letter-exchange"] = DeadLetterExchange, ["x-dead-letter-routing-key"] = SettlementQueue },
            cancellationToken);
        await channel.QueueBindAsync(SettlementQueue, EventsExchange, IntegrationEventMapper.RoutingKey(typeof(SettlementRequestedV1)), cancellationToken: cancellationToken);

        // A retry queue has no consumer. When its TTL expires, RabbitMQ moves the message back to the work queue.
        foreach (var delay in options.EffectiveRetryDelays.Distinct())
        {
            await DeclareQueueAsync(
                channel,
                RetryQueue(delay),
                new()
                {
                    ["x-message-ttl"] = (long)delay.TotalMilliseconds,
                    ["x-dead-letter-exchange"] = string.Empty,
                    ["x-dead-letter-routing-key"] = SettlementQueue,
                },
                cancellationToken);
        }
    }

    private static Task<QueueDeclareOk> DeclareQueueAsync(IChannel channel, string name, Dictionary<string, object?> arguments, CancellationToken cancellationToken)
    {
        arguments["x-queue-type"] = "quorum";
        return channel.QueueDeclareAsync(name, durable: true, exclusive: false, autoDelete: false, arguments, cancellationToken: cancellationToken);
    }
}

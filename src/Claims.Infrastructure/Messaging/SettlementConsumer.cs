using System.Diagnostics;
using System.Globalization;
using System.Text;
using Claims.Infrastructure.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Claims.Infrastructure.Messaging;

/// <summary>Transport concerns only: subscribing, acknowledging, delayed retries and dead-lettering.</summary>
public sealed class SettlementConsumer(IServiceScopeFactory scopes, RabbitMqConnection connection, IOptions<RabbitMqOptions> options, ClaimsTelemetry telemetry, ILogger<SettlementConsumer> logger)
    : BackgroundService
{
    public const string AttemptHeader = "x-attempt";
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeUntilClosedAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "The settlement consumer lost its connection and will reconnect");
                await Task.Delay(ReconnectDelay, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private async Task ConsumeUntilClosedAsync(CancellationToken stoppingToken)
    {
        var broker = await connection.GetAsync(stoppingToken);
        await using var channel = await broker.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            stoppingToken);
        await channel.BasicQosAsync(0, options.Value.Prefetch, global: false, stoppingToken);

        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.ChannelShutdownAsync += (_, _) =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => OnReceivedAsync(channel, delivery, stoppingToken);
        await channel.BasicConsumeAsync(Topology.SettlementQueue, autoAck: false, consumer, stoppingToken);
        logger.LogInformation("Consuming from {Queue}", Topology.SettlementQueue);
        await closed.Task.WaitAsync(stoppingToken);
    }

    private async Task OnReceivedAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken cancellationToken)
    {
        ActivityContext.TryParse(ReadHeader(delivery, "traceparent"), null, out var parent);
        using var activity = ClaimsTelemetry.ActivitySource.StartActivity($"{Topology.SettlementQueue} process", ActivityKind.Consumer, parent);
        using var logScope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = delivery.BasicProperties.CorrelationId,
            ["MessageId"] = delivery.BasicProperties.MessageId,
        });

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<SettlementMessageHandler>().HandleAsync(delivery.Body, cancellationToken);
            telemetry.Consumed(result.ToString());
            if (result == HandlingResult.Poison)
            {
                logger.LogError("Message {MessageId} cannot be processed and was dead-lettered", delivery.BasicProperties.MessageId);
                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, cancellationToken);
                return;
            }

            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            await RetryOrDeadLetterAsync(channel, delivery, exception, cancellationToken);
        }
    }

    private async Task RetryOrDeadLetterAsync(IChannel channel, BasicDeliverEventArgs delivery, Exception exception, CancellationToken cancellationToken)
    {
        var attempt = int.TryParse(ReadHeader(delivery, AttemptHeader), NumberStyles.Integer, CultureInfo.InvariantCulture, out var previous) ? previous + 1 : 1;
        var delays = options.Value.EffectiveRetryDelays;
        if (attempt > delays.Count)
        {
            telemetry.Consumed("DeadLettered");
            logger.LogError(exception, "Message {MessageId} failed {Attempts} times and was dead-lettered", delivery.BasicProperties.MessageId, attempt);
            await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, cancellationToken);
            return;
        }

        telemetry.Consumed("Retried");
        logger.LogWarning(exception, "Message {MessageId} failed on attempt {Attempt} and will be retried", delivery.BasicProperties.MessageId, attempt);
        var properties = new BasicProperties(delivery.BasicProperties)
        {
            Headers = new Dictionary<string, object?>(delivery.BasicProperties.Headers ?? new Dictionary<string, object?>())
            {
                [AttemptHeader] = attempt.ToString(CultureInfo.InvariantCulture),
            },
        };

        // Publish and wait for the confirm before the ack. A crash in between duplicates the message but never loses it.
        await channel.BasicPublishAsync(string.Empty, Topology.RetryQueue(delays[attempt - 1]), mandatory: true, properties, delivery.Body, cancellationToken);
        await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken);
    }

    private static string? ReadHeader(BasicDeliverEventArgs delivery, string name) =>
        delivery.BasicProperties.Headers is { } headers && headers.TryGetValue(name, out var value)
            ? value switch
            {
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                string text => text,
                _ => null,
            }
            : null;
}

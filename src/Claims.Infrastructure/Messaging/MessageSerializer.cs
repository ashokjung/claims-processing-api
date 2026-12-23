using System.Diagnostics;
using System.Text.Json;
using Claims.Application.Messaging;
using Claims.Infrastructure.Persistence;

namespace Claims.Infrastructure.Messaging;

/// <summary>What travels on the wire. The envelope is versioned separately from the data it carries.</summary>
public sealed record MessageEnvelope<TData>(Guid Id, string Type, int EnvelopeVersion, DateTimeOffset OccurredAt, string? CorrelationId, TData Data);

public static class MessageSerializer
{
    public const int EnvelopeVersion = 1;

    /// <summary>Web defaults: camelCase, and unknown fields are ignored so that producers can add optional ones.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);

    public static OutboxMessage ToOutbox(IntegrationEvent integrationEvent, DateTimeOffset occurredAt, DateTimeOffset now, string? correlationId)
    {
        var id = Guid.CreateVersion7();
        var routingKey = IntegrationEventMapper.RoutingKey(integrationEvent);

        // Typed as object so that System.Text.Json serializes the concrete event, not the base record.
        var envelope = new MessageEnvelope<object>(id, routingKey, EnvelopeVersion, occurredAt, correlationId, integrationEvent);
        return new OutboxMessage
        {
            Id = id,
            RoutingKey = routingKey,
            Payload = JsonSerializer.Serialize(envelope, Options),
            CorrelationId = correlationId,
            TraceParent = Activity.Current?.Id,
            OccurredAt = occurredAt,
            NextAttemptAt = now,
        };
    }

    public static MessageEnvelope<TData> Read<TData>(ReadOnlySpan<byte> body)
        where TData : IntegrationEvent
    {
        var envelope = JsonSerializer.Deserialize<MessageEnvelope<TData>>(body, Options);
        return envelope is { Data: not null } && envelope.Id != Guid.Empty
            ? envelope
            : throw new JsonException("The message is not a valid envelope.");
    }
}

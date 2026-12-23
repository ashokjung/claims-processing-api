namespace Claims.Infrastructure.Persistence;

/// <summary>An integration event waiting to be published. Written in the same transaction as the claim change.</summary>
public sealed class OutboxMessage
{
    public Guid Id { get; set; }

    public string RoutingKey { get; set; } = null!;

    public string Payload { get; set; } = null!;

    public string? CorrelationId { get; set; }

    public string? TraceParent { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; }

    public DateTimeOffset? PublishedAt { get; set; }

    public int Attempts { get; set; }

    public string? LastError { get; set; }
}

/// <summary>A message this service has already handled. The key makes consumers idempotent.</summary>
public sealed class InboxMessage
{
    public Guid MessageId { get; set; }

    public string Consumer { get; set; } = null!;

    public DateTimeOffset ProcessedAt { get; set; }
}

/// <summary>The stored outcome of a command, returned again when a client retries with the same key.</summary>
public sealed class IdempotencyRecord
{
    public string UserId { get; set; } = null!;

    public string Key { get; set; } = null!;

    public string RequestHash { get; set; } = null!;

    public int? StatusCode { get; set; }

    public string? ResponseBody { get; set; }

    public string? Location { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Who looked at unmasked personal data, when and why.</summary>
public sealed class AccessAuditRecord
{
    public Guid Id { get; set; }

    public Guid ClaimId { get; set; }

    public string UserId { get; set; } = null!;

    public string Action { get; set; } = null!;

    public string Purpose { get; set; } = null!;

    public string? CorrelationId { get; set; }

    public DateTimeOffset OccurredAt { get; set; }
}

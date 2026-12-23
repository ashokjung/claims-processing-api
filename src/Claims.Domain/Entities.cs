namespace Claims.Domain;

/// <summary>Metadata only. The file itself lives in object storage and never passes through this service.</summary>
public sealed class EvidenceItem
{
    private EvidenceItem()
    {
    }

    internal EvidenceItem(string fileName, string contentType, long sizeBytes, string sha256, string storageKey, string uploadedBy, DateTimeOffset uploadedAt)
    {
        Id = Guid.CreateVersion7();
        FileName = fileName;
        ContentType = contentType;
        SizeBytes = sizeBytes;
        Sha256 = sha256;
        StorageKey = storageKey;
        UploadedBy = uploadedBy;
        UploadedAt = uploadedAt;
    }

    public Guid Id { get; private set; }

    public string FileName { get; private set; } = null!;

    public string ContentType { get; private set; } = null!;

    public long SizeBytes { get; private set; }

    public string Sha256 { get; private set; } = null!;

    public string StorageKey { get; private set; } = null!;

    public string UploadedBy { get; private set; } = null!;

    public DateTimeOffset UploadedAt { get; private set; }
}

public sealed class Investigation
{
    private Investigation()
    {
    }

    internal Investigation(int round, string investigatorId, DateTimeOffset startedAt)
    {
        Id = Guid.CreateVersion7();
        Round = round;
        InvestigatorId = investigatorId;
        StartedAt = startedAt;
    }

    public Guid Id { get; private set; }

    /// <summary>1 for the first investigation, higher after each customer dispute.</summary>
    public int Round { get; private set; }

    public string InvestigatorId { get; private set; } = null!;

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public string? Findings { get; private set; }

    public InvestigationRecommendation? Recommendation { get; private set; }

    internal void Complete(string findings, InvestigationRecommendation recommendation, DateTimeOffset now)
    {
        Findings = findings;
        Recommendation = recommendation;
        CompletedAt = now;
    }
}

public sealed class Decision
{
    private Decision()
    {
    }

    internal Decision(int round, DecisionOutcome outcome, Money? approvedAmount, string reason, string decidedBy, DateTimeOffset decidedAt)
    {
        Id = Guid.CreateVersion7();
        Round = round;
        Outcome = outcome;
        ApprovedAmount = approvedAmount;
        Reason = reason;
        DecidedBy = decidedBy;
        DecidedAt = decidedAt;
    }

    public Guid Id { get; private set; }

    public int Round { get; private set; }

    public DecisionOutcome Outcome { get; private set; }

    public Money? ApprovedAmount { get; private set; }

    public string Reason { get; private set; } = null!;

    public string DecidedBy { get; private set; } = null!;

    public DateTimeOffset DecidedAt { get; private set; }
}

public sealed class Settlement
{
    private Settlement()
    {
    }

    internal Settlement(Money amount, string requestedBy, DateTimeOffset requestedAt)
    {
        Id = Guid.CreateVersion7();
        Amount = amount;
        RequestedBy = requestedBy;
        RequestedAt = requestedAt;
        Status = SettlementStatus.Requested;
    }

    /// <summary>Also the idempotency key sent to the payment gateway, so a redelivered message cannot pay twice.</summary>
    public Guid Id { get; private set; }

    public Money Amount { get; private set; } = null!;

    public SettlementStatus Status { get; private set; }

    public string RequestedBy { get; private set; } = null!;

    public DateTimeOffset RequestedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public string? PaymentReference { get; private set; }

    public string? FailureReason { get; private set; }

    internal void Complete(string paymentReference, DateTimeOffset now)
    {
        Status = SettlementStatus.Completed;
        PaymentReference = paymentReference;
        CompletedAt = now;
    }

    internal void Fail(string reason, DateTimeOffset now)
    {
        Status = SettlementStatus.Failed;
        FailureReason = reason;
        CompletedAt = now;
    }
}

public sealed class Recovery
{
    private Recovery()
    {
    }

    internal Recovery(Money amount, RecoverySource source, string reference, string recordedBy, DateTimeOffset recordedAt)
    {
        Id = Guid.CreateVersion7();
        Amount = amount;
        Source = source;
        Reference = reference;
        RecordedBy = recordedBy;
        RecordedAt = recordedAt;
    }

    public Guid Id { get; private set; }

    public Money Amount { get; private set; } = null!;

    public RecoverySource Source { get; private set; }

    public string Reference { get; private set; } = null!;

    public string RecordedBy { get; private set; } = null!;

    public DateTimeOffset RecordedAt { get; private set; }
}

/// <summary>One append-only line in the claim's audit history.</summary>
public sealed class ClaimHistoryEntry
{
    private ClaimHistoryEntry()
    {
    }

    internal ClaimHistoryEntry(int revision, string action, ClaimStatus? from, ClaimStatus to, string actor, string? note, DateTimeOffset occurredAt)
    {
        Id = Guid.CreateVersion7();
        Revision = revision;
        Action = action;
        FromStatus = from;
        ToStatus = to;
        Actor = actor;
        Note = note;
        OccurredAt = occurredAt;
    }

    public Guid Id { get; private set; }

    /// <summary>The claim revision this change produced.</summary>
    public int Revision { get; private set; }

    public string Action { get; private set; } = null!;

    public ClaimStatus? FromStatus { get; private set; }

    public ClaimStatus ToStatus { get; private set; }

    public string Actor { get; private set; } = null!;

    public string? Note { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }
}

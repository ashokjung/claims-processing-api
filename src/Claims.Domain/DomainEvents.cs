namespace Claims.Domain;

/// <summary>Something that happened to a claim. Raised inside the aggregate and turned into integration events on save.</summary>
public abstract record DomainEvent(ClaimId ClaimId, DateTimeOffset OccurredAt);

public sealed record ClaimRegistered(ClaimId ClaimId, string Reference, string BranchCode, ClaimType Type, CustomerSegment Segment, Money ClaimedAmount, DateTimeOffset OccurredAt)
    : DomainEvent(ClaimId, OccurredAt);

public sealed record ClaimValidated(ClaimId ClaimId, DateTimeOffset OccurredAt) : DomainEvent(ClaimId, OccurredAt);

public sealed record ClaimSubmitted(ClaimId ClaimId, DateTimeOffset OccurredAt) : DomainEvent(ClaimId, OccurredAt);

public sealed record InvestigationStarted(ClaimId ClaimId, string InvestigatorId, int Round, DateTimeOffset OccurredAt) : DomainEvent(ClaimId, OccurredAt);

public sealed record InvestigationCompleted(ClaimId ClaimId, InvestigationRecommendation Recommendation, int Round, DateTimeOffset OccurredAt) : DomainEvent(ClaimId, OccurredAt);

public sealed record ClaimApproved(ClaimId ClaimId, Money ApprovedAmount, DateTimeOffset OccurredAt) : DomainEvent(ClaimId, OccurredAt);

public sealed record ClaimRejected(ClaimId ClaimId, DateTimeOffset OccurredAt) : DomainEvent(ClaimId, OccurredAt);

public sealed record ClaimDisputed(ClaimId ClaimId, DateTimeOffset OccurredAt) : DomainEvent(ClaimId, OccurredAt);

public sealed record SettlementRequested(ClaimId ClaimId, Guid SettlementId, Money Amount, DateTimeOffset OccurredAt) : DomainEvent(ClaimId, OccurredAt);

public sealed record SettlementCompleted(ClaimId ClaimId, Guid SettlementId, Money Amount, DateTimeOffset OccurredAt) : DomainEvent(ClaimId, OccurredAt);

public sealed record SettlementFailed(ClaimId ClaimId, Guid SettlementId, string Reason, DateTimeOffset OccurredAt) : DomainEvent(ClaimId, OccurredAt);

public sealed record RecoveryRecorded(ClaimId ClaimId, Guid RecoveryId, Money Amount, DateTimeOffset OccurredAt) : DomainEvent(ClaimId, OccurredAt);

public sealed record ClaimEscalated(ClaimId ClaimId, ClaimStatus Status, int Level, DateTimeOffset OccurredAt) : DomainEvent(ClaimId, OccurredAt);

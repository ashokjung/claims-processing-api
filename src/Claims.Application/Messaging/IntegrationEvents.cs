using Claims.Domain;

namespace Claims.Application.Messaging;

/// <summary>
/// Public message contracts. Rules: never rename or remove a field within a version, only add optional ones,
/// and publish a breaking change as a new version next to the old one. Contracts never carry personal data.
/// </summary>
public abstract record IntegrationEvent(Guid ClaimId);

public sealed record ClaimRegisteredV1(Guid ClaimId, string Reference, string BranchCode, string ClaimType, string Segment, decimal ClaimedAmount, string Currency) : IntegrationEvent(ClaimId);

public sealed record ClaimValidatedV1(Guid ClaimId) : IntegrationEvent(ClaimId);

public sealed record ClaimSubmittedV1(Guid ClaimId) : IntegrationEvent(ClaimId);

public sealed record InvestigationStartedV1(Guid ClaimId, string InvestigatorId, int Round) : IntegrationEvent(ClaimId);

public sealed record InvestigationCompletedV1(Guid ClaimId, string Recommendation, int Round) : IntegrationEvent(ClaimId);

public sealed record ClaimApprovedV1(Guid ClaimId, decimal ApprovedAmount, string Currency) : IntegrationEvent(ClaimId);

public sealed record ClaimRejectedV1(Guid ClaimId) : IntegrationEvent(ClaimId);

public sealed record ClaimDisputedV1(Guid ClaimId) : IntegrationEvent(ClaimId);

public sealed record SettlementRequestedV1(Guid ClaimId, Guid SettlementId, decimal Amount, string Currency) : IntegrationEvent(ClaimId);

public sealed record SettlementCompletedV1(Guid ClaimId, Guid SettlementId, decimal Amount, string Currency) : IntegrationEvent(ClaimId);

public sealed record SettlementFailedV1(Guid ClaimId, Guid SettlementId, string Reason) : IntegrationEvent(ClaimId);

public sealed record RecoveryRecordedV1(Guid ClaimId, Guid RecoveryId, decimal Amount, string Currency) : IntegrationEvent(ClaimId);

public sealed record ClaimEscalatedV1(Guid ClaimId, string Status, int Level) : IntegrationEvent(ClaimId);

/// <summary>Maps internal domain events to published contracts, so either side can change without the other.</summary>
public static class IntegrationEventMapper
{
    public static IntegrationEvent Map(DomainEvent domainEvent)
    {
        var id = domainEvent.ClaimId.Value;
        return domainEvent switch
        {
            ClaimRegistered e => new ClaimRegisteredV1(id, e.Reference, e.BranchCode, e.Type.ToString(), e.Segment.ToString(), e.ClaimedAmount.Amount, e.ClaimedAmount.Currency),
            ClaimValidated => new ClaimValidatedV1(id),
            ClaimSubmitted => new ClaimSubmittedV1(id),
            InvestigationStarted e => new InvestigationStartedV1(id, e.InvestigatorId, e.Round),
            InvestigationCompleted e => new InvestigationCompletedV1(id, e.Recommendation.ToString(), e.Round),
            ClaimApproved e => new ClaimApprovedV1(id, e.ApprovedAmount.Amount, e.ApprovedAmount.Currency),
            ClaimRejected => new ClaimRejectedV1(id),
            ClaimDisputed => new ClaimDisputedV1(id),
            SettlementRequested e => new SettlementRequestedV1(id, e.SettlementId, e.Amount.Amount, e.Amount.Currency),
            SettlementCompleted e => new SettlementCompletedV1(id, e.SettlementId, e.Amount.Amount, e.Amount.Currency),
            SettlementFailed e => new SettlementFailedV1(id, e.SettlementId, e.Reason),
            RecoveryRecorded e => new RecoveryRecordedV1(id, e.RecoveryId, e.Amount.Amount, e.Amount.Currency),
            ClaimEscalated e => new ClaimEscalatedV1(id, e.Status.ToString(), e.Level),
            _ => throw new NotSupportedException($"No integration event is mapped for {domainEvent.GetType().Name}."),
        };
    }

    /// <summary>The routing key, for example claims.settlement-requested.v1.</summary>
    public static string RoutingKey(IntegrationEvent integrationEvent) => RoutingKey(integrationEvent.GetType());

    public static string RoutingKey(Type contract)
    {
        var name = contract.Name;
        var split = name.LastIndexOf('V');
        var words = string.Concat(name[..split].Select((c, i) => i > 0 && char.IsUpper(c) ? $"-{char.ToLowerInvariant(c)}" : $"{char.ToLowerInvariant(c)}"));
        return $"claims.{words}.v{name[(split + 1)..]}";
    }
}

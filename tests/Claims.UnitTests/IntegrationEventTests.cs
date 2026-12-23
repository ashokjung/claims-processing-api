using Claims.Application.Messaging;
using Claims.Domain;
using static Claims.UnitTests.TestData;

namespace Claims.UnitTests;

/// <summary>Guards the published contracts. A failure here means that other teams' consumers could break.</summary>
public sealed class IntegrationEventTests
{
    private static readonly ClaimId Id = new(Guid.Parse("0197f1b0-0000-7000-8000-000000000001"));
    private static readonly Guid Child = Guid.Parse("0197f1b0-0000-7000-8000-000000000002");

    public static TheoryData<string, string[]> Contracts() => new()
    {
        { "claims.claim-registered.v1", ["ClaimId", "Reference", "BranchCode", "ClaimType", "Segment", "ClaimedAmount", "Currency"] },
        { "claims.claim-validated.v1", ["ClaimId"] },
        { "claims.claim-submitted.v1", ["ClaimId"] },
        { "claims.investigation-started.v1", ["ClaimId", "InvestigatorId", "Round"] },
        { "claims.investigation-completed.v1", ["ClaimId", "Recommendation", "Round"] },
        { "claims.claim-approved.v1", ["ClaimId", "ApprovedAmount", "Currency"] },
        { "claims.claim-rejected.v1", ["ClaimId"] },
        { "claims.claim-disputed.v1", ["ClaimId"] },
        { "claims.settlement-requested.v1", ["ClaimId", "SettlementId", "Amount", "Currency"] },
        { "claims.settlement-completed.v1", ["ClaimId", "SettlementId", "Amount", "Currency"] },
        { "claims.settlement-failed.v1", ["ClaimId", "SettlementId", "Reason"] },
        { "claims.recovery-recorded.v1", ["ClaimId", "RecoveryId", "Amount", "Currency"] },
        { "claims.claim-escalated.v1", ["ClaimId", "Status", "Level"] },
    };

    [Theory]
    [MemberData(nameof(Contracts))]
    public void Published_fields_do_not_change_within_a_version(string routingKey, string[] fields)
    {
        var contract = ContractTypes().Single(t => IntegrationEventMapper.RoutingKey(t) == routingKey);

        Assert.Equal(fields.Order(), contract.GetProperties().Select(p => p.Name).Where(n => n != "EqualityContract").Order());
    }

    [Fact]
    public void Every_contract_is_covered_by_the_snapshot()
    {
        Assert.Equal(Contracts().Select(row => (string)row[0]).Order(), ContractTypes().Select(IntegrationEventMapper.RoutingKey).Order());
    }

    [Fact]
    public void Every_domain_event_has_a_contract()
    {
        DomainEvent[] events =
        [
            new ClaimRegistered(Id, "CLM-1", "LDN01", ClaimType.CardDispute, CustomerSegment.Consumer, Gbp(1), Now),
            new ClaimValidated(Id, Now),
            new ClaimSubmitted(Id, Now),
            new InvestigationStarted(Id, Investigator, 1, Now),
            new InvestigationCompleted(Id, InvestigationRecommendation.Approve, 1, Now),
            new ClaimApproved(Id, Gbp(1), Now),
            new ClaimRejected(Id, Now),
            new ClaimDisputed(Id, Now),
            new SettlementRequested(Id, Child, Gbp(1), Now),
            new SettlementCompleted(Id, Child, Gbp(1), Now),
            new SettlementFailed(Id, Child, "Declined", Now),
            new RecoveryRecorded(Id, Child, Gbp(1), Now),
            new ClaimEscalated(Id, ClaimStatus.Submitted, 1, Now),
        ];
        var domainEventTypes = typeof(DomainEvent).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(DomainEvent)));

        Assert.Equal(domainEventTypes.Select(t => t.Name).Order(), events.Select(e => e.GetType().Name).Order());
        Assert.All(events, e => Assert.Equal(Id.Value, IntegrationEventMapper.Map(e).ClaimId));
        Assert.Throws<NotSupportedException>(() => IntegrationEventMapper.Map(new Unmapped(Id, Now)));
    }

    [Fact]
    public void Contracts_carry_no_personal_data()
    {
        string[] forbidden = ["Name", "Email", "Account", "Customer", "Address", "Phone", "Description"];

        var names = ContractTypes().SelectMany(t => t.GetProperties()).Select(p => p.Name);

        Assert.DoesNotContain(names, n => forbidden.Any(f => n.Contains(f, StringComparison.OrdinalIgnoreCase)));
    }

    private static IEnumerable<Type> ContractTypes() =>
        typeof(IntegrationEvent).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(IntegrationEvent)));

    private sealed record Unmapped(ClaimId ClaimId, DateTimeOffset OccurredAt) : DomainEvent(ClaimId, OccurredAt);
}

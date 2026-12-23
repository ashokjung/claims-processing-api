using Claims.Domain;
using static Claims.UnitTests.TestData;

namespace Claims.UnitTests;

public sealed class ClaimLifecycleTests
{
    private static readonly Dictionary<string, (ClaimStatus[] AllowedFrom, Action<Claim> Run)> Actions = new()
    {
        ["AttachEvidence"] = ([ClaimStatus.Draft, ClaimStatus.Validated, ClaimStatus.Submitted, ClaimStatus.UnderInvestigation, ClaimStatus.Disputed], c => c.AddEvidence('b')),
        ["Validate"] = ([ClaimStatus.Draft], c => c.Validate(Processor, Now)),
        ["Submit"] = ([ClaimStatus.Validated], c => c.Submit(Processor, Now)),
        ["Investigate"] = ([ClaimStatus.Submitted, ClaimStatus.Disputed], c => c.StartInvestigation(OtherInvestigator, OtherInvestigator, Now)),
        ["CompleteInvestigation"] = ([ClaimStatus.UnderInvestigation], c => c.CompleteInvestigation("Done", InvestigationRecommendation.Approve, Investigator, Now)),
        ["Approve"] = ([ClaimStatus.PendingDecision], c => c.Approve(Gbp(250), "ok", OtherApprover, Now)),
        ["Reject"] = ([ClaimStatus.PendingDecision], c => c.Reject("no", OtherApprover, Now)),
        ["Dispute"] = ([ClaimStatus.Rejected], c => c.Dispute("why", Processor, Now)),
        ["Settle"] = ([ClaimStatus.Approved], c => c.RequestSettlement(Settler, Now)),
        ["RecordRecovery"] = ([ClaimStatus.Settled], c => c.RecordRecovery(Gbp(10), RecoverySource.Merchant, "R-1", Settler, Now)),
    };

    public static TheoryData<string, ClaimStatus> EveryActionInEveryStatus()
    {
        var data = new TheoryData<string, ClaimStatus>();
        foreach (var action in Actions.Keys)
        {
            foreach (var status in Enum.GetValues<ClaimStatus>())
            {
                data.Add(action, status);
            }
        }

        return data;
    }

    /// <summary>Covers the full matrix of 10 actions and 10 statuses, so no transition is left undefined.</summary>
    [Theory]
    [MemberData(nameof(EveryActionInEveryStatus))]
    public void Every_action_is_either_allowed_or_refused_without_side_effects(string action, ClaimStatus status)
    {
        var (allowedFrom, run) = Actions[action];
        var claim = InStatus(status);
        var revision = claim.Revision;
        Assert.Equal(status, claim.Status);

        if (allowedFrom.Contains(status))
        {
            run(claim);
            Assert.Equal(revision + 1, claim.Revision);
            return;
        }

        var exception = Assert.Throws<InvalidClaimTransitionException>(() => run(claim));
        Assert.Equal(action, exception.Action);
        Assert.Equal(status, exception.From);
        Assert.Equal(status, claim.Status);
        Assert.Equal(revision, claim.Revision);
    }

    [Fact]
    public void A_new_claim_is_a_draft_with_a_reference_and_one_history_line()
    {
        var claim = Draft();

        Assert.Equal(ClaimStatus.Draft, claim.Status);
        Assert.Matches("^CLM-2026-[0-9A-F]{10}$", claim.Reference);
        Assert.Equal(1, claim.Revision);
        var line = Assert.Single(claim.History);
        Assert.Equal("Registered", line.Action);
        Assert.Null(line.FromStatus);
        Assert.IsType<ClaimRegistered>(Assert.Single(claim.DomainEvents));
    }

    [Fact]
    public void History_records_who_did_what_in_revision_order()
    {
        var claim = InStatus(ClaimStatus.Settled);

        Assert.Equal(Enumerable.Range(1, claim.Revision), claim.History.Select(h => h.Revision));
        Assert.Equal(
            ["Registered", "EvidenceAttached", "Validated", "Submitted", "InvestigationStarted", "InvestigationCompleted", "Approved", "SettlementRequested", "Settled"],
            claim.History.Select(h => h.Action));
        Assert.Equal(Claim.SystemActor, claim.History[^1].Actor);
    }

    [Fact]
    public void A_full_lifecycle_raises_one_event_per_transition()
    {
        var events = InStatus(ClaimStatus.Settled).DequeueDomainEvents();

        Assert.Equal(
            [typeof(ClaimRegistered), typeof(ClaimValidated), typeof(ClaimSubmitted), typeof(InvestigationStarted), typeof(InvestigationCompleted), typeof(ClaimApproved), typeof(SettlementRequested), typeof(SettlementCompleted)],
            events.Select(e => e.GetType()));
    }

    [Fact]
    public void Dequeuing_events_empties_the_queue()
    {
        var claim = Draft();

        Assert.NotEmpty(claim.DequeueDomainEvents());
        Assert.Empty(claim.DequeueDomainEvents());
    }

    [Fact]
    public void A_disputed_claim_goes_through_a_second_round_with_new_people()
    {
        var claim = InStatus(ClaimStatus.Disputed);
        Assert.Null(claim.AssignedInvestigatorId);
        Assert.Equal("investigation.independent_review", CodeOf(() => claim.StartInvestigation(Investigator, Investigator, Now)));

        claim.StartInvestigation(OtherInvestigator, OtherInvestigator, Now);
        claim.CompleteInvestigation("The signature was forged.", InvestigationRecommendation.Approve, OtherInvestigator, Now);
        Assert.Equal("decision.independent_review", CodeOf(() => claim.Approve(Gbp(250), "ok", Approver, Now)));

        claim.Approve(Gbp(250), "Overturned.", OtherApprover, Now);
        Assert.Equal(ClaimStatus.Approved, claim.Status);
        Assert.Equal([1, 2], claim.Investigations.Select(i => i.Round));
    }

    [Fact]
    public void A_claim_can_be_disputed_only_once()
    {
        var claim = InStatus(ClaimStatus.Disputed);
        claim.StartInvestigation(OtherInvestigator, OtherInvestigator, Now);
        claim.CompleteInvestigation("No change.", InvestigationRecommendation.Reject, OtherInvestigator, Now);
        claim.Reject("Upheld.", OtherApprover, Now);

        Assert.Equal("dispute.already_used", CodeOf(() => claim.Dispute("Again", Processor, Now)));
    }
}

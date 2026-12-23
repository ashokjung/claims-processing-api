using Claims.Domain;
using static Claims.UnitTests.TestData;

namespace Claims.UnitTests;

public sealed class ClaimRuleTests
{
    [Theory]
    [InlineData(CustomerSegment.Consumer, 120, true)]
    [InlineData(CustomerSegment.Consumer, 121, false)]
    [InlineData(CustomerSegment.Commercial, 60, true)]
    [InlineData(CustomerSegment.Commercial, 61, false)]
    public void The_filing_window_includes_its_last_day(CustomerSegment segment, int ageInDays, bool accepted)
    {
        var claim = Draft(segment: segment, transactionAgeDays: ageInDays);
        claim.AddEvidence();

        if (accepted)
        {
            claim.Validate(Processor, Now);
            Assert.Equal(ClaimStatus.Validated, claim.Status);
            return;
        }

        var exception = Assert.Throws<ClaimValidationException>(() => claim.Validate(Processor, Now));
        Assert.Equal("claim.outside_filing_window", Assert.Single(exception.Violations).Code);
    }

    [Fact]
    public void Validation_reports_every_problem_at_once_and_changes_nothing()
    {
        var claim = Draft(transactionAgeDays: -1);

        var exception = Assert.Throws<ClaimValidationException>(() => claim.Validate(Processor, Now));

        Assert.Equal(["transaction.future_date", "evidence.required"], exception.Violations.Select(v => v.Code));
        Assert.Equal(ClaimStatus.Draft, claim.Status);
    }

    [Fact]
    public void Fee_disputes_need_no_evidence()
    {
        var claim = Draft(type: ClaimType.FeeDispute);

        claim.Validate(Processor, Now);

        Assert.Equal(ClaimStatus.Validated, claim.Status);
    }

    [Theory]
    [InlineData(0, "claim.amount_zero")]
    [InlineData(100.01, "claim.amount_exceeds_transaction")]
    public void The_claimed_amount_must_be_positive_and_within_the_transaction(decimal claimed, string code)
    {
        Assert.Equal(code, CodeOf(() => Register(Gbp(claimed), "LDN01")));
    }

    [Fact]
    public void A_claim_needs_a_branch_and_one_currency()
    {
        Assert.Equal("claim.branch_required", CodeOf(() => Register(Gbp(100), " ")));
        Assert.Equal("money.currency_mismatch", CodeOf(() => Register(Money.Of(100, "EUR"), "LDN01")));
    }

    [Fact]
    public void The_same_file_cannot_be_attached_twice()
    {
        var claim = Draft();
        claim.AddEvidence();

        Assert.Equal("evidence.duplicate", CodeOf(() => claim.AddEvidence()));
    }

    [Fact]
    public void Evidence_is_limited()
    {
        var claim = Draft();
        for (var i = 0; i < ClaimPolicy.MaxEvidenceItems; i++)
        {
            claim.AttachEvidence("f.pdf", "application/pdf", 1, i.ToString("x64", System.Globalization.CultureInfo.InvariantCulture), "k", Processor, Now);
        }

        Assert.Equal("evidence.limit", CodeOf(() => claim.AddEvidence('f')));
    }

    [Fact]
    public void Whoever_registered_the_claim_cannot_investigate_or_decide_it()
    {
        Assert.Equal("claim.segregation_of_duties", CodeOf(() => InStatus(ClaimStatus.Submitted).StartInvestigation(Processor, Processor, Now)));
        Assert.Equal("claim.segregation_of_duties", CodeOf(() => InStatus(ClaimStatus.PendingDecision).Approve(Gbp(1), "ok", Processor, Now)));
        Assert.Equal("claim.segregation_of_duties", CodeOf(() => InStatus(ClaimStatus.PendingDecision).Reject("no", Investigator, Now)));
    }

    [Fact]
    public void Only_the_assigned_investigator_can_complete_the_investigation()
    {
        var claim = InStatus(ClaimStatus.UnderInvestigation);

        Assert.Equal("investigation.not_assigned", CodeOf(() => claim.CompleteInvestigation("x", InvestigationRecommendation.Approve, OtherInvestigator, Now)));
    }

    [Theory]
    [InlineData(0, "decision.amount_zero")]
    [InlineData(250.01, "decision.amount_exceeds_claim")]
    public void The_approved_amount_must_be_positive_and_within_the_claim(decimal amount, string code)
    {
        Assert.Equal(code, CodeOf(() => InStatus(ClaimStatus.PendingDecision).Approve(Gbp(amount), "ok", Approver, Now)));
    }

    [Fact]
    public void A_claim_at_the_threshold_needs_one_approval()
    {
        var claim = InStatus(ClaimStatus.PendingDecision, ClaimPolicy.DualApprovalThreshold);

        claim.Approve(Gbp(ClaimPolicy.DualApprovalThreshold), "ok", Approver, Now);

        Assert.Equal(ClaimStatus.Approved, claim.Status);
    }

    [Fact]
    public void A_claim_above_the_threshold_needs_two_different_approvers_who_agree()
    {
        var claim = InStatus(ClaimStatus.PendingDecision, 10_000.01m);

        // Approving a small amount does not avoid the second approval, because the claimed amount decides.
        claim.Approve(Gbp(500), "partial", Approver, Now);
        Assert.Equal(ClaimStatus.PendingDecision, claim.Status);
        Assert.Null(claim.ApprovedAmount);

        Assert.Equal("decision.same_approver", CodeOf(() => claim.Approve(Gbp(500), "again", Approver, Now)));
        Assert.Equal("decision.amount_mismatch", CodeOf(() => claim.Approve(Gbp(501), "different", OtherApprover, Now)));

        claim.Approve(Gbp(500), "agreed", OtherApprover, Now);
        Assert.Equal(ClaimStatus.Approved, claim.Status);
        Assert.Equal(Gbp(500), claim.ApprovedAmount);
    }

    [Fact]
    public void An_approver_cannot_also_settle()
    {
        Assert.Equal("claim.segregation_of_duties", CodeOf(() => InStatus(ClaimStatus.Approved).RequestSettlement(Approver, Now)));
    }

    [Fact]
    public void Confirming_a_settlement_twice_has_no_second_effect()
    {
        var claim = InStatus(ClaimStatus.SettlementPending);
        var id = claim.Settlements[0].Id;

        Assert.True(claim.ConfirmSettlement(id, "PAY-1", Now));
        var revision = claim.Revision;
        Assert.False(claim.ConfirmSettlement(id, "PAY-2", Now));

        Assert.Equal(revision, claim.Revision);
        Assert.Equal("PAY-1", claim.Settlements[0].PaymentReference);
    }

    [Fact]
    public void A_failed_settlement_returns_to_approved_and_can_be_tried_again()
    {
        var claim = InStatus(ClaimStatus.SettlementPending);
        var first = claim.Settlements[0].Id;

        Assert.True(claim.FailSettlement(first, "Account closed", Now));
        Assert.False(claim.FailSettlement(first, "Account closed", Now));
        Assert.Equal(ClaimStatus.Approved, claim.Status);

        var second = claim.RequestSettlement(Settler, Now);
        claim.ConfirmSettlement(second.Id, "PAY-2", Now);
        Assert.Equal(ClaimStatus.Settled, claim.Status);
        Assert.Throws<InvalidClaimTransitionException>(() => claim.ConfirmSettlement(first, "PAY-3", Now));
        Assert.Throws<InvalidClaimTransitionException>(() => claim.FailSettlement(second.Id, "late", Now));
    }

    [Fact]
    public void An_unknown_settlement_is_refused()
    {
        Assert.Equal("settlement.unknown", CodeOf(() => InStatus(ClaimStatus.SettlementPending).ConfirmSettlement(Guid.NewGuid(), "PAY", Now)));
    }

    [Fact]
    public void Recoveries_cannot_exceed_the_settlement()
    {
        var claim = InStatus(ClaimStatus.Settled);
        claim.RecordRecovery(Gbp(200), RecoverySource.Merchant, "R-1", Settler, Now);

        Assert.Equal("recovery.exceeds_settlement", CodeOf(() => claim.RecordRecovery(Gbp(50.01m), RecoverySource.Insurer, "R-2", Settler, Now)));
        Assert.Equal("recovery.amount_zero", CodeOf(() => claim.RecordRecovery(Gbp(0), RecoverySource.Insurer, "R-2", Settler, Now)));

        claim.RecordRecovery(Gbp(50), RecoverySource.Insurer, "R-2", Settler, Now);
        Assert.Equal(250m, claim.Recoveries.Sum(r => r.Amount.Amount));
    }

    [Fact]
    public void An_overdue_claim_escalates_once_per_interval_up_to_the_limit()
    {
        var claim = InStatus(ClaimStatus.Submitted);
        Assert.Equal(Now.AddDays(2), claim.SlaDueAt);
        Assert.False(claim.EscalateIfOverdue(Now.AddDays(1)));

        var late = Now.AddDays(2);
        Assert.True(claim.EscalateIfOverdue(late));
        Assert.False(claim.EscalateIfOverdue(late));
        Assert.True(claim.EscalateIfOverdue(late.AddDays(1)));
        Assert.True(claim.EscalateIfOverdue(late.AddDays(2)));
        Assert.False(claim.EscalateIfOverdue(late.AddDays(30)));
        Assert.Equal(SlaPolicy.MaxEscalationLevel, claim.EscalationLevel);

        claim.StartInvestigation(Investigator, Investigator, late);
        Assert.Equal(0, claim.EscalationLevel);
    }

    [Theory]
    [InlineData(ClaimStatus.Draft)]
    [InlineData(ClaimStatus.Validated)]
    [InlineData(ClaimStatus.Rejected)]
    [InlineData(ClaimStatus.Settled)]
    public void Statuses_without_a_deadline_never_escalate(ClaimStatus status)
    {
        var claim = InStatus(status);

        Assert.Null(claim.SlaDueAt);
        Assert.False(claim.EscalateIfOverdue(Now.AddYears(1)));
    }

    [Fact]
    public void Commercial_claims_get_longer_deadlines()
    {
        Assert.Equal(Now.AddDays(3), SlaPolicy.DueAt(ClaimStatus.Submitted, CustomerSegment.Commercial, Now));
        Assert.Equal(Now.AddDays(20), SlaPolicy.DueAt(ClaimStatus.UnderInvestigation, CustomerSegment.Commercial, Now));
        Assert.Equal(Now.AddDays(5), SlaPolicy.DueAt(ClaimStatus.PendingDecision, CustomerSegment.Commercial, Now));
    }

    private static Claim Register(Money claimed, string branch) => Claim.Register(
        branch,
        ClaimType.CardDispute,
        CustomerSegment.Consumer,
        Claimant.Of("CUST-1", "Asha Example", "asha@example.com", "12345678"),
        DisputedTransaction.Of("TXN-1", Gbp(100), new DateOnly(2026, 3, 1)),
        claimed,
        "Test",
        Processor,
        Now);
}

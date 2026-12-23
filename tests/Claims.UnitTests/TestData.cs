using Claims.Domain;

namespace Claims.UnitTests;

/// <summary>Deterministic people, dates and amounts, plus shortcuts that drive a claim to a given status.</summary>
internal static class TestData
{
    public const string Processor = "processor-1";
    public const string Investigator = "investigator-1";
    public const string OtherInvestigator = "investigator-2";
    public const string Approver = "approver-1";
    public const string OtherApprover = "approver-2";
    public const string Settler = "processor-2";

    public static readonly DateTimeOffset Now = new(2026, 3, 16, 9, 0, 0, TimeSpan.Zero);

    public static Money Gbp(decimal amount) => Money.Of(amount, "GBP");

    public static Claim Draft(decimal amount = 250m, ClaimType type = ClaimType.CardDispute, CustomerSegment segment = CustomerSegment.Consumer, int transactionAgeDays = 10) =>
        Claim.Register(
            "LDN01",
            type,
            segment,
            Claimant.Of("CUST-1", "Asha Example", "asha@example.com", "GB00EXMP00000012345678"),
            DisputedTransaction.Of("TXN-1", Gbp(amount), DateOnly.FromDateTime(Now.UtcDateTime).AddDays(-transactionAgeDays)),
            Gbp(amount),
            "Goods never arrived.",
            Processor,
            Now);

    public static EvidenceItem AddEvidence(this Claim claim, char hash = 'a') =>
        claim.AttachEvidence("receipt.pdf", "application/pdf", 1024, new string(hash, 64), "evidence/receipt.pdf", Processor, Now);

    public static Claim InStatus(ClaimStatus status, decimal amount = 250m)
    {
        var claim = Draft(amount);
        claim.AddEvidence();
        if (status == ClaimStatus.Draft)
        {
            return claim;
        }

        claim.Validate(Processor, Now);
        if (status == ClaimStatus.Validated)
        {
            return claim;
        }

        claim.Submit(Processor, Now);
        if (status == ClaimStatus.Submitted)
        {
            return claim;
        }

        claim.StartInvestigation(Investigator, Investigator, Now);
        if (status == ClaimStatus.UnderInvestigation)
        {
            return claim;
        }

        claim.CompleteInvestigation("Delivery was not proven.", InvestigationRecommendation.Approve, Investigator, Now);
        if (status == ClaimStatus.PendingDecision)
        {
            return claim;
        }

        if (status is ClaimStatus.Rejected or ClaimStatus.Disputed)
        {
            claim.Reject("Not supported by evidence.", Approver, Now);
            if (status == ClaimStatus.Disputed)
            {
                claim.Dispute("The signature is not mine.", Processor, Now);
            }

            return claim;
        }

        claim.Approve(Gbp(amount), "Supported by evidence.", Approver, Now);
        if (claim.Status == ClaimStatus.PendingDecision)
        {
            claim.Approve(Gbp(amount), "Second approval.", OtherApprover, Now);
        }

        if (status == ClaimStatus.Approved)
        {
            return claim;
        }

        var settlement = claim.RequestSettlement(Settler, Now);
        if (status == ClaimStatus.Settled)
        {
            claim.ConfirmSettlement(settlement.Id, "PAY-1", Now);
        }

        return claim;
    }

    public static string CodeOf(Action action) => Assert.ThrowsAny<DomainException>(action).Code;
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

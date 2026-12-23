namespace Claims.Domain;

/// <summary>
/// Business thresholds. The numbers are illustrative defaults for this reference solution. Your operations,
/// risk and compliance teams must set the real ones.
/// </summary>
public static class ClaimPolicy
{
    public const int ConsumerFilingWindowDays = 120;
    public const int CommercialFilingWindowDays = 60;
    public const decimal DualApprovalThreshold = 10_000m;
    public const int MaxEvidenceItems = 50;

    public static int FilingWindowDays(CustomerSegment segment) =>
        segment == CustomerSegment.Consumer ? ConsumerFilingWindowDays : CommercialFilingWindowDays;

    public static bool RequiresEvidence(ClaimType type) => type != ClaimType.FeeDispute;

    public static int RequiredApprovals(Money amount) => amount.Amount > DualApprovalThreshold ? 2 : 1;
}

/// <summary>Turnaround target for each stage in calendar days, and how often an overdue claim is escalated.</summary>
public static class SlaPolicy
{
    public const int MaxEscalationLevel = 3;

    public static readonly TimeSpan EscalationInterval = TimeSpan.FromDays(1);

    public static DateTimeOffset? DueAt(ClaimStatus status, CustomerSegment segment, DateTimeOffset now)
    {
        var consumer = segment == CustomerSegment.Consumer;
        int? days = status switch
        {
            ClaimStatus.Submitted => consumer ? 2 : 3,
            ClaimStatus.UnderInvestigation => consumer ? 10 : 20,
            ClaimStatus.PendingDecision => consumer ? 3 : 5,
            ClaimStatus.Disputed => 5,
            ClaimStatus.Approved => 2,
            ClaimStatus.SettlementPending => 1,
            _ => null,
        };

        return days is null ? null : now.AddDays(days.Value);
    }
}

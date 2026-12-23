using Claims.Domain;

namespace Claims.Application.Commands;

/// <summary>What a command returns: enough for the caller to know where the claim stands now.</summary>
public sealed record ClaimSnapshot(Guid Id, string Reference, ClaimStatus Status, int Revision, DateTimeOffset? SlaDueAt)
{
    public static ClaimSnapshot From(Claim claim) =>
        new(claim.Id.Value, claim.Reference, claim.Status, claim.Revision, claim.SlaDueAt);
}

public sealed record RegisterClaimCommand(
    string BranchCode,
    ClaimType Type,
    CustomerSegment Segment,
    string CustomerId,
    string FullName,
    string Email,
    string AccountNumber,
    string TransactionReference,
    decimal TransactionAmount,
    DateOnly TransactionPostedOn,
    decimal ClaimedAmount,
    string Currency,
    string Description);

public sealed record AttachEvidenceCommand(string FileName, string ContentType, long SizeBytes, string Sha256, string StorageKey);

public sealed record CompleteInvestigationCommand(string Findings, InvestigationRecommendation Recommendation);

public sealed record ApproveClaimCommand(decimal Amount, string Currency, string Reason);

public sealed record RecordRecoveryCommand(decimal Amount, string Currency, RecoverySource Source, string Reference);

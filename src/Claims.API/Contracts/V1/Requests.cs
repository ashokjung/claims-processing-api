using Claims.Application.Commands;
using Claims.Domain;

namespace Claims.API.Contracts.V1;

/// <summary>Marks request bodies, so the validation and idempotency filters can find them.</summary>
public interface IRequestBody;

public sealed record MoneyDto(decimal Amount, string Currency);

public sealed record ClaimantRequest(string CustomerId, string FullName, string Email, string AccountNumber);

public sealed record TransactionRequest(string Reference, decimal Amount, DateOnly PostedOn);

public sealed record RegisterClaimRequest(
    string BranchCode,
    ClaimType Type,
    CustomerSegment Segment,
    ClaimantRequest Claimant,
    TransactionRequest Transaction,
    MoneyDto ClaimedAmount,
    string Description) : IRequestBody
{
    public RegisterClaimCommand ToCommand() => new(
        BranchCode,
        Type,
        Segment,
        Claimant.CustomerId,
        Claimant.FullName,
        Claimant.Email,
        Claimant.AccountNumber,
        Transaction.Reference,
        Transaction.Amount,
        Transaction.PostedOn,
        ClaimedAmount.Amount,
        ClaimedAmount.Currency,
        Description);
}

public sealed record AttachEvidenceRequest(string FileName, string ContentType, long SizeBytes, string Sha256, string StorageKey) : IRequestBody
{
    public AttachEvidenceCommand ToCommand() => new(FileName, ContentType, SizeBytes, Sha256, StorageKey);
}

/// <summary>Leave the investigator empty to take the claim yourself.</summary>
public sealed record StartInvestigationRequest(string? InvestigatorId) : IRequestBody;

public sealed record CompleteInvestigationRequest(string Findings, InvestigationRecommendation Recommendation) : IRequestBody
{
    public CompleteInvestigationCommand ToCommand() => new(Findings, Recommendation);
}

public sealed record ApproveClaimRequest(MoneyDto ApprovedAmount, string Reason) : IRequestBody
{
    public ApproveClaimCommand ToCommand() => new(ApprovedAmount.Amount, ApprovedAmount.Currency, Reason);
}

public sealed record RejectClaimRequest(string Reason) : IRequestBody;

public sealed record DisputeClaimRequest(string Reason) : IRequestBody;

public sealed record RecordRecoveryRequest(MoneyDto Amount, RecoverySource Source, string Reference) : IRequestBody
{
    public RecordRecoveryCommand ToCommand() => new(Amount.Amount, Amount.Currency, Source, Reference);
}

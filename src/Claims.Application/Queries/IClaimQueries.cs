using Claims.Application.Security;
using Claims.Domain;

namespace Claims.Application.Queries;

public enum ClaimSortField
{
    CreatedAt,
    UpdatedAt,
    ClaimedAmount,
    SlaDueAt,
}

public sealed record ClaimSearch(
    ClaimStatus? Status = null,
    ClaimType? Type = null,
    string? BranchCode = null,
    DateTimeOffset? CreatedFrom = null,
    DateTimeOffset? CreatedTo = null,
    bool? Overdue = null,
    ClaimSortField SortBy = ClaimSortField.CreatedAt,
    bool Descending = true,
    int Page = 1,
    int PageSize = 20);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalItems);

public sealed record ClaimSummary(
    Guid Id,
    string Reference,
    string BranchCode,
    ClaimType Type,
    CustomerSegment Segment,
    ClaimStatus Status,
    decimal ClaimedAmount,
    string Currency,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? SlaDueAt,
    int EscalationLevel);

public sealed record EvidenceView(Guid Id, string FileName, string ContentType, long SizeBytes, string Sha256, string UploadedBy, DateTimeOffset UploadedAt);

public sealed record SettlementView(Guid Id, SettlementStatus Status, decimal Amount, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt, string? PaymentReference, string? FailureReason);

public sealed record ClaimDetails(
    ClaimSummary Summary,
    string TransactionReference,
    decimal TransactionAmount,
    DateOnly TransactionPostedOn,
    decimal? ApprovedAmount,
    string Description,
    string? AssignedInvestigatorId,
    string CustomerId,
    string MaskedAccountNumber,
    int Revision,
    IReadOnlyList<EvidenceView> Evidence,
    IReadOnlyList<SettlementView> Settlements,
    decimal RecoveredAmount);

public sealed record HistoryView(int Revision, string Action, ClaimStatus? FromStatus, ClaimStatus ToStatus, string Actor, string? Note, DateTimeOffset OccurredAt);

public sealed record ClaimantView(string CustomerId, string FullName, string Email, string AccountNumber);

/// <summary>
/// Read side. The methods project straight from the database into read models without loading the aggregate.
/// Every method applies <see cref="ClaimScope"/> for the actor.
/// </summary>
public interface IClaimQueries
{
    Task<PagedResult<ClaimSummary>> SearchAsync(ClaimSearch search, Actor actor, CancellationToken cancellationToken);

    Task<ClaimDetails> GetAsync(Guid claimId, Actor actor, CancellationToken cancellationToken);

    Task<PagedResult<HistoryView>> GetHistoryAsync(Guid claimId, Actor actor, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>Returns unmasked personal data and writes an access audit record in the same transaction.</summary>
    Task<ClaimantView> GetClaimantAsync(Guid claimId, Actor actor, string purpose, CancellationToken cancellationToken);
}

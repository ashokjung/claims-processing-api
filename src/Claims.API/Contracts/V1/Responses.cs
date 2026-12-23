using Claims.Application.Commands;
using Claims.Application.Queries;
using Claims.Domain;

namespace Claims.API.Contracts.V1;

/// <summary>Where a claim stands after a command. Send the revision back as If-Match to detect changes by others.</summary>
public sealed record ClaimStatusResponse(Guid Id, string Reference, ClaimStatus Status, int Revision, DateTimeOffset? SlaDueAt)
{
    public static ClaimStatusResponse From(ClaimSnapshot s) => new(s.Id, s.Reference, s.Status, s.Revision, s.SlaDueAt);
}

public sealed record ClaimSummaryResponse(
    Guid Id,
    string Reference,
    string BranchCode,
    ClaimType Type,
    CustomerSegment Segment,
    ClaimStatus Status,
    MoneyDto ClaimedAmount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? SlaDueAt,
    int EscalationLevel)
{
    public static ClaimSummaryResponse From(ClaimSummary s) => new(
        s.Id, s.Reference, s.BranchCode, s.Type, s.Segment, s.Status, new MoneyDto(s.ClaimedAmount, s.Currency), s.CreatedAt, s.UpdatedAt, s.SlaDueAt, s.EscalationLevel);
}

public sealed record EvidenceResponse(Guid Id, string FileName, string ContentType, long SizeBytes, string Sha256, string UploadedBy, DateTimeOffset UploadedAt);

public sealed record SettlementResponse(Guid Id, SettlementStatus Status, MoneyDto Amount, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt, string? PaymentReference, string? FailureReason);

public sealed record ClaimResponse(
    ClaimSummaryResponse Summary,
    TransactionRequest Transaction,
    MoneyDto? ApprovedAmount,
    MoneyDto RecoveredAmount,
    string Description,
    string? AssignedInvestigatorId,
    string CustomerId,
    string MaskedAccountNumber,
    int Revision,
    IReadOnlyList<EvidenceResponse> Evidence,
    IReadOnlyList<SettlementResponse> Settlements)
{
    public static ClaimResponse From(ClaimDetails d)
    {
        var currency = d.Summary.Currency;
        return new ClaimResponse(
            ClaimSummaryResponse.From(d.Summary),
            new TransactionRequest(d.TransactionReference, d.TransactionAmount, d.TransactionPostedOn),
            d.ApprovedAmount is { } approved ? new MoneyDto(approved, currency) : null,
            new MoneyDto(d.RecoveredAmount, currency),
            d.Description,
            d.AssignedInvestigatorId,
            d.CustomerId,
            d.MaskedAccountNumber,
            d.Revision,
            [.. d.Evidence.Select(e => new EvidenceResponse(e.Id, e.FileName, e.ContentType, e.SizeBytes, e.Sha256, e.UploadedBy, e.UploadedAt))],
            [.. d.Settlements.Select(s => new SettlementResponse(s.Id, s.Status, new MoneyDto(s.Amount, currency), s.RequestedAt, s.CompletedAt, s.PaymentReference, s.FailureReason))]);
    }
}

public sealed record HistoryEntryResponse(int Revision, string Action, ClaimStatus? FromStatus, ClaimStatus ToStatus, string Actor, string? Note, DateTimeOffset OccurredAt)
{
    public static HistoryEntryResponse From(HistoryView h) => new(h.Revision, h.Action, h.FromStatus, h.ToStatus, h.Actor, h.Note, h.OccurredAt);
}

/// <summary>Unmasked personal data. Every read is written to the access audit.</summary>
public sealed record ClaimantResponse(string CustomerId, string FullName, string Email, string AccountNumber)
{
    public static ClaimantResponse From(ClaimantView c) => new(c.CustomerId, c.FullName, c.Email, c.AccountNumber);
}

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalItems, int TotalPages);

public static class PagedResponse
{
    public static PagedResponse<T> From<TSource, T>(PagedResult<TSource> result, Func<TSource, T> map) => new(
        [.. result.Items.Select(map)],
        result.Page,
        result.PageSize,
        result.TotalItems,
        (int)Math.Ceiling(result.TotalItems / (double)result.PageSize));
}

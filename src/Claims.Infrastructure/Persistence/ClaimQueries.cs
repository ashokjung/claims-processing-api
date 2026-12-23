using Claims.Application;
using Claims.Application.Queries;
using Claims.Application.Security;
using Claims.Domain;
using Microsoft.EntityFrameworkCore;

namespace Claims.Infrastructure.Persistence;

public sealed class ClaimQueries(ClaimsDbContext db, ICorrelationContext correlation, TimeProvider clock) : IClaimQueries
{
    public async Task<PagedResult<ClaimSummary>> SearchAsync(ClaimSearch search, Actor actor, CancellationToken cancellationToken)
    {
        var query = Visible(actor);
        if (search.Status is { } status)
        {
            query = query.Where(c => c.Status == status);
        }

        if (search.Type is { } type)
        {
            query = query.Where(c => c.Type == type);
        }

        if (search.BranchCode is { } branch)
        {
            query = query.Where(c => c.BranchCode == branch);
        }

        if (search.CreatedFrom is { } from)
        {
            query = query.Where(c => c.CreatedAt >= from);
        }

        if (search.CreatedTo is { } to)
        {
            query = query.Where(c => c.CreatedAt < to);
        }

        if (search.Overdue is { } overdue)
        {
            var now = clock.GetUtcNow();
            query = overdue ? query.Where(c => c.SlaDueAt < now) : query.Where(c => c.SlaDueAt == null || c.SlaDueAt >= now);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await Sort(query, search)
            .Skip((search.Page - 1) * search.PageSize)
            .Take(search.PageSize)
            .Select(c => new ClaimSummary(
                c.Id.Value,
                c.Reference,
                c.BranchCode,
                c.Type,
                c.Segment,
                c.Status,
                c.ClaimedAmount.Amount,
                c.ClaimedAmount.Currency,
                c.CreatedAt,
                c.UpdatedAt,
                c.SlaDueAt,
                c.EscalationLevel))
            .ToListAsync(cancellationToken);

        return new PagedResult<ClaimSummary>(items, search.Page, search.PageSize, total);
    }

    public async Task<ClaimDetails> GetAsync(Guid claimId, Actor actor, CancellationToken cancellationToken)
    {
        var id = new ClaimId(claimId);
        var row = await Visible(actor)
            .Where(c => c.Id == id)
            .AsSplitQuery()
            .Select(c => new
            {
                Summary = new ClaimSummary(
                    c.Id.Value,
                    c.Reference,
                    c.BranchCode,
                    c.Type,
                    c.Segment,
                    c.Status,
                    c.ClaimedAmount.Amount,
                    c.ClaimedAmount.Currency,
                    c.CreatedAt,
                    c.UpdatedAt,
                    c.SlaDueAt,
                    c.EscalationLevel),
                TransactionReference = c.Transaction.Reference,
                TransactionAmount = c.Transaction.Amount.Amount,
                c.Transaction.PostedOn,
                ApprovedAmount = c.ApprovedAmount == null ? (decimal?)null : c.ApprovedAmount.Amount,
                c.Description,
                c.AssignedInvestigatorId,
                c.Claimant.CustomerId,
                c.Claimant.AccountNumber,
                c.Revision,
                Evidence = c.Evidence
                    .OrderBy(e => e.UploadedAt)
                    .Select(e => new EvidenceView(e.Id, e.FileName, e.ContentType, e.SizeBytes, e.Sha256, e.UploadedBy, e.UploadedAt))
                    .ToList(),
                Settlements = c.Settlements
                    .OrderBy(s => s.RequestedAt)
                    .Select(s => new SettlementView(s.Id, s.Status, s.Amount.Amount, s.RequestedAt, s.CompletedAt, s.PaymentReference, s.FailureReason))
                    .ToList(),
                Recovered = c.Recoveries.Select(r => r.Amount.Amount).ToList(),
            })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new ClaimNotFoundException(claimId);

        return new ClaimDetails(
            row.Summary,
            row.TransactionReference,
            row.TransactionAmount,
            row.PostedOn,
            row.ApprovedAmount,
            row.Description,
            row.AssignedInvestigatorId,
            row.CustomerId,
            Masking.AccountNumber(row.AccountNumber),
            row.Revision,
            row.Evidence,
            row.Settlements,
            row.Recovered.Sum());
    }

    public async Task<PagedResult<HistoryView>> GetHistoryAsync(Guid claimId, Actor actor, int page, int pageSize, CancellationToken cancellationToken)
    {
        var id = new ClaimId(claimId);
        var claim = Visible(actor).Where(c => c.Id == id);
        if (!await claim.AnyAsync(cancellationToken))
        {
            throw new ClaimNotFoundException(claimId);
        }

        var history = claim.SelectMany(c => c.History);
        var total = await history.CountAsync(cancellationToken);
        var items = await history
            .OrderBy(h => h.Revision)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(h => new HistoryView(h.Revision, h.Action, h.FromStatus, h.ToStatus, h.Actor, h.Note, h.OccurredAt))
            .ToListAsync(cancellationToken);

        return new PagedResult<HistoryView>(items, page, pageSize, total);
    }

    public async Task<ClaimantView> GetClaimantAsync(Guid claimId, Actor actor, string purpose, CancellationToken cancellationToken)
    {
        var id = new ClaimId(claimId);
        var claimant = await Visible(actor)
            .Where(c => c.Id == id)
            .Select(c => new ClaimantView(c.Claimant.CustomerId, c.Claimant.FullName, c.Claimant.Email, c.Claimant.AccountNumber))
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new ClaimNotFoundException(claimId);

        // The audit row is saved before the data is returned. If the audit fails, the caller sees no personal data.
        db.AccessAudit.Add(new AccessAuditRecord
        {
            Id = Guid.CreateVersion7(),
            ClaimId = claimId,
            UserId = actor.UserId,
            Action = "ClaimantViewed",
            Purpose = purpose,
            CorrelationId = correlation.CorrelationId,
            OccurredAt = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(cancellationToken);
        return claimant;
    }

    private IQueryable<Claim> Visible(Actor actor) => db.Claims.AsNoTracking().Where(ClaimScope.For(actor));

    /// <summary>The id is always the last sort key. Without a unique tie breaker, rows could repeat or vanish between pages.</summary>
    private static IOrderedQueryable<Claim> Sort(IQueryable<Claim> query, ClaimSearch search)
    {
        var ordered = (search.SortBy, search.Descending) switch
        {
            (ClaimSortField.UpdatedAt, true) => query.OrderByDescending(c => c.UpdatedAt),
            (ClaimSortField.UpdatedAt, false) => query.OrderBy(c => c.UpdatedAt),
            (ClaimSortField.ClaimedAmount, true) => query.OrderByDescending(c => c.ClaimedAmount.Amount),
            (ClaimSortField.ClaimedAmount, false) => query.OrderBy(c => c.ClaimedAmount.Amount),
            (ClaimSortField.SlaDueAt, true) => query.OrderByDescending(c => c.SlaDueAt),
            (ClaimSortField.SlaDueAt, false) => query.OrderBy(c => c.SlaDueAt),
            (_, true) => query.OrderByDescending(c => c.CreatedAt),
            (_, false) => query.OrderBy(c => c.CreatedAt),
        };

        return ordered.ThenBy(c => c.Id);
    }
}

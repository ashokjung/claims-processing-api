using Claims.Application;
using Claims.Application.Messaging;
using Claims.Domain;
using Claims.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Claims.Infrastructure.Workers;

/// <summary>Raises the escalation level of claims that are past their SLA date.</summary>
public sealed class SlaEscalationJob(ClaimsDbContext db, IServiceScopeFactory scopes, TimeProvider clock, ILogger<SlaEscalationJob> logger) : IPeriodicJob
{
    private const int BatchSize = 100;

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var overdue = await db.Claims.AsNoTracking()
            .Where(c => c.SlaDueAt <= now && c.EscalationLevel < SlaPolicy.MaxEscalationLevel)
            .OrderBy(c => c.SlaDueAt)
            .Take(BatchSize)
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);

        var escalated = 0;
        foreach (var id in overdue)
        {
            // One scope and one transaction per claim, so a conflict on one claim does not undo the others.
            await using var scope = scopes.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IClaimRepository>();
            try
            {
                var claim = await repository.GetForSystemAsync(id.Value, cancellationToken);
                if (claim.EscalateIfOverdue(now))
                {
                    await repository.SaveAsync(cancellationToken);
                    escalated++;
                }
            }
            catch (ConcurrencyConflictException)
            {
                logger.LogInformation("Claim {ClaimId} changed during escalation and will be checked again on the next run", id);
            }
        }

        return escalated;
    }
}

/// <summary>
/// Finds settlements that should have finished by now and sends the request again. This is safe because the
/// payment gateway and the claim both treat a repeated settlement id as already done.
/// </summary>
public sealed class SettlementReconciliationJob(ClaimsDbContext db, TimeProvider clock, ILogger<SettlementReconciliationJob> logger) : IPeriodicJob
{
    public static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(15);

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var cutoff = clock.GetUtcNow() - StuckAfter;
        var stuck = await db.Claims.AsNoTracking()
            .Where(c => c.Status == ClaimStatus.SettlementPending)
            .SelectMany(
                c => c.Settlements.Where(s => s.Status == SettlementStatus.Requested && s.RequestedAt < cutoff),
                (c, s) => new { ClaimId = c.Id, s.Id, s.RequestedAt, s.Amount.Amount, s.Amount.Currency })
            .OrderBy(s => s.RequestedAt)
            .Take(100)
            .ToListAsync(cancellationToken);

        foreach (var settlement in stuck)
        {
            logger.LogWarning("Settlement {SettlementId} for claim {ClaimId} is overdue and will be requested again", settlement.Id, settlement.ClaimId);
            db.AddToOutbox(new SettlementRequestedV1(settlement.ClaimId.Value, settlement.Id, settlement.Amount, settlement.Currency), clock.GetUtcNow());
        }

        await db.SaveChangesAsync(cancellationToken);
        return stuck.Count;
    }
}

/// <summary>Deletes technical rows that are no longer needed. Claims, history and the access audit are never touched.</summary>
public sealed class RetentionJob(ClaimsDbContext db, TimeProvider clock) : IPeriodicJob
{
    public static readonly TimeSpan IdempotencyRetention = TimeSpan.FromDays(7);
    public static readonly TimeSpan OutboxRetention = TimeSpan.FromDays(7);
    public static readonly TimeSpan InboxRetention = TimeSpan.FromDays(30);

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var idempotencyCutoff = now - IdempotencyRetention;
        var outboxCutoff = now - OutboxRetention;
        var inboxCutoff = now - InboxRetention;
        return await db.IdempotencyRecords.Where(r => r.CreatedAt < idempotencyCutoff).ExecuteDeleteAsync(cancellationToken)
            + await db.Outbox.Where(m => m.PublishedAt < outboxCutoff).ExecuteDeleteAsync(cancellationToken)
            + await db.Inbox.Where(m => m.ProcessedAt < inboxCutoff).ExecuteDeleteAsync(cancellationToken);
    }
}

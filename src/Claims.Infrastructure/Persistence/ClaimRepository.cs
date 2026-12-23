using Claims.Application;
using Claims.Application.Security;
using Claims.Domain;
using Claims.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Claims.Infrastructure.Persistence;

public sealed class ClaimRepository(ClaimsDbContext db) : IClaimRepository
{
    public Task<Claim> GetForActorAsync(Guid claimId, Actor actor, CancellationToken cancellationToken) =>
        LoadAsync(db.Claims.Where(ClaimScope.For(actor)), claimId, cancellationToken);

    public Task<Claim> GetForSystemAsync(Guid claimId, CancellationToken cancellationToken) =>
        LoadAsync(db.Claims, claimId, cancellationToken);

    public Task<bool> HasOpenClaimForTransactionAsync(string transactionReference, CancellationToken cancellationToken) =>
        db.Claims.AnyAsync(c => c.Transaction.Reference == transactionReference && c.Status != ClaimStatus.Rejected, cancellationToken);

    public void Add(Claim claim) => db.Claims.Add(claim);

    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConcurrencyConflictException("The claim was changed by someone else. Reload it and try again.");
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } violation)
        {
            if (violation.ConstraintName == ClaimConfiguration.OpenTransactionIndex)
            {
                var reference = db.ChangeTracker.Entries<Claim>().First().Entity.Transaction.Reference;
                throw new DuplicateClaimException(reference);
            }

            // Two writers can also collide on a child table's unique index, such as history (claim_id, revision).
            throw new ConcurrencyConflictException("The claim was changed by someone else. Reload it and try again.");
        }
    }

    /// <summary>The whole aggregate is tracked. Split queries avoid multiplying rows across six child tables.</summary>
    private static async Task<Claim> LoadAsync(IQueryable<Claim> source, Guid claimId, CancellationToken cancellationToken)
    {
        var id = new ClaimId(claimId);
        return await source.AsSplitQuery().SingleOrDefaultAsync(c => c.Id == id, cancellationToken)
            ?? throw new ClaimNotFoundException(claimId);
    }
}

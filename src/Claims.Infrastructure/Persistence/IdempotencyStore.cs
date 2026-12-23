using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Claims.Infrastructure.Persistence;

public sealed record StoredResponse(int StatusCode, string? Body, string? Location);

/// <summary>The same Idempotency-Key was sent with a different request.</summary>
public sealed class IdempotencyKeyReusedException() : Exception("This Idempotency-Key was already used for a different request.");

/// <summary>
/// Runs a command and stores its response in one database transaction. A second request with the same key waits
/// on the primary key until the first one commits, then gets the stored response. If the command fails, the
/// transaction rolls back and the key is free again.
/// </summary>
public sealed class IdempotencyStore(ClaimsDbContext db, TimeProvider clock) : IAsyncDisposable
{
    private IDbContextTransaction? _transaction;

    /// <summary>Returns the stored response for a repeated request, or null when the caller should run the command.</summary>
    public async Task<StoredResponse?> BeginAsync(string userId, string key, string requestHash, CancellationToken cancellationToken)
    {
        _transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var inserted = await db.Database.ExecuteSqlAsync(
            $"INSERT INTO claims.idempotency_records (user_id, key, request_hash, created_at) VALUES ({userId}, {key}, {requestHash}, {now}) ON CONFLICT DO NOTHING",
            cancellationToken);
        if (inserted == 1)
        {
            return null;
        }

        var existing = await db.IdempotencyRecords.AsNoTracking().SingleAsync(r => r.UserId == userId && r.Key == key, cancellationToken);
        await _transaction.RollbackAsync(cancellationToken);

        return existing.RequestHash == requestHash
            ? new StoredResponse(existing.StatusCode!.Value, existing.ResponseBody, existing.Location)
            : throw new IdempotencyKeyReusedException();
    }

    public async Task CompleteAsync(string userId, string key, StoredResponse response, CancellationToken cancellationToken)
    {
        await db.IdempotencyRecords
            .Where(r => r.UserId == userId && r.Key == key)
            .ExecuteUpdateAsync(
                s => s.SetProperty(r => r.StatusCode, response.StatusCode)
                    .SetProperty(r => r.ResponseBody, response.Body)
                    .SetProperty(r => r.Location, response.Location),
                cancellationToken);
        await _transaction!.CommitAsync(cancellationToken);
    }

    /// <summary>Disposing without <see cref="CompleteAsync"/> rolls everything back.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
        {
            await _transaction.DisposeAsync();
        }
    }
}

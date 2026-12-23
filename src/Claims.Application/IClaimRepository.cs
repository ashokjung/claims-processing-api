using Claims.Application.Security;
using Claims.Domain;

namespace Claims.Application;

/// <summary>
/// Loads and saves the claim aggregate. This is the only repository in the solution. It exists because every
/// load must be complete and must apply <see cref="ClaimScope"/>. Read models bypass it (see IClaimQueries).
/// </summary>
public interface IClaimRepository
{
    /// <summary>Loads a claim the actor may see, or throws <see cref="ClaimNotFoundException"/>.</summary>
    Task<Claim> GetForActorAsync(Guid claimId, Actor actor, CancellationToken cancellationToken);

    /// <summary>Loads a claim for background work that has no user. Never call this from a request.</summary>
    Task<Claim> GetForSystemAsync(Guid claimId, CancellationToken cancellationToken);

    Task<bool> HasOpenClaimForTransactionAsync(string transactionReference, CancellationToken cancellationToken);

    void Add(Claim claim);

    /// <summary>Saves the aggregate, its history and its outbox messages in one transaction.</summary>
    Task SaveAsync(CancellationToken cancellationToken);
}

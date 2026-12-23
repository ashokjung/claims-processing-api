using Claims.Application.Security;
using Claims.Domain;

namespace Claims.Application.Commands;

/// <summary>Use case: take in a new claim as a draft.</summary>
public sealed class RegisterClaim(IClaimRepository repository, IActorProvider actors, TimeProvider clock)
{
    public async Task<ClaimSnapshot> ExecuteAsync(RegisterClaimCommand command, CancellationToken cancellationToken)
    {
        var actor = actors.Current;
        var branch = command.BranchCode.Trim().ToUpperInvariant();
        if (!actor.IsInRole(Roles.Admin) && !actor.Branches.Contains(branch))
        {
            throw new AccessDeniedException("You can only register claims for your own branches.");
        }

        var transaction = DisputedTransaction.Of(
            command.TransactionReference,
            Money.Of(command.TransactionAmount, command.Currency),
            command.TransactionPostedOn);

        // A friendly early answer. The partial unique index in the database is what actually prevents a race.
        if (await repository.HasOpenClaimForTransactionAsync(transaction.Reference, cancellationToken))
        {
            throw new DuplicateClaimException(transaction.Reference);
        }

        var claim = Claim.Register(
            branch,
            command.Type,
            command.Segment,
            Claimant.Of(command.CustomerId, command.FullName, command.Email, command.AccountNumber),
            transaction,
            Money.Of(command.ClaimedAmount, command.Currency),
            command.Description,
            actor.UserId,
            clock.GetUtcNow());

        repository.Add(claim);
        await repository.SaveAsync(cancellationToken);
        return ClaimSnapshot.From(claim);
    }
}

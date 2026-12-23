using Claims.Application.Security;
using Claims.Domain;

namespace Claims.Application.Commands;

/// <summary>
/// The use cases that change an existing claim. They all follow the same three steps (scoped load, one domain
/// call, save), so they share a class and one private method instead of a mediator pipeline.
/// </summary>
public sealed class ClaimCommands(IClaimRepository repository, IActorProvider actors, TimeProvider clock)
{
    public Task<ClaimSnapshot> AttachEvidenceAsync(Guid id, AttachEvidenceCommand command, int? expectedRevision, CancellationToken cancellationToken) =>
        ChangeAsync(id, expectedRevision, (claim, actor, now) => claim.AttachEvidence(command.FileName, command.ContentType, command.SizeBytes, command.Sha256, command.StorageKey, actor.UserId, now), cancellationToken);

    public Task<ClaimSnapshot> ValidateAsync(Guid id, int? expectedRevision, CancellationToken cancellationToken) =>
        ChangeAsync(id, expectedRevision, (claim, actor, now) => claim.Validate(actor.UserId, now), cancellationToken);

    public Task<ClaimSnapshot> SubmitAsync(Guid id, int? expectedRevision, CancellationToken cancellationToken) =>
        ChangeAsync(id, expectedRevision, (claim, actor, now) => claim.Submit(actor.UserId, now), cancellationToken);

    /// <summary>Investigators may only assign themselves. Administrators may assign anyone.</summary>
    public Task<ClaimSnapshot> StartInvestigationAsync(Guid id, string? investigatorId, int? expectedRevision, CancellationToken cancellationToken) =>
        ChangeAsync(
            id,
            expectedRevision,
            (claim, actor, now) =>
            {
                var assignee = investigatorId ?? actor.UserId;
                if (assignee != actor.UserId && !actor.IsInRole(Roles.Admin))
                {
                    throw new AccessDeniedException("Only an administrator can assign an investigation to someone else.");
                }

                if (assignee == actor.UserId && !actor.IsInRole(Roles.Investigator))
                {
                    throw new AccessDeniedException("You need the INVESTIGATOR role to take an investigation yourself.");
                }

                claim.StartInvestigation(assignee, actor.UserId, now);
            },
            cancellationToken);

    public Task<ClaimSnapshot> CompleteInvestigationAsync(Guid id, CompleteInvestigationCommand command, int? expectedRevision, CancellationToken cancellationToken) =>
        ChangeAsync(id, expectedRevision, (claim, actor, now) => claim.CompleteInvestigation(command.Findings, command.Recommendation, actor.UserId, now), cancellationToken);

    public Task<ClaimSnapshot> ApproveAsync(Guid id, ApproveClaimCommand command, int? expectedRevision, CancellationToken cancellationToken) =>
        ChangeAsync(id, expectedRevision, (claim, actor, now) => claim.Approve(Money.Of(command.Amount, command.Currency), command.Reason, actor.UserId, now), cancellationToken);

    public Task<ClaimSnapshot> RejectAsync(Guid id, string reason, int? expectedRevision, CancellationToken cancellationToken) =>
        ChangeAsync(id, expectedRevision, (claim, actor, now) => claim.Reject(reason, actor.UserId, now), cancellationToken);

    public Task<ClaimSnapshot> DisputeAsync(Guid id, string reason, int? expectedRevision, CancellationToken cancellationToken) =>
        ChangeAsync(id, expectedRevision, (claim, actor, now) => claim.Dispute(reason, actor.UserId, now), cancellationToken);

    public Task<ClaimSnapshot> RequestSettlementAsync(Guid id, int? expectedRevision, CancellationToken cancellationToken) =>
        ChangeAsync(id, expectedRevision, (claim, actor, now) => claim.RequestSettlement(actor.UserId, now), cancellationToken);

    public Task<ClaimSnapshot> RecordRecoveryAsync(Guid id, RecordRecoveryCommand command, int? expectedRevision, CancellationToken cancellationToken) =>
        ChangeAsync(id, expectedRevision, (claim, actor, now) => claim.RecordRecovery(Money.Of(command.Amount, command.Currency), command.Source, command.Reference, actor.UserId, now), cancellationToken);

    private async Task<ClaimSnapshot> ChangeAsync(Guid id, int? expectedRevision, Action<Claim, Actor, DateTimeOffset> change, CancellationToken cancellationToken)
    {
        var actor = actors.Current;
        var claim = await repository.GetForActorAsync(id, actor, cancellationToken);
        if (expectedRevision is { } expected && expected != claim.Revision)
        {
            throw new StaleRevisionException(expected, claim.Revision);
        }

        change(claim, actor, clock.GetUtcNow());
        await repository.SaveAsync(cancellationToken);
        return ClaimSnapshot.From(claim);
    }
}

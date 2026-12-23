using System.Linq.Expressions;
using Claims.Domain;

namespace Claims.Application.Security;

/// <summary>
/// Resource-level access rule. Every query and every aggregate load applies this one expression, so there is
/// no second copy of the rule to forget or to drift.
/// </summary>
public static class ClaimScope
{
    public static Expression<Func<Claim, bool>> For(Actor actor)
    {
        var allBranches = actor.IsInRole(Roles.Admin) || actor.IsInRole(Roles.Auditor);
        var ownBranches = actor.IsInRole(Roles.Processor) || actor.IsInRole(Roles.Approver);
        var investigator = actor.IsInRole(Roles.Investigator);
        var userId = actor.UserId;
        var branches = actor.Branches.ToArray();

        return claim =>
            allBranches
            || (ownBranches && branches.Contains(claim.BranchCode))
            || (investigator
                && (claim.AssignedInvestigatorId == userId
                    || (branches.Contains(claim.BranchCode)
                        && (claim.Status == ClaimStatus.Submitted || claim.Status == ClaimStatus.Disputed))));
    }
}

namespace Claims.Application.Security;

public static class Roles
{
    public const string Admin = "CLAIMS_ADMIN";
    public const string Processor = "CLAIMS_PROCESSOR";
    public const string Investigator = "INVESTIGATOR";
    public const string Approver = "APPROVER";
    public const string Auditor = "AUDITOR";
}

/// <summary>The authenticated caller, reduced to what authorization decisions need.</summary>
public sealed record Actor(string UserId, IReadOnlySet<string> Roles, IReadOnlySet<string> Branches)
{
    public bool IsInRole(string role) => Roles.Contains(role);
}

/// <summary>Supplies the caller of the current request.</summary>
public interface IActorProvider
{
    Actor Current { get; }
}

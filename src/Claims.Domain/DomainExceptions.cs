namespace Claims.Domain;

/// <summary>Base type for every rule the domain refuses to break. <see cref="Code"/> is stable and safe to expose.</summary>
public abstract class DomainException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>A business invariant would be violated.</summary>
public sealed class BusinessRuleException(string code, string message) : DomainException(code, message);

/// <summary>The requested action is not allowed from the claim's current status.</summary>
public sealed class InvalidClaimTransitionException(ClaimStatus from, string action)
    : DomainException("claim.invalid_transition", $"A claim in status '{from}' cannot be moved by action '{action}'.")
{
    public ClaimStatus From { get; } = from;

    public string Action { get; } = action;
}

/// <summary>The claim failed one or more intake validation rules.</summary>
public sealed class ClaimValidationException(IReadOnlyList<RuleViolation> violations)
    : DomainException("claim.validation_failed", "The claim failed one or more intake validation rules.")
{
    public IReadOnlyList<RuleViolation> Violations { get; } = violations;
}

public sealed record RuleViolation(string Code, string Message);

using System.Text.RegularExpressions;
using FluentValidation;

namespace Claims.API.Contracts.V1;

/// <summary>
/// Shape checks only: required fields, lengths and formats. Business rules live in the domain, so they hold for
/// every caller and not just for HTTP.
/// </summary>
internal static class Rules
{
    public const int UserIdLength = 100;

    public static IRuleBuilderOptions<T, string> Text<T>(this IRuleBuilder<T, string> rule, int max) => rule.NotEmpty().MaximumLength(max);

    public static IRuleBuilderOptions<T, decimal> PositiveAmount<T>(this IRuleBuilder<T, decimal> rule) => rule.GreaterThan(0).PrecisionScale(18, 2, true);
}

public sealed class MoneyValidator : AbstractValidator<MoneyDto>
{
    public MoneyValidator()
    {
        RuleFor(x => x.Amount).PositiveAmount();
        RuleFor(x => x.Currency).NotEmpty().Matches("^[A-Za-z]{3}$").WithMessage("Currency must be a three letter ISO 4217 code.");
    }
}

public sealed class RegisterClaimValidator : AbstractValidator<RegisterClaimRequest>
{
    public RegisterClaimValidator()
    {
        RuleFor(x => x.BranchCode).Text(20);
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.Segment).IsInEnum();
        RuleFor(x => x.Description).Text(2000);
        RuleFor(x => x.ClaimedAmount).NotNull().SetValidator(new MoneyValidator());
        RuleFor(x => x.Claimant).NotNull();
        When(x => x.Claimant is not null, () =>
        {
            RuleFor(x => x.Claimant.CustomerId).Text(64);
            RuleFor(x => x.Claimant.FullName).Text(200);
            RuleFor(x => x.Claimant.Email).Text(254).EmailAddress();
            RuleFor(x => x.Claimant.AccountNumber).NotEmpty().Matches("^[A-Za-z0-9 ]{8,42}$").WithMessage("Account number must be 8 to 34 letters or digits.");
        });
        RuleFor(x => x.Transaction).NotNull();
        When(x => x.Transaction is not null, () =>
        {
            RuleFor(x => x.Transaction.Reference).Text(64);
            RuleFor(x => x.Transaction.Amount).PositiveAmount();
            RuleFor(x => x.Transaction.PostedOn).NotEmpty();
        });
    }
}

public sealed partial class AttachEvidenceValidator : AbstractValidator<AttachEvidenceRequest>
{
    private const long MaxFileSize = 25 * 1024 * 1024;

    private static readonly string[] AllowedContentTypes = ["application/pdf", "image/jpeg", "image/png", "text/plain", "message/rfc822"];

    public AttachEvidenceValidator()
    {
        RuleFor(x => x.FileName).Text(255).Must(name => name is null || name.IndexOfAny(['/', '\\', '\0']) < 0).WithMessage("File name must not contain a path.");
        RuleFor(x => x.ContentType).Must(type => AllowedContentTypes.Contains(type)).WithMessage($"Content type must be one of: {string.Join(", ", AllowedContentTypes)}.");
        RuleFor(x => x.SizeBytes).InclusiveBetween(1, MaxFileSize);
        RuleFor(x => x.Sha256).NotEmpty().Matches(Sha256Pattern()).WithMessage("Sha256 must be 64 hexadecimal characters.");
        RuleFor(x => x.StorageKey).Text(500);
    }

    [GeneratedRegex("^[A-Fa-f0-9]{64}$")]
    private static partial Regex Sha256Pattern();
}

public sealed class StartInvestigationValidator : AbstractValidator<StartInvestigationRequest>
{
    public StartInvestigationValidator() => RuleFor(x => x.InvestigatorId).MaximumLength(Rules.UserIdLength);
}

public sealed class CompleteInvestigationValidator : AbstractValidator<CompleteInvestigationRequest>
{
    public CompleteInvestigationValidator()
    {
        RuleFor(x => x.Findings).Text(4000);
        RuleFor(x => x.Recommendation).IsInEnum();
    }
}

public sealed class ApproveClaimValidator : AbstractValidator<ApproveClaimRequest>
{
    public ApproveClaimValidator()
    {
        RuleFor(x => x.ApprovedAmount).NotNull().SetValidator(new MoneyValidator());
        RuleFor(x => x.Reason).Text(2000);
    }
}

public sealed class RejectClaimValidator : AbstractValidator<RejectClaimRequest>
{
    public RejectClaimValidator() => RuleFor(x => x.Reason).Text(2000);
}

public sealed class DisputeClaimValidator : AbstractValidator<DisputeClaimRequest>
{
    public DisputeClaimValidator() => RuleFor(x => x.Reason).Text(2000);
}

public sealed class RecordRecoveryValidator : AbstractValidator<RecordRecoveryRequest>
{
    public RecordRecoveryValidator()
    {
        RuleFor(x => x.Amount).NotNull().SetValidator(new MoneyValidator());
        RuleFor(x => x.Source).IsInEnum();
        RuleFor(x => x.Reference).Text(100);
    }
}

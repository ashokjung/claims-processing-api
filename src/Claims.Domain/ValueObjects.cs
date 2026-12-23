using System.Text.RegularExpressions;

namespace Claims.Domain;

public readonly record struct ClaimId(Guid Value)
{
    /// <summary>Version 7 GUIDs are time ordered, which keeps the primary key index compact.</summary>
    public static ClaimId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}

/// <summary>An amount in a single ISO 4217 currency, held to two decimal places.</summary>
public sealed record Money
{
    private Money(decimal amount, string currency)
    {
        Amount = amount;
        Currency = currency;
    }

    public decimal Amount { get; }

    public string Currency { get; }

    public static Money Of(decimal amount, string currency)
    {
        if (amount < 0)
        {
            throw new BusinessRuleException("money.negative", "An amount cannot be negative.");
        }

        if (decimal.Round(amount, 2) != amount)
        {
            throw new BusinessRuleException("money.precision", "An amount cannot have more than two decimal places.");
        }

        if (currency is not { Length: 3 } || !currency.All(char.IsAsciiLetter))
        {
            throw new BusinessRuleException("money.currency", "Currency must be a three letter ISO 4217 code.");
        }

        return new Money(amount, currency.ToUpperInvariant());
    }

    public static Money Zero(string currency) => Of(0, currency);

    public Money Add(Money other)
    {
        EnsureSameCurrency(other);
        return new Money(Amount + other.Amount, Currency);
    }

    public bool IsGreaterThan(Money other)
    {
        EnsureSameCurrency(other);
        return Amount > other.Amount;
    }

    private void EnsureSameCurrency(Money other)
    {
        if (Currency != other.Currency)
        {
            throw new BusinessRuleException("money.currency_mismatch", $"Cannot combine {Currency} with {other.Currency}.");
        }
    }

    public override string ToString() => FormattableString.Invariant($"{Amount:0.00} {Currency}");
}

/// <summary>The customer making the claim. Everything here except the customer id is personal data.</summary>
public sealed partial record Claimant
{
    private Claimant(string customerId, string fullName, string email, string accountNumber)
    {
        CustomerId = customerId;
        FullName = fullName;
        Email = email;
        AccountNumber = accountNumber;
    }

    public string CustomerId { get; }

    public string FullName { get; }

    public string Email { get; }

    public string AccountNumber { get; }

    public static Claimant Of(string customerId, string fullName, string email, string accountNumber)
    {
        Require(customerId, "customer id");
        Require(fullName, "full name");
        Require(email, "email");
        var compact = accountNumber?.Replace(" ", string.Empty, StringComparison.Ordinal) ?? string.Empty;
        if (!AccountNumberPattern().IsMatch(compact))
        {
            throw new BusinessRuleException("claimant.account_number", "The account number must be 8 to 34 letters or digits.");
        }

        return new Claimant(customerId.Trim(), fullName.Trim(), email.Trim(), compact.ToUpperInvariant());
    }

    /// <summary>Keeps personal data out of logs and exception messages if a claimant is ever interpolated.</summary>
    public override string ToString() => $"Claimant {{ CustomerId = {CustomerId} }}";

    private static void Require(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new BusinessRuleException("claimant.incomplete", $"The claimant's {name} is required.");
        }
    }

    [GeneratedRegex("^[A-Za-z0-9]{8,34}$")]
    private static partial Regex AccountNumberPattern();
}

/// <summary>The posted transaction the customer is claiming against.</summary>
public sealed record DisputedTransaction
{
    private DisputedTransaction(string reference, Money amount, DateOnly postedOn)
    {
        Reference = reference;
        Amount = amount;
        PostedOn = postedOn;
    }

    private DisputedTransaction()
    {
    }

    public string Reference { get; private init; } = null!;

    public Money Amount { get; private init; } = null!;

    public DateOnly PostedOn { get; private init; }

    public static DisputedTransaction Of(string reference, Money amount, DateOnly postedOn)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            throw new BusinessRuleException("transaction.reference", "The transaction reference is required.");
        }

        return new DisputedTransaction(reference.Trim().ToUpperInvariant(), amount, postedOn);
    }
}

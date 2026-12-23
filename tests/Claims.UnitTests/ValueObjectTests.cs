using Claims.Application.Queries;
using Claims.Domain;
using static Claims.UnitTests.TestData;

namespace Claims.UnitTests;

public sealed class ValueObjectTests
{
    [Theory]
    [InlineData(-0.01, "GBP", "money.negative")]
    [InlineData(1.001, "GBP", "money.precision")]
    [InlineData(1, "GB", "money.currency")]
    [InlineData(1, "G8P", "money.currency")]
    public void Money_refuses_invalid_values(decimal amount, string currency, string code)
    {
        Assert.Equal(code, CodeOf(() => Money.Of(amount, currency)));
    }

    [Fact]
    public void Money_compares_by_value_and_adds_within_one_currency()
    {
        Assert.Equal(Money.Of(10, "gbp"), Gbp(10.00m));
        Assert.Equal(Gbp(15), Gbp(10).Add(Gbp(5)));
        Assert.Equal(Gbp(0), Money.Zero("GBP"));
        Assert.Equal("10.50 GBP", Gbp(10.5m).ToString());
        Assert.Equal("money.currency_mismatch", CodeOf(() => Gbp(1).Add(Money.Of(1, "USD"))));
    }

    [Fact]
    public void Account_numbers_are_normalised()
    {
        Assert.Equal("GB00EXMP12345678", Claimant.Of("C", "N", "e@example.com", "gb00 exmp 1234 5678").AccountNumber);
    }

    [Theory]
    [InlineData("", "N", "e", "12345678", "claimant.incomplete")]
    [InlineData("C", " ", "e", "12345678", "claimant.incomplete")]
    [InlineData("C", "N", "", "12345678", "claimant.incomplete")]
    [InlineData("C", "N", "e", "1234567", "claimant.account_number")]
    [InlineData("C", "N", "e", "1234-5678", "claimant.account_number")]
    public void Claimants_must_be_complete(string id, string name, string email, string account, string code)
    {
        Assert.Equal(code, CodeOf(() => Claimant.Of(id, name, email, account)));
    }

    [Fact]
    public void A_claimant_never_prints_personal_data()
    {
        var text = $"{Claimant.Of("CUST-1", "Asha Example", "asha@example.com", "12345678")}";

        Assert.Equal("Claimant { CustomerId = CUST-1 }", text);
    }

    [Fact]
    public void A_transaction_needs_a_reference()
    {
        Assert.Equal("transaction.reference", CodeOf(() => DisputedTransaction.Of(" ", Gbp(1), new DateOnly(2026, 1, 1))));
    }

    [Theory]
    [InlineData("12345678", "****5678")]
    [InlineData("123", "***")]
    public void Masking_keeps_at_most_the_last_four_characters(string value, string expected)
    {
        Assert.Equal(expected, Masking.AccountNumber(value));
    }
}

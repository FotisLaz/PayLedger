using PayLedger.Core.Ledger;

namespace PayLedger.UnitTests.Ledger;

public class CurrencyTests
{
    [Theory]
    [InlineData("")]
    [InlineData("EU")]
    [InlineData("EURO")]
    [InlineData("eur")]
    [InlineData("E1R")]
    public void Currency_rejects_codes_that_are_not_three_uppercase_letters(string code)
    {
        Assert.Throws<ArgumentException>(() => Currency.From(code));
    }

    [Fact]
    public void Currencies_with_the_same_code_are_equal()
    {
        Assert.Equal(Currency.From("EUR"), Currency.From("EUR"));
    }
}
using PayLedger.Web.Client.Money;

namespace PayLedger.Web.Tests.Money;

public class AmountFormatTests
{
    [Theory]
    [InlineData(100000, "EUR", "1,000.00 EUR")]
    [InlineData(7550, "USD", "75.50 USD")]
    [InlineData(5, "EUR", "0.05 EUR")]
    [InlineData(0, "EUR", "0.00 EUR")]
    [InlineData(-2500, "EUR", "-25.00 EUR")]
    [InlineData(long.MinValue, "EUR", "-92,233,720,368,547,758.08 EUR")]
    public void Minor_units_are_shown_with_the_currency_decimals(long minorUnits, string currency, string expected) =>
        Assert.Equal(expected, AmountFormat.Format(minorUnits, currency));

    [Fact]
    public void Unknown_currency_is_shown_as_minor_units() =>
        Assert.Equal("1234 JPY minor units", AmountFormat.Format(1234, "JPY"));
}
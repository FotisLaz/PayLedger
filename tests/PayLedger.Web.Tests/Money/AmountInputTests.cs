using PayLedger.Web.Money;

namespace PayLedger.Web.Tests.Money;

public class AmountInputTests
{
    [Theory]
    [InlineData("25.00", "EUR", 2500)]
    [InlineData("0.01", "EUR", 1)]
    [InlineData("1000.00", "USD", 100000)]
    [InlineData("007.50", "USD", 750)]
    [InlineData("92233720368547758.07", "EUR", long.MaxValue)]
    public void Amount_with_two_decimals_is_converted_to_minor_units(string text, string currency, long expected)
    {
        var parsed = AmountInput.TryParse(text, currency, out var minorUnits, out var error);

        Assert.True(parsed, error);
        Assert.Equal(expected, minorUnits);
    }

    [Theory]
    [InlineData("25")]
    [InlineData("25.0")]
    [InlineData("25.000")]
    [InlineData("25,00")]
    [InlineData("1,000.00")]
    [InlineData("-1.00")]
    [InlineData("+1.00")]
    [InlineData("1e3")]
    [InlineData(".50")]
    [InlineData("25.")]
    [InlineData("2 5.00")]
    [InlineData("25.0 0")]
    [InlineData("abc")]
    [InlineData("1.2.00")]
    [InlineData("٢٥.00")]
    public void Amount_not_written_with_exactly_two_decimals_is_rejected(string text)
    {
        var parsed = AmountInput.TryParse(text, "EUR", out _, out var error);

        Assert.False(parsed);
        Assert.Equal("Enter the amount with 2 decimals, e.g. 25.00.", error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Missing_amount_is_rejected(string? text)
    {
        Assert.False(AmountInput.TryParse(text, "EUR", out _, out var error));
        Assert.Equal("Enter an amount.", error);
    }

    [Fact]
    public void Zero_amount_is_rejected()
    {
        Assert.False(AmountInput.TryParse("0.00", "EUR", out _, out var error));
        Assert.Equal("The amount must be more than zero.", error);
    }

    [Theory]
    [InlineData("92233720368547758.08")]
    [InlineData("99999999999999999999.00")]
    public void Amount_beyond_the_largest_long_is_rejected(string text)
    {
        Assert.False(AmountInput.TryParse(text, "EUR", out _, out var error));
        Assert.Equal("The amount is too large.", error);
    }

    [Fact]
    public void Currency_the_dashboard_does_not_know_is_rejected()
    {
        Assert.False(AmountInput.TryParse("25.00", "JPY", out _, out var error));
        Assert.Equal("The dashboard only sends EUR and USD transfers.", error);
    }
}
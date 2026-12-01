using PayLedger.Core.Ledger;

namespace PayLedger.UnitTests.Ledger;

public class MoneyTests
{
    private static readonly Currency Eur = Currency.From("EUR");
    private static readonly Currency Usd = Currency.From("USD");

    [Fact]
    public void Adding_money_in_the_same_currency_adds_minor_units()
    {
        var sum = new Money(1_050, Eur).Add(new Money(250, Eur));

        Assert.Equal(new Money(1_300, Eur), sum);
    }

    [Fact]
    public void Adding_money_in_different_currencies_throws()
    {
        Assert.Throws<CurrencyMismatchException>(() => new Money(100, Eur).Add(new Money(100, Usd)));
    }

    [Fact]
    public void Subtracting_money_in_different_currencies_throws()
    {
        Assert.Throws<CurrencyMismatchException>(() => new Money(100, Eur).Subtract(new Money(100, Usd)));
    }

    [Fact]
    public void Adding_past_the_largest_amount_throws_instead_of_wrapping()
    {
        Assert.Throws<OverflowException>(() => new Money(long.MaxValue, Eur).Add(new Money(1, Eur)));
    }

    [Fact]
    public void Negating_the_smallest_amount_throws_instead_of_wrapping()
    {
        Assert.Throws<OverflowException>(() => new Money(long.MinValue, Eur).Negate());
    }
}
namespace PayLedger.Web.Client.Money;

// The currencies the dashboard can enter and format, with their number of decimals. The seeded accounts use these two.
public static class CurrencyRules
{
    private static readonly Dictionary<string, int> Exponents = new(StringComparer.Ordinal)
    {
        ["EUR"] = 2,
        ["USD"] = 2,
    };

    public static IReadOnlyCollection<string> Supported => Exponents.Keys;

    public static bool TryGetExponent(string currency, out int exponent) => Exponents.TryGetValue(currency, out exponent);
}
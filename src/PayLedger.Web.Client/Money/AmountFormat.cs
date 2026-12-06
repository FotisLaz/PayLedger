using System.Globalization;

namespace PayLedger.Web.Client.Money;

public static class AmountFormat
{
    // 100000 EUR is "1,000.00 EUR". A currency the dashboard doesn't know is shown as raw minor units.
    public static string Format(long minorUnits, string currency)
    {
        if (!CurrencyRules.TryGetExponent(currency, out var exponent))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{minorUnits} {currency} minor units");
        }

        // Via ulong, so long.MinValue has a magnitude too.
        var magnitude = minorUnits < 0 ? (ulong)(-(minorUnits + 1)) + 1 : (ulong)minorUnits;
        var divisor = 1UL;
        for (var i = 0; i < exponent; i++)
        {
            divisor *= 10;
        }

        var sign = minorUnits < 0 ? "-" : string.Empty;
        var whole = (magnitude / divisor).ToString("N0", CultureInfo.InvariantCulture);
        var fraction = (magnitude % divisor).ToString(CultureInfo.InvariantCulture).PadLeft(exponent, '0');
        return exponent == 0 ? $"{sign}{whole} {currency}" : $"{sign}{whole}.{fraction} {currency}";
    }
}
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

using PayLedger.Web.Client.Money;

namespace PayLedger.Web.Money;

// Turns what the user typed into minor units with integer arithmetic only. The input must have exactly as many
// decimals as the currency, so "25" or "25.0" is rejected instead of guessed at.
public static class AmountInput
{
    public static bool TryParse(string? text, string currency, out long minorUnits, [NotNullWhen(false)] out string? error)
    {
        minorUnits = 0;
        if (!CurrencyRules.TryGetExponent(currency, out var exponent))
        {
            error = $"The dashboard only sends {string.Join(" and ", CurrencyRules.Supported)} transfers.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Enter an amount.";
            return false;
        }

        // ASCII digits, one '.', then exactly `exponent` digits. No sign, separators, spaces or exponent.
        var separator = text.IndexOf('.', StringComparison.Ordinal);
        if (separator <= 0 || text.Length - separator - 1 != exponent || !text.Remove(separator, 1).All(char.IsAsciiDigit))
        {
            error = $"Enter the amount with {exponent} decimals, e.g. 25.{new string('0', exponent)}.";
            return false;
        }

        try
        {
            var whole = long.Parse(text.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture);
            var fraction = exponent == 0 ? 0 : long.Parse(text.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture);
            minorUnits = checked((whole * PowerOfTen(exponent)) + fraction);
        }
        catch (OverflowException)
        {
            error = "The amount is too large.";
            return false;
        }

        if (minorUnits == 0)
        {
            error = "The amount must be more than zero.";
            return false;
        }

        error = null;
        return true;
    }

    private static long PowerOfTen(int exponent)
    {
        var result = 1L;
        for (var i = 0; i < exponent; i++)
        {
            result *= 10;
        }

        return result;
    }
}
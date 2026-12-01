namespace PayLedger.Core.Ledger;

public sealed record Currency
{
    private Currency(string code) => Code = code;

    public string Code { get; }

    public static Currency From(string code)
    {
        if (code is not { Length: 3 } || !code.All(char.IsAsciiLetterUpper))
        {
            throw new ArgumentException($"'{code}' is not a three-letter uppercase ISO 4217 code.", nameof(code));
        }

        return new Currency(code);
    }

    public override string ToString() => Code;
}
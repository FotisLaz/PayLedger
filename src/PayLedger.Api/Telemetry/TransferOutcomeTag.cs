using PayLedger.Api.Transfers;

namespace PayLedger.Api.Telemetry;

// The only values transfers_total's outcome tag can take, so the metric has a fixed number of series.
public static class TransferOutcomeTag
{
    public const string Succeeded = "succeeded";
    public const string InsufficientFunds = "insufficient_funds";
    public const string CurrencyMismatch = "currency_mismatch";
    public const string DestinationNotFound = "destination_not_found";
    public const string Conflict = "conflict";
    public const string ClaimLost = "claim_lost";
    public const string Error = "error";

    public static IReadOnlyList<string> All { get; } =
        [Succeeded, InsufficientFunds, CurrencyMismatch, DestinationNotFound, Conflict, ClaimLost, Error];

    public static string For(TransferOutcome outcome) => outcome switch
    {
        TransferOutcome.Succeeded => Succeeded,
        TransferOutcome.InsufficientFunds => InsufficientFunds,
        TransferOutcome.CurrencyMismatch => CurrencyMismatch,
        TransferOutcome.DestinationNotFound => DestinationNotFound,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown transfer outcome."),
    };
}
using PayLedger.Core.Ledger;

namespace PayLedger.Infrastructure.History;

// From is inclusive and To is exclusive, so consecutive ranges never return the same entry twice.
public sealed record HistoryFilter(DateTimeOffset? From = null, DateTimeOffset? To = null, LedgerTransactionType? Type = null);
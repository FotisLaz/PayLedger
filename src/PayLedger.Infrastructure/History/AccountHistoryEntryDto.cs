using PayLedger.Core.Ledger;

namespace PayLedger.Infrastructure.History;

public sealed record AccountHistoryEntryDto(
    Guid EntryId,
    Guid TransactionId,
    LedgerTransactionType Type,
    long Amount,
    string Currency,
    DateTimeOffset CreatedAt);
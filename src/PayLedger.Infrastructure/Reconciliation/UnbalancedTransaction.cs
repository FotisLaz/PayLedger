using PayLedger.Core.Ledger;

namespace PayLedger.Infrastructure.Reconciliation;

// Either the entries don't sum to zero, or there are fewer than two of them.
public sealed record UnbalancedTransaction(Guid TransactionId, LedgerTransactionType Type, int EntryCount, long EntriesTotal);
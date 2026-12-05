namespace PayLedger.Web.Api;

public sealed record ReconciliationReport(
    DateTimeOffset CheckedAt,
    int AccountsChecked,
    int TransactionsChecked,
    int AccountMismatchCount,
    IReadOnlyList<AccountMismatch> AccountMismatches,
    int UnbalancedTransactionCount,
    IReadOnlyList<UnbalancedTransaction> UnbalancedTransactions,
    bool IsBalanced);

public sealed record AccountMismatch(Guid AccountId, string Currency, long Balance, long EntriesTotal, long Difference);

public sealed record UnbalancedTransaction(Guid TransactionId, string Type, int EntryCount, long EntriesTotal);
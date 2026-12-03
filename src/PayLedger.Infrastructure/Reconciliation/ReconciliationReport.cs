namespace PayLedger.Infrastructure.Reconciliation;

// The lists hold at most LedgerReconciler.MaxReported rows each. The counts are always complete.
public sealed record ReconciliationReport(
    DateTimeOffset CheckedAt,
    int AccountsChecked,
    int TransactionsChecked,
    int AccountMismatchCount,
    IReadOnlyList<AccountMismatch> AccountMismatches,
    int UnbalancedTransactionCount,
    IReadOnlyList<UnbalancedTransaction> UnbalancedTransactions)
{
    public bool IsBalanced => AccountMismatchCount == 0 && UnbalancedTransactionCount == 0;
}
using PayLedger.Core.Ledger;
using PayLedger.Infrastructure.Reconciliation;

namespace PayLedger.UnitTests.Reconciliation;

public class ReconciliationReportTests
{
    [Fact]
    public void Report_without_mismatches_is_balanced()
    {
        var report = new ReconciliationReport(DateTimeOffset.UnixEpoch, 10, 5, 0, [], 0, []);

        Assert.True(report.IsBalanced);
    }

    [Fact]
    public void Report_with_an_account_mismatch_is_not_balanced()
    {
        var mismatch = new AccountMismatch(Guid.NewGuid(), "EUR", 100, 90);
        var report = new ReconciliationReport(DateTimeOffset.UnixEpoch, 10, 5, 1, [mismatch], 0, []);

        Assert.False(report.IsBalanced);
    }

    [Fact]
    public void Report_with_an_unbalanced_transaction_is_not_balanced()
    {
        var unbalanced = new UnbalancedTransaction(Guid.NewGuid(), LedgerTransactionType.Transfer, 2, -100);
        var report = new ReconciliationReport(DateTimeOffset.UnixEpoch, 10, 5, 0, [], 1, [unbalanced]);

        Assert.False(report.IsBalanced);
    }

    [Fact]
    public void Report_counts_decide_balance_even_when_the_list_was_cut_off()
    {
        var report = new ReconciliationReport(DateTimeOffset.UnixEpoch, 10, 5, 101, [], 0, []);

        Assert.False(report.IsBalanced);
    }

    [Theory]
    [InlineData(100, 90, 10)]
    [InlineData(90, 100, -10)]
    [InlineData(-50, 0, -50)]
    public void Account_mismatch_difference_is_balance_minus_entries(long balance, long entries, long difference)
    {
        Assert.Equal(difference, new AccountMismatch(Guid.NewGuid(), "EUR", balance, entries).Difference);
    }
}
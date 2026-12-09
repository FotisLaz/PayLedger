using Microsoft.Extensions.DependencyInjection;

using PayLedger.Infrastructure.Deposits;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

// The same check as OutboxQueryPlanTests: with 100,000 finished deposits a scan reads thousands of pages, so only a
// plan that reads the filtered index of Pending deposits stays under the limit. The read counts come from SQL
// Server's plan cache for the exact statements the store sends.
[Collection(LargeDepositsCollection.Name)]
public class DepositRecoveryQueryPlanTests(ApiFactory factory)
{
    private const int BatchSize = 20;
    private const long MaxReads = 300;

    private const string Claim = "FROM [Deposits] WITH (ROWLOCK, UPDLOCK, READPAST)";
    private const string OverdueCount = "SELECT COUNT_BIG(*) AS [Value] FROM [Deposits] WHERE";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Recovery_claim_reads_only_the_pending_rows_of_a_large_deposits_table()
    {
        var (userId, accountId) = await factory.SeedDepositsAsync();
        await factory.AddOldPendingAsync(userId, accountId, BatchSize);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.NotEmpty(await scope.ServiceProvider.GetRequiredService<DepositRecoveryStore>()
                .ClaimAsync(BatchSize, TestRecovery.MinAge, TestRecovery.ClaimLease, _ct));
        }

        await AssertReadsAsync(Claim);
    }

    [Fact]
    public async Task Overdue_count_reads_only_the_pending_rows_of_a_large_deposits_table()
    {
        var (userId, accountId) = await factory.SeedDepositsAsync();
        await factory.AddOldPendingAsync(userId, accountId, BatchSize);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<DepositRecoveryStore>().CountOverdueAsync(TestRecovery.MinAge, _ct) >= BatchSize);
        }

        await AssertReadsAsync(OverdueCount);
    }

    private async Task AssertReadsAsync(string statement)
    {
        var pages = await factory.ClusteredIndexPagesAsync("Deposits");
        var reads = await factory.LastLogicalReadsAsync(statement);

        Assert.True(pages > 5 * MaxReads, $"The Deposits clustered index has only {pages} pages, too few to tell a seek from a scan.");
        Assert.True(reads <= MaxReads, $"The statement read {reads} pages. The Deposits clustered index has {pages}.");
    }
}
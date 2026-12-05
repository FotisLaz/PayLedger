using Microsoft.Extensions.DependencyInjection;

using PayLedger.Api.Telemetry;
using PayLedger.Infrastructure.Outbox;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests.Outbox;

// With 100,000 finished rows a clustered index scan reads thousands of pages, against about a hundred for a seek of the
// filtered pending indexes, so the optimizer can't pick the scan as the cheaper plan for a small table. The read
// counts come from SQL Server's plan cache for the exact statements the store sends.
[Collection(LargeOutboxCollection.Name)]
public class OutboxQueryPlanTests(ApiFactory factory) : IAsyncLifetime
{
    private const int BatchSize = 20;
    private const long MaxReads = 300;

    private const string MessageClaim = "FROM [OutboxMessages] WITH (ROWLOCK, UPDLOCK, READPAST)";
    private const string DeliveryClaim = "FROM [WebhookDeliveries] WITH (ROWLOCK, UPDLOCK, READPAST)";
    private const string PendingCount = "SELECT (SELECT COUNT_BIG(*) FROM [OutboxMessages] WHERE";

    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await factory.SeedAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Message_claim_reads_only_the_pending_rows_of_a_large_outbox()
    {
        await factory.EnqueueEventsAsync(BatchSize);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OutboxStore>().ExpandAsync(BatchSize, Lease, _ct);
        }

        await AssertReadsAsync(MessageClaim, "OutboxMessages");
    }

    [Fact]
    public async Task Delivery_claim_reads_only_the_pending_rows_of_a_large_outbox()
    {
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        await factory.EnqueueEventsAsync(BatchSize);
        await factory.ExpandAsync();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.NotEmpty(await scope.ServiceProvider.GetRequiredService<OutboxStore>().ClaimDeliveriesAsync(BatchSize, Lease, _ct));
        }

        await AssertReadsAsync(DeliveryClaim, "WebhookDeliveries");
    }

    [Fact]
    public async Task Pending_count_reads_only_the_pending_rows_of_a_large_outbox()
    {
        await factory.EnqueueEventsAsync(BatchSize);

        await factory.Services.GetRequiredService<OutboxPendingMonitor>().RefreshAsync(_ct);

        await AssertReadsAsync(PendingCount, "OutboxMessages");
    }

    private async Task AssertReadsAsync(string statement, string table)
    {
        var pages = await factory.ClusteredIndexPagesAsync(table);
        var reads = await factory.LastLogicalReadsAsync(statement);

        Assert.True(pages > 5 * MaxReads, $"The {table} clustered index has only {pages} pages, too few to tell a seek from a scan.");
        Assert.True(reads <= MaxReads, $"The statement read {reads} pages. The {table} clustered index has {pages}.");
    }
}
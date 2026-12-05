using System.Net;

using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Api.Telemetry;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests.Telemetry;

// Each test listens to its own host's meter, and tests in a collection run one at a time, so the counts are exact.
[Collection(ApiCollection.Name)]
public class MetricsTests(ApiFactory factory)
{
    private const string Transfers = "transfers_total";
    private const string Conflicts = "transfer_conflicts_total";

    [Fact]
    public async Task Transfers_are_counted_by_outcome()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        using var metrics = new MetricCapture(host.Services);
        var (client, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var __ = client;
        var source = await host.CreateFundedAccountAsync(client, 10_00);
        var destination = await client.CreateAccountAsync("Savings");
        var key = TestLedger.NewKey();

        var succeeded = await client.TransferAsync(TransfersApiTests.Body(source.Id, destination.Id, 1_00), key);
        var replayed = await client.TransferAsync(TransfersApiTests.Body(source.Id, destination.Id, 1_00), key);
        var insufficient = await client.TransferAsync(TransfersApiTests.Body(source.Id, destination.Id, 1_000_00), TestLedger.NewKey());
        var mismatch = await client.TransferAsync(TransfersApiTests.Body(source.Id, destination.Id, 1_00, "USD"), TestLedger.NewKey());
        var missing = await client.TransferAsync(TransfersApiTests.Body(source.Id, Guid.NewGuid(), 1_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.Created, succeeded.StatusCode);
        Assert.Equal(HttpStatusCode.Created, replayed.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, insufficient.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatch.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // The replay is answered from the stored response and isn't a transfer, so there are four, not five.
        Assert.Equal(4, metrics.Sum(Transfers));
        Assert.Equal(1, metrics.Sum(Transfers, PayLedgerMetrics.OutcomeTag, TransferOutcomeTag.Succeeded));
        Assert.Equal(1, metrics.Sum(Transfers, PayLedgerMetrics.OutcomeTag, TransferOutcomeTag.InsufficientFunds));
        Assert.Equal(1, metrics.Sum(Transfers, PayLedgerMetrics.OutcomeTag, TransferOutcomeTag.CurrencyMismatch));
        Assert.Equal(1, metrics.Sum(Transfers, PayLedgerMetrics.OutcomeTag, TransferOutcomeTag.DestinationNotFound));
        Assert.Equal(0, metrics.Sum(Conflicts));
    }

    [Fact]
    public async Task Transfer_conflicts_are_counted_when_a_save_conflicts()
    {
        var faults = new FaultInjector();
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(faults.Interceptors))));
        using var metrics = new MetricCapture(host.Services);
        var (client, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var __ = client;
        var source = await host.CreateFundedAccountAsync(client, 10_00);
        var destination = await client.CreateAccountAsync("Savings");

        // The first save of the transfer conflicts the way a changed rowversion would; the retry goes through.
        faults.FailCommands(
            sql => sql.Contains("INSERT INTO [LedgerEntries]", StringComparison.Ordinal),
            once: true,
            () => new DbUpdateConcurrencyException("Simulated rowversion conflict."));
        var response = await client.TransferAsync(TransfersApiTests.Body(source.Id, destination.Id, 1_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, metrics.Sum(Conflicts));
        Assert.Equal(1, metrics.Sum(Transfers, PayLedgerMetrics.OutcomeTag, TransferOutcomeTag.Succeeded));
    }

    [Fact]
    public async Task Transfer_that_keeps_conflicting_is_counted_as_a_conflict()
    {
        var faults = new FaultInjector();
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(faults.Interceptors))));
        using var metrics = new MetricCapture(host.Services);
        var (client, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var __ = client;
        var source = await host.CreateFundedAccountAsync(client, 10_00);
        var destination = await client.CreateAccountAsync("Savings");

        faults.FailCommands(
            sql => sql.Contains("INSERT INTO [LedgerEntries]", StringComparison.Ordinal),
            exception: () => new DbUpdateConcurrencyException("Simulated rowversion conflict."));
        var response = await client.TransferAsync(TransfersApiTests.Body(source.Id, destination.Id, 1_00), TestLedger.NewKey());
        faults.Clear();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(5, metrics.Sum(Conflicts));
        Assert.Equal(1, metrics.Sum(Transfers, PayLedgerMetrics.OutcomeTag, TransferOutcomeTag.Conflict));
    }

    [Fact]
    public async Task Custom_metrics_only_use_low_cardinality_tags()
    {
        await using var host = factory.WithWebHostBuilder(_ => { });
        using var metrics = new MetricCapture(host.Services);
        var (client, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var __ = client;
        var source = await host.CreateFundedAccountAsync(client, 10_00);
        var destination = await client.CreateAccountAsync("Savings");
        await client.TransferAsync(TransfersApiTests.Body(source.Id, destination.Id, 1_00), TestLedger.NewKey());
        await client.TransferAsync(TransfersApiTests.Body(source.Id, destination.Id, 1_000_00), TestLedger.NewKey());
        await host.Services.GetRequiredService<OutboxPendingMonitor>().RefreshAsync(TestContext.Current.CancellationToken);

        var allowed = new Dictionary<string, IReadOnlyList<string>>
        {
            [PayLedgerMetrics.OutcomeTag] = TransferOutcomeTag.All,
            [PayLedgerMetrics.StageTag] = [PayLedgerMetrics.MessageStage, PayLedgerMetrics.DeliveryStage],
        };
        var points = metrics.Points.Concat(metrics.Observe("outbox_pending")).ToList();

        Assert.Contains(points, p => p.Name == Transfers);
        Assert.Contains(points, p => p.Name == "outbox_pending");
        Assert.All(points, p => Assert.All(p.Tags, tag =>
        {
            Assert.True(allowed.ContainsKey(tag.Key), $"{p.Name} has an unexpected tag {tag.Key}.");
            Assert.Contains(tag.Value, allowed[tag.Key]);
        }));
    }
}
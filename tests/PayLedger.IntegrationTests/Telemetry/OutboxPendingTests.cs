using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using PayLedger.Api.Telemetry;
using PayLedger.Core.Outbox;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests.Telemetry;

// The gauge counts every pending row in the database, so it runs with the other outbox tests, one at a time.
[Collection(OutboxCollection.Name)]
public class OutboxPendingTests(ApiFactory factory)
{
    private const string Gauge = "outbox_pending";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Outbox_pending_is_counted_at_startup_without_waiting_for_an_interval()
    {
        await factory.EnqueueEventsAsync(3);

        // A long interval, so only the count at startup can explain a value.
        await using var host = factory.WithWebHostBuilder(b => b.UseSetting("Telemetry:OutboxPendingInterval", "01:00:00"));
        using var metrics = new MetricCapture(host.Services);
        var points = await ObserveAsync(metrics);
        var (messages, deliveries) = await CountAsync();

        Assert.True(messages >= 3);
        Assert.Equal(messages, Stage(points, PayLedgerMetrics.MessageStage));
        Assert.Equal(deliveries, Stage(points, PayLedgerMetrics.DeliveryStage));
    }

    [Fact]
    public async Task Outbox_pending_moves_from_messages_to_deliveries_when_events_are_expanded()
    {
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        await factory.EnqueueEventsAsync(2);
        await using var host = factory.WithWebHostBuilder(b => b.UseSetting("Telemetry:OutboxPendingInterval", "01:00:00"));
        var monitor = host.Services.GetRequiredService<OutboxPendingMonitor>();
        using var metrics = new MetricCapture(host.Services);

        await monitor.RefreshAsync(_ct);
        var before = metrics.Observe(Gauge);
        await host.ExpandAsync();
        await monitor.RefreshAsync(_ct);
        var after = metrics.Observe(Gauge);
        var (messages, deliveries) = await CountAsync();

        Assert.True(Stage(before, PayLedgerMetrics.MessageStage) >= 2);
        Assert.Equal(messages, Stage(after, PayLedgerMetrics.MessageStage));
        Assert.Equal(deliveries, Stage(after, PayLedgerMetrics.DeliveryStage));
        Assert.True(Stage(after, PayLedgerMetrics.DeliveryStage) >= Stage(before, PayLedgerMetrics.DeliveryStage) + 2);
    }

    [Fact]
    public async Task Outbox_pending_reports_nothing_after_a_failed_count()
    {
        await using var host = factory.WithWebHostBuilder(b => b
            .UseUnreachableDatabase()
            .UseSetting("Telemetry:OutboxPendingInterval", "01:00:00"));
        var monitor = host.Services.GetRequiredService<OutboxPendingMonitor>();
        using var metrics = new MetricCapture(host.Services);

        await monitor.RefreshAsync(_ct);

        Assert.Empty(metrics.Observe(Gauge));
    }

    // The Azure alerts read this line, so its wording is part of the contract with infra/apps.bicep.
    [Fact]
    public async Task Outbox_backlog_is_logged_once_a_minute_however_often_it_is_counted()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = factory.WithWebHostBuilder(b => b
            .UseSetting("Telemetry:OutboxPendingInterval", "01:00:00")
            .ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        var monitor = host.Services.GetRequiredService<OutboxPendingMonitor>();
        using var metrics = new MetricCapture(host.Services);
        await ObserveAsync(metrics);

        try
        {
            for (var i = 0; i < 5; i++)
            {
                await monitor.RefreshAsync(_ct);
            }

            var firstMinute = Lines();
            factory.Clock.Advance(TimeSpan.FromMinutes(1));
            await monitor.RefreshAsync(_ct);

            Assert.Equal(1, firstMinute);
            Assert.Equal(2, Lines());
        }
        finally
        {
            factory.Clock.Reset();
        }

        int Lines() => logs.For<OutboxPendingMonitor>().Count(l => l.Message.StartsWith("Outbox backlog: ", StringComparison.Ordinal));
    }

    private static long Stage(IReadOnlyList<MetricPoint> points, string stage) =>
        Assert.Single(points, p => p.Tags[PayLedgerMetrics.StageTag] == stage).Value;

    // The startup count runs in the background, so the gauge stays empty for a moment after the host starts.
    private static async Task<IReadOnlyList<MetricPoint>> ObserveAsync(MetricCapture metrics)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
        IReadOnlyList<MetricPoint> points;
        while ((points = metrics.Observe(Gauge)).Count == 0 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        return points;
    }

    // Counted with LINQ rather than the store's SQL, so the gauge is checked against a second query.
    private async Task<(long Messages, long Deliveries)> CountAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return (
            await db.OutboxMessages.LongCountAsync(m => m.ProcessedAt == null, _ct),
            await db.WebhookDeliveries.LongCountAsync(d => d.Status == WebhookDeliveryStatus.Pending, _ct));
    }
}
using System.Diagnostics;
using System.Globalization;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Api.Deposits;
using PayLedger.Core.Deposits;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests.Telemetry;

// The worker counts every Pending deposit in its database, so these run with the other recovery tests.
[Collection(DepositRecoveryCollection.Name)]
public sealed class DepositRecoveryTelemetryTests(ApiFactory factory) : IDisposable
{
    private const string Gauge = "deposits_pending_overdue";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    public void Dispose() => factory.Clock.Reset();

    [Fact]
    public async Task Recovery_run_is_one_root_span_with_counts_only()
    {
        var capture = new TelemetryCapture();
        using var provider = TestProvider.Start();
        TestProvider.AcceptCharges(provider);
        await using var host = capture.Attach(factory.WithProvider(provider));
        var (alice, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var account = await alice.CreateAccountAsync("Savings");
        var deposit = await alice.CreateDepositAsync(account.Id, 43_21);
        TestLookups.Know(provider, TestLookups.Charge(deposit.Id, "succeeded", 43_21));
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));

        using var ambient = new Activity("test").Start();
        await host.RecoverAsync();
        ambient.Stop();

        var run = Assert.Single(capture.Spans, s => s.DisplayName == DepositRecoveryWorker.SpanName && (int?)s.GetTagItem("payledger.recovery.succeeded") >= 1);
        Assert.Equal(default, run.ParentSpanId);
        Assert.NotEqual(ambient.TraceId, run.TraceId);
        Assert.All(run.TagObjects, t => Assert.StartsWith("payledger.recovery.", t.Key, StringComparison.Ordinal));

        // The run's own children: the claim and the lookup. WireMock's server span runs in this process too, but a
        // real provider records it in its own.
        var trace = capture.InTrace(run.TraceId)
            .Where(s => !(s.Kind == ActivityKind.Server && Equals(s.GetTagItem("server.port"), provider.Port)))
            .ToList();
        Assert.Contains(trace, s => s.Kind == ActivityKind.Client && s.GetTagItem("url.full") is string);
        Assert.Contains(trace, s => s.GetTagItem("db.system.name") is not null);
        // The outbox event of the credit hangs on the deposit's own child span, which the delivery links to (ADR 0010).
        Assert.Contains(trace, s => s.DisplayName == DepositRecoveryWorker.ApplySpanName && s.ParentSpanId == run.SpanId && s.GetTagItem("payledger.event_id") is string);
        string[] data = [deposit.Id.ToString(), $"ch_{deposit.Id}", "4321", account.Id.ToString()];
        foreach (var span in trace)
        {
            var text = string.Join(
                ' ', [span.DisplayName, .. span.TagObjects.Select(t => Convert.ToString(t.Value, CultureInfo.InvariantCulture))]);
            Assert.All(data, d => Assert.DoesNotContain(d, text, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task Deposits_pending_overdue_counts_only_pending_deposits_older_than_the_minimum_age()
    {
        using var provider = TestProvider.Start();
        TestProvider.AcceptCharges(provider);
        TestLookups.AnswerLookups(provider, 503);
        await using var host = factory.WithProvider(provider);
        using var metrics = new MetricCapture(host.Services);
        var (alice, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var account = await alice.CreateAccountAsync("Savings");
        var old = await alice.CreateDepositAsync(account.Id, 1_00);
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));
        var young = await alice.CreateDepositAsync(account.Id, 1_00);

        await host.RecoverAsync();
        var gauge = Assert.Single(metrics.Observe(Gauge)).Value;
        var cutoff = factory.Clock.GetUtcNow() - TestRecovery.MinAge;
        var overdue = await OverdueIdsAsync(host, cutoff);

        Assert.Contains(old.Id, overdue);
        Assert.DoesNotContain(young.Id, overdue);
        Assert.Equal(overdue.Count, gauge);
    }

    [Fact]
    public async Task Deposits_pending_overdue_reports_nothing_after_a_failed_count()
    {
        var faults = new FaultInjector();
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(faults.Interceptors))));
        using var metrics = new MetricCapture(host.Services);

        await host.RecoverAsync();
        var before = metrics.Observe(Gauge);
        faults.FailCommands(sql => sql.Contains("COUNT_BIG(*) AS [Value] FROM [Deposits]", StringComparison.Ordinal));
        var report = await host.Services.GetRequiredService<DepositRecoveryWorker>().RunOnceAsync(_ct);

        Assert.Single(before);
        Assert.NotNull(report);
        Assert.Empty(metrics.Observe(Gauge));
    }

    // Counted with LINQ rather than the store's SQL, so the gauge is checked against a second query.
    private async Task<List<Guid>> OverdueIdsAsync(WebApplicationFactory<Program> host, DateTimeOffset cutoff)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.Deposits.AsNoTracking()
            .Where(d => d.Status == DepositStatus.Pending && d.CreatedAt <= cutoff)
            .Select(d => d.Id)
            .ToListAsync(_ct);
    }
}
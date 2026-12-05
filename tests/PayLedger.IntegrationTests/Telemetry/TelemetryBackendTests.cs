using System.Diagnostics;
using System.Net;

using Microsoft.AspNetCore.Hosting;

using PayLedger.Core.Users;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests.Telemetry;

[Collection(ApiCollection.Name)]
public class TelemetryBackendTests(ApiFactory factory)
{
    // The host's shutdown timeout is 30 seconds. Shutdown flushes each provider once, bounded by the 3 second
    // export timeout, so it should take a fraction of that.
    private static readonly TimeSpan ShutdownBudget = TimeSpan.FromSeconds(15);

    public static TheoryData<string> Backends => ["black hole", "refused"];

    [Theory]
    [MemberData(nameof(Backends))]
    public async Task Api_keeps_serving_and_shuts_down_in_time_when_the_telemetry_backend_is_down(string backend)
    {
        await using var collector = backend == "black hole" ? DeadCollector.BlackHole() : DeadCollector.Refusing();
        var host = factory.WithWebHostBuilder(b => b
            .UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", collector.Endpoint)
            .UseSetting("OTEL_BSP_SCHEDULE_DELAY", "100")
            .UseSetting("OTEL_BLRP_SCHEDULE_DELAY", "100")
            .UseSetting("OTEL_METRIC_EXPORT_INTERVAL", "200"));
        Stopwatch shutdown;
        try
        {
            var (client, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
            using var __ = client;
            var source = await host.CreateFundedAccountAsync(client, 100_00);
            var destination = await client.CreateAccountAsync("Savings");

            var statuses = new List<HttpStatusCode>();
            for (var i = 0; i < 20; i++)
            {
                var response = await client.TransferAsync(TransfersApiTests.Body(source.Id, destination.Id, 1_00), TestLedger.NewKey());
                statuses.Add(response.StatusCode);
            }

            var ready = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

            Assert.All(statuses, s => Assert.Equal(HttpStatusCode.Created, s));
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
            Assert.Equal(80_00, await host.BalanceAsync(source.Id));
            if (backend == "black hole")
            {
                // Proves the exporters really were trying, and stuck, while the requests went through.
                Assert.True(await WaitForConnectionsAsync(collector), "Nothing tried to export to the black hole.");
            }
        }
        finally
        {
            shutdown = Stopwatch.StartNew();
            await host.DisposeAsync();
            shutdown.Stop();
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"Shutdown with the backend {backend} took {shutdown.Elapsed.TotalSeconds:0.0} s.");
        Assert.True(shutdown.Elapsed < ShutdownBudget, $"Shutdown took {shutdown.Elapsed}.");
    }

    private static async Task<bool> WaitForConnectionsAsync(DeadCollector collector)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while (collector.Connections == 0 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        return collector.Connections > 0;
    }
}
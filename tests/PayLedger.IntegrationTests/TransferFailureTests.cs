using System.Net;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Api.Idempotency;
using PayLedger.Core.Idempotency;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

// Each test gets its own host with a fault injector on the DbContext, so the faults can't leak into other tests.
[Collection(ApiCollection.Name)]
public class TransferFailureTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Transfer_is_rolled_back_when_the_database_fails_before_commit()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults);
        var (alice, source, destination) = await ArrangeAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();
        var body = TransfersApiTests.Body(source, destination, 10_00);

        faults.FailNextTransferWrite();
        var failed = await alice.TransferAsync(body, key);
        var balanceAfterFailure = await host.BalanceAsync(source);
        var retry = await alice.TransferAsync(body, key);

        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal("application/problem+json", failed.Content.Headers.ContentType?.MediaType);
        Assert.Equal(100_00, balanceAfterFailure);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.False(retry.Headers.Contains(IdempotencyHeaders.Replayed));
        Assert.Equal(90_00, await host.BalanceAsync(source));
        Assert.Equal(10_00, await host.BalanceAsync(destination));
    }

    [Fact]
    public async Task Transfer_committed_before_the_connection_dropped_is_replayed_on_retry()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults);
        var (alice, source, destination) = await ArrangeAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();
        var body = TransfersApiTests.Body(source, destination, 10_00);

        faults.FailAfterNextTransferCommit();
        var failed = await alice.TransferAsync(body, key);
        var retry = await alice.TransferAsync(body, key);

        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.True(retry.Headers.Contains(IdempotencyHeaders.Replayed));
        Assert.Equal(90_00, await host.BalanceAsync(source));
        Assert.Equal(10_00, await host.BalanceAsync(destination));
    }

    [Fact]
    public async Task Key_stays_in_progress_until_the_lease_expires_when_the_database_is_down()
    {
        var faults = new FaultInjector();
        await using var host = WithFaults(faults);
        var (alice, source, destination) = await ArrangeAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();
        var body = TransfersApiTests.Body(source, destination, 10_00);

        // The transfer write fails, and so does the release of the claim afterwards.
        faults.FailCommands(sql =>
            sql.Contains("INSERT INTO [LedgerEntries]", StringComparison.Ordinal)
            || (sql.StartsWith("DELETE", StringComparison.Ordinal) && sql.Contains("[IdempotencyRecords]", StringComparison.Ordinal)));
        var failed = await alice.TransferAsync(body, key);
        faults.Clear();

        try
        {
            var whileLeased = await alice.TransferAsync(body, key);
            factory.Clock.Advance(IdempotencyRecord.Lease + TimeSpan.FromSeconds(1));
            var afterLease = await alice.TransferAsync(body, key);

            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, whileLeased.StatusCode);
            Assert.Equal(HttpStatusCode.Created, afterLease.StatusCode);
            Assert.Equal(90_00, await host.BalanceAsync(source));
            Assert.Equal(1, await TransferCountAsync(host, source));
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    private static async Task<(HttpClient Client, Guid Source, Guid Destination)> ArrangeAsync(WebApplicationFactory<Program> host)
    {
        var (client, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        var source = await host.CreateFundedAccountAsync(client, 100_00);
        var destination = await client.CreateAccountAsync("Savings");
        return (client, source.Id, destination.Id);
    }

    private WebApplicationFactory<Program> WithFaults(FaultInjector faults) =>
        factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(faults.Interceptors))));

    private async Task<int> TransferCountAsync(WebApplicationFactory<Program> host, Guid accountId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.LedgerEntries.CountAsync(e => e.AccountId == accountId && e.Amount < 0, _ct);
    }
}
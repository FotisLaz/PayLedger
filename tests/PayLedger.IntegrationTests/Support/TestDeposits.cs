using System.Net;
using System.Net.Http.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Api.Idempotency;
using PayLedger.Core.Deposits;
using PayLedger.Core.Ledger;
using PayLedger.Infrastructure.Deposits;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.IntegrationTests.Support;

public static class TestDeposits
{
    public const string DepositsUrl = "/api/v1/deposits";

    public static object Body(Guid accountId, long amount, string currency = "EUR") => new { accountId, amount, currency };

    public static Task<HttpResponseMessage> DepositAsync(this HttpClient client, object body, string? idempotencyKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, DepositsUrl) { Content = JsonContent.Create(body) };
        if (idempotencyKey is not null)
        {
            request.Headers.Add(IdempotencyHeaders.Key, idempotencyKey);
        }

        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static async Task<DepositDto> CreateDepositAsync(this HttpClient client, Guid accountId, long amount, string currency = "EUR")
    {
        var response = await client.DepositAsync(Body(accountId, amount, currency), TestLedger.NewKey());
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DepositDto>(TestJson.Options, TestContext.Current.CancellationToken))!;
    }

    public static async Task<DepositDto> ReadDepositAsync(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<DepositDto>(TestJson.Options, TestContext.Current.CancellationToken))!;

    public static async Task<Deposit?> FindDepositAsync(this WebApplicationFactory<Program> factory, Guid depositId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.Deposits.AsNoTracking().SingleOrDefaultAsync(d => d.Id == depositId, TestContext.Current.CancellationToken);
    }

    public static async Task<IReadOnlyList<Deposit>> DepositsForKeyAsync(this WebApplicationFactory<Program> factory, Guid userId, string key)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.Deposits.AsNoTracking()
            .Where(d => d.RequestedBy == userId && d.IdempotencyKey == key)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<Account?> SettlementAccountAsync(this WebApplicationFactory<Program> factory, string currency)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var code = Currency.From(currency);
        return await db.Accounts.AsNoTracking()
            .SingleOrDefaultAsync(a => a.SystemPurpose == SystemPurpose.ProviderSettlement && a.Currency == code, TestContext.Current.CancellationToken);
    }

    public static async Task<int> EntryCountAsync(this WebApplicationFactory<Program> factory, Guid accountId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.LedgerEntries.CountAsync(e => e.AccountId == accountId, TestContext.Current.CancellationToken);
    }
}
using System.Net.Http.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Api.Idempotency;
using PayLedger.Core.Ledger;
using PayLedger.Infrastructure.Accounts;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.IntegrationTests.Support;

public static class TestLedger
{
    public const string AccountsUrl = "/api/v1/accounts";
    public const string TransfersUrl = "/api/v1/transfers";

    public static async Task<AccountDto> CreateAccountAsync(this HttpClient client, string name, string currency = "EUR")
    {
        var response = await client.PostAsJsonAsync(AccountsUrl, new { name, currency }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AccountDto>(TestContext.Current.CancellationToken))!;
    }

    // Opening balances come from a fresh treasury account, the same way the dev seeder funds accounts.
    public static async Task FundAsync(this WebApplicationFactory<Program> factory, Guid accountId, long amount)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var ct = TestContext.Current.CancellationToken;

        var account = await db.Accounts.SingleAsync(a => a.Id == accountId, ct);
        var treasury = Account.Open("Test treasury", account.Currency, time, overdraftLimit: long.MaxValue);
        db.Accounts.Add(treasury);
        db.LedgerTransactions.Add(LedgerTransaction.Post(
            LedgerTransactionType.OpeningBalance,
            [new Posting(treasury, new Money(-amount, account.Currency)), new Posting(account, new Money(amount, account.Currency))],
            time));
        await db.SaveChangesAsync(ct);
    }

    public static async Task<AccountDto> CreateFundedAccountAsync(
        this WebApplicationFactory<Program> factory, HttpClient owner, long amount, string currency = "EUR")
    {
        var account = await owner.CreateAccountAsync("Funded", currency);
        await factory.FundAsync(account.Id, amount);
        return account;
    }

    public static async Task<long> BalanceAsync(this WebApplicationFactory<Program> factory, Guid accountId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.Accounts.Where(a => a.Id == accountId).Select(a => a.Balance).SingleAsync(TestContext.Current.CancellationToken);
    }

    public static Task<HttpResponseMessage> TransferAsync(this HttpClient client, object body, string? idempotencyKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, TransfersUrl) { Content = JsonContent.Create(body) };
        if (idempotencyKey is not null)
        {
            request.Headers.Add(IdempotencyHeaders.Key, idempotencyKey);
        }

        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static string NewKey() => $"test-{Guid.NewGuid():N}";
}
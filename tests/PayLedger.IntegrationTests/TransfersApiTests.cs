using System.Net;
using System.Net.Http.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Api.Errors;
using PayLedger.Api.Transfers;
using PayLedger.Core.Ledger;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

[Collection(ApiCollection.Name)]
public class TransfersApiTests(ApiFactory factory)
{
    private const int MaxClientRetries = 20;
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Transfer_moves_money_and_writes_balanced_entries()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var (bob, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        using var __ = bob;
        var source = await factory.CreateFundedAccountAsync(alice, 100_00);
        var destination = await bob.CreateAccountAsync("Bob EUR");

        var response = await alice.TransferAsync(Body(source.Id, destination.Id, 25_00), TestLedger.NewKey());
        var transfer = await response.Content.ReadFromJsonAsync<TransferResponse>(_ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(transfer);
        Assert.Equal(source.Id, transfer.SourceAccountId);
        Assert.Equal(destination.Id, transfer.DestinationAccountId);
        Assert.Equal(25_00, transfer.Amount);
        Assert.Equal("EUR", transfer.Currency);
        Assert.Equal(75_00, await factory.BalanceAsync(source.Id));
        Assert.Equal(25_00, await factory.BalanceAsync(destination.Id));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var entries = await db.LedgerEntries.Where(e => e.TransactionId == transfer.Id).ToListAsync(_ct);
        var type = await db.LedgerTransactions.Where(t => t.Id == transfer.Id).Select(t => t.Type).SingleAsync(_ct);
        Assert.Equal(LedgerTransactionType.Transfer, type);
        Assert.Equal(2, entries.Count);
        Assert.Equal(0, entries.Sum(e => e.Amount));
    }

    [Fact]
    public async Task Fifty_parallel_transfers_of_10_00_from_100_00_let_exactly_10_succeed()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var (bob, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        using var __ = bob;
        var source = await factory.CreateFundedAccountAsync(alice, 100_00);
        var destination = await bob.CreateAccountAsync("Bob EUR");

        var statuses = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ =>
            TransferRetryingConflictsAsync(alice, Body(source.Id, destination.Id, 10_00), TestLedger.NewKey())));

        Assert.Equal(10, statuses.Count(s => s == HttpStatusCode.Created));
        Assert.Equal(40, statuses.Count(s => s == HttpStatusCode.UnprocessableEntity));
        Assert.Equal(0, await factory.BalanceAsync(source.Id));
        Assert.Equal(100_00, await factory.BalanceAsync(destination.Id));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var sourceEntries = await db.LedgerEntries.Where(e => e.AccountId == source.Id).SumAsync(e => e.Amount, _ct);
        var transactionIds = await db.LedgerEntries.Where(e => e.AccountId == source.Id).Select(e => e.TransactionId).ToListAsync(_ct);
        var unbalanced = await db.LedgerEntries
            .Where(e => transactionIds.Contains(e.TransactionId))
            .GroupBy(e => e.TransactionId)
            .CountAsync(g => g.Sum(e => e.Amount) != 0, _ct);
        Assert.Equal(0, sourceEntries);
        Assert.Equal(11, transactionIds.Count);
        Assert.Equal(0, unbalanced);
    }

    [Fact]
    public async Task Transfer_from_another_customers_account_returns_404()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var (bob, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        using var __ = bob;
        var bobs = await factory.CreateFundedAccountAsync(bob, 100_00);
        var alices = await alice.CreateAccountAsync("Alice EUR");

        var response = await alice.TransferAsync(Body(bobs.Id, alices.Id, 10_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(100_00, await factory.BalanceAsync(bobs.Id));
    }

    [Fact]
    public async Task Transfer_from_an_unknown_account_returns_404()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var alices = await alice.CreateAccountAsync("Alice EUR");

        var response = await alice.TransferAsync(Body(Guid.NewGuid(), alices.Id, 10_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Transfer_to_an_unknown_account_returns_404()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var source = await factory.CreateFundedAccountAsync(alice, 100_00);

        var response = await alice.TransferAsync(Body(source.Id, Guid.NewGuid(), 10_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(100_00, await factory.BalanceAsync(source.Id));
    }

    [Fact]
    public async Task Transfer_fails_when_balance_is_insufficient()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var source = await factory.CreateFundedAccountAsync(alice, 10_00);
        var destination = await alice.CreateAccountAsync("Savings");
        var key = TestLedger.NewKey();
        var body = Body(source.Id, destination.Id, 10_01);

        var first = await alice.TransferAsync(body, key);
        var replay = await alice.TransferAsync(body, key);
        var problem = await first.Content.ReadFromJsonAsync<Problem>(_ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, first.StatusCode);
        Assert.Equal("application/problem+json", first.Content.Headers.ContentType?.MediaType);
        Assert.Equal(ProblemTypes.InsufficientFunds, problem!.Type);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, replay.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(_ct), await replay.Content.ReadAsStringAsync(_ct));
        Assert.Equal(10_00, await factory.BalanceAsync(source.Id));
        Assert.Equal(0, await factory.BalanceAsync(destination.Id));
    }

    [Theory]
    [InlineData("EUR", "USD", "EUR")]
    [InlineData("EUR", "EUR", "USD")]
    public async Task Transfer_with_a_currency_that_doesnt_match_the_accounts_returns_422(
        string sourceCurrency, string destinationCurrency, string requestCurrency)
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var source = await factory.CreateFundedAccountAsync(alice, 100_00, sourceCurrency);
        var destination = await alice.CreateAccountAsync("Other", destinationCurrency);

        var response = await alice.TransferAsync(Body(source.Id, destination.Id, 10_00, requestCurrency), TestLedger.NewKey());
        var problem = await response.Content.ReadFromJsonAsync<Problem>(_ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ProblemTypes.CurrencyMismatch, problem!.Type);
        Assert.Equal(100_00, await factory.BalanceAsync(source.Id));
    }

    [Theory]
    [InlineData(0L, false)]
    [InlineData(-100L, false)]
    [InlineData(100L, true)]
    public async Task Transfer_with_an_invalid_amount_or_to_the_same_account_returns_400(long amount, bool sameAccount)
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var source = await factory.CreateFundedAccountAsync(alice, 100_00);
        var destination = sameAccount ? source : await alice.CreateAccountAsync("Savings");

        var response = await alice.TransferAsync(Body(source.Id, destination.Id, amount), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(100_00, await factory.BalanceAsync(source.Id));
    }

    [Fact]
    public async Task Admin_cannot_create_a_transfer()
    {
        var (admin, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Admin);
        using var _ = admin;

        var response = await admin.TransferAsync(Body(Guid.NewGuid(), Guid.NewGuid(), 10_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Transfer_without_a_token_returns_401()
    {
        using var client = factory.CreateClient();

        var response = await client.TransferAsync(Body(Guid.NewGuid(), Guid.NewGuid(), 10_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    internal static object Body(Guid source, Guid destination, long amount, string currency = "EUR") =>
        new { sourceAccountId = source, destinationAccountId = destination, amount, currency };

    // A well-behaved client retries a 409 with the same key. The cap makes a bug fail the test instead of hanging it.
    private async Task<HttpStatusCode> TransferRetryingConflictsAsync(HttpClient client, object body, string key)
    {
        for (var attempt = 0; attempt <= MaxClientRetries; attempt++)
        {
            var response = await client.TransferAsync(body, key);
            if (response.StatusCode != HttpStatusCode.Conflict)
            {
                return response.StatusCode;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(10, 50)), _ct);
        }

        Assert.Fail($"Transfer with key {key} still returned 409 after {MaxClientRetries} retries.");
        return HttpStatusCode.Conflict;
    }
}
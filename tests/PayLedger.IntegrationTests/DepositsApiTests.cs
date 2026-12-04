using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using PayLedger.Api.Errors;
using PayLedger.Api.Idempotency;
using PayLedger.Core.Deposits;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Deposits;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

[Collection(ApiCollection.Name)]
public class DepositsApiTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Deposit_is_created_pending_with_no_entries_and_its_id_as_the_provider_key()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var account = await alice.CreateAccountAsync("Savings");

        var response = await alice.DepositAsync(TestDeposits.Body(account.Id, 25_00), TestLedger.NewKey());
        var deposit = await response.ReadDepositAsync();

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(DepositStatus.Pending, deposit.Status);
        Assert.Equal(account.Id, deposit.AccountId);
        Assert.Equal(25_00, deposit.Amount);
        Assert.Equal("EUR", deposit.Currency);
        Assert.Null(deposit.TransactionId);
        Assert.Equal(0, await factory.BalanceAsync(account.Id));
        Assert.Equal(0, await factory.EntryCountAsync(account.Id));

        var charge = Assert.Single(factory.Provider.ChargeRequestsFor(deposit.Id));
        using var body = JsonDocument.Parse(charge.Body!);
        Assert.Equal(deposit.Id.ToString(), body.RootElement.GetProperty("reference").GetString());
        Assert.Equal(25_00, body.RootElement.GetProperty("amount").GetInt64());
        Assert.Equal($"ch_{deposit.Id}", (await factory.FindDepositAsync(deposit.Id))!.ProviderChargeId);
    }

    [Fact]
    public async Task Deposit_into_another_customers_account_returns_404()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var (bob, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        using var __ = bob;
        var bobs = await bob.CreateAccountAsync("Bob EUR");

        var response = await alice.DepositAsync(TestDeposits.Body(bobs.Id, 10_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await factory.BalanceAsync(bobs.Id));
    }

    [Fact]
    public async Task Admin_cannot_create_a_deposit()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var (admin, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Admin);
        using var _ = alice;
        using var __ = admin;
        var account = await alice.CreateAccountAsync("Savings");

        var response = await admin.DepositAsync(TestDeposits.Body(account.Id, 10_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Deposit_without_an_idempotency_key_returns_400()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var account = await alice.CreateAccountAsync("Savings");

        var response = await alice.DepositAsync(TestDeposits.Body(account.Id, 10_00), idempotencyKey: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task Deposit_with_a_zero_or_negative_amount_returns_400(long amount)
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var account = await alice.CreateAccountAsync("Savings");

        var response = await alice.DepositAsync(TestDeposits.Body(account.Id, amount), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Deposit_in_another_currency_than_the_account_returns_422_without_calling_the_provider()
    {
        var (alice, user) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var account = await alice.CreateAccountAsync("Savings");
        var key = TestLedger.NewKey();

        var response = await alice.DepositAsync(TestDeposits.Body(account.Id, 10_00, "USD"), key);
        var problem = await response.Content.ReadFromJsonAsync<Problem>(_ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ProblemTypes.CurrencyMismatch, problem!.Type);
        Assert.Empty(await factory.DepositsForKeyAsync(user.Id, key));
    }

    [Fact]
    public async Task Replaying_a_deposit_key_returns_the_same_response_and_charges_once()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var account = await alice.CreateAccountAsync("Savings");
        var key = TestLedger.NewKey();
        var body = TestDeposits.Body(account.Id, 10_00);

        var first = await alice.DepositAsync(body, key);
        var replay = await alice.DepositAsync(body, key);
        var deposit = await first.ReadDepositAsync();

        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(_ct), await replay.Content.ReadAsStringAsync(_ct));
        Assert.True(replay.Headers.Contains(IdempotencyHeaders.Replayed));
        Assert.Single(factory.Provider.ChargeRequestsFor(deposit.Id));
    }

    [Fact]
    public async Task Reusing_a_deposit_key_with_a_different_body_returns_422()
    {
        var (alice, user) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var account = await alice.CreateAccountAsync("Savings");
        var key = TestLedger.NewKey();
        await alice.DepositAsync(TestDeposits.Body(account.Id, 10_00), key);

        var response = await alice.DepositAsync(TestDeposits.Body(account.Id, 20_00), key);
        var problem = await response.Content.ReadFromJsonAsync<Problem>(_ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ProblemTypes.IdempotencyKeyReuse, problem!.Type);
        Assert.Equal(10_00, Assert.Single(await factory.DepositsForKeyAsync(user.Id, key)).Amount);
    }

    [Fact]
    public async Task Owner_and_admin_can_get_a_deposit_but_another_customer_gets_404()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var (bob, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var (admin, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Admin);
        using var _ = alice;
        using var __ = bob;
        using var ___ = admin;
        var account = await alice.CreateAccountAsync("Savings");
        var deposit = await alice.CreateDepositAsync(account.Id, 10_00);
        var url = $"{TestDeposits.DepositsUrl}/{deposit.Id}";

        var forOwner = await alice.GetFromJsonAsync<DepositDto>(url, TestJson.Options, _ct);
        var forAdmin = await admin.GetFromJsonAsync<DepositDto>(url, TestJson.Options, _ct);
        var forBob = await bob.GetAsync(url, _ct);
        var missing = await alice.GetAsync($"{TestDeposits.DepositsUrl}/{Guid.NewGuid()}", _ct);

        Assert.Equal(deposit, forOwner);
        Assert.Equal(deposit, forAdmin);
        Assert.Equal(HttpStatusCode.NotFound, forBob.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
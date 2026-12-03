using System.Net;
using System.Net.Http.Json;

using PayLedger.Api.Accounts;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Accounts;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

[Collection(ApiCollection.Name)]
public class AccountsApiTests(ApiFactory factory)
{
    private const string AccountsUrl = "/api/v1/accounts";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Customer_can_create_an_account_and_get_it_back()
    {
        var (client, user) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = client;

        var response = await client.PostAsJsonAsync(AccountsUrl, new { name = "Savings", currency = "EUR" }, _ct);
        var created = await response.Content.ReadFromJsonAsync<AccountDto>(_ct);
        var fetched = await client.GetFromJsonAsync<AccountDto>(response.Headers.Location, _ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(created);
        Assert.Equal("Savings", created.Name);
        Assert.Equal("EUR", created.Currency);
        Assert.Equal(0, created.Balance);
        Assert.Equal(0, created.OverdraftLimit);
        Assert.Equal(user.Id, created.OwnerId);
        Assert.Equal(created, fetched);
    }

    [Theory]
    [InlineData("eur")]
    [InlineData("EU")]
    [InlineData("EUR1")]
    [InlineData("")]
    public async Task Create_account_with_an_invalid_currency_returns_a_validation_problem(string currency)
    {
        var (client, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = client;

        var response = await client.PostAsJsonAsync(AccountsUrl, new { name = "Savings", currency }, _ct);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblem>(_ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Currency", problem!.Errors.Keys);
    }

    [Fact]
    public async Task Create_account_without_a_name_returns_a_validation_problem()
    {
        var (client, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = client;

        var response = await client.PostAsJsonAsync(AccountsUrl, new { currency = "EUR" }, _ct);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblem>(_ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Name", problem!.Errors.Keys);
    }

    [Fact]
    public async Task Getting_another_customers_account_returns_404()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var (bob, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        using var __ = bob;
        var bobsAccount = await CreateAccountAsync(bob, "Bob EUR");

        var response = await alice.GetAsync($"{AccountsUrl}/{bobsAccount.Id}", _ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Getting_an_unknown_account_returns_404()
    {
        var (client, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = client;

        var response = await client.GetAsync($"{AccountsUrl}/{Guid.NewGuid()}", _ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Admin_can_get_any_account()
    {
        var (customer, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var (admin, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Admin);
        using var _ = customer;
        using var __ = admin;
        var account = await CreateAccountAsync(customer, "Checking");

        var fetched = await admin.GetFromJsonAsync<AccountDto>($"{AccountsUrl}/{account.Id}", _ct);

        Assert.Equal(account, fetched);
    }

    [Fact]
    public async Task Admin_cannot_create_an_account()
    {
        var (admin, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Admin);
        using var _ = admin;

        var response = await admin.PostAsJsonAsync(AccountsUrl, new { name = "Admin EUR", currency = "EUR" }, _ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task List_returns_only_my_accounts()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var (bob, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        using var __ = bob;
        var eur = await CreateAccountAsync(alice, "Alice EUR");
        var usd = await CreateAccountAsync(alice, "Alice USD", "USD");
        await CreateAccountAsync(bob, "Bob EUR");

        var page = await alice.GetFromJsonAsync<AccountListResponse>(AccountsUrl, _ct);

        Assert.Equal([eur.Id, usd.Id], page!.Items.Select(a => a.Id));
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task List_pages_through_accounts_with_a_cursor()
    {
        var (client, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = client;
        var created = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            created.Add((await CreateAccountAsync(client, $"Account {i}")).Id);
        }

        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var url = cursor is null ? $"{AccountsUrl}?limit=2" : $"{AccountsUrl}?limit=2&cursor={cursor}";
            var page = await client.GetFromJsonAsync<AccountListResponse>(url, _ct);
            seen.AddRange(page!.Items.Select(a => a.Id));
            cursor = page.NextCursor;
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(created, seen);
        Assert.Equal(3, pages);
    }

    [Theory]
    [InlineData("cursor=not-a-cursor")]
    [InlineData("cursor=AAAA")]
    [InlineData("cursor=%21%21%21%21")]
    [InlineData("limit=0")]
    [InlineData("limit=101")]
    public async Task List_with_invalid_paging_returns_400(string query)
    {
        var (client, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = client;

        var response = await client.GetAsync($"{AccountsUrl}?{query}", _ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    private async Task<AccountDto> CreateAccountAsync(HttpClient client, string name, string currency = "EUR")
    {
        var response = await client.PostAsJsonAsync(AccountsUrl, new { name, currency }, _ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AccountDto>(_ct))!;
    }

    private sealed record ValidationProblem(Dictionary<string, string[]> Errors);
}
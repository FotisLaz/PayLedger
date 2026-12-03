using System.Net;
using System.Net.Http.Json;

using PayLedger.Api.History;
using PayLedger.Core.Ledger;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.History;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

[Collection(ApiCollection.Name)]
public class AccountHistoryTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task History_lists_my_account_entries_newest_first()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var source = await factory.CreateFundedAccountAsync(alice, 100_00);
        var destination = await alice.CreateAccountAsync("Savings");
        await TransferAsync(alice, source.Id, destination.Id, 25_00);
        await TransferAsync(alice, source.Id, destination.Id, 5_00);

        var page = await GetHistoryAsync(alice, source.Id);

        Assert.Equal([-5_00, -25_00, 100_00], page.Items.Select(e => e.Amount));
        Assert.Equal(
            [LedgerTransactionType.Transfer, LedgerTransactionType.Transfer, LedgerTransactionType.OpeningBalance],
            page.Items.Select(e => e.Type));
        Assert.All(page.Items, e => Assert.Equal("EUR", e.Currency));
        Assert.Equal(page.Items.OrderByDescending(e => e.CreatedAt).Select(e => e.EntryId), page.Items.Select(e => e.EntryId));
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task History_writes_the_transaction_type_as_a_name()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var account = await factory.CreateFundedAccountAsync(alice, 10_00);

        var json = await alice.GetStringAsync(HistoryUrl(account.Id), _ct);

        Assert.Contains("\"type\":\"OpeningBalance\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task History_of_another_customers_account_returns_404()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var (bob, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        using var __ = bob;
        var bobsAccount = await factory.CreateFundedAccountAsync(bob, 10_00);

        var response = await alice.GetAsync(HistoryUrl(bobsAccount.Id), _ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task History_of_an_unknown_account_returns_404()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;

        var response = await alice.GetAsync(HistoryUrl(Guid.NewGuid()), _ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Admin_can_read_any_accounts_history()
    {
        var (customer, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        var (admin, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Admin);
        using var _ = customer;
        using var __ = admin;
        var account = await factory.CreateFundedAccountAsync(customer, 10_00);

        var page = await GetHistoryAsync(admin, account.Id);

        var entry = Assert.Single(page.Items);
        Assert.Equal(10_00, entry.Amount);
    }

    [Fact]
    public async Task History_pages_through_entries_with_a_cursor()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var source = await factory.CreateFundedAccountAsync(alice, 100_00);
        var destination = await alice.CreateAccountAsync("Savings");
        for (var i = 1; i <= 4; i++)
        {
            await TransferAsync(alice, source.Id, destination.Id, i * 1_00);
        }

        var all = await GetHistoryAsync(alice, source.Id);
        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await GetHistoryAsync(alice, source.Id, cursor is null ? "limit=2" : $"limit=2&cursor={cursor}");
            seen.AddRange(page.Items.Select(e => e.EntryId));
            cursor = page.NextCursor;
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(5, all.Items.Count);
        Assert.Equal(all.Items.Select(e => e.EntryId), seen);
        Assert.Equal(3, pages);
    }

    [Fact]
    public async Task History_filters_by_type()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var source = await factory.CreateFundedAccountAsync(alice, 100_00);
        var destination = await alice.CreateAccountAsync("Savings");
        await TransferAsync(alice, source.Id, destination.Id, 25_00);

        var transfers = await GetHistoryAsync(alice, source.Id, "type=Transfer");
        var openings = await GetHistoryAsync(alice, source.Id, "type=OpeningBalance");

        Assert.Equal(-25_00, Assert.Single(transfers.Items).Amount);
        Assert.Equal(100_00, Assert.Single(openings.Items).Amount);
    }

    [Fact]
    public async Task History_filters_by_date_range_with_from_inclusive_and_to_exclusive()
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var source = await factory.CreateFundedAccountAsync(alice, 100_00);
        var destination = await alice.CreateAccountAsync("Savings");

        try
        {
            factory.Clock.Advance(TimeSpan.FromMinutes(1));
            await TransferAsync(alice, source.Id, destination.Id, 1_00);
            factory.Clock.Advance(TimeSpan.FromMinutes(1));
            await TransferAsync(alice, source.Id, destination.Id, 2_00);
        }
        finally
        {
            factory.Clock.Reset();
        }

        var all = (await GetHistoryAsync(alice, source.Id)).Items;
        var first = all.Single(e => e.Amount == -1_00).CreatedAt;
        var second = all.Single(e => e.Amount == -2_00).CreatedAt;

        var range = await GetHistoryAsync(alice, source.Id, $"from={Escape(first)}&to={Escape(second)}");
        var fromOnly = await GetHistoryAsync(alice, source.Id, $"from={Escape(first)}");
        var toOnly = await GetHistoryAsync(alice, source.Id, $"to={Escape(first)}");

        Assert.Equal([-1_00], range.Items.Select(e => e.Amount));
        Assert.Equal([-2_00, -1_00], fromOnly.Items.Select(e => e.Amount));
        Assert.Equal([100_00], toOnly.Items.Select(e => e.Amount));
    }

    [Theory]
    [InlineData("cursor=not-a-cursor")]
    [InlineData("cursor=AAAA")]
    [InlineData("cursor=%21%21%21%21")]
    [InlineData("limit=0")]
    [InlineData("limit=101")]
    [InlineData("type=Refund")]
    [InlineData("type=99")]
    [InlineData("from=yesterday")]
    [InlineData("from=2026-12-02&to=2026-12-01")]
    [InlineData("from=2026-12-01&to=2026-12-01")]
    public async Task History_with_an_invalid_query_returns_400(string query)
    {
        var (alice, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;
        var account = await alice.CreateAccountAsync("Checking");

        var response = await alice.GetAsync($"{HistoryUrl(account.Id)}?{query}", _ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    private static string HistoryUrl(Guid accountId) => $"{TestLedger.AccountsUrl}/{accountId}/history";

    private static string Escape(DateTimeOffset value) => Uri.EscapeDataString(value.ToString("O"));

    private async Task<AccountHistoryResponse> GetHistoryAsync(HttpClient client, Guid accountId, string? query = null)
    {
        var url = query is null ? HistoryUrl(accountId) : $"{HistoryUrl(accountId)}?{query}";
        return (await client.GetFromJsonAsync<AccountHistoryResponse>(url, TestJson.Options, _ct))!;
    }

    private static async Task TransferAsync(HttpClient client, Guid source, Guid destination, long amount)
    {
        var response = await client.TransferAsync(TransfersApiTests.Body(source, destination, amount), TestLedger.NewKey());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }
}
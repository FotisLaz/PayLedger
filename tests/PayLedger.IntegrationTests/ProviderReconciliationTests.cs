using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;

using PayLedger.Core.Deposits;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Reconciliation;
using PayLedger.IntegrationTests.Support;

using WireMock.Server;

namespace PayLedger.IntegrationTests;

// Each test's window starts when the test does, after the clock was put back, so deposits of earlier tests in this
// database fall before it. Deposits are created before the clock moves forward for the same reason.
[Collection(ProviderReconciliationCollection.Name)]
public sealed class ProviderReconciliationTests(ApiFactory factory) : IDisposable
{
    private const string Url = "/api/v1/reconciliation/provider";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly DateTimeOffset _from = factory.Clock.GetUtcNow();

    public void Dispose() => factory.Clock.Reset();

    [Fact]
    public async Task Charge_with_no_deposit_is_missing_on_our_side()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var stranger = new TestCharge("ch_stranger", Guid.NewGuid().ToString(), 5_00, "EUR", "succeeded");
        var notOurs = new TestCharge("ch_not_ours", "order-17", 7_00, "EUR", "succeeded");
        TestLookups.ListCharges(provider, [stranger, notOurs]);

        var report = await ReportAsync(host);

        Assert.Equal(
            ["ch_not_ours", "ch_stranger"],
            report.MissingOnOurSide.Select(i => i.ProviderChargeId).Order(StringComparer.Ordinal));
        Assert.All(report.MissingOnOurSide, i => Assert.Null(i.DepositId));
        Assert.All(report.MissingOnOurSide, i => Assert.Null(i.OurChargeId));
    }

    // The provider accepted this charge and then lost it. It stays Pending and the report is where a person sees it.
    [Fact]
    public async Task Deposit_the_provider_does_not_know_is_missing_at_the_provider()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await alice.CreateDepositAsync(account, 25_00);
        TestLookups.ListCharges(provider, []);
        TestLookups.KnowNoCharges(provider);
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));

        var report = await ReportAsync(host);

        var missing = Assert.Single(report.MissingAtProvider);
        Assert.Equal(deposit.Id, missing.DepositId);
        Assert.Equal($"ch_{deposit.Id}", missing.OurChargeId);
        Assert.Null(missing.ProviderChargeId);
        Assert.Equal(nameof(DepositStatus.Pending), missing.OurStatus);
        Assert.Null(missing.ProviderStatus);
    }

    [Fact]
    public async Task Charge_that_succeeded_for_a_deposit_still_pending_is_a_status_mismatch()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await alice.CreateDepositAsync(account, 25_00);
        TestLookups.ListCharges(provider, [TestLookups.Charge(deposit.Id, "succeeded", 25_00)]);
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));

        var report = await ReportAsync(host);

        var mismatch = Assert.Single(report.StatusMismatches);
        Assert.Equal((deposit.Id, "Pending", "Succeeded"), (mismatch.DepositId!.Value, mismatch.OurStatus, mismatch.ProviderStatus));
        Assert.Empty(report.AmountOrCurrencyMismatches);
    }

    [Fact]
    public async Task Charge_with_another_amount_or_currency_is_an_amount_or_currency_mismatch()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, account) = await ArrangeAsync(host);
        using var _ = alice;
        var amount = await alice.CreateDepositAsync(account, 25_00);
        var currency = await alice.CreateDepositAsync(account, 30_00);
        TestLookups.ListCharges(provider, [TestLookups.Charge(amount.Id, "pending", 26_00), TestLookups.Charge(currency.Id, "pending", 30_00, "USD")]);
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));

        var report = await ReportAsync(host);

        Assert.Equal(2, report.AmountOrCurrencyMismatches.Count);
        var byAmount = Assert.Single(report.AmountOrCurrencyMismatches, i => i.DepositId == amount.Id);
        Assert.Equal((25_00L, 26_00L), (byAmount.OurAmount!.Value, byAmount.ProviderAmount!.Value));
        var byCurrency = Assert.Single(report.AmountOrCurrencyMismatches, i => i.DepositId == currency.Id);
        Assert.Equal(("EUR", "USD"), (byCurrency.OurCurrency, byCurrency.ProviderCurrency));
        Assert.Empty(report.StatusMismatches);
    }

    // The late-charge race: "not found" failed the deposit, then the charge appeared after all.
    [Fact]
    public async Task Charge_that_appears_after_a_not_found_failure_is_a_status_mismatch()
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, 503);
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeWithUserAsync(host);
        using var _ = alice;
        var deposit = await host.CreateUnchargedDepositAsync(alice, user.Id, account, 25_00);
        TestLookups.KnowNoCharges(provider);
        factory.Clock.Advance(TestRecovery.NotFoundGrace + TimeSpan.FromSeconds(1));
        await host.RecoverAsync();
        TestLookups.ListCharges(provider, [TestLookups.Charge(deposit.Id, "succeeded", 25_00)]);

        var report = await ReportAsync(host);

        var mismatch = Assert.Single(report.StatusMismatches);
        Assert.Equal((deposit.Id, "Failed", "Succeeded"), (mismatch.DepositId!.Value, mismatch.OurStatus, mismatch.ProviderStatus));
    }

    // Our deposit succeeded on its own charge, and the provider now lists another one for the same reference.
    [Fact]
    public async Task Charge_with_another_charge_id_for_the_same_reference_is_reported()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await alice.CreateDepositAsync(account, 25_00);
        TestLookups.Know(provider, TestLookups.Charge(deposit.Id, "succeeded", 25_00));
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));
        await host.RecoverAsync();
        TestLookups.ListCharges(provider, [new TestCharge("ch_other", deposit.Id.ToString(), 25_00, "EUR", "succeeded")]);

        var report = await ReportAsync(host);

        Assert.False(report.IsConsistent);
        var mismatch = Assert.Single(report.ChargeIdMismatches);
        Assert.Equal(
            (deposit.Id, $"ch_{deposit.Id}", "ch_other", "Succeeded"),
            (mismatch.DepositId!.Value, mismatch.OurChargeId, mismatch.ProviderChargeId, mismatch.OurStatus));
        Assert.Empty(report.StatusMismatches);
        Assert.Empty(report.AmountOrCurrencyMismatches);
    }

    // Both sides still Pending, so no status mismatch. The resolver ignores the other charge, so only the report shows it.
    [Fact]
    public async Task Pending_deposit_and_a_pending_charge_with_another_charge_id_are_reported()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await alice.CreateDepositAsync(account, 25_00);
        TestLookups.ListCharges(provider, [new TestCharge("ch_other", deposit.Id.ToString(), 25_00, "EUR", "pending")]);
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));

        var report = await ReportAsync(host);

        Assert.False(report.IsConsistent);
        var mismatch = Assert.Single(report.ChargeIdMismatches);
        Assert.Equal(
            (deposit.Id, $"ch_{deposit.Id}", "ch_other", "Pending", "Pending"),
            (mismatch.DepositId!.Value, mismatch.OurChargeId, mismatch.ProviderChargeId, mismatch.OurStatus, mismatch.ProviderStatus));
        Assert.Empty(report.StatusMismatches);
        Assert.Empty(report.AmountOrCurrencyMismatches);
    }

    [Fact]
    public async Task Failed_deposit_that_never_got_a_charge_is_not_reported()
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, 503);
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeWithUserAsync(host);
        using var _ = alice;
        await host.CreateUnchargedDepositAsync(alice, user.Id, account, 25_00);
        TestLookups.KnowNoCharges(provider);
        factory.Clock.Advance(TestRecovery.NotFoundGrace + TimeSpan.FromSeconds(1));
        await host.RecoverAsync();
        TestLookups.ListCharges(provider, []);

        var report = await ReportAsync(host);

        Assert.True(report.IsConsistent);
        Assert.Equal(0, report.ProviderLookups);
    }

    // The deposit is in the window and its charge was made just after it; the lookup by reference finds it.
    [Fact]
    public async Task Charge_just_outside_the_window_is_not_reported_missing()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await alice.CreateDepositAsync(account, 25_00);
        TestLookups.ListCharges(provider, []);
        TestLookups.Know(provider, TestLookups.Charge(deposit.Id, "pending", 25_00));
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));

        var report = await ReportAsync(host);

        Assert.True(report.IsConsistent);
        Assert.Equal(1, report.ProviderLookups);
        Assert.Equal([deposit.Id.ToString()], provider.LookedUpReferences());
    }

    // The other edge: the charge is in the window and its deposit was made just before it.
    [Fact]
    public async Task Deposit_just_before_the_window_is_not_reported_missing_on_our_side()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, account) = await ArrangeAsync(host);
        using var _ = alice;
        var deposit = await alice.CreateDepositAsync(account, 25_00);
        factory.Clock.Advance(TestRecovery.MinAge + TimeSpan.FromSeconds(1));
        TestLookups.ListCharges(provider, [TestLookups.Charge(deposit.Id, "pending", 25_00)]);

        var report = await ReportAsync(host, from: factory.Clock.GetUtcNow().AddSeconds(-1));

        Assert.True(report.IsConsistent);
        Assert.Equal(0, report.DepositsChecked);
        Assert.Equal(1, report.ChargesChecked);
    }

    [Fact]
    public async Task Pending_deposit_younger_than_the_minimum_age_is_not_reported_missing()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, account) = await ArrangeAsync(host);
        using var _ = alice;
        await alice.CreateDepositAsync(account, 25_00);
        TestLookups.ListCharges(provider, []);
        TestLookups.KnowNoCharges(provider);

        var report = await ReportAsync(host);

        Assert.True(report.IsConsistent);
        Assert.Equal(1, report.DepositsChecked);
        Assert.Equal(0, report.ProviderLookups);
        Assert.Empty(provider.LookedUpReferences());
    }

    [Fact]
    public async Task Charges_on_several_pages_are_all_read()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var strangers = Enumerable.Range(0, 250)
            .Select(i => new TestCharge($"ch_page_{i:D3}", Guid.NewGuid().ToString(), 1_00, "EUR", "succeeded"))
            .ToList();
        TestLookups.ListCharges(provider, strangers);

        var report = await ReportAsync(host);

        Assert.Equal(250, report.ChargesChecked);
        Assert.Equal(250, report.MissingOnOurSide.Count);
    }

    [Fact]
    public async Task Report_needing_more_than_200_provider_lookups_returns_400()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeWithUserAsync(host);
        using var _ = alice;
        await host.AddOldPendingAsync(user.Id, account, ProviderReconciler.MaxProviderLookups + 1);
        TestLookups.ListCharges(provider, []);
        TestLookups.KnowNoCharges(provider);
        using var admin = await AdminAsync(host);

        var response = await admin.GetAsync(Window(_from.AddMinutes(-11), factory.Clock.GetUtcNow().AddSeconds(1)), _ct);

        await AssertValidationAsync(response, "to");
        Assert.Empty(provider.LookedUpReferences());
    }

    // Without the provider lookups the 200 cap doesn't apply, so only a cap on the deposit read stops this window.
    [Fact]
    public async Task Window_with_more_than_10000_deposits_returns_400()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeWithUserAsync(host);
        using var _ = alice;
        // Two days old, so no other test's deposits share the window.
        var age = TimeSpan.FromDays(2);
        await host.AddOldDepositsAsync(user.Id, account, ProviderReconciler.MaxDeposits + 1, DepositStatus.Failed, age);
        TestLookups.ListCharges(provider, []);
        using var admin = await AdminAsync(host);

        var at = factory.Clock.GetUtcNow() - age;
        var response = await admin.GetAsync(Window(at.AddMinutes(-1), at.AddMinutes(1)), _ct);

        await AssertValidationAsync(response, "to");
    }

    [Fact]
    public async Task Provider_page_that_promises_more_but_is_empty_returns_503()
    {
        using var provider = AcceptingProvider();
        TestLookups.ListEmptyPageWithMore(provider);
        await using var host = factory.WithProvider(provider);
        using var admin = await AdminAsync(host);

        var response = await admin.GetAsync(Window(_from, factory.Clock.GetUtcNow().AddSeconds(1)), _ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Report_returns_503_when_the_provider_is_down()
    {
        using var provider = AcceptingProvider();
        TestLookups.AnswerListings(provider, 503);
        await using var host = factory.WithProvider(provider);
        using var admin = await AdminAsync(host);

        var response = await admin.GetAsync(Window(_from, factory.Clock.GetUtcNow().AddSeconds(1)), _ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Report_is_admin_only()
    {
        using var provider = AcceptingProvider();
        await using var host = factory.WithProvider(provider);
        var (alice, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = alice;

        var response = await alice.GetAsync(Window(_from, factory.Clock.GetUtcNow().AddSeconds(1)), _ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData(0, 32)]
    [InlineData(5, 1)]
    public async Task Window_that_is_too_long_or_backwards_returns_400(int fromDays, int toDays)
    {
        using var admin = await AdminAsync(factory);

        var response = await admin.GetAsync(Window(_from.AddDays(fromDays), _from.AddDays(toDays)), _ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Window_without_from_returns_400()
    {
        using var admin = await AdminAsync(factory);

        var response = await admin.GetAsync($"{Url}?to={Format(_from)}", _ct);

        await AssertValidationAsync(response, "from");
    }

    private async Task AssertValidationAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(_ct);
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), $"No error for {field}: {problem}");
    }

    private static WireMockServer AcceptingProvider()
    {
        var provider = TestProvider.Start();
        TestProvider.AcceptCharges(provider);
        return provider;
    }

    private static string Format(DateTimeOffset at) => Uri.EscapeDataString(at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));

    private static string Window(DateTimeOffset from, DateTimeOffset to) => $"{Url}?from={Format(from)}&to={Format(to)}";

    private static async Task<HttpClient> AdminAsync(WebApplicationFactory<Program> host) =>
        (await host.CreateAuthenticatedClientAsync(UserRole.Admin)).Client;

    private static async Task<(HttpClient Client, Guid Account)> ArrangeAsync(WebApplicationFactory<Program> host)
    {
        var (client, _, account) = await ArrangeWithUserAsync(host);
        return (client, account);
    }

    private static async Task<(HttpClient Client, TestUser User, Guid Account)> ArrangeWithUserAsync(WebApplicationFactory<Program> host)
    {
        var (client, user) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        var account = await client.CreateAccountAsync("Savings");
        return (client, user, account.Id);
    }

    private async Task<ProviderReconciliationReport> ReportAsync(WebApplicationFactory<Program> host, DateTimeOffset? from = null)
    {
        using var admin = await AdminAsync(host);
        var response = await admin.GetAsync(Window(from ?? _from, factory.Clock.GetUtcNow().AddSeconds(1)), _ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProviderReconciliationReport>(TestJson.Options, _ct))!;
    }
}
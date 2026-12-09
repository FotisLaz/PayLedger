using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Infrastructure.Provider;
using PayLedger.IntegrationTests.Support;

using WireMock.Server;

namespace PayLedger.IntegrationTests;

// The typed client's lookups against a WireMock provider. Each test has its own stub and host.
[Collection(ApiCollection.Name)]
public class ProviderLookupTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Lookup_answered_with_an_empty_list_is_not_found()
    {
        using var provider = TestProvider.Start();
        TestLookups.KnowNoCharges(provider);

        var lookup = await FindAsync(provider, Guid.NewGuid());

        Assert.IsType<ChargeLookup.NotFound>(lookup);
    }

    // A wrong base URL or path also answers 404. Reading that as "no charge" could fail every old Pending deposit.
    [Theory]
    [InlineData(404)]
    [InlineData(400)]
    [InlineData(503)]
    public async Task Lookup_answered_with_an_error_status_is_unavailable_not_not_found(int statusCode)
    {
        using var provider = TestProvider.Start();
        TestLookups.AnswerLookups(provider, statusCode);

        var lookup = await FindAsync(provider, Guid.NewGuid());

        Assert.IsType<ChargeLookup.Unavailable>(lookup);
    }

    [Theory]
    [InlineData("pending", ProviderChargeStatus.Pending)]
    [InlineData("succeeded", ProviderChargeStatus.Succeeded)]
    [InlineData("failed", ProviderChargeStatus.Failed)]
    public async Task Lookup_reads_the_charge_and_its_status(string status, ProviderChargeStatus expected)
    {
        using var provider = TestProvider.Start();
        var depositId = Guid.NewGuid();
        TestLookups.Know(provider, TestLookups.Charge(depositId, status, 12_34, failureReason: status == "failed" ? "card_declined" : null));

        var lookup = await FindAsync(provider, depositId);

        var found = Assert.IsType<ChargeLookup.Found>(lookup);
        Assert.Equal(
            new ProviderCharge($"ch_{depositId}", depositId.ToString(), 12_34, "EUR", expected, status == "failed" ? "card_declined" : null),
            found.Charge);
        Assert.Equal([depositId.ToString()], provider.LookedUpReferences());
    }

    [Theory]
    [InlineData("""{"data":[{"id":"ch_1","reference":"{ref}","amount":100,"currency":"EUR","status":"refunded"}],"hasMore":false}""")]
    [InlineData("""{"data":[{"id":"","reference":"{ref}","amount":100,"currency":"EUR","status":"succeeded"}],"hasMore":false}""")]
    [InlineData("""{"data":[{"id":"ch_1","reference":"{ref}","amount":0,"currency":"EUR","status":"succeeded"}],"hasMore":false}""")]
    [InlineData("""{"data":[{"id":"ch_1","reference":"someone-else","amount":100,"currency":"EUR","status":"succeeded"}],"hasMore":false}""")]
    [InlineData("""{"data":null,"hasMore":false}""")]
    [InlineData("""not json""")]
    public async Task Lookup_with_an_answer_we_cannot_trust_is_unavailable(string body)
    {
        using var provider = TestProvider.Start();
        var depositId = Guid.NewGuid();
        TestLookups.AnswerLookupWith(provider, depositId.ToString(), body.Replace("{ref}", depositId.ToString(), StringComparison.Ordinal));

        var lookup = await FindAsync(provider, depositId);

        Assert.IsType<ChargeLookup.Unavailable>(lookup);
    }

    private async Task<ChargeLookup> FindAsync(WireMockServer provider, Guid depositId)
    {
        await using var host = factory.WithProvider(provider);
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ProviderClient>().FindChargeAsync(depositId, _ct);
    }
}
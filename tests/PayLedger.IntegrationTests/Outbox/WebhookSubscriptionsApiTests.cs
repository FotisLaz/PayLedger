using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using PayLedger.Api.Outbox;
using PayLedger.Api.Webhooks;
using PayLedger.Core.Outbox;
using PayLedger.Core.Users;
using PayLedger.Core.Webhooks;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests.Outbox;

[Collection(OutboxCollection.Name)]
public class WebhookSubscriptionsApiTests(ApiFactory factory)
{
    private const string Url = "/api/v1/webhook-subscriptions";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Admin_creates_a_subscription_with_a_generated_secret()
    {
        using var admin = await AdminAsync(factory);
        var target = $"https://hooks.example.com/payledger/{Guid.NewGuid():N}";

        var response = await admin.PostAsJsonAsync(Url, new { url = target }, _ct);
        var created = await response.Content.ReadFromJsonAsync<WebhookSubscriptionCreatedResponse>(_ct);
        var again = await (await admin.PostAsJsonAsync(Url, new { url = target }, _ct))
            .Content.ReadFromJsonAsync<WebhookSubscriptionCreatedResponse>(_ct);
        var stored = await FindAsync(created!.Id);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(target, created.Url);
        Assert.InRange(created.Secret.Length, WebhookSubscription.MinSecretLength, WebhookSubscription.MaxSecretLength);
        Assert.NotEqual(created.Secret, again!.Secret);
        Assert.True(stored!.IsActive);
        Assert.Equal(created.Secret, stored.Secret);
        await DeleteAsync(admin, created.Id);
        await DeleteAsync(admin, again.Id);
    }

    [Fact]
    public async Task Customer_cannot_manage_subscriptions()
    {
        var (customer, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = customer;
        using var anonymous = factory.CreateClient();

        var create = await customer.PostAsJsonAsync(Url, new { url = "https://hooks.example.com/" }, _ct);
        var delete = await customer.DeleteAsync($"{Url}/{Guid.NewGuid()}", _ct);
        var unauthenticated = await anonymous.PostAsJsonAsync(Url, new { url = "https://hooks.example.com/" }, _ct);

        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
    }

    [Fact]
    public async Task Subscription_url_must_be_https()
    {
        using var admin = await AdminAsync(factory);

        var response = await admin.PostAsJsonAsync(Url, new { url = "http://hooks.example.com/payledger" }, _ct);

        await AssertUrlRejectedAsync(response, "The URL must use https.");
    }

    [Theory]
    [InlineData("https://127.0.0.1/hooks")]
    [InlineData("https://10.0.0.5/hooks")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://[::1]/hooks")]
    [InlineData("https://[::ffff:10.0.0.1]/hooks")]
    [InlineData("https://api.localhost/hooks")]
    [InlineData("https://sql/hooks")]
    [InlineData("http://fakeprovider:8080/subscriber")]
    [InlineData("not a url")]
    [InlineData("ftp://hooks.example.com/")]
    public async Task Subscription_url_with_a_private_or_internal_host_is_rejected(string url)
    {
        using var admin = await AdminAsync(factory);

        var response = await admin.PostAsJsonAsync(Url, new { url }, _ct);

        await AssertUrlRejectedAsync(response, expectedMessage: null);
    }

    [Fact]
    public async Task Allowlisted_host_may_use_http()
    {
        await using var host = factory.WithWebHostBuilder(b => b.UseSetting("Webhooks:InsecureHostAllowlist:1", "fakeprovider"));
        using var admin = await AdminAsync(host);

        var response = await admin.PostAsJsonAsync(Url, new { url = "http://fakeprovider:8080/subscriber" }, _ct);
        var created = await response.Content.ReadFromJsonAsync<WebhookSubscriptionCreatedResponse>(_ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await DeleteAsync(admin, created!.Id);
    }

    [Fact]
    public async Task Deleting_a_subscription_cancels_its_pending_deliveries()
    {
        using var admin = await AdminAsync(factory);
        var created = await (await admin.PostAsJsonAsync(Url, new { url = "https://hooks.example.com/cancelled" }, _ct))
            .Content.ReadFromJsonAsync<WebhookSubscriptionCreatedResponse>(_ct);
        var pendingEvent = await factory.TransferEventAsync();
        await factory.ExpandAsync();

        var response = await admin.DeleteAsync($"{Url}/{created!.Id}", _ct);
        var again = await admin.DeleteAsync($"{Url}/{created.Id}", _ct);
        var laterEvent = await factory.TransferEventAsync();
        await factory.ExpandAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        var stored = await FindAsync(created.Id);
        Assert.False(stored!.IsActive);
        Assert.NotNull(stored.DeactivatedAt);
        var cancelled = Assert.Single(await factory.DeliveriesAsync(pendingEvent), d => d.SubscriptionId == created.Id);
        Assert.Equal(WebhookDeliveryStatus.Cancelled, cancelled.Status);
        Assert.Null(cancelled.LockToken);
        Assert.DoesNotContain(await factory.DeliveriesAsync(laterEvent), d => d.SubscriptionId == created.Id);
    }

    // DELETE runs while the dispatcher is waiting for the subscriber's answer. The send is already on the wire, so
    // the delivery has to record what really happened instead of being cancelled under the dispatcher.
    [Fact]
    public async Task Deleting_a_subscription_while_a_delivery_is_in_flight_records_its_real_outcome()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = factory.WithWebHostBuilder(b => b
            .UseSetting("Outbox:DeliveryTimeout", "00:00:05")
            .ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        using var admin = await AdminAsync(factory);
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        using var held = subscriber.HoldRequests();
        var eventId = await factory.TransferEventAsync();
        await factory.ExpandAsync();

        var dispatch = host.DispatchAsync();
        await held.Arrived.WaitAsync(TimeSpan.FromSeconds(10), _ct);
        var deleted = await admin.DeleteAsync($"{Url}/{subscriber.SubscriptionId}", _ct);
        held.Release();
        var report = await dispatch;
        var delivery = await factory.DeliveryAsync(eventId, subscriber);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.False((await FindAsync(subscriber.SubscriptionId))!.IsActive);
        Assert.Equal(WebhookDeliveryStatus.Delivered, delivery.Status);
        Assert.Equal(0, report.LostClaims);
        Assert.DoesNotContain(logs.For<OutboxDispatcher>(), l => l.Level == LogLevel.Warning);
        Assert.Single(subscriber.RequestsFor(eventId));
    }

    [Fact]
    public async Task Deleting_an_unknown_subscription_returns_404()
    {
        using var admin = await AdminAsync(factory);

        var response = await admin.DeleteAsync($"{Url}/{Guid.NewGuid()}", _ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Demo_subscriber_is_seeded_once_from_configuration()
    {
        var url = $"https://hooks.example.com/demo/{Guid.NewGuid():N}";
        var secret = WebhookSubscription.GenerateSecret();

        for (var start = 0; start < 2; start++)
        {
            await using var host = factory.WithWebHostBuilder(b => b
                .UseSetting("Webhooks:DemoSubscriber:Url", url)
                .UseSetting("Webhooks:DemoSubscriber:Secret", secret));
            _ = host.Services;
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var seeded = Assert.Single(await db.WebhookSubscriptions.Where(s => s.Url == url).ToListAsync(_ct));
        Assert.Equal(secret, seeded.Secret);
        seeded.Deactivate(factory.Clock);
        await db.SaveChangesAsync(_ct);
    }

    private static async Task<HttpClient> AdminAsync(WebApplicationFactory<Program> host) =>
        (await host.CreateAuthenticatedClientAsync(UserRole.Admin)).Client;

    private async Task DeleteAsync(HttpClient admin, Guid id) =>
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Url}/{id}", _ct)).StatusCode);

    private async Task<WebhookSubscription?> FindAsync(Guid id)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.WebhookSubscriptions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, _ct);
    }

    private async Task AssertUrlRejectedAsync(HttpResponseMessage response, string? expectedMessage)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(_ct));
        var errors = problem.RootElement.GetProperty("errors").GetProperty("Url");
        if (expectedMessage is not null)
        {
            Assert.Equal(expectedMessage, errors[0].GetString());
        }
    }
}
using System.Net.Http.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using PayLedger.Api.Outbox;
using PayLedger.Api.Transfers;
using PayLedger.Core.Outbox;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Outbox;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.IntegrationTests.Support;

public static class TestOutbox
{
    public static async Task<DispatchReport> DispatchAsync(this WebApplicationFactory<Program> host)
    {
        var report = await host.Services.GetRequiredService<OutboxDispatcher>().RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(report);
        return report;
    }

    // Stage 1 only, the way a dispatcher that died before sending would leave it.
    public static async Task ExpandAsync(this WebApplicationFactory<Program> host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<OutboxOptions>>().Value;
        var store = scope.ServiceProvider.GetRequiredService<OutboxStore>();
        while (await store.ExpandAsync(options.BatchSize, options.ClaimLease, TestContext.Current.CancellationToken) > 0)
        {
        }
    }

    // A completed transfer through the API. Returns the id of its transfer.completed event.
    public static async Task<Guid> TransferEventAsync(this WebApplicationFactory<Program> host)
    {
        var (client, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = client;
        var source = await host.CreateFundedAccountAsync(client, 100_00);
        var destination = await client.CreateAccountAsync("Savings");

        var response = await client.TransferAsync(TransfersApiTests.Body(source.Id, destination.Id, 1_00), TestLedger.NewKey());
        response.EnsureSuccessStatusCode();
        var transfer = await response.Content.ReadFromJsonAsync<TransferResponse>(TestContext.Current.CancellationToken);

        return (await host.SingleOutboxMessageAsync(WebhookEventTypes.TransferCompleted, transfer!.Id)).Id;
    }

    // Events whose payload mentions the given id, such as a transaction, deposit or account id.
    public static async Task<IReadOnlyList<OutboxMessage>> OutboxMessagesAsync(this WebApplicationFactory<Program> host, string type, Guid mentioned)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var id = mentioned.ToString();
        return await db.OutboxMessages.AsNoTracking()
            .Where(m => m.Type == type && m.Payload.Contains(id))
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<IReadOnlyList<OutboxMessage>> OutboxMessagesMentioningAsync(this WebApplicationFactory<Program> host, Guid mentioned)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var id = mentioned.ToString();
        return await db.OutboxMessages.AsNoTracking().Where(m => m.Payload.Contains(id)).ToListAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<OutboxMessage> SingleOutboxMessageAsync(this WebApplicationFactory<Program> host, string type, Guid mentioned) =>
        Assert.Single(await host.OutboxMessagesAsync(type, mentioned));

    public static async Task<OutboxMessage> OutboxMessageAsync(this WebApplicationFactory<Program> host, Guid eventId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == eventId, TestContext.Current.CancellationToken);
    }

    public static async Task<IReadOnlyList<WebhookDelivery>> DeliveriesAsync(this WebApplicationFactory<Program> host, Guid eventId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.WebhookDeliveries.AsNoTracking().Where(d => d.OutboxMessageId == eventId).ToListAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<WebhookDelivery> DeliveryAsync(this WebApplicationFactory<Program> host, Guid eventId, TestSubscriber subscriber) =>
        Assert.Single(await host.DeliveriesAsync(eventId), d => d.SubscriptionId == subscriber.SubscriptionId);

    public static async Task<IReadOnlyList<Guid>> EnqueueEventsAsync(this WebApplicationFactory<Program> host, int count)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var writer = scope.ServiceProvider.GetRequiredService<OutboxWriter>();
        var ids = Enumerable.Range(0, count)
            .Select(i => writer.Enqueue(WebhookEventTypes.TransferCompleted, new { test = i }).Id)
            .ToList();
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return ids;
    }

    public static async Task DeactivateAllSubscriptionsAsync(this WebApplicationFactory<Program> host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        await db.WebhookSubscriptions
            .Where(s => s.IsActive)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.IsActive, false).SetProperty(s => s.DeactivatedAt, now), TestContext.Current.CancellationToken);
    }

    // Moves the factory clock just past the given time, so a delivery scheduled for then is due.
    public static void MoveClockPast(this ApiFactory factory, DateTimeOffset when) =>
        factory.Clock.Advance(when - factory.Clock.GetUtcNow() + TimeSpan.FromMilliseconds(10));
}
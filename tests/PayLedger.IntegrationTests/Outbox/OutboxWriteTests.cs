using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Api.Idempotency;
using PayLedger.Api.Transfers;
using PayLedger.Core.Outbox;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests.Outbox;

// The business change and its outbox event commit together or not at all, and nothing else writes an event.
[Collection(OutboxCollection.Name)]
public class OutboxWriteTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Completed_transfer_writes_one_transfer_completed_message()
    {
        var (alice, source, destination) = await ArrangeTransferAsync(factory);
        using var _ = alice;

        var response = await alice.TransferAsync(TransfersApiTests.Body(source, destination, 10_00), TestLedger.NewKey());
        var transfer = await response.Content.ReadFromJsonAsync<TransferResponse>(_ct);
        var message = await factory.SingleOutboxMessageAsync(WebhookEventTypes.TransferCompleted, transfer!.Id);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Null(message.ProcessedAt);
        using var payload = JsonDocument.Parse(message.Payload);
        var root = payload.RootElement;
        Assert.Equal(message.Id, root.GetProperty("id").GetGuid());
        Assert.Equal(WebhookEventTypes.TransferCompleted, root.GetProperty("type").GetString());
        Assert.Equal(message.CreatedAt, root.GetProperty("createdAt").GetDateTimeOffset());
        var data = root.GetProperty("data");
        Assert.Equal(transfer.Id, data.GetProperty("id").GetGuid());
        Assert.Equal(source, data.GetProperty("sourceAccountId").GetGuid());
        Assert.Equal(destination, data.GetProperty("destinationAccountId").GetGuid());
        Assert.Equal(10_00, data.GetProperty("amount").GetInt64());
        Assert.Equal("EUR", data.GetProperty("currency").GetString());
    }

    [Fact]
    public async Task Failed_transfer_writes_no_outbox_message()
    {
        var (alice, source, destination) = await ArrangeTransferAsync(factory, balance: 5_00);
        using var _ = alice;

        var response = await alice.TransferAsync(TransfersApiTests.Body(source, destination, 10_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Empty(await factory.OutboxMessagesMentioningAsync(source));
    }

    [Fact]
    public async Task Transfer_rolled_back_by_a_database_failure_writes_no_outbox_message()
    {
        var faults = new FaultInjector();
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(faults.Interceptors))));
        var (alice, source, destination) = await ArrangeTransferAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();
        var body = TransfersApiTests.Body(source, destination, 10_00);

        faults.FailNextTransferWrite();
        var failed = await alice.TransferAsync(body, key);
        var messagesAfterFailure = await factory.OutboxMessagesMentioningAsync(source);
        var retry = await alice.TransferAsync(body, key);

        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Empty(messagesAfterFailure);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Single(await factory.OutboxMessagesMentioningAsync(source));
    }

    [Fact]
    public async Task Transfer_does_not_read_webhook_subscriptions()
    {
        var commands = new CommandLog();
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(commands))));
        var (alice, source, destination) = await ArrangeTransferAsync(host);
        using var _ = alice;
        await using var subscriber = await TestSubscriber.StartAsync(factory);

        var response = await alice.TransferAsync(TransfersApiTests.Body(source, destination, 10_00), TestLedger.NewKey());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains(commands.Commands, c => c.Contains("[OutboxMessages]", StringComparison.Ordinal));
        Assert.DoesNotContain(commands.Commands, c => c.Contains("WebhookSubscriptions", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Replayed_transfer_writes_no_second_outbox_message()
    {
        var (alice, source, destination) = await ArrangeTransferAsync(factory);
        using var _ = alice;
        var key = TestLedger.NewKey();
        var body = TransfersApiTests.Body(source, destination, 10_00);

        var first = await alice.TransferAsync(body, key);
        var replay = await alice.TransferAsync(body, key);
        var transfer = await first.Content.ReadFromJsonAsync<TransferResponse>(_ct);

        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(replay.Headers.Contains(IdempotencyHeaders.Replayed));
        await factory.SingleOutboxMessageAsync(WebhookEventTypes.TransferCompleted, transfer!.Id);
        Assert.Single(await factory.OutboxMessagesMentioningAsync(source));
    }

    [Fact]
    public async Task Duplicate_deposit_webhooks_write_deposit_succeeded_once()
    {
        var (alice, account) = await ArrangeDepositAsync(factory);
        using var _ = alice;
        using var webhooks = factory.CreateClient();
        var deposit = await alice.CreateDepositAsync(account, 25_00);
        var webhookEvent = TestWebhooks.Event(deposit);

        var first = await webhooks.SendWebhookAsync(factory.WebhookSecret, webhookEvent);
        var second = await webhooks.SendWebhookAsync(factory.WebhookSecret, webhookEvent);
        var message = await factory.SingleOutboxMessageAsync(WebhookEventTypes.DepositSucceeded, deposit.Id);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        using var payload = JsonDocument.Parse(message.Payload);
        var data = payload.RootElement.GetProperty("data");
        Assert.Equal(deposit.Id, data.GetProperty("id").GetGuid());
        Assert.Equal("Succeeded", data.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.String, data.GetProperty("transactionId").ValueKind);
        Assert.Empty(await factory.OutboxMessagesAsync(WebhookEventTypes.DepositFailed, deposit.Id));
    }

    [Fact]
    public async Task Declined_deposit_webhook_writes_deposit_failed()
    {
        var (alice, account) = await ArrangeDepositAsync(factory);
        using var _ = alice;
        using var webhooks = factory.CreateClient();
        var deposit = await alice.CreateDepositAsync(account, 25_00);

        var response = await webhooks.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(deposit, TestWebhooks.Failed));
        var message = await factory.SingleOutboxMessageAsync(WebhookEventTypes.DepositFailed, deposit.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var payload = JsonDocument.Parse(message.Payload);
        var data = payload.RootElement.GetProperty("data");
        Assert.Equal("Failed", data.GetProperty("status").GetString());
        Assert.Equal("card_declined", data.GetProperty("failureReason").GetString());
        Assert.Empty(await factory.OutboxMessagesAsync(WebhookEventTypes.DepositSucceeded, deposit.Id));
    }

    [Fact]
    public async Task Provider_rejection_writes_deposit_failed()
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, 400);
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeDepositWithUserAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();

        var response = await alice.DepositAsync(TestDeposits.Body(account, 10_00), key);
        var deposit = Assert.Single(await host.DepositsForKeyAsync(user.Id, key));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        await factory.SingleOutboxMessageAsync(WebhookEventTypes.DepositFailed, deposit.Id);
    }

    [Fact]
    public async Task Replayed_rejected_deposit_writes_no_second_deposit_failed_message()
    {
        using var provider = TestProvider.Start();
        TestProvider.AnswerCharges(provider, 400);
        await using var host = factory.WithProvider(provider);
        var (alice, user, account) = await ArrangeDepositWithUserAsync(host);
        using var _ = alice;
        var key = TestLedger.NewKey();

        var first = await alice.DepositAsync(TestDeposits.Body(account, 10_00), key);
        var replay = await alice.DepositAsync(TestDeposits.Body(account, 10_00), key);
        var deposit = Assert.Single(await host.DepositsForKeyAsync(user.Id, key));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, first.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, replay.StatusCode);
        Assert.True(replay.Headers.Contains(IdempotencyHeaders.Replayed));
        await factory.SingleOutboxMessageAsync(WebhookEventTypes.DepositFailed, deposit.Id);
        Assert.Single(await factory.OutboxMessagesMentioningAsync(deposit.Id));
    }

    [Fact]
    public async Task Replayed_deposit_after_success_writes_no_second_deposit_succeeded_message()
    {
        var (alice, account) = await ArrangeDepositAsync(factory);
        using var _ = alice;
        using var webhooks = factory.CreateClient();
        var key = TestLedger.NewKey();
        var body = TestDeposits.Body(account, 25_00);

        var first = await alice.DepositAsync(body, key);
        var deposit = await first.ReadDepositAsync();
        var webhook = await webhooks.SendWebhookAsync(factory.WebhookSecret, TestWebhooks.Event(deposit));
        var replay = await alice.DepositAsync(body, key);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, webhook.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.True(replay.Headers.Contains(IdempotencyHeaders.Replayed));
        await factory.SingleOutboxMessageAsync(WebhookEventTypes.DepositSucceeded, deposit.Id);
        Assert.Single(await factory.OutboxMessagesMentioningAsync(deposit.Id));
    }

    private static async Task<(HttpClient Client, Guid Source, Guid Destination)> ArrangeTransferAsync(
        WebApplicationFactory<Program> host, long balance = 100_00)
    {
        var (client, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        var source = await host.CreateFundedAccountAsync(client, balance);
        var destination = await client.CreateAccountAsync("Savings");
        return (client, source.Id, destination.Id);
    }

    private static async Task<(HttpClient Client, Guid Account)> ArrangeDepositAsync(WebApplicationFactory<Program> host)
    {
        var (client, _, account) = await ArrangeDepositWithUserAsync(host);
        return (client, account);
    }

    private static async Task<(HttpClient Client, TestUser User, Guid Account)> ArrangeDepositWithUserAsync(WebApplicationFactory<Program> host)
    {
        var (client, user) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        var account = await client.CreateAccountAsync("Card top-ups");
        return (client, user, account.Id);
    }
}
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using PayLedger.Api.Outbox;
using PayLedger.Api.Telemetry;
using PayLedger.Api.Transfers;
using PayLedger.Api.Webhooks;
using PayLedger.Core.Outbox;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests.Telemetry;

// These tests dispatch the outbox, which works on every pending message in its database, so they share the
// outbox collection's database and never run alongside the other outbox tests.
[Collection(OutboxCollection.Name)]
public class TelemetryTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Telemetry_never_contains_secrets_or_personal_data()
    {
        var capture = new TelemetryCapture();
        await using var host = capture.Attach(factory);
        var subscriberPath = $"/hooks/path-secret-{Guid.NewGuid():N}";
        await using var subscriber = await TestSubscriber.StartAsync(factory, path: subscriberPath);
        var user = await factory.CreateUserAsync(UserRole.Customer);
        using var client = host.CreateClient();
        var traceId = client.StartTrace();

        var token = await client.GetTokenAsync(user.UserName, user.Password);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var accountName = $"Account name secret {Guid.NewGuid():N}";
        var source = await client.CreateAccountAsync(accountName);
        await factory.FundAsync(source.Id, 100_00);
        var destination = await client.CreateAccountAsync("Savings");

        // The replay goes through a caught primary key violation whose SQL Server message holds the key.
        var idempotencyKey = $"idempotency-secret-{Guid.NewGuid():N}";
        var body = TransfersApiTests.Body(source.Id, destination.Id, 1_00);
        var first = await client.TransferAsync(body, idempotencyKey);
        var replay = await client.TransferAsync(body, idempotencyKey);

        var deposit = await client.CreateDepositAsync(source.Id, 5_00);
        var providerEvent = TestWebhooks.Event(deposit);
        var payload = JsonSerializer.SerializeToUtf8Bytes(providerEvent, JsonSerializerOptions.Web);
        var sentAt = DateTimeOffset.UtcNow;
        var inboundSignature = TestWebhooks.Sign(
            factory.WebhookSecret, sentAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), payload);
        var webhook = await host.CreateClient().SendWebhookAsync(factory.WebhookSecret, providerEvent, sentAt, inboundSignature);

        await host.DispatchAsync();
        var outboundSignatures = subscriber.Requests().Select(r => r.Signature!["v1=".Length..]).ToList();
        // Token, two accounts, the transfer, its replay and the deposit.
        await capture.WaitForAsync(spans => spans.Count(s => s.TraceId == traceId && s.Kind == ActivityKind.Server) >= 6);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(HttpStatusCode.OK, webhook.StatusCode);
        Assert.NotEmpty(outboundSignatures);

        // The sweep has to have looked at real telemetry: SQL spans, the delivery and its HTTP call.
        var spans = capture.Spans;
        Assert.Contains(spans, s => s.TraceId == traceId && s.GetTagItem("db.system.name") is not null);
        var origin = $"http://localhost:{subscriber.Server.Port}";
        var deliveryCalls = spans
            .Where(s => s.Kind == ActivityKind.Client && s.GetTagItem("url.full") is string url && url.StartsWith(origin, StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(deliveryCalls);
        Assert.All(deliveryCalls, s => Assert.Equal(origin, s.GetTagItem("url.full")));

        string[] secrets =
        [
            user.Password,
            token,
            accountName,
            idempotencyKey,
            factory.WebhookSecret,
            inboundSignature["v1=".Length..],
            subscriber.Secret,
            subscriberPath,
            .. outboundSignatures,
        ];
        // WireMock runs on ASP.NET Core inside the test process, so the subscriber's own server span shows up here. A
        // real subscriber records that span in its own process, not in ours.
        var exported = capture.ExportedText(notOurs: s =>
            s.Kind == ActivityKind.Server && Equals(s.GetTagItem("server.port"), subscriber.Server.Port));
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(exported, text => text.Contains(secret, StringComparison.OrdinalIgnoreCase));
        }

        Assert.DoesNotContain(capture.TagKeys(), key =>
            key.StartsWith("db.query.parameter.", StringComparison.Ordinal)
            || key.StartsWith("http.request.header.", StringComparison.Ordinal)
            || key.StartsWith("http.response.header.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Logs_written_during_a_request_carry_its_trace_and_span_ids()
    {
        var capture = new TelemetryCapture();
        await using var host = capture.Attach(factory);
        using var client = host.CreateClient();
        var traceId = client.StartTrace();

        var response = await client.SendWebhookAsync(factory.WebhookSecret, new { id = "evt_bad" }, signature: "v1=00");
        var spans = await capture.WaitForAsync(s => s.Any(a => a.TraceId == traceId && a.Kind == ActivityKind.Server));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var server = Assert.Single(spans, s => s.TraceId == traceId && s.Kind == ActivityKind.Server);
        var log = Assert.Single(capture.Logs, l => l.Category == typeof(ProviderWebhooksController).FullName && l.TraceId == traceId);
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Equal(server.SpanId, log.SpanId);
    }

    [Fact]
    public async Task Problem_details_trace_id_is_the_request_trace_id()
    {
        var (client, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = client;
        var traceId = client.StartTrace();

        var response = await client.GetAsync($"{TestLedger.AccountsUrl}/{Guid.NewGuid()}", _ct);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(_ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(traceId.ToString(), problem.GetProperty("traceId").GetString());
    }

    [Fact]
    public async Task Provider_call_carries_the_request_trace_context()
    {
        var (client, _) = await factory.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var _ = client;
        var account = await client.CreateAccountAsync("Wallet");
        var traceId = client.StartTrace();

        var deposit = await client.CreateDepositAsync(account.Id, 5_00);

        var charge = Assert.Single(factory.Provider.LogEntries, e =>
            e.RequestMessage?.Body?.Contains(deposit.Id.ToString(), StringComparison.Ordinal) == true);
        var traceParent = charge.RequestMessage!.Headers!
            .Single(h => h.Key.Equals(TraceParents.Header, StringComparison.OrdinalIgnoreCase)).Value.Single();
        Assert.StartsWith($"00-{traceId}-", traceParent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Webhook_delivery_does_not_send_our_trace_context_to_the_subscriber()
    {
        var capture = new TelemetryCapture();
        await using var host = capture.Attach(factory);
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        var (client, eventId) = await TransferEventAsync(host);
        using var _ = client;

        await host.DispatchAsync();
        await capture.WaitForAsync(s => capture.Deliveries(eventId).Count == 1);

        var request = Assert.Single(subscriber.RequestsFor(eventId));
        Assert.DoesNotContain(request.HeaderNames, h =>
            h.Equals("traceparent", StringComparison.OrdinalIgnoreCase)
            || h.Equals("tracestate", StringComparison.OrdinalIgnoreCase)
            || h.Equals("baggage", StringComparison.OrdinalIgnoreCase));

        // The delivery was traced: it just isn't shared with the subscriber.
        Assert.Single(capture.Deliveries(eventId));
    }

    [Fact]
    public async Task Deliver_span_links_to_the_request_trace_and_is_not_its_child()
    {
        var capture = new TelemetryCapture();
        await using var host = capture.Attach(factory);
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        var (client, eventId) = await TransferEventAsync(host);
        using var _ = client;
        var requestTrace = await RequestTraceAsync(capture, eventId);

        await host.DispatchAsync();
        var deliver = Assert.Single(await DeliveriesAsync(capture, eventId, 1));

        Assert.Equal(default, deliver.ParentSpanId);
        Assert.NotEqual(requestTrace.TraceId, deliver.TraceId);
        Assert.Equal(ActivityKind.Producer, deliver.Kind);
        var link = Assert.Single(deliver.Links);
        Assert.Equal(requestTrace.TraceId, link.Context.TraceId);
        Assert.Equal(requestTrace.SpanId, link.Context.SpanId);
        Assert.Contains(capture.Spans, s => s.ParentSpanId == deliver.SpanId && s.Kind == ActivityKind.Client);
    }

    [Fact]
    public async Task Every_retry_of_a_delivery_links_to_the_request_trace()
    {
        var capture = new TelemetryCapture();
        await using var host = capture.Attach(factory);
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        subscriber.FailThenAccept(1, 503);
        var (client, eventId) = await TransferEventAsync(host);
        using var _ = client;
        var requestTrace = await RequestTraceAsync(capture, eventId);

        await host.DispatchAsync();
        try
        {
            factory.MoveClockPast((await factory.DeliveryAsync(eventId, subscriber)).NextAttemptAt);
            await host.DispatchAsync();
        }
        finally
        {
            factory.Clock.Reset();
        }

        var attempts = await DeliveriesAsync(capture, eventId, 2);

        Assert.Equal(2, attempts.Count);
        Assert.Equal(["failed", "delivered"], attempts.OrderBy(a => a.StartTimeUtc).Select(a => a.GetTagItem("webhook.outcome")));
        Assert.All(attempts, a => Assert.Equal(requestTrace.TraceId, Assert.Single(a.Links).Context.TraceId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("garbage")]
    [InlineData("00-ffffffffffffffffffffffffffffffff-ffffffffffffffff-zz")]
    public async Task Deliver_span_has_no_link_when_the_stored_trace_context_is_missing_or_invalid(string? stored)
    {
        var capture = new TelemetryCapture();
        await using var host = capture.Attach(factory);
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        var (client, eventId) = await TransferEventAsync(host);
        using var _ = client;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>().OutboxMessages
                .Where(m => m.Id == eventId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.TraceParent, stored), _ct);
        }

        var report = await host.DispatchAsync();
        var deliver = Assert.Single(await DeliveriesAsync(capture, eventId, 1));

        Assert.Equal(1, report.Delivered);
        Assert.Empty(deliver.Links);
        Assert.Single(subscriber.RequestsFor(eventId));
    }

    [Fact]
    public async Task Deliveries_in_one_dispatcher_run_get_separate_root_traces()
    {
        var capture = new TelemetryCapture();
        await using var host = capture.Attach(factory);
        await using var first = await TestSubscriber.StartAsync(factory);
        await using var second = await TestSubscriber.StartAsync(factory);
        var (client, eventId) = await TransferEventAsync(host);
        using var _ = client;

        // Whatever span is current when the dispatcher runs must not become the parent of its deliveries.
        using (var ambient = new Activity("ambient").SetIdFormat(ActivityIdFormat.W3C).Start())
        {
            await host.DispatchAsync();
            Assert.Same(ambient, Activity.Current);
        }

        var deliveries = await DeliveriesAsync(capture, eventId, 2);
        Assert.Equal(2, deliveries.Count);
        Assert.All(deliveries, d => Assert.Equal(default, d.ParentSpanId));
        Assert.NotEqual(deliveries[0].TraceId, deliveries[1].TraceId);
    }

    [Fact]
    public async Task Database_commands_outside_a_trace_are_not_recorded()
    {
        var capture = new TelemetryCapture();
        await using var host = capture.Attach(factory);
        var (client, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        using var __ = client;
        var traceId = client.StartTrace();

        await host.Services.GetRequiredService<OutboxDispatcher>().RunOnceAsync(_ct);
        await host.Services.GetRequiredService<OutboxPendingMonitor>().RefreshAsync(_ct);
        await client.GetAsync(TestLedger.AccountsUrl, _ct);
        var spans = await capture.WaitForAsync(s => s.Any(a => a.TraceId == traceId && a.GetTagItem("db.system.name") is not null));

        Assert.Contains(spans, s => s.TraceId == traceId && s.GetTagItem("db.system.name") is not null);
        Assert.DoesNotContain(spans, s => s.GetTagItem("db.system.name") is not null && s.ParentSpanId == default);
    }

    [Fact]
    public async Task Dispatcher_run_with_nothing_to_do_exports_no_per_command_ef_logs()
    {
        var capture = new TelemetryCapture();
        await using var host = capture.Attach(factory);
        var dispatcher = host.Services.GetRequiredService<OutboxDispatcher>();
        await dispatcher.RunOnceAsync(_ct);

        await dispatcher.RunOnceAsync(_ct);

        Assert.NotEmpty(capture.Logs);
        Assert.DoesNotContain(capture.Logs, l => l.Category == "Microsoft.EntityFrameworkCore.Database.Command" && l.Level <= LogLevel.Information);
    }

    private static async Task<(HttpClient Client, Guid EventId)> TransferEventAsync(WebApplicationFactory<Program> host)
    {
        var (client, _) = await host.CreateAuthenticatedClientAsync(UserRole.Customer);
        var source = await host.CreateFundedAccountAsync(client, 100_00);
        var destination = await client.CreateAccountAsync("Savings");
        client.StartTrace();

        var response = await client.TransferAsync(TransfersApiTests.Body(source.Id, destination.Id, 1_00), TestLedger.NewKey());
        response.EnsureSuccessStatusCode();
        var transfer = await response.Content.ReadFromJsonAsync<TransferResponse>(TestContext.Current.CancellationToken);
        var message = await host.SingleOutboxMessageAsync(WebhookEventTypes.TransferCompleted, transfer!.Id);
        return (client, message.Id);
    }

    // The server span of the transfer that wrote the event, found by the event id it carries.
    private static async Task<Activity> RequestTraceAsync(TelemetryCapture capture, Guid eventId)
    {
        var spans = await capture.WaitForAsync(s => s.Any(a => IsWriter(a, eventId)));
        return Assert.Single(spans, a => IsWriter(a, eventId));
    }

    private static bool IsWriter(Activity span, Guid eventId) =>
        span.Kind == ActivityKind.Server && Equals(span.GetTagItem("payledger.event_id"), eventId.ToString());

    private static async Task<IReadOnlyList<Activity>> DeliveriesAsync(TelemetryCapture capture, Guid eventId, int expected)
    {
        await capture.WaitForAsync(_ => capture.Deliveries(eventId).Count >= expected);
        return capture.Deliveries(eventId);
    }
}
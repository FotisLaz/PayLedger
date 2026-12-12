using System.Diagnostics;
using System.Globalization;
using System.Text;

using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using PayLedger.Api.Outbox;
using PayLedger.Core.Outbox;
using PayLedger.Infrastructure.Outbox;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests.Outbox;

// The dispatcher's background loop is off in these hosts. Tests call RunOnceAsync and move TestClock past each
// backoff or lease instead of sleeping. ApiFactory sets 3 attempts, a 10 s base delay, a 60 s lease and a 1 s timeout.
[Collection(OutboxCollection.Name)]
public class OutboxDispatcherTests(ApiFactory factory)
{
    private static readonly TimeSpan BaseDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);

    // Only the dispatcher's claim of messages. The outbox pending monitor also reads [OutboxMessages], and a fault aimed
    // at every command on that table could hit its count instead of the dispatcher.
    private const string OutboxClaim = "FROM [OutboxMessages] WITH (ROWLOCK, UPDLOCK, READPAST)";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Event_is_expanded_into_one_delivery_per_active_subscription()
    {
        await using var first = await TestSubscriber.StartAsync(factory);
        await using var second = await TestSubscriber.StartAsync(factory);
        var inactive = await TestSubscriber.StartAsync(factory);
        await inactive.DisposeAsync();
        var eventId = await factory.TransferEventAsync();

        await factory.DispatchAsync();
        var deliveries = await factory.DeliveriesAsync(eventId);

        Assert.NotNull((await factory.OutboxMessageAsync(eventId)).ProcessedAt);
        Assert.Equal(
            new[] { first.SubscriptionId, second.SubscriptionId }.Order(),
            deliveries.Select(d => d.SubscriptionId).Order());
        Assert.All(deliveries, d => Assert.Equal(WebhookDeliveryStatus.Delivered, d.Status));
        Assert.Single(first.RequestsFor(eventId));
        Assert.Single(second.RequestsFor(eventId));
    }

    [Fact]
    public async Task Event_with_no_active_subscriptions_is_processed_with_no_deliveries()
    {
        await factory.DeactivateAllSubscriptionsAsync();
        var eventId = await factory.TransferEventAsync();

        await factory.DispatchAsync();

        Assert.NotNull((await factory.OutboxMessageAsync(eventId)).ProcessedAt);
        Assert.Empty(await factory.DeliveriesAsync(eventId));
    }

    [Fact]
    public async Task Delivery_is_signed_with_the_subscription_secret_and_carries_the_event_id()
    {
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        var eventId = await factory.TransferEventAsync();
        var message = await factory.OutboxMessageAsync(eventId);

        await factory.DispatchAsync();
        var request = Assert.Single(subscriber.RequestsFor(eventId));

        Assert.Equal("1", request.Attempt);
        Assert.Equal(message.Payload, request.Body);
        Assert.StartsWith("application/json", request.ContentType, StringComparison.Ordinal);
        var sentAt = DateTimeOffset.FromUnixTimeSeconds(long.Parse(request.Timestamp!, CultureInfo.InvariantCulture));
        Assert.True((factory.Clock.GetUtcNow() - sentAt).Duration() < TimeSpan.FromMinutes(1));
        Assert.Equal(TestWebhooks.Sign(subscriber.Secret, request.Timestamp!, Encoding.UTF8.GetBytes(request.Body)), request.Signature);
    }

    [Fact]
    public async Task Message_is_not_lost_when_the_process_stops_after_the_commit_before_sending()
    {
        await using var subscriber = await TestSubscriber.StartAsync(factory);

        // The factory's own dispatcher is off: the event commits and nothing sends it, as if the process stopped.
        var eventId = await factory.TransferEventAsync();
        var beforeRestart = subscriber.RequestsFor(eventId);
        var pending = await factory.OutboxMessageAsync(eventId);

        // A restarted instance runs the real background loop.
        await using var restarted = factory.WithWebHostBuilder(b => b
            .UseSetting("Outbox:Enabled", "true")
            .UseSetting("Outbox:PollInterval", "00:00:00.100"));
        _ = restarted.Services;
        var received = await subscriber.WaitForAsync(eventId, TimeSpan.FromSeconds(15));

        Assert.Empty(beforeRestart);
        Assert.Null(pending.ProcessedAt);
        var request = Assert.Single(received);
        Assert.Equal("1", request.Attempt);
    }

    [Fact]
    public async Task Delivery_claimed_by_a_dispatcher_that_died_is_sent_after_the_lease_expires()
    {
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        var eventId = await factory.TransferEventAsync();
        await factory.ExpandAsync();

        try
        {
            // A dispatcher claims the delivery and dies before sending it.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var claimed = await scope.ServiceProvider.GetRequiredService<OutboxStore>().ClaimDeliveriesAsync(100, Lease, _ct);
                Assert.Contains(claimed, c => c.EventId == eventId);
            }

            var held = await factory.DeliveryAsync(eventId, subscriber);
            await factory.DispatchAsync();
            var requestsWhileHeld = subscriber.RequestsFor(eventId);

            factory.MoveClockPast(held.NextAttemptAt);
            await factory.DispatchAsync();
            var delivery = await factory.DeliveryAsync(eventId, subscriber);

            Assert.Equal(1, held.Attempts);
            Assert.NotNull(held.LockToken);
            Assert.Empty(requestsWhileHeld);
            Assert.Equal(WebhookDeliveryStatus.Delivered, delivery.Status);
            Assert.Equal(2, delivery.Attempts);
            Assert.Equal("2", Assert.Single(subscriber.RequestsFor(eventId)).Attempt);
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    [Fact]
    public async Task Failed_delivery_is_retried_with_exponential_backoff_and_the_same_event_id()
    {
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        subscriber.FailThenAccept(failures: 2, statusCode: 500);
        var eventId = await factory.TransferEventAsync();

        try
        {
            var firstAttemptAt = factory.Clock.GetUtcNow();
            await factory.DispatchAsync();
            var afterFirst = await factory.DeliveryAsync(eventId, subscriber);

            await factory.DispatchAsync();
            var requestsBeforeDue = subscriber.RequestsFor(eventId).Count;

            factory.MoveClockPast(afterFirst.NextAttemptAt);
            var secondAttemptAt = factory.Clock.GetUtcNow();
            await factory.DispatchAsync();
            var afterSecond = await factory.DeliveryAsync(eventId, subscriber);

            factory.MoveClockPast(afterSecond.NextAttemptAt);
            await factory.DispatchAsync();
            var delivered = await factory.DeliveryAsync(eventId, subscriber);

            Assert.Equal(WebhookDeliveryStatus.Pending, afterFirst.Status);
            Assert.Equal("HTTP 500", afterFirst.LastError);
            AssertBackoff(afterFirst.NextAttemptAt - firstAttemptAt, BaseDelay);
            Assert.Equal(1, requestsBeforeDue);
            Assert.Equal(2, afterSecond.Attempts);
            AssertBackoff(afterSecond.NextAttemptAt - secondAttemptAt, 2 * BaseDelay);
            Assert.Equal(WebhookDeliveryStatus.Delivered, delivered.Status);
            Assert.Equal(3, delivered.Attempts);
            var requests = subscriber.RequestsFor(eventId);
            Assert.Equal(["1", "2", "3"], requests.Select(r => r.Attempt));
            Assert.Single(requests.Select(r => r.Body).Distinct());
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    [Fact]
    public async Task Delivery_that_keeps_failing_is_dead_lettered_after_the_maximum_attempts()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        subscriber.Answer(503);
        var eventId = await factory.TransferEventAsync();

        try
        {
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                await host.DispatchAsync();
                var delivery = await factory.DeliveryAsync(eventId, subscriber);
                factory.MoveClockPast(delivery.NextAttemptAt);
            }

            var deadLettered = await factory.DeliveryAsync(eventId, subscriber);
            factory.Clock.Advance(TimeSpan.FromHours(2));
            await host.DispatchAsync();

            Assert.Equal(WebhookDeliveryStatus.DeadLettered, deadLettered.Status);
            Assert.Equal(3, deadLettered.Attempts);
            Assert.Equal("HTTP 503", deadLettered.LastError);
            Assert.NotNull(deadLettered.CompletedAt);
            Assert.Equal(3, subscriber.RequestsFor(eventId).Count);
            Assert.Contains(
                logs.For<OutboxDispatcher>(),
                l => l.Level == LogLevel.Error && l.Message.Contains("dead-lettered", StringComparison.Ordinal)
                    && l.Message.Contains(eventId.ToString(), StringComparison.Ordinal));
        }
        finally
        {
            factory.Clock.Reset();
        }
    }

    // The one real wait in these tests: a 1 s delivery timeout against a subscriber that takes 3 s.
    [Fact]
    public async Task Slow_subscriber_times_out_and_counts_as_a_failed_attempt()
    {
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        subscriber.Answer(200, delay: TimeSpan.FromSeconds(3));
        var eventId = await factory.TransferEventAsync();

        var stopwatch = Stopwatch.StartNew();
        await factory.DispatchAsync();
        stopwatch.Stop();
        var delivery = await factory.DeliveryAsync(eventId, subscriber);

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2.5), $"Dispatch took {stopwatch.Elapsed}.");
        Assert.Equal(WebhookDeliveryStatus.Pending, delivery.Status);
        Assert.Equal(1, delivery.Attempts);
        Assert.Equal("The attempt timed out.", delivery.LastError);
    }

    // Scale-in cancels the stopping token while a send is on the wire. The subscriber still answers 2xx, so the
    // delivery has to be recorded as delivered on its first attempt, not sent again after the lease.
    [Fact]
    public async Task Shutdown_lets_a_send_in_flight_finish_and_records_its_result()
    {
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        using var held = subscriber.HoldRequests();
        var eventId = await factory.TransferEventAsync();
        using var stopping = new CancellationTokenSource();

        var dispatch = factory.Services.GetRequiredService<OutboxDispatcher>().RunOnceAsync(stopping.Token);
        await held.Arrived.WaitAsync(TimeSpan.FromSeconds(10), _ct);
        await stopping.CancelAsync();
        held.Release();
        await dispatch;
        var delivery = await factory.DeliveryAsync(eventId, subscriber);

        Assert.Equal(WebhookDeliveryStatus.Delivered, delivery.Status);
        Assert.Equal(1, delivery.Attempts);
        Assert.Equal("1", Assert.Single(subscriber.RequestsFor(eventId)).Attempt);
    }

    [Fact]
    public async Task Failing_subscriber_does_not_hold_up_another_subscriber()
    {
        await using var healthy = await TestSubscriber.StartAsync(factory);
        await using var failing = await TestSubscriber.StartAsync(factory);
        failing.Answer(500);
        var eventId = await factory.TransferEventAsync();

        await factory.DispatchAsync();

        Assert.Equal(WebhookDeliveryStatus.Delivered, (await factory.DeliveryAsync(eventId, healthy)).Status);
        var failed = await factory.DeliveryAsync(eventId, failing);
        Assert.Equal(WebhookDeliveryStatus.Pending, failed.Status);
        Assert.Equal(1, failed.Attempts);
        Assert.Single(healthy.RequestsFor(eventId));
    }

    [Fact]
    public async Task Two_dispatchers_running_at_once_expand_and_send_each_event_once()
    {
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        await using var first = factory.WithWebHostBuilder(b => b.UseSetting("Outbox:BatchSize", "5"));
        await using var second = factory.WithWebHostBuilder(b => b.UseSetting("Outbox:BatchSize", "5"));

        // Both hosts run once before the events exist, so both are started and have dispatched before this round. The
        // subscriber's delay keeps the delivery stage long enough for both of them to take part.
        await first.DispatchAsync();
        await second.DispatchAsync();
        subscriber.Answer(200, delay: TimeSpan.FromMilliseconds(100));
        var eventIds = await factory.EnqueueEventsAsync(40);

        var reports = await Task.WhenAll(Task.Run(first.DispatchAsync, _ct), Task.Run(second.DispatchAsync, _ct));
        await factory.DispatchAsync();

        Assert.All(reports, r => Assert.Equal(0, r.LostClaims));
        Assert.All(reports, r => Assert.True(r.Delivered > 0, $"A dispatcher delivered nothing: {string.Join(" / ", reports.Select(x => x.ToString()))}"));
        foreach (var eventId in eventIds)
        {
            var delivery = await factory.DeliveryAsync(eventId, subscriber);
            Assert.Equal(WebhookDeliveryStatus.Delivered, delivery.Status);
            Assert.Equal(1, delivery.Attempts);
            Assert.Single(subscriber.RequestsFor(eventId));
        }
    }

    // The first expansion is paused right after its claim statement, with its transaction still open. A second
    // dispatcher must claim other messages instead of finding every pending row locked.
    [Fact]
    public async Task Second_dispatcher_expands_other_messages_while_a_claim_is_held_open()
    {
        await factory.EnqueueEventsAsync(10);
        var hook = new CommandHook();
        await using var first = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(hook))));
        var secondExpanded = -1;
        hook.Arm(
            sql => sql.Contains("UPDATE batch SET", StringComparison.Ordinal) && sql.Contains("[OutboxMessages]", StringComparison.Ordinal),
            async () =>
            {
                await using var second = factory.Services.CreateAsyncScope();
                secondExpanded = await second.ServiceProvider.GetRequiredService<OutboxStore>().ExpandAsync(5, Lease, _ct);
            });

        await using var scope = first.Services.CreateAsyncScope();
        var firstExpanded = await scope.ServiceProvider.GetRequiredService<OutboxStore>().ExpandAsync(5, Lease, _ct);

        Assert.Equal(5, firstExpanded);
        Assert.Equal(5, secondExpanded);
    }

    // The same for deliveries: a claim held open in a transaction must leave the other due deliveries claimable.
    [Fact]
    public async Task Second_dispatcher_claims_other_deliveries_while_a_claim_is_held_open()
    {
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        await factory.EnqueueEventsAsync(10);
        await factory.ExpandAsync();

        await using var firstScope = factory.Services.CreateAsyncScope();
        var db = firstScope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var (held, first) = await db.HoldAsync(
            () => firstScope.ServiceProvider.GetRequiredService<OutboxStore>().ClaimDeliveriesAsync(5, Lease, _ct));
        await using var _ = held;

        await using var secondScope = factory.Services.CreateAsyncScope();
        var second = await secondScope.ServiceProvider.GetRequiredService<OutboxStore>().ClaimDeliveriesAsync(5, Lease, _ct);
        await held.RollbackAsync(_ct);

        Assert.Equal(5, first.Count);
        Assert.Equal(5, second.Count);
        Assert.Empty(first.Select(c => c.Delivery.Id).Intersect(second.Select(c => c.Delivery.Id)));
    }

    // A delivery can only fail once it is claimed, and only the claim SQL claims, so the cut is checked through the store.
    [Fact]
    public async Task Long_error_is_cut_to_the_limit_when_an_attempt_fails()
    {
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        var eventId = (await factory.EnqueueEventsAsync(1))[0];
        await factory.ExpandAsync();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<OutboxStore>();
            var claimed = Assert.Single(
                await store.ClaimDeliveriesAsync(100, Lease, _ct), c => c.EventId == eventId && c.Delivery.SubscriptionId == subscriber.SubscriptionId);
            claimed.Delivery.RecordFailure(new string('e', WebhookDelivery.MaxErrorLength + 100), new DeliveryRetryPolicy(3, BaseDelay, Lease), 0, factory.Clock);
            Assert.True(await store.SaveAttemptAsync(claimed.Delivery, _ct));
        }

        var stored = await factory.DeliveryAsync(eventId, subscriber);
        Assert.Equal(WebhookDelivery.MaxErrorLength, stored.LastError!.Length);
        Assert.Equal(WebhookDeliveryStatus.Pending, stored.Status);
        Assert.Equal(1, stored.Attempts);
    }

    [Fact]
    public async Task Delivery_for_a_deactivated_subscription_is_cancelled_without_sending()
    {
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        var eventId = await factory.TransferEventAsync();
        await factory.ExpandAsync();

        // Deactivated without the API's cancellation, as when an expansion races with a DELETE.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
            var subscription = await db.WebhookSubscriptions.SingleAsync(s => s.Id == subscriber.SubscriptionId, _ct);
            subscription.Deactivate(factory.Clock);
            await db.SaveChangesAsync(_ct);
        }

        await factory.DispatchAsync();
        var delivery = await factory.DeliveryAsync(eventId, subscriber);

        Assert.Equal(WebhookDeliveryStatus.Cancelled, delivery.Status);
        Assert.Empty(subscriber.RequestsFor(eventId));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("[::ffff:127.0.0.1]")]
    public async Task Delivery_to_a_private_address_is_blocked_at_connect_time(string urlHost)
    {
        await using var subscriber = await TestSubscriber.StartAsync(factory, urlHost);
        var eventId = await factory.TransferEventAsync();

        await factory.DispatchAsync();
        var delivery = await factory.DeliveryAsync(eventId, subscriber);

        Assert.Equal(WebhookDeliveryStatus.Pending, delivery.Status);
        Assert.Equal(1, delivery.Attempts);
        Assert.Contains("private or internal address", delivery.LastError, StringComparison.Ordinal);
        Assert.Empty(subscriber.Requests());
    }

    [Fact]
    public async Task Dispatcher_survives_a_database_failure_and_delivers_on_the_next_run()
    {
        var logs = new CapturingLoggerProvider();
        var faults = new FaultInjector();
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.AddSingleton<ILoggerProvider>(logs);
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(faults.Interceptors));
        }));
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        var eventId = await factory.TransferEventAsync();

        faults.FailCommands(sql => sql.Contains(OutboxClaim, StringComparison.Ordinal), once: true);
        var failed = await host.Services.GetRequiredService<OutboxDispatcher>().RunOnceAsync(_ct);
        var requestsAfterFailure = subscriber.RequestsFor(eventId);
        await host.DispatchAsync();

        Assert.Null(failed);
        Assert.Contains(logs.For<OutboxDispatcher>(), l => l.Level == LogLevel.Error && l.Exception is SimulatedDatabaseFailure);
        Assert.Empty(requestsAfterFailure);
        Assert.Single(subscriber.RequestsFor(eventId));
    }

    // Before the commit, the new deliveries are in the change tracker when the attempt fails. Had the second attempt kept
    // them, every event would be delivered twice. After the commit, the second attempt finds the messages processed.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Expansion_whose_connection_drops_creates_each_delivery_once(bool afterCommit)
    {
        const string deliveryWrite = "INSERT INTO [WebhookDeliveries]";
        var faults = new FaultInjector();
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(faults.Interceptors))));
        await using var subscriber = await TestSubscriber.StartAsync(factory);
        var events = await host.EnqueueEventsAsync(3);

        if (afterCommit)
        {
            faults.DropAfterCommitOf(deliveryWrite, SqlFailures.Dropped);
        }
        else
        {
            faults.FailCommands(sql => sql.Contains(deliveryWrite, StringComparison.Ordinal), once: true, SqlFailures.Dropped);
        }

        await host.ExpandAsync();

        Assert.Equal(1, faults.Fired);
        foreach (var eventId in events)
        {
            Assert.Single(await factory.DeliveriesAsync(eventId), d => d.SubscriptionId == subscriber.SubscriptionId);
            Assert.NotNull((await factory.OutboxMessageAsync(eventId)).ProcessedAt);
        }
    }

    [Fact]
    public async Task Dispatcher_run_with_the_database_unreachable_logs_an_error_without_sql_server_text()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = factory.WithWebHostBuilder(b => b
            .UseUnreachableDatabase()
            .ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));

        var failed = await host.Services.GetRequiredService<OutboxDispatcher>().RunOnceAsync(_ct);

        Assert.Null(failed);
        var error = Assert.Single(logs.For<OutboxDispatcher>(), l => l.Level >= LogLevel.Warning);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Null(error.Exception);
        Assert.Contains("SqlException", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("network", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Dispatcher_run_that_fails_with_a_non_sql_exception_logs_it_with_the_exception()
    {
        var logs = new CapturingLoggerProvider();
        var faults = new FaultInjector();
        await using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.AddSingleton<ILoggerProvider>(logs);
            services.ConfigureDbContext<PayLedgerDbContext>(o => o.AddInterceptors(faults.Interceptors));
        }));

        faults.FailCommands(
            sql => sql.Contains(OutboxClaim, StringComparison.Ordinal),
            once: true,
            () => new InvalidOperationException("A bug in our code."));
        var failed = await host.Services.GetRequiredService<OutboxDispatcher>().RunOnceAsync(_ct);

        Assert.Null(failed);
        Assert.Contains(logs.For<OutboxDispatcher>(), l => l.Level == LogLevel.Error && l.Exception is InvalidOperationException);
    }

    [Fact]
    public async Task Delivery_logs_never_contain_the_secret_or_the_signature()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = factory.WithWebHostBuilder(b => b
            .UseSetting("Logging:LogLevel:Default", "Trace")
            .UseSetting("Logging:LogLevel:System.Net.Http", "Trace")
            .UseSetting("Logging:LogLevel:System.Net.Http.HttpClient.WebhookClient", "Trace")
            .ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        await using var healthy = await TestSubscriber.StartAsync(factory);
        await using var failing = await TestSubscriber.StartAsync(factory);
        failing.Answer(500);
        var eventId = await factory.TransferEventAsync();

        await host.DispatchAsync();
        var signatures = healthy.RequestsFor(eventId).Concat(failing.RequestsFor(eventId))
            .Select(r => r.Signature!["v1=".Length..])
            .ToList();
        var failed = await factory.DeliveryAsync(eventId, failing);
        string[] secrets = [healthy.Secret, failing.Secret, .. signatures];
        var logText = logs.Logs.Select(l => $"{l.Message} {l.Exception}").ToList();

        Assert.Equal(2, signatures.Count);
        Assert.Contains(logs.Logs, l => l.Category.StartsWith("System.Net.Http.HttpClient.WebhookClient", StringComparison.Ordinal));
        Assert.Contains(logs.Logs, l => l.Category == typeof(OutboxDispatcher).FullName && l.Message.Contains(eventId.ToString(), StringComparison.Ordinal));
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(logText, line => line.Contains(secret, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(secret, failed.LastError, StringComparison.OrdinalIgnoreCase);
        }
    }

    // Exponential backoff scaled by 50-100% jitter, with a little room for the time the dispatch itself took.
    private static void AssertBackoff(TimeSpan actual, TimeSpan full) =>
        Assert.InRange(actual, full / 2 - TimeSpan.FromSeconds(1), full + TimeSpan.FromSeconds(1));
}
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Core.Webhooks;
using PayLedger.Infrastructure.Persistence;

using WireMock;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace PayLedger.IntegrationTests.Support;

public sealed class HeldRequest : IDisposable
{
    private static readonly TimeSpan MaxHold = TimeSpan.FromSeconds(10);

    private readonly TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim _released = new();

    public Task Arrived => _arrived.Task;

    public void Release() => _released.Set();

    public void Dispose() => _released.Dispose();

    // Runs on WireMock's request thread and blocks it until the test releases the request.
    internal void Arrive()
    {
        _arrived.TrySetResult();
        _released.Wait(MaxHold);
    }
}

public sealed record ReceivedWebhook(
    string? EventId, string? Attempt, string? Timestamp, string? Signature, string? ContentType, string Body, IReadOnlyCollection<string> HeaderNames);

// A WireMock server plus an active subscription pointing at it. The subscription is written straight to the database,
// so a test can also point one at an address the API itself would refuse. Disposing deactivates it.
public sealed class TestSubscriber : IAsyncDisposable
{
    private const string DefaultPath = "/hooks";
    private const string Scenario = "fails first";

    private readonly WebApplicationFactory<Program> _factory;
    private readonly string _path;

    private TestSubscriber(WebApplicationFactory<Program> factory, WireMockServer server, WebhookSubscription subscription, string path)
    {
        _factory = factory;
        _path = path;
        Server = server;
        SubscriptionId = subscription.Id;
        Secret = subscription.Secret;
    }

    public WireMockServer Server { get; }

    public Guid SubscriptionId { get; }

    public string Secret { get; }

    public static async Task<TestSubscriber> StartAsync(WebApplicationFactory<Program> factory, string urlHost = "localhost", string path = DefaultPath)
    {
        var server = WireMockServer.Start();
        var subscriber = await CreateAsync(factory, server, new Uri($"http://{urlHost}:{server.Port}{path}"), path);
        subscriber.Answer(200);
        return subscriber;
    }

    public void Answer(int statusCode, TimeSpan? delay = null)
    {
        Server.ResetMappings();
        var response = Response.Create().WithStatusCode(statusCode);
        Server.Given(Hooks()).RespondWith(delay is { } d ? response.WithDelay(d) : response);
    }

    // Answers 200, but only once the test releases the request, so the test can act while a send is on the wire.
    public HeldRequest HoldRequests()
    {
        var held = new HeldRequest();
        Server.ResetMappings();
        Server.Given(Hooks()).RespondWith(Response.Create().WithCallback(_ =>
        {
            held.Arrive();
            return new ResponseMessage { StatusCode = 200 };
        }));
        return held;
    }

    public void FailThenAccept(int failures, int statusCode)
    {
        Server.ResetMappings();
        for (var i = 0; i < failures; i++)
        {
            var mapping = Server.Given(Hooks()).InScenario(Scenario);
            mapping = i == 0 ? mapping : mapping.WhenStateIs($"failed {i}");
            mapping.WillSetStateTo($"failed {i + 1}").RespondWith(Response.Create().WithStatusCode(statusCode));
        }

        Server.Given(Hooks()).InScenario(Scenario).WhenStateIs($"failed {failures}").RespondWith(Response.Create().WithStatusCode(200));
    }

    public IReadOnlyList<ReceivedWebhook> Requests() =>
        [.. Server.LogEntries
            .Select(e => e.RequestMessage)
            .Where(m => m?.Path == _path)
            .Select(m => new ReceivedWebhook(
                Header(m!.Headers, "Webhook-Id"),
                Header(m.Headers, "Webhook-Attempt"),
                Header(m.Headers, "Webhook-Timestamp"),
                Header(m.Headers, "Webhook-Signature"),
                Header(m.Headers, "Content-Type"),
                m.Body ?? string.Empty,
                [.. m.Headers?.Keys ?? []]))];

    public IReadOnlyList<ReceivedWebhook> RequestsFor(Guid eventId) => [.. Requests().Where(r => r.EventId == eventId.ToString())];

    // WireMock logs a request once its response is finished, so this waits for it with a deadline.
    public async Task<IReadOnlyList<ReceivedWebhook>> WaitForAsync(Guid eventId, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (RequestsFor(eventId).Count == 0 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        return RequestsFor(eventId);
    }

    public async ValueTask DisposeAsync()
    {
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
            var subscription = await db.WebhookSubscriptions.SingleAsync(s => s.Id == SubscriptionId);
            subscription.Deactivate(scope.ServiceProvider.GetRequiredService<TimeProvider>());
            await db.SaveChangesAsync();
        }

        Server.Dispose();
    }

    private static async Task<TestSubscriber> CreateAsync(WebApplicationFactory<Program> factory, WireMockServer server, Uri url, string path)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        var subscription = WebhookSubscription.Create(url, WebhookSubscription.GenerateSecret(), scope.ServiceProvider.GetRequiredService<TimeProvider>());
        db.WebhookSubscriptions.Add(subscription);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return new TestSubscriber(factory, server, subscription, path);
    }

    private IRequestBuilder Hooks() => Request.Create().WithPath(_path).UsingPost();

    private static string? Header(IDictionary<string, WireMock.Types.WireMockList<string>>? headers, string name) =>
        headers?.FirstOrDefault(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Value?.FirstOrDefault();
}
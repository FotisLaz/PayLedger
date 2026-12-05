using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;

namespace PayLedger.Web.Tests.Support;

public sealed record SentRequest(HttpMethod Method, string PathAndQuery, string? IdempotencyKey, string? Authorization, string? Activity);

// Stands in for the API behind the real typed client in bUnit tests. It records what the page sent, including the
// span that was current, and answers with whatever the test set up.
public sealed class StubApi : HttpMessageHandler
{
    private readonly List<SentRequest> _sent = [];

    public Func<HttpRequestMessage, Task<HttpResponseMessage>> Respond { get; set; } =
        _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

    public IReadOnlyList<SentRequest> Sent
    {
        get
        {
            lock (_sent)
            {
                return [.. _sent];
            }
        }
    }

    public static HttpResponseMessage Json(HttpStatusCode status, object body, bool replayed = false, int? retryAfterSeconds = null)
    {
        var response = new HttpResponseMessage(status) { Content = JsonContent.Create(body) };
        if (replayed)
        {
            response.Headers.Add("Idempotent-Replayed", "true");
        }

        if (retryAfterSeconds is { } seconds)
        {
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        }

        return response;
    }

    public static HttpResponseMessage Problem(HttpStatusCode status, string title, string? detail = null, string traceId = "4bf92f3577b34da6a3ce929d0e0e4736") =>
        Json(status, new { status = (int)status, title, detail, traceId });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (_sent)
        {
            _sent.Add(new SentRequest(
                request.Method,
                request.RequestUri!.PathAndQuery,
                request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null,
                request.Headers.Authorization?.ToString(),
                Activity.Current?.DisplayName));
        }

        return await Respond(request);
    }
}
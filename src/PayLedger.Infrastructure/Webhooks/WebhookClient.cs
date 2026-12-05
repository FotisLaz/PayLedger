using System.Globalization;
using System.Net.Http.Headers;
using System.Text;

using Polly.Timeout;

namespace PayLedger.Infrastructure.Webhooks;

// Sends one delivery attempt. It never retries: the dispatcher owns retries, backoff and dead-lettering, so a failed
// attempt is reported as a result. Errors name a status code or an exception type, never a header or the secret.
public sealed class WebhookClient(HttpClient http, TimeProvider timeProvider)
{
    public const string IdHeader = "Webhook-Id";
    public const string AttemptHeader = "Webhook-Attempt";

    // Tells the tracing setup to leave the subscriber's URL path out of the span.
    public static readonly HttpRequestOptionsKey<bool> HideUrlPath = new("PayLedger.HideUrlPath");

    public async Task<DeliveryResult> SendAsync(
        Uri url, string secret, Guid eventId, int attempt, string payload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentException.ThrowIfNullOrEmpty(secret);
        ArgumentException.ThrowIfNullOrEmpty(payload);

        // Signed at send time, so a late retry still falls inside the receiver's timestamp window.
        var body = Encoding.UTF8.GetBytes(payload);
        var timestamp = timeProvider.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        request.Options.Set(HideUrlPath, true);
        request.Headers.Add(IdHeader, eventId.ToString());
        request.Headers.Add(AttemptHeader, attempt.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(WebhookSignature.TimestampHeader, timestamp);
        request.Headers.Add(WebhookSignature.SignatureHeader, WebhookSignature.Compute(secret, timestamp, body));

        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.IsSuccessStatusCode
                ? DeliveryResult.Success
                : DeliveryResult.Failure($"HTTP {(int)response.StatusCode}");
        }
        catch (Exception ex) when (IsAttemptFailure(ex, cancellationToken))
        {
            return DeliveryResult.Failure(Describe(ex));
        }
    }

    // The dispatcher shutting down is not a failed attempt: that cancellation propagates and the lease runs out.
    private static bool IsAttemptFailure(Exception ex, CancellationToken cancellationToken) => ex switch
    {
        HttpRequestException or TimeoutRejectedException => true,
        OperationCanceledException => !cancellationToken.IsCancellationRequested,
        _ => false,
    };

    private static string Describe(Exception ex) => ex switch
    {
        HttpRequestException { InnerException: BlockedAddressException blocked } => blocked.Message,
        HttpRequestException http => $"{nameof(HttpRequestException)}: {http.HttpRequestError}",
        TimeoutRejectedException => "The attempt timed out.",
        _ => ex.GetType().Name,
    };
}
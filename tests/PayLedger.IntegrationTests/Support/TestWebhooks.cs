using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using PayLedger.Infrastructure.Deposits;

namespace PayLedger.IntegrationTests.Support;

// Signs events on its own, the way the provider does, rather than with the API's WebhookSignature class.
public static class TestWebhooks
{
    public const string Url = "/api/v1/webhooks/provider";
    public const string Succeeded = "charge.succeeded";
    public const string Failed = "charge.failed";

    public static Dictionary<string, object?> Event(
        DepositDto deposit, string type = Succeeded, string? chargeId = null, long? amount = null) => new()
        {
            ["id"] = $"evt_{Guid.NewGuid():N}",
            ["type"] = type,
            ["chargeId"] = chargeId ?? $"ch_{deposit.Id}",
            ["reference"] = deposit.Id.ToString(),
            ["amount"] = amount ?? deposit.Amount,
            ["currency"] = deposit.Currency,
            ["failureReason"] = type == Failed ? "card_declined" : null,
            ["createdAt"] = DateTimeOffset.UtcNow,
        };

    public static async Task<HttpResponseMessage> SendWebhookAsync(
        this HttpClient client, string secret, object payload, DateTimeOffset? sentAt = null, string? signature = null)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(payload, JsonSerializerOptions.Web);
        var timestamp = (sentAt ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        using var request = new HttpRequestMessage(HttpMethod.Post, Url) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("Webhook-Timestamp", timestamp);
        request.Headers.Add("Webhook-Signature", signature ?? Sign(secret, timestamp, body));
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static string Sign(string secret, string timestamp, byte[] body)
    {
        byte[] signed = [.. Encoding.UTF8.GetBytes($"{timestamp}."), .. body];
        return "v1=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed));
    }
}
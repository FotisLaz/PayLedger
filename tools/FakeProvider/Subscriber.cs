using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Options;

namespace FakeProvider;

// Plays a PayLedger webhook subscriber, so a signed delivery can be seen by hand in compose. It checks signatures
// with its own code, not PayLedger's, the way a real subscriber would.
public sealed class SubscriberOptions
{
    public const string SectionName = "Subscriber";

    // The secret of the PayLedger subscription that points here. Without it every delivery fails the check.
    [MinLength(32)]
    public string? Secret { get; init; }

    // Share of deliveries answered with 503, to watch PayLedger retry and dead-letter.
    [Range(0.0, 1.0)]
    public double FailureRate { get; init; }
}

public sealed record SubscriberDelivery(
    string? EventId, string? Type, string? Attempt, bool SignatureValid, int StatusCode, DateTimeOffset ReceivedAt);

public sealed class SubscriberInbox
{
    private const int Capacity = 50;

    private readonly Lock _lock = new();
    private readonly LinkedList<SubscriberDelivery> _deliveries = new();

    public void Add(SubscriberDelivery delivery)
    {
        lock (_lock)
        {
            _deliveries.AddFirst(delivery);
            if (_deliveries.Count > Capacity)
            {
                _deliveries.RemoveLast();
            }
        }
    }

    public IReadOnlyList<SubscriberDelivery> Latest()
    {
        lock (_lock)
        {
            return [.. _deliveries];
        }
    }
}

public static class Subscriber
{
    private const int MaxBodyBytes = 64 * 1024;

    // "v1=" and the hex of a 32 byte HMAC-SHA256.
    private const int SignatureLength = 3 + 64;
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    public static IServiceCollection AddSubscriber(this IServiceCollection services)
    {
        services.AddOptions<SubscriberOptions>()
            .BindConfiguration(SubscriberOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<SubscriberInbox>();
        return services;
    }

    public static void MapSubscriber(this WebApplication app)
    {
        app.MapGet("/subscriber", (SubscriberInbox inbox) => inbox.Latest());

        app.MapPost("/subscriber", async (
            HttpRequest request,
            SubscriberInbox inbox,
            IOptionsMonitor<SubscriberOptions> options,
            TimeProvider timeProvider,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            var body = await ReadBodyAsync(request, cancellationToken);
            var settings = options.CurrentValue;
            var now = timeProvider.GetUtcNow();

            var valid = settings.Secret is { } secret
                && IsSignatureValid(secret, Header(request, "Webhook-Timestamp"), Header(request, "Webhook-Signature"), body, now);
            var statusCode = !valid
                ? StatusCodes.Status401Unauthorized
                : Random.Shared.NextDouble() < settings.FailureRate ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status200OK;

            var delivery = new SubscriberDelivery(
                Header(request, "Webhook-Id"), valid ? ReadType(body) : null, Header(request, "Webhook-Attempt"), valid, statusCode, now);
            inbox.Add(delivery);
            loggers.CreateLogger(typeof(Subscriber)).LogInformation(
                "Subscriber received {Type} {EventId} attempt {Attempt}: signature valid {SignatureValid}, answered {StatusCode}",
                delivery.Type,
                delivery.EventId,
                delivery.Attempt,
                delivery.SignatureValid,
                statusCode);

            return Results.StatusCode(statusCode);
        });
    }

    // HMAC-SHA256 over "{timestamp}.{raw body}", sent as "v1=<hex>", with a 5 minute timestamp window.
    private static bool IsSignatureValid(string secret, string? timestamp, string? signature, byte[] body, DateTimeOffset now)
    {
        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            || (now - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() > Tolerance
            || signature is not { Length: SignatureLength } || !signature.StartsWith("v1=", StringComparison.Ordinal))
        {
            return false;
        }

        byte[] provided;
        try
        {
            provided = Convert.FromHexString(signature.AsSpan(3));
        }
        catch (FormatException)
        {
            return false;
        }

        byte[] signed = [.. Encoding.UTF8.GetBytes($"{timestamp}."), .. body];
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed);
        return CryptographicOperations.FixedTimeEquals(provided, expected);
    }

    private static string? ReadType(byte[] body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.TryGetProperty("type", out var type) ? type.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<byte[]> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                break;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static string? Header(HttpRequest request, string name) =>
        request.Headers.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;
}
using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace PayLedger.Infrastructure.Webhooks;

public enum WebhookVerification
{
    Valid,
    MissingHeaders,
    TimestampOutsideTolerance,
    BadSignature,
}

// HMAC-SHA256 over "{timestamp}.{raw body}", sent as "Webhook-Signature: v1=<hex>". The key is the UTF-8 bytes of the
// shared secret. Signing the timestamp means a captured request can only be replayed within the tolerance window,
// and the processed event ids cover that window.
public static class WebhookSignature
{
    public const string TimestampHeader = "Webhook-Timestamp";
    public const string SignatureHeader = "Webhook-Signature";

    private const string Version = "v1=";
    private const int SignatureHexLength = HMACSHA256.HashSizeInBytes * 2;

    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdefABCDEF");

    public static string Compute(string secret, string timestamp, ReadOnlySpan<byte> body) =>
        Version + Convert.ToHexStringLower(Hash(secret, timestamp, body));

    public static WebhookVerification Verify(
        string secret, string? timestamp, string? signature, ReadOnlySpan<byte> body, DateTimeOffset now, TimeSpan tolerance)
    {
        ArgumentException.ThrowIfNullOrEmpty(secret);

        if (string.IsNullOrEmpty(timestamp) || string.IsNullOrEmpty(signature))
        {
            return WebhookVerification.MissingHeaders;
        }

        if (!TryParseTimestamp(timestamp, out var sentAt) || (now - sentAt).Duration() > tolerance)
        {
            return WebhookVerification.TimestampOutsideTolerance;
        }

        if (!signature.StartsWith(Version, StringComparison.Ordinal)
            || signature.Length != Version.Length + SignatureHexLength
            || signature.AsSpan(Version.Length).ContainsAnyExcept(HexDigits))
        {
            return WebhookVerification.BadSignature;
        }

        var provided = Convert.FromHexString(signature.AsSpan(Version.Length));
        return CryptographicOperations.FixedTimeEquals(provided, Hash(secret, timestamp, body))
            ? WebhookVerification.Valid
            : WebhookVerification.BadSignature;
    }

    private static byte[] Hash(string secret, string timestamp, ReadOnlySpan<byte> body)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret));
        hmac.AppendData(Encoding.UTF8.GetBytes($"{timestamp}."));
        hmac.AppendData(body);
        return hmac.GetHashAndReset();
    }

    private static bool TryParseTimestamp(string value, out DateTimeOffset sentAt)
    {
        sentAt = default;
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            return false;
        }

        sentAt = DateTimeOffset.FromUnixTimeSeconds(seconds);
        return true;
    }
}
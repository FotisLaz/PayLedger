using System.Security.Cryptography;
using System.Text;

using PayLedger.Infrastructure.Provider;

namespace PayLedger.UnitTests.Provider;

public class WebhookSignatureTests
{
    private const string Secret = "a-shared-secret-of-at-least-32-characters";

    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("""{"id":"evt_1","type":"charge.succeeded"}""");

    [Fact]
    public void Signature_is_hmac_sha256_of_the_timestamp_a_dot_and_the_body_keyed_by_the_utf8_secret()
    {
        var timestamp = Timestamp(Now);
        byte[] signed = [.. Encoding.UTF8.GetBytes($"{timestamp}."), .. Body];
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), signed);

        var signature = WebhookSignature.Compute(Secret, timestamp, Body);

        Assert.Equal($"v1={Convert.ToHexStringLower(expected)}", signature);
    }

    [Fact]
    public void Valid_signature_within_the_tolerance_verifies()
    {
        var timestamp = Timestamp(Now);

        var result = Verify(timestamp, WebhookSignature.Compute(Secret, timestamp, Body), Body);

        Assert.Equal(WebhookVerification.Valid, result);
    }

    [Fact]
    public void Uppercase_hex_signature_verifies()
    {
        var timestamp = Timestamp(Now);
        var signature = WebhookSignature.Compute(Secret, timestamp, Body);

        var result = Verify(timestamp, $"v1={signature[3..].ToUpperInvariant()}", Body);

        Assert.Equal(WebhookVerification.Valid, result);
    }

    [Fact]
    public void Tampered_body_fails()
    {
        var timestamp = Timestamp(Now);
        var signature = WebhookSignature.Compute(Secret, timestamp, Body);

        var result = Verify(timestamp, signature, Encoding.UTF8.GetBytes("""{"id":"evt_1","type":"charge.failed"}"""));

        Assert.Equal(WebhookVerification.BadSignature, result);
    }

    [Fact]
    public void Signature_from_another_secret_fails()
    {
        var timestamp = Timestamp(Now);

        var result = Verify(timestamp, WebhookSignature.Compute("another-secret-that-is-also-32-characters", timestamp, Body), Body);

        Assert.Equal(WebhookVerification.BadSignature, result);
    }

    [Fact]
    public void Signature_for_another_timestamp_fails()
    {
        var signature = WebhookSignature.Compute(Secret, Timestamp(Now), Body);

        var result = Verify(Timestamp(Now.AddSeconds(1)), signature, Body);

        Assert.Equal(WebhookVerification.BadSignature, result);
    }

    [Theory]
    [InlineData(-300, WebhookVerification.Valid)]
    [InlineData(300, WebhookVerification.Valid)]
    [InlineData(-301, WebhookVerification.TimestampOutsideTolerance)]
    [InlineData(301, WebhookVerification.TimestampOutsideTolerance)]
    public void Timestamp_must_be_within_the_tolerance_either_way(int secondsFromNow, WebhookVerification expected)
    {
        var timestamp = Timestamp(Now.AddSeconds(secondsFromNow));

        var result = Verify(timestamp, WebhookSignature.Compute(Secret, timestamp, Body), Body);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("not-a-number")]
    [InlineData("-5")]
    [InlineData(" 1796385600")]
    [InlineData("99999999999999999999")]
    public void Unparseable_timestamp_fails(string timestamp)
    {
        var result = Verify(timestamp, WebhookSignature.Compute(Secret, timestamp, Body), Body);

        Assert.Equal(WebhookVerification.TimestampOutsideTolerance, result);
    }

    [Theory]
    [InlineData(null, "v1=00")]
    [InlineData("1796385600", null)]
    [InlineData("", "v1=00")]
    [InlineData("1796385600", "")]
    public void Missing_headers_fail(string? timestamp, string? signature)
    {
        Assert.Equal(WebhookVerification.MissingHeaders, Verify(timestamp, signature, Body));
    }

    [Fact]
    public void Malformed_signature_fails()
    {
        var timestamp = Timestamp(Now);
        var hex = WebhookSignature.Compute(Secret, timestamp, Body)[3..];

        Assert.Equal(WebhookVerification.BadSignature, Verify(timestamp, $"v2={hex}", Body));
        Assert.Equal(WebhookVerification.BadSignature, Verify(timestamp, hex, Body));
        Assert.Equal(WebhookVerification.BadSignature, Verify(timestamp, $"v1={hex[..^2]}", Body));
        Assert.Equal(WebhookVerification.BadSignature, Verify(timestamp, $"v1={new string('z', hex.Length)}", Body));
    }

    private static WebhookVerification Verify(string? timestamp, string? signature, byte[] body) =>
        WebhookSignature.Verify(Secret, timestamp, signature, body, Now, Tolerance);

    private static string Timestamp(DateTimeOffset at) => at.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
}
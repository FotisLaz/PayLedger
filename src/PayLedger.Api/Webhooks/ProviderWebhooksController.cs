using System.Text.Json;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

using PayLedger.Api.Deposits;
using PayLedger.Core.Deposits;
using PayLedger.Infrastructure.Provider;
using PayLedger.Infrastructure.Webhooks;

namespace PayLedger.Api.Webhooks;

// Called by the card provider, not by users, so it is authenticated by its HMAC signature instead of a JWT.
// Anything the provider shouldn't send again gets a 200, including replays and events that are ignored.
[ApiController]
[Route(Route)]
[AllowAnonymous]
public sealed class ProviderWebhooksController(
    DepositWebhookProcessor processor,
    IOptions<ProviderOptions> options,
    TimeProvider timeProvider,
    ILogger<ProviderWebhooksController> logger) : ControllerBase
{
    public const string Route = "api/v1/webhooks/provider";
    public const int MaxBodyBytes = 64 * 1024;

    [HttpPost]
    [RequestSizeLimit(MaxBodyBytes)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Receive(CancellationToken cancellationToken)
    {
        // The signature covers the raw bytes, so they are verified before anything parses them.
        var body = await ReadBodyAsync(cancellationToken);
        var settings = options.Value;
        var verification = WebhookSignature.Verify(
            settings.WebhookSecret,
            SingleHeader(WebhookSignature.TimestampHeader),
            SingleHeader(WebhookSignature.SignatureHeader),
            body,
            timeProvider.GetUtcNow(),
            settings.WebhookTolerance);

        if (verification != WebhookVerification.Valid)
        {
            logger.LogWarning("Rejected a provider webhook: {Verification}", verification);
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "The webhook signature is not valid.");
        }

        var webhookEvent = TryParse(body);
        if (webhookEvent is null)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The webhook payload is not valid.");
        }

        var result = await processor.ProcessAsync(webhookEvent, cancellationToken);
        if (result == WebhookResult.Busy)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The deposit is busy. Deliver the event again.");
        }

        return Ok();
    }

    private static ProviderWebhookEvent? TryParse(byte[] body)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<ProviderWebhookEvent>(body, JsonSerializerOptions.Web);
            return parsed is
            {
                Type.Length: > 0,
                ChargeId.Length: > 0 and <= Deposit.MaxChargeIdLength,
                Reference: not null,
                Amount: > 0,
                Currency: not null,
            } && ProcessedWebhookEvent.IsValidEventId(parsed.Id)
                ? parsed
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<byte[]> ReadBodyAsync(CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    private string? SingleHeader(string name) =>
        Request.Headers.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;
}
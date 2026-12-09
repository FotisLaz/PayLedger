using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

using Microsoft.Extensions.Options;

namespace FakeProvider;

public sealed record WebhookEvent(
    string Id,
    string Type,
    string ChargeId,
    string Reference,
    long Amount,
    string Currency,
    string? FailureReason,
    DateTimeOffset CreatedAt);

public sealed class WebhookQueue
{
    private readonly Channel<Charge> _channel = Channel.CreateUnbounded<Charge>();

    public ChannelReader<Charge> Reader => _channel.Reader;

    public void Enqueue(Charge charge) => _channel.Writer.TryWrite(charge);
}

// Sends one signed event per charge when it settles, unless WebhookDropRate drops it. The standard resilience
// handler on the client retries failed deliveries, so the receiver can get the same event more than once.
public sealed class WebhookSender(
    WebhookQueue queue,
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<FakeProviderOptions> providerOptions,
    IOptions<WebhookOptions> webhookOptions,
    TimeProvider timeProvider,
    ILogger<WebhookSender> logger) : BackgroundService
{
    public const string ClientName = "webhooks";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var charge in queue.Reader.ReadAllAsync(stoppingToken))
        {
            // Not awaited, so one slow delivery doesn't hold up the others.
            _ = DeliverAsync(charge, stoppingToken);
        }
    }

    private async Task DeliverAsync(Charge charge, CancellationToken cancellationToken)
    {
        try
        {
            var wait = charge.SettlesAt - timeProvider.GetUtcNow();
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, timeProvider, cancellationToken);
            }

            if (Random.Shared.NextDouble() < providerOptions.CurrentValue.WebhookDropRate)
            {
                logger.LogWarning("Dropped the webhook for charge {ChargeId} (simulated)", charge.Id);
                return;
            }

            var declined = charge.DeclineReason is not null;
            var webhookEvent = new WebhookEvent(
                $"evt_{Guid.NewGuid():N}",
                declined ? "charge.failed" : "charge.succeeded",
                charge.Id,
                charge.Request.Reference,
                charge.Request.Amount,
                charge.Request.Currency,
                charge.DeclineReason,
                timeProvider.GetUtcNow());

            await SendAsync(webhookEvent, cancellationToken);
            logger.LogInformation("Delivered {Type} {EventId} for charge {ChargeId}", webhookEvent.Type, webhookEvent.Id, charge.Id);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Gave up delivering the webhook for charge {ChargeId}", charge.Id);
        }
    }

    private async Task SendAsync(WebhookEvent webhookEvent, CancellationToken cancellationToken)
    {
        // Serialized once: the signature covers exactly the bytes that are sent.
        var body = JsonSerializer.SerializeToUtf8Bytes(webhookEvent, JsonSerializerOptions.Web);
        var timestamp = timeProvider.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        using var request = new HttpRequestMessage(HttpMethod.Post, webhookOptions.Value.Url)
        {
            Content = new ByteArrayContent(body),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("Webhook-Timestamp", timestamp);
        request.Headers.Add("Webhook-Signature", $"v1={Sign(timestamp, body)}");

        using var response = await httpClientFactory.CreateClient(ClientName).SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private string Sign(string timestamp, byte[] body)
    {
        var key = Encoding.UTF8.GetBytes(webhookOptions.Value.Secret);
        byte[] signed = [.. Encoding.UTF8.GetBytes($"{timestamp}."), .. body];
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, signed));
    }
}
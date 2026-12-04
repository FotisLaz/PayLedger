using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.Extensions.Logging;

using PayLedger.Core.Deposits;
using PayLedger.Core.Ledger;

using Polly.CircuitBreaker;
using Polly.Timeout;

namespace PayLedger.Infrastructure.Provider;

// The standard resilience handler retries this POST. That is safe because every attempt, and every later retry of
// the same deposit, sends the deposit id as the provider's Idempotency-Key, and the provider returns the existing
// charge for a key it has seen instead of creating a second one.
public sealed class ProviderClient(HttpClient http, ILogger<ProviderClient> logger)
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    public async Task<ChargeOutcome> CreateChargeAsync(Guid depositId, Money amount, CancellationToken cancellationToken)
    {
        var reference = depositId.ToString();
        using var request = new HttpRequestMessage(HttpMethod.Post, "charges")
        {
            Content = JsonContent.Create(new ChargeRequest(amount.MinorUnits, amount.Currency.Code, reference), options: JsonSerializerOptions.Web),
        };
        request.Headers.Add(IdempotencyKeyHeader, reference);

        try
        {
            using var response = await http.SendAsync(request, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                var charge = await response.Content.ReadFromJsonAsync<ChargeResponse>(JsonSerializerOptions.Web, cancellationToken);
                if (charge?.Id is { Length: > 0 and <= Deposit.MaxChargeIdLength } chargeId)
                {
                    return new ChargeOutcome.Accepted(chargeId);
                }

                logger.LogError("Provider accepted deposit {DepositId} without a usable charge id", depositId);
                return new ChargeOutcome.Unavailable();
            }

            if (IsTransient(response.StatusCode))
            {
                logger.LogWarning("Provider still answered {StatusCode} for deposit {DepositId} after retries", (int)response.StatusCode, depositId);
                return new ChargeOutcome.Unavailable();
            }

            logger.LogWarning("Provider rejected deposit {DepositId} with {StatusCode}", depositId, (int)response.StatusCode);
            return new ChargeOutcome.Rejected($"The provider rejected the charge with status {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (IsUnknownOutcome(ex, cancellationToken))
        {
            logger.LogWarning(ex, "Provider call for deposit {DepositId} failed with an unknown outcome", depositId);
            return new ChargeOutcome.Unavailable();
        }
    }

    // 408 and 429 are "try again later", not "no", so they count as an outage like a 5xx.
    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500;

    // The caller giving up is not an outage: that cancellation propagates.
    private static bool IsUnknownOutcome(Exception ex, CancellationToken cancellationToken) => ex switch
    {
        HttpRequestException or TimeoutRejectedException or BrokenCircuitException or JsonException => true,
        OperationCanceledException => !cancellationToken.IsCancellationRequested,
        _ => false,
    };

    private sealed record ChargeRequest(long Amount, string Currency, string Reference);

    private sealed record ChargeResponse(string? Id, string? Status);
}
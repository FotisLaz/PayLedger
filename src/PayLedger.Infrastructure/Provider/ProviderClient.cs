using System.Globalization;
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

            if (IsDecline(response.StatusCode))
            {
                logger.LogWarning("Provider rejected deposit {DepositId} with {StatusCode}", depositId, (int)response.StatusCode);
                return new ChargeOutcome.Rejected($"The provider rejected the charge with status {(int)response.StatusCode}.");
            }

            if (IsTransient(response.StatusCode))
            {
                logger.LogWarning("Provider still answered {StatusCode} for deposit {DepositId} after retries", (int)response.StatusCode, depositId);
                return new ChargeOutcome.Unavailable();
            }

            logger.LogError(
                "Provider answered {StatusCode} for deposit {DepositId}, which is not a decline, so it stays Pending for the recovery worker. "
                    + "The cause may be a wrong Provider:BaseUrl or key, or a charge that already exists for this deposit",
                (int)response.StatusCode,
                depositId);
            return new ChargeOutcome.Unavailable();
        }
        catch (Exception ex) when (IsUnknownOutcome(ex, cancellationToken))
        {
            logger.LogWarning(ex, "Provider call for deposit {DepositId} failed with an unknown outcome", depositId);
            return new ChargeOutcome.Unavailable();
        }
    }

    // The reference goes in the query string, whose values the HTTP client telemetry redacts, and "not found" is an
    // empty list. A 404 means the URL is wrong, not that the charge is missing, so it counts as unavailable, as it
    // does for the POST.
    public async Task<ChargeLookup> FindChargeAsync(Guid depositId, CancellationToken cancellationToken)
    {
        var reference = depositId.ToString();
        var page = await GetPageAsync($"charges?reference={Uri.EscapeDataString(reference)}", cancellationToken);
        switch (page)
        {
            case null:
                return new ChargeLookup.Unavailable();
            case { Charges.Count: 0 }:
                return new ChargeLookup.NotFound();
            case { Charges: [var charge] } when charge.Reference == reference:
                return new ChargeLookup.Found(charge);
            default:
                logger.LogError("Provider answered the lookup for deposit {DepositId} with charges for another reference", depositId);
                return new ChargeLookup.Unavailable();
        }
    }

    // Charges created in [from, to), oldest first, after the given charge id. Null when the provider is unavailable.
    public Task<ChargePage?> ListChargesAsync(
        DateTimeOffset from, DateTimeOffset to, string? startingAfter, int limit, CancellationToken cancellationToken)
    {
        var query = $"charges?createdFrom={Uri.EscapeDataString(from.ToString("O", CultureInfo.InvariantCulture))}"
            + $"&createdTo={Uri.EscapeDataString(to.ToString("O", CultureInfo.InvariantCulture))}"
            + $"&limit={limit.ToString(CultureInfo.InvariantCulture)}"
            + (startingAfter is null ? string.Empty : $"&startingAfter={Uri.EscapeDataString(startingAfter)}");
        return GetPageAsync(query, cancellationToken);
    }

    private async Task<ChargePage?> GetPageAsync(string uri, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(uri, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Provider answered a charge lookup with {StatusCode}", (int)response.StatusCode);
                return null;
            }

            var list = await response.Content.ReadFromJsonAsync<ChargeListResponse>(JsonSerializerOptions.Web, cancellationToken);
            var charges = list?.Data?.Select(ToCharge).ToList();
            if (charges is null || charges.Contains(null))
            {
                logger.LogError("Provider answered a charge lookup with a list we can't read");
                return null;
            }

            return new ChargePage([.. charges.Select(c => c!)], list!.HasMore);
        }
        catch (Exception ex) when (IsUnknownOutcome(ex, cancellationToken))
        {
            logger.LogWarning(ex, "Provider charge lookup failed with an unknown outcome");
            return null;
        }
    }

    private static ProviderCharge? ToCharge(ChargeItem? item)
    {
        ProviderChargeStatus? status = item?.Status switch
        {
            "pending" => ProviderChargeStatus.Pending,
            "succeeded" => ProviderChargeStatus.Succeeded,
            "failed" => ProviderChargeStatus.Failed,
            _ => null,
        };

        return item is { Id.Length: > 0 and <= Deposit.MaxChargeIdLength, Reference.Length: > 0, Amount: > 0, Currency.Length: 3 }
            && status is { } s
            ? new ProviderCharge(item.Id, item.Reference, item.Amount, item.Currency, s, item.FailureReason)
            : null;
    }

    // Only a 400 is a final "no": the provider checks the request before it makes a charge. Any other answer may come
    // from a wrong URL or key, or, for a 409 or 422, from a charge that already exists for this reference, so money may
    // move. Those stay Pending for the recovery worker to settle.
    private static bool IsDecline(HttpStatusCode status) => status == HttpStatusCode.BadRequest;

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

    private sealed record ChargeListResponse(IReadOnlyList<ChargeItem?>? Data, bool HasMore);

    private sealed record ChargeItem(string? Id, string? Reference, long Amount, string? Currency, string? Status, string? FailureReason);
}
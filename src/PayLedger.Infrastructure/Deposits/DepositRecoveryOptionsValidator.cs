using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

using PayLedger.Core.Idempotency;

namespace PayLedger.Infrastructure.Deposits;

// The rules that tie recovery to the provider client's timeouts and the idempotency lease.
internal sealed class DepositRecoveryOptionsValidator(IOptionsMonitor<HttpStandardResilienceOptions> resilience, string providerPipeline)
    : IValidateOptions<DepositRecoveryOptions>
{
    public ValidateOptionsResult Validate(string? name, DepositRecoveryOptions options)
    {
        var providerTimeout = resilience.Get(providerPipeline).TotalRequestTimeout.Timeout;
        var key = DepositRecoveryOptions.SectionName;
        var failures = new List<string>();

        // The request that created the deposit can hold it for the whole lease, so the worker waits longer.
        if (options.MinAge <= IdempotencyRecord.Lease)
        {
            failures.Add($"{key}:{nameof(options.MinAge)} must be longer than the {IdempotencyRecord.Lease.TotalSeconds:0} second idempotency lease.");
        }

        // A request may start one last provider call just before MinAge. It must be over before "not found" can fail
        // the deposit, or the charge it creates would arrive after the deposit failed.
        if (options.NotFoundGrace < options.MinAge + providerTimeout)
        {
            failures.Add($"{key}:{nameof(options.NotFoundGrace)} must be at least {nameof(options.MinAge)} plus the provider's total request timeout.");
        }

        // An out-of-range concurrency is already reported by its Range attribute; this rule would divide by it.
        if (options.LookupConcurrency >= 1 && options.ClaimLease < 2 * options.LookupWaves() * providerTimeout)
        {
            failures.Add(
                $"{key}:{nameof(options.ClaimLease)} must be at least twice ceil({nameof(options.BatchSize)} / {nameof(options.LookupConcurrency)}) "
                    + "times the provider's total request timeout.");
        }

        if (options.RecheckMaxDelay < options.RecheckBaseDelay)
        {
            failures.Add($"{key}:{nameof(options.RecheckMaxDelay)} must be at least {nameof(options.RecheckBaseDelay)}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
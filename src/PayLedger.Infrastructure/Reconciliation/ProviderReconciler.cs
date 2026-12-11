using System.Collections.Concurrent;
using System.Linq.Expressions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using PayLedger.Core.Deposits;
using PayLedger.Infrastructure.Deposits;
using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Provider;

namespace PayLedger.Infrastructure.Reconciliation;

// Compares our deposits with the provider's charges for a time window and only reports. Both sides are matched by
// reference, our deposit id. Something unmatched near the window's edge may sit just across it on the other side,
// so it is looked up there directly before it counts as missing.
public sealed class ProviderReconciler(
    PayLedgerDbContext db, ProviderClient provider, IOptions<DepositRecoveryOptions> recovery, TimeProvider timeProvider)
{
    public const int MaxDeposits = 10_000;
    public const int MaxCharges = 10_000;
    public const int MaxProviderLookups = 200;

    private const int PageSize = 100;
    private const int LookupConcurrency = 4;
    private const int IdsPerQuery = 1_000;

    public async Task<ProviderReconciliationResult> RunAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        // One more than the cap is read, to know the window holds too many without loading all of them.
        var deposits = await DepositsAsync(d => d.CreatedAt >= from && d.CreatedAt < to, MaxDeposits + 1, cancellationToken);
        if (deposits.Count > MaxDeposits)
        {
            return new ProviderReconciliationResult.TooLarge($"There are more than {MaxDeposits} deposits in this window. Narrow the window.");
        }

        var charges = new List<ProviderCharge>();
        string? after = null;
        do
        {
            var page = await provider.ListChargesAsync(from, to, after, PageSize, cancellationToken);
            if (page is null)
            {
                return new ProviderReconciliationResult.ProviderUnavailable();
            }

            charges.AddRange(page.Charges);
            if (charges.Count > MaxCharges)
            {
                return new ProviderReconciliationResult.TooLarge($"The provider has more than {MaxCharges} charges in this window. Narrow the window.");
            }

            // A page that promises more but holds nothing gives no charge id to continue after. The rest of the
            // window can't be read, so nothing can be called missing.
            if (page.HasMore && page.Charges.Count == 0)
            {
                return new ProviderReconciliationResult.ProviderUnavailable();
            }

            after = page.HasMore ? page.Charges[^1].ChargeId : null;
        }
        while (after is not null);

        var youngSince = timeProvider.GetUtcNow() - recovery.Value.MinAge;
        var report = new Builder();

        // A second charge for the same reference is money with no deposit behind it.
        var chargesByReference = new Dictionary<string, ProviderCharge>(StringComparer.Ordinal);
        foreach (var charge in charges.Where(c => !chargesByReference.TryAdd(c.Reference, c)))
        {
            report.MissingOnOurSide.Add(Missing(charge));
        }

        var unmatchedCharges = chargesByReference.Values.Where(c => !deposits.ContainsKey(c.Reference)).ToList();
        foreach (var (reference, deposit) in deposits)
        {
            if (chargesByReference.TryGetValue(reference, out var charge))
            {
                report.Compare(deposit, charge, youngSince);
            }
        }

        // Charges with no deposit in the window: the deposit may have been made just before it.
        var outside = await DepositsByIdAsync(unmatchedCharges.Select(c => c.Reference), cancellationToken);
        foreach (var charge in unmatchedCharges)
        {
            if (outside.TryGetValue(charge.Reference, out var deposit))
            {
                report.Compare(deposit, charge, youngSince);
            }
            else
            {
                report.MissingOnOurSide.Add(Missing(charge));
            }
        }

        // Deposits with no charge in the window: the charge may have been made just after it. A deposit that is still
        // young or that failed without ever getting a charge id is expected to have none.
        var unmatchedDeposits = deposits.Values
            .Where(d => !chargesByReference.ContainsKey(d.Reference) && !ExpectsNoCharge(d, youngSince))
            .ToList();
        if (unmatchedDeposits.Count > MaxProviderLookups)
        {
            return new ProviderReconciliationResult.TooLarge(
                $"{unmatchedDeposits.Count} deposits have no charge in this window, more than the {MaxProviderLookups} the report looks up. Narrow the window.");
        }

        var lookups = new ConcurrentDictionary<Guid, ChargeLookup>();
        await Parallel.ForEachAsync(
            unmatchedDeposits,
            new ParallelOptions { MaxDegreeOfParallelism = LookupConcurrency, CancellationToken = cancellationToken },
            async (d, ct) => lookups[d.Id] = await provider.FindChargeAsync(d.Id, ct));

        foreach (var deposit in unmatchedDeposits)
        {
            switch (lookups[deposit.Id])
            {
                case ChargeLookup.Found found:
                    report.Compare(deposit, found.Charge, youngSince);
                    break;
                case ChargeLookup.NotFound:
                    report.MissingAtProvider.Add(new ProviderReconciliationItem(
                        Reference: deposit.Reference,
                        DepositId: deposit.Id,
                        OurChargeId: deposit.ChargeId,
                        ProviderChargeId: null,
                        OurStatus: deposit.Status.ToString(),
                        ProviderStatus: null,
                        OurAmount: deposit.Amount,
                        ProviderAmount: null,
                        OurCurrency: deposit.Currency,
                        ProviderCurrency: null));
                    break;
                default:
                    return new ProviderReconciliationResult.ProviderUnavailable();
            }
        }

        return new ProviderReconciliationResult.Completed(
            report.Build(from, to, deposits.Count, charges.Count, unmatchedDeposits.Count));
    }

    private static bool ExpectsNoCharge(OurDeposit deposit, DateTimeOffset youngSince) =>
        IsInFlight(deposit, youngSince) || (deposit.Status == DepositStatus.Failed && deposit.ChargeId is null);

    // A Pending deposit younger than the recovery worker's MinAge is still in the hands of its request and webhook.
    private static bool IsInFlight(OurDeposit deposit, DateTimeOffset youngSince) =>
        deposit.Status == DepositStatus.Pending && deposit.CreatedAt > youngSince;

    private static ProviderReconciliationItem Missing(ProviderCharge charge) =>
        new(
            Reference: charge.Reference,
            DepositId: null,
            OurChargeId: null,
            ProviderChargeId: charge.ChargeId,
            OurStatus: null,
            ProviderStatus: Status(charge),
            OurAmount: null,
            ProviderAmount: charge.Amount,
            OurCurrency: null,
            ProviderCurrency: charge.Currency);

    private static string Status(ProviderCharge charge) => charge.Status switch
    {
        ProviderChargeStatus.Pending => nameof(DepositStatus.Pending),
        ProviderChargeStatus.Succeeded => nameof(DepositStatus.Succeeded),
        _ => nameof(DepositStatus.Failed),
    };

    private async Task<Dictionary<string, OurDeposit>> DepositsByIdAsync(IEnumerable<string> references, CancellationToken cancellationToken)
    {
        var ids = references.Select(r => Guid.TryParse(r, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToList();
        var found = new Dictionary<string, OurDeposit>(StringComparer.Ordinal);
        foreach (var chunk in ids.Chunk(IdsPerQuery))
        {
            foreach (var (reference, deposit) in await DepositsAsync(d => chunk.Contains(d.Id), chunk.Length, cancellationToken))
            {
                found[reference] = deposit;
            }
        }

        return found;
    }

    private async Task<Dictionary<string, OurDeposit>> DepositsAsync(
        Expression<Func<Deposit, bool>> filter, int limit, CancellationToken cancellationToken)
    {
        var rows = await db.Deposits.AsNoTracking()
            .Where(filter)
            .OrderBy(d => d.CreatedAt)
            .Take(limit)
            .Select(d => new { d.Id, d.Amount, d.Currency, d.Status, d.ProviderChargeId, d.CreatedAt })
            .ToListAsync(cancellationToken);
        return rows
            .Select(d => new OurDeposit(d.Id, d.Amount, d.Currency.Code, d.Status, d.ProviderChargeId, d.CreatedAt))
            .ToDictionary(d => d.Reference, StringComparer.Ordinal);
    }

    private sealed record OurDeposit(Guid Id, long Amount, string Currency, DepositStatus Status, string? ChargeId, DateTimeOffset CreatedAt)
    {
        public string Reference => Id.ToString();
    }

    private sealed class Builder
    {
        public List<ProviderReconciliationItem> MissingOnOurSide { get; } = [];

        public List<ProviderReconciliationItem> MissingAtProvider { get; } = [];

        public List<ProviderReconciliationItem> StatusMismatches { get; } = [];

        public List<ProviderReconciliationItem> AmountOrCurrencyMismatches { get; } = [];

        public List<ProviderReconciliationItem> ChargeIdMismatches { get; } = [];

        public void Compare(OurDeposit deposit, ProviderCharge charge, DateTimeOffset youngSince)
        {
            var item = new ProviderReconciliationItem(
                Reference: deposit.Reference,
                DepositId: deposit.Id,
                OurChargeId: deposit.ChargeId,
                ProviderChargeId: charge.ChargeId,
                OurStatus: deposit.Status.ToString(),
                ProviderStatus: Status(charge),
                OurAmount: deposit.Amount,
                ProviderAmount: charge.Amount,
                OurCurrency: deposit.Currency,
                ProviderCurrency: charge.Currency);

            if (deposit.Amount != charge.Amount || deposit.Currency != charge.Currency)
            {
                AmountOrCurrencyMismatches.Add(item);
            }

            if (item.OurStatus != item.ProviderStatus && !IsInFlight(deposit, youngSince))
            {
                StatusMismatches.Add(item);
            }

            // At any age: our charge id only ever comes from the provider's answer for this reference, so another id
            // is never a request still in flight. A deposit without one takes the provider's when it resolves.
            if (deposit.ChargeId is { } ours && ours != charge.ChargeId)
            {
                ChargeIdMismatches.Add(item);
            }
        }

        public ProviderReconciliationReport Build(DateTimeOffset from, DateTimeOffset to, int deposits, int charges, int lookups) =>
            new(from, to, deposits, charges, lookups, MissingOnOurSide, MissingAtProvider, StatusMismatches, AmountOrCurrencyMismatches, ChargeIdMismatches);
    }
}
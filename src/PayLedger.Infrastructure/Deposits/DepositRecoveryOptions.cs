using System.ComponentModel.DataAnnotations;

using PayLedger.Core.Scheduling;

namespace PayLedger.Infrastructure.Deposits;

public sealed class DepositRecoveryOptions
{
    public const string SectionName = "DepositRecovery";

    public bool Enabled { get; init; } = true;

    // Each poll is a database query, so in Azure it keeps a serverless database awake.
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMinutes(1);

    // A Pending deposit younger than this is left to its request and its webhook. From this age on, the worker owns it
    // and a retry of the request no longer calls the provider.
    [Range(typeof(TimeSpan), "00:00:31", "1.00:00:00")]
    public TimeSpan MinAge { get; init; } = TimeSpan.FromMinutes(5);

    // How old a deposit without a charge id must be before "the provider has no charge" fails it.
    [Range(typeof(TimeSpan), "00:01:00", "7.00:00:00")]
    public TimeSpan NotFoundGrace { get; init; } = TimeSpan.FromMinutes(15);

    [Range(1, 500)]
    public int BatchSize { get; init; } = 20;

    // How many provider lookups one batch runs at a time.
    [Range(1, 20)]
    public int LookupConcurrency { get; init; } = 4;

    // How long a claimed deposit belongs to one worker. Startup checks it covers a batch's lookups.
    [Range(typeof(TimeSpan), "00:00:10", "01:00:00")]
    public TimeSpan ClaimLease { get; init; } = TimeSpan.FromMinutes(3);

    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan RecheckBaseDelay { get; init; } = TimeSpan.FromMinutes(1);

    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan RecheckMaxDelay { get; init; } = TimeSpan.FromHours(1);

    // Methods, not properties: DataAnnotations validation reads every property, and these throw on invalid values
    // before the validator can report them.
    public ExponentialBackoff RecheckBackoff() => new(RecheckBaseDelay, RecheckMaxDelay);

    // Lookups run in waves of LookupConcurrency, and each can take the provider's whole total timeout.
    public int LookupWaves() => (BatchSize + LookupConcurrency - 1) / LookupConcurrency;
}
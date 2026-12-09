namespace PayLedger.Api.Deposits;

public enum RecoveryOutcome
{
    Succeeded,
    Failed,
    Pending,
    Unavailable,
    AlreadyFinal,
    Errored,
}
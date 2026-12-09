namespace PayLedger.Api.Deposits;

public enum DepositResolution
{
    Applied,

    // The deposit was already Succeeded or Failed.
    AlreadyFinal,

    // The charge's amount, currency or charge id doesn't match the deposit.
    Mismatch,

    // The provider hasn't decided the charge yet.
    StillPending,
}
namespace PayLedger.Infrastructure.Provider;

public abstract record ChargeOutcome
{
    private ChargeOutcome()
    {
    }

    public sealed record Accepted(string ChargeId) : ChargeOutcome;

    // The provider gave a final no. Retrying the same request won't change it.
    public sealed record Rejected(string Reason) : ChargeOutcome;

    // We don't know whether the charge exists: the provider timed out, was down, kept failing or the circuit is open.
    public sealed record Unavailable : ChargeOutcome;
}
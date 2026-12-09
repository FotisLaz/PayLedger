namespace PayLedger.Infrastructure.Provider;

public abstract record ChargeLookup
{
    private ChargeLookup()
    {
    }

    public sealed record Found(ProviderCharge Charge) : ChargeLookup;

    // The provider answered and has no charge for the reference.
    public sealed record NotFound : ChargeLookup;

    // We don't know: the provider timed out, was down, answered anything but 2xx (404 included) or sent something
    // we can't read. Never a reason to fail a deposit.
    public sealed record Unavailable : ChargeLookup;
}
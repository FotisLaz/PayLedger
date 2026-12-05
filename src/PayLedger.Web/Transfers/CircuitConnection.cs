using Microsoft.AspNetCore.Components.Server.Circuits;

namespace PayLedger.Web.Transfers;

// Whether the browser is connected to this circuit right now. An answer rendered while it's down may never be seen.
public sealed class CircuitConnection : CircuitHandler
{
    public bool IsUp { get; private set; } = true;

    public override Task OnConnectionDownAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        IsUp = false;
        return Task.CompletedTask;
    }

    public override Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        IsUp = true;
        return Task.CompletedTask;
    }
}
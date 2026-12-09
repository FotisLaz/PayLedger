using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using PayLedger.Api.Errors;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Reconciliation;

namespace PayLedger.Api.Reconciliation;

[ApiController]
[Route("api/v1/reconciliation")]
[Authorize(Roles = nameof(UserRole.Admin))]
public sealed class ReconciliationController(LedgerReconciler reconciler, ProviderReconciler providerReconciler) : ControllerBase
{
    public static readonly TimeSpan MaxProviderWindow = TimeSpan.FromDays(31);

    // Runs the check on demand and returns the report. It only reads, so it never changes a balance.
    [HttpGet]
    [ProducesResponseType<ReconciliationReport>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public Task<ReconciliationReport> Get(CancellationToken cancellationToken) => reconciler.RunAsync(cancellationToken);

    // Compares our deposits with the provider's charges created in [from, to). It reports and never fixes anything.
    [HttpGet("provider")]
    [ProducesResponseType<ProviderReconciliationReport>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Provider(
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken cancellationToken)
    {
        if (from is null)
        {
            ModelState.AddModelError(nameof(from), "from is required.");
        }

        if (to is null)
        {
            ModelState.AddModelError(nameof(to), "to is required.");
        }

        if (from >= to)
        {
            ModelState.AddModelError(nameof(from), "from must be earlier than to.");
        }
        else if (to - from > MaxProviderWindow)
        {
            ModelState.AddModelError(nameof(to), $"The window can be at most {MaxProviderWindow.TotalDays:0} days.");
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        switch (await providerReconciler.RunAsync(from!.Value, to!.Value, cancellationToken))
        {
            case ProviderReconciliationResult.Completed completed:
                return Ok(completed.Report);

            case ProviderReconciliationResult.TooLarge tooLarge:
                ModelState.AddModelError(nameof(to), tooLarge.Reason);
                return ValidationProblem(ModelState);

            default:
                return Problem(
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    type: ProblemTypes.ProviderUnavailable,
                    title: "The card provider is not responding. Try the report again later.");
        }
    }
}
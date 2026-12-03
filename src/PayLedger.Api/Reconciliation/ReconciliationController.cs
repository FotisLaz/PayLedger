using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using PayLedger.Core.Users;
using PayLedger.Infrastructure.Reconciliation;

namespace PayLedger.Api.Reconciliation;

[ApiController]
[Route("api/v1/reconciliation")]
[Authorize(Roles = nameof(UserRole.Admin))]
public sealed class ReconciliationController(LedgerReconciler reconciler) : ControllerBase
{
    // Runs the check on demand and returns the report. It only reads, so it never changes a balance.
    [HttpGet]
    [ProducesResponseType<ReconciliationReport>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public Task<ReconciliationReport> Get(CancellationToken cancellationToken) => reconciler.RunAsync(cancellationToken);
}
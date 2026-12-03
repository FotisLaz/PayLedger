using System.ComponentModel.DataAnnotations;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using PayLedger.Api.Accounts;
using PayLedger.Api.Paging;
using PayLedger.Core.Ledger;
using PayLedger.Infrastructure.Accounts;
using PayLedger.Infrastructure.History;
using PayLedger.Infrastructure.Paging;

namespace PayLedger.Api.History;

[ApiController]
[Route("api/v1/accounts/{accountId:guid}/history")]
[Authorize]
public sealed class AccountHistoryController(
    AccountQueries accounts,
    HistoryQueries history,
    IAuthorizationService authorization) : ControllerBase
{
    public const int MaxPageSize = 100;

    // Same read rule as GET /accounts/{id}: the owner or an Admin. Anyone else gets a 404.
    [HttpGet]
    [ProducesResponseType<AccountHistoryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> List(
        Guid accountId,
        [FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null,
        [FromQuery] LedgerTransactionType? type = null,
        [FromQuery, Range(1, MaxPageSize)] int limit = 20,
        [FromQuery] string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        if (from >= to)
        {
            ModelState.AddModelError(nameof(from), "from must be earlier than to.");
        }

        KeysetCursor? after = null;
        if (cursor is not null && !CursorCodec.TryDecode(cursor, out after))
        {
            ModelState.AddModelError(nameof(cursor), "The cursor is not valid.");
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var account = await accounts.GetAsync(accountId, cancellationToken);
        if (account is null || !(await authorization.AuthorizeAsync(User, account, AccountOperations.Read)).Succeeded)
        {
            return NotFound();
        }

        var page = await history.ListAsync(accountId, new HistoryFilter(from, to, type), after, limit, cancellationToken);
        var nextCursor = page.Next is null ? null : CursorCodec.Encode(page.Next);
        return Ok(new AccountHistoryResponse(page.Items, nextCursor));
    }
}
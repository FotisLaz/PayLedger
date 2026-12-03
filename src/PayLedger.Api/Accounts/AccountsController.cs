using System.ComponentModel.DataAnnotations;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using PayLedger.Api.Auth;
using PayLedger.Api.Paging;
using PayLedger.Core.Ledger;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Accounts;
using PayLedger.Infrastructure.Paging;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Api.Accounts;

[ApiController]
[Route("api/v1/accounts")]
[Authorize]
public sealed class AccountsController(
    AccountQueries queries,
    IAuthorizationService authorization,
    TimeProvider timeProvider) : ControllerBase
{
    public const int MaxPageSize = 100;

    [HttpPost]
    [Authorize(Roles = nameof(UserRole.Customer))]
    [ProducesResponseType<AccountDto>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create(
        CreateAccountRequest request, [FromServices] PayLedgerDbContext db, CancellationToken cancellationToken)
    {
        var account = Account.Open(request.Name, Currency.From(request.Currency), timeProvider, ownerId: User.GetUserId());
        db.Accounts.Add(account);
        await db.SaveChangesAsync(cancellationToken);

        var created = await queries.GetAsync(account.Id, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = account.Id }, created);
    }

    // Someone else's account is reported as missing, so ids of other customers' accounts can't be probed.
    [HttpGet("{id:guid}")]
    [ProducesResponseType<AccountDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var account = await queries.GetAsync(id, cancellationToken);
        if (account is null || !(await authorization.AuthorizeAsync(User, account, AccountOperations.Read)).Succeeded)
        {
            return NotFound();
        }

        return Ok(account);
    }

    [HttpGet]
    [ProducesResponseType<AccountListResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery, Range(1, MaxPageSize)] int limit = 20,
        [FromQuery] string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        KeysetCursor? after = null;
        if (cursor is not null && !CursorCodec.TryDecode(cursor, out after))
        {
            ModelState.AddModelError(nameof(cursor), "The cursor is not valid.");
            return ValidationProblem(ModelState);
        }

        var page = await queries.ListByOwnerAsync(User.GetUserId(), after, limit, cancellationToken);
        var nextCursor = page.Next is null ? null : CursorCodec.Encode(page.Next);
        return Ok(new AccountListResponse(page.Items, nextCursor));
    }
}
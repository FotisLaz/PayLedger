using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

using PayLedger.Api.Accounts;
using PayLedger.Api.Auth;
using PayLedger.Api.Errors;
using PayLedger.Api.Idempotency;
using PayLedger.Api.RateLimiting;
using PayLedger.Core.Idempotency;
using PayLedger.Core.Ledger;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Accounts;
using PayLedger.Infrastructure.Deposits;
using PayLedger.Infrastructure.Idempotency;

namespace PayLedger.Api.Deposits;

[ApiController]
[Route(Route)]
[Authorize]
public sealed class DepositsController(
    AccountQueries accounts,
    DepositQueries deposits,
    IAuthorizationService authorization,
    IdempotencyStore idempotency,
    DepositExecutor executor,
    IOptions<JsonOptions> jsonOptions) : IdempotentController(idempotency, jsonOptions)
{
    public const string Route = "api/v1/deposits";

    private const string ProviderRetryAfterSeconds = "5";

    // 202 because the provider decides the outcome later, through its webhook. GET the deposit for its current status.
    [HttpPost]
    [Authorize(Roles = nameof(UserRole.Customer))]
    [EnableRateLimiting(RateLimitPolicies.MoneyMovement)]
    [ProducesResponseType<DepositDto>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Create(
        DepositRequest request,
        [FromHeader(Name = IdempotencyHeaders.Key)] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!TryValidateKey(idempotencyKey))
        {
            return ValidationProblem(ModelState);
        }

        var account = await accounts.GetAsync(request.AccountId!.Value, cancellationToken);
        if (account is null || !(await authorization.AuthorizeAsync(User, account, AccountOperations.Deposit)).Succeeded)
        {
            return NotFound();
        }

        var (claim, early) = await BeginAsync(Route, request, idempotencyKey, cancellationToken);
        if (claim is null)
        {
            return early!;
        }

        var command = new DepositCommand(
            account.Id, User.GetUserId(), idempotencyKey, new Money(request.Amount!.Value, Currency.From(request.Currency)));

        return await executor.ExecuteAsync(command, claim, Render, cancellationToken) switch
        {
            DepositResult.Completed completed => Stored(completed.Response),
            DepositResult.KeyReused => KeyReused(),
            DepositResult.ProviderUnavailable => ProviderUnavailable(),
            DepositResult.Busy => Busy("The deposit is busy. Retry with the same Idempotency-Key."),
            var result => throw new InvalidOperationException($"Unknown deposit result {result}."),
        };
    }

    // The account owner or an Admin. Anyone else gets a 404, the same as for the account itself.
    [HttpGet("{id:guid}")]
    [ProducesResponseType<DepositDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var deposit = await deposits.GetAsync(id, cancellationToken);
        var account = deposit is null ? null : await accounts.GetAsync(deposit.AccountId, cancellationToken);
        if (account is null || !(await authorization.AuthorizeAsync(User, account, AccountOperations.Read)).Succeeded)
        {
            return NotFound();
        }

        return Ok(deposit);
    }

    private ObjectResult ProviderUnavailable()
    {
        Response.Headers.RetryAfter = ProviderRetryAfterSeconds;
        return Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            type: ProblemTypes.ProviderUnavailable,
            title: "The card provider is not responding. Retry with the same Idempotency-Key.");
    }

    private StoredResponse Render(DepositOutcome outcome) => outcome switch
    {
        DepositOutcome.Accepted accepted => RenderJson(StatusCodes.Status202Accepted, accepted.Deposit),
        DepositOutcome.Rejected rejected => RenderProblem(
            StatusCodes.Status422UnprocessableEntity,
            ProblemTypes.DepositRejected,
            "The card provider rejected the charge.",
            $"Deposit {rejected.Deposit.Id} failed and no money moved."),
        DepositOutcome.CurrencyMismatch m => RenderProblem(
            StatusCodes.Status422UnprocessableEntity,
            ProblemTypes.CurrencyMismatch,
            "The deposit currency doesn't match the account.",
            $"Expected {m.Expected} but got {m.Actual}."),
        _ => throw new InvalidOperationException($"Unknown deposit outcome {outcome}."),
    };
}
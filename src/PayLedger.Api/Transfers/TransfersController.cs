using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

using PayLedger.Api.Accounts;
using PayLedger.Api.Errors;
using PayLedger.Api.Idempotency;
using PayLedger.Api.RateLimiting;
using PayLedger.Core.Idempotency;
using PayLedger.Core.Ledger;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Accounts;
using PayLedger.Infrastructure.Idempotency;

namespace PayLedger.Api.Transfers;

[ApiController]
[Route(Route)]
[Authorize(Roles = nameof(UserRole.Customer))]
[EnableRateLimiting(RateLimitPolicies.MoneyMovement)]
public sealed class TransfersController(
    AccountQueries accounts,
    IAuthorizationService authorization,
    IdempotencyStore idempotency,
    TransferExecutor executor,
    IOptions<JsonOptions> jsonOptions) : IdempotentController(idempotency, jsonOptions)
{
    public const string Route = "api/v1/transfers";

    [HttpPost]
    [ProducesResponseType<TransferResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Create(
        TransferRequest request,
        [FromHeader(Name = IdempotencyHeaders.Key)] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!TryValidateKey(idempotencyKey))
        {
            return ValidationProblem(ModelState);
        }

        // Same rule as GET: someone else's account looks missing, so its id can't be probed.
        var source = await accounts.GetAsync(request.SourceAccountId!.Value, cancellationToken);
        if (source is null || !(await authorization.AuthorizeAsync(User, source, AccountOperations.Debit)).Succeeded)
        {
            return NotFound();
        }

        var (claim, early) = await BeginAsync(Route, request, idempotencyKey, cancellationToken);
        if (claim is null)
        {
            return early!;
        }

        var command = new TransferCommand(
            source.Id,
            request.DestinationAccountId!.Value,
            new Money(request.Amount!.Value, Currency.From(request.Currency)));

        var stored = await executor.TryExecuteAsync(command, claim, outcome => Render(command, outcome), cancellationToken);
        return stored is null ? Busy("The account is busy. Retry with the same Idempotency-Key.") : Stored(stored);
    }

    private StoredResponse Render(TransferCommand command, TransferOutcome outcome) => outcome switch
    {
        TransferOutcome.Succeeded s => RenderJson(
            StatusCodes.Status201Created,
            new TransferResponse(
                s.TransactionId,
                command.SourceAccountId,
                command.DestinationAccountId,
                command.Amount.MinorUnits,
                command.Amount.Currency.Code,
                s.CreatedAt)),
        TransferOutcome.DestinationNotFound => RenderProblem(
            StatusCodes.Status404NotFound, type: null, "The destination account was not found."),
        TransferOutcome.InsufficientFunds => RenderProblem(
            StatusCodes.Status422UnprocessableEntity, ProblemTypes.InsufficientFunds, "The source account has insufficient funds."),
        TransferOutcome.CurrencyMismatch m => RenderProblem(
            StatusCodes.Status422UnprocessableEntity,
            ProblemTypes.CurrencyMismatch,
            "The transfer currency doesn't match the accounts.",
            $"Expected {m.Expected} but got {m.Actual}."),
        _ => throw new InvalidOperationException($"Unknown transfer outcome {outcome}."),
    };
}
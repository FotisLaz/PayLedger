using System.Text.Json;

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
    IOptions<JsonOptions> jsonOptions) : ControllerBase
{
    public const string Route = "api/v1/transfers";

    private const string RetryAfterSeconds = "1";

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
        if (!IdempotencyRecord.IsValidKey(idempotencyKey))
        {
            ModelState.AddModelError(
                IdempotencyHeaders.Key,
                $"The {IdempotencyHeaders.Key} header is required and must be 1 to {IdempotencyRecord.MaxKeyLength} printable ASCII characters.");
            return ValidationProblem(ModelState);
        }

        // Same rule as GET: someone else's account looks missing, so its id can't be probed.
        var source = await accounts.GetAsync(request.SourceAccountId!.Value, cancellationToken);
        if (source is null || !(await authorization.AuthorizeAsync(User, source, AccountOperations.Debit)).Succeeded)
        {
            return NotFound();
        }

        var fingerprint = RequestFingerprint.Compute(HttpMethods.Post, Route, request);
        var begin = await idempotency.BeginAsync(User.GetUserId(), idempotencyKey, fingerprint, cancellationToken);

        switch (begin)
        {
            case IdempotencyBegin.Replay replay:
                Response.Headers[IdempotencyHeaders.Replayed] = "true";
                return Stored(replay.Response);
            case IdempotencyBegin.Mismatch:
                return Problem(
                    statusCode: StatusCodes.Status422UnprocessableEntity,
                    type: ProblemTypes.IdempotencyKeyReuse,
                    title: "This Idempotency-Key was already used with a different request.");
            case IdempotencyBegin.InProgress:
                return Busy("A request with this Idempotency-Key is still in progress.");
        }

        var claim = ((IdempotencyBegin.Claimed)begin).Record;
        var command = new TransferCommand(
            source.Id,
            request.DestinationAccountId!.Value,
            new Money(request.Amount!.Value, Currency.From(request.Currency)));

        var stored = await executor.TryExecuteAsync(command, claim, outcome => Render(command, outcome), cancellationToken);
        return stored is null ? Busy("The account is busy. Retry with the same Idempotency-Key.") : Stored(stored);
    }

    private static ContentResult Stored(StoredResponse response) => new()
    {
        StatusCode = response.StatusCode,
        ContentType = response.ContentType,
        Content = response.Body,
    };

    private ObjectResult Busy(string title)
    {
        Response.Headers.RetryAfter = RetryAfterSeconds;
        return Problem(statusCode: StatusCodes.Status409Conflict, title: title);
    }

    private StoredResponse Render(TransferCommand command, TransferOutcome outcome) => outcome switch
    {
        TransferOutcome.Succeeded s => new StoredResponse(
            StatusCodes.Status201Created,
            "application/json; charset=utf-8",
            JsonSerializer.Serialize(
                new TransferResponse(
                    s.TransactionId,
                    command.SourceAccountId,
                    command.DestinationAccountId,
                    command.Amount.MinorUnits,
                    command.Amount.Currency.Code,
                    s.CreatedAt),
                jsonOptions.Value.JsonSerializerOptions)),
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

    private StoredResponse RenderProblem(int statusCode, string? type, string title, string? detail = null)
    {
        var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode, title, type, detail);
        return new StoredResponse(
            statusCode,
            "application/problem+json; charset=utf-8",
            JsonSerializer.Serialize(problem, jsonOptions.Value.JsonSerializerOptions));
    }
}
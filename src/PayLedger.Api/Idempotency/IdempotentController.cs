using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

using PayLedger.Api.Auth;
using PayLedger.Api.Errors;
using PayLedger.Core.Idempotency;
using PayLedger.Infrastructure.Idempotency;

namespace PayLedger.Api.Idempotency;

public sealed record IdempotencyStart(IdempotencyRecord? Claim, IActionResult? Response);

// Shared by the endpoints that move money. Each takes an Idempotency-Key and stores its response under it.
public abstract class IdempotentController(IdempotencyStore idempotency, IOptions<JsonOptions> jsonOptions) : ControllerBase
{
    private const string RetryAfterSeconds = "1";

    protected bool TryValidateKey([NotNullWhen(true)] string? idempotencyKey)
    {
        if (IdempotencyRecord.IsValidKey(idempotencyKey))
        {
            return true;
        }

        ModelState.AddModelError(
            IdempotencyHeaders.Key,
            $"The {IdempotencyHeaders.Key} header is required and must be 1 to {IdempotencyRecord.MaxKeyLength} printable ASCII characters.");
        return false;
    }

    // Either a claim to do the work under, or the response to send instead: a replay, a 422 or a 409.
    protected async Task<IdempotencyStart> BeginAsync<TRequest>(
        string route, TRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        var fingerprint = RequestFingerprint.Compute(HttpMethods.Post, route, request);
        var begin = await idempotency.BeginAsync(User.GetUserId(), idempotencyKey, fingerprint, cancellationToken);

        switch (begin)
        {
            case IdempotencyBegin.Claimed claimed:
                return new IdempotencyStart(claimed.Record, null);
            case IdempotencyBegin.Replay replay:
                Response.Headers[IdempotencyHeaders.Replayed] = "true";
                return new IdempotencyStart(null, Stored(replay.Response));
            case IdempotencyBegin.Mismatch:
                return new IdempotencyStart(null, KeyReused());
            case IdempotencyBegin.InProgress:
                return new IdempotencyStart(null, Busy("A request with this Idempotency-Key is still in progress."));
            default:
                throw new InvalidOperationException($"Unknown idempotency result {begin}.");
        }
    }

    protected static ContentResult Stored(StoredResponse response) => new()
    {
        StatusCode = response.StatusCode,
        ContentType = response.ContentType,
        Content = response.Body,
    };

    protected ObjectResult Busy(string title)
    {
        Response.Headers.RetryAfter = RetryAfterSeconds;
        return Problem(statusCode: StatusCodes.Status409Conflict, title: title);
    }

    protected ObjectResult KeyReused() => Problem(
        statusCode: StatusCodes.Status422UnprocessableEntity,
        type: ProblemTypes.IdempotencyKeyReuse,
        title: "This Idempotency-Key was already used with a different request.");

    protected StoredResponse RenderJson<T>(int statusCode, T body) => new(
        statusCode,
        "application/json; charset=utf-8",
        JsonSerializer.Serialize(body, jsonOptions.Value.JsonSerializerOptions));

    protected StoredResponse RenderProblem(int statusCode, string? type, string title, string? detail = null)
    {
        var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode, title, type, detail);
        return new StoredResponse(
            statusCode,
            "application/problem+json; charset=utf-8",
            JsonSerializer.Serialize(problem, jsonOptions.Value.JsonSerializerOptions));
    }
}
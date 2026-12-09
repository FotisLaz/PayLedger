using FakeProvider;

using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.AddFakeProviderTelemetry();

builder.Services.AddProblemDetails();
builder.Services.AddOptions<FakeProviderOptions>()
    .BindConfiguration(FakeProviderOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddOptions<WebhookOptions>()
    .BindConfiguration(WebhookOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ChargeStore>();
builder.Services.AddSingleton<WebhookQueue>();
builder.Services.AddHttpClient(WebhookSender.ClientName).AddStandardResilienceHandler();
builder.Services.AddHostedService<WebhookSender>();
builder.Services.AddSubscriber();

var app = builder.Build();

app.UseExceptionHandler();

app.MapGet("/health/live", () => Results.Ok());
app.MapSubscriber();

const int MaxPageSize = 100;

app.MapPost("/charges", async (
    [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
    ChargeRequest request,
    ChargeStore charges,
    WebhookQueue webhooks,
    IOptionsMonitor<FakeProviderOptions> options,
    TimeProvider timeProvider,
    CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(idempotencyKey))
    {
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The Idempotency-Key header is required.");
    }

    if (request.Amount <= 0 || request.Currency is not { Length: 3 } || string.IsNullOrWhiteSpace(request.Reference))
    {
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Amount, currency and reference are required.");
    }

    var settings = options.CurrentValue;
    if (Random.Shared.NextDouble() < settings.FailureRate)
    {
        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Simulated provider failure.");
    }

    var now = timeProvider.GetUtcNow();
    var declineReason = Random.Shared.NextDouble() < settings.DeclineRate ? "card_declined" : null;
    var candidate = new Charge($"ch_{Guid.NewGuid():N}", request, now, now + settings.WebhookDelay, declineReason);
    var charge = charges.GetOrAdd(candidate);
    if (charge.Request != request)
    {
        return Results.Problem(
            statusCode: StatusCodes.Status422UnprocessableEntity, title: "This reference was already charged with a different request.");
    }

    if (ReferenceEquals(charge, candidate))
    {
        webhooks.Enqueue(charge);
    }

    await Task.Delay(settings.Latency, timeProvider, cancellationToken);
    return Results.Json(new ChargeResponse(charge.Id, "pending"), statusCode: StatusCodes.Status202Accepted);
});

// Either one charge by the caller's reference, or a page of charges created in [createdFrom, createdTo). An unknown
// reference is an empty list, not a 404, so a caller can tell "no such charge" from a wrong URL.
app.MapGet("/charges", (
    [FromQuery] string? reference,
    [FromQuery] DateTimeOffset? createdFrom,
    [FromQuery] DateTimeOffset? createdTo,
    [FromQuery] string? startingAfter,
    [FromQuery] int? limit,
    ChargeStore charges,
    IOptionsMonitor<FakeProviderOptions> options,
    TimeProvider timeProvider) =>
{
    if (Random.Shared.NextDouble() < options.CurrentValue.FailureRate)
    {
        return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Simulated provider failure.");
    }

    var now = timeProvider.GetUtcNow();
    if (reference is not null)
    {
        var found = charges.FindByReference(reference);
        return Results.Ok(new ChargeList(found is null ? [] : [found.ViewAt(now)], HasMore: false));
    }

    if (createdFrom is not { } from || createdTo is not { } to || from >= to)
    {
        return Results.Problem(
            statusCode: StatusCodes.Status400BadRequest, title: "Give a reference, or createdFrom and createdTo with createdFrom first.");
    }

    var size = limit ?? MaxPageSize;
    if (size is < 1 or > MaxPageSize)
    {
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: $"The limit is 1 to {MaxPageSize}.");
    }

    Charge? after = null;
    if (startingAfter is not null && (after = charges.FindById(startingAfter)) is null)
    {
        return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "startingAfter is not a known charge id.");
    }

    var (page, hasMore) = charges.List(from, to, after, size);
    return Results.Ok(new ChargeList([.. page.Select(c => c.ViewAt(now))], hasMore));
});

await app.RunAsync();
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

    var candidate = new Charge($"ch_{Guid.NewGuid():N}", request, timeProvider.GetUtcNow());
    var charge = charges.GetOrAdd(idempotencyKey, candidate);
    if (charge.Request != request)
    {
        return Results.Problem(
            statusCode: StatusCodes.Status422UnprocessableEntity, title: "This Idempotency-Key was already used with a different request.");
    }

    if (ReferenceEquals(charge, candidate))
    {
        webhooks.Enqueue(charge);
    }

    await Task.Delay(settings.Latency, timeProvider, cancellationToken);
    return Results.Json(new ChargeResponse(charge.Id, "pending"), statusCode: StatusCodes.Status202Accepted);
});

await app.RunAsync();
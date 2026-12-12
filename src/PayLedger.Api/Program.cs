using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Diagnostics.HealthChecks;

using PayLedger.Api.Auth;
using PayLedger.Api.Concurrency;
using PayLedger.Api.Deposits;
using PayLedger.Api.Errors;
using PayLedger.Api.OpenApi;
using PayLedger.Api.Outbox;
using PayLedger.Api.Paging;
using PayLedger.Api.Proxies;
using PayLedger.Api.RateLimiting;
using PayLedger.Api.Reconciliation;
using PayLedger.Api.Telemetry;
using PayLedger.Api.Transfers;
using PayLedger.Infrastructure;
using PayLedger.Infrastructure.Persistence;

using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.AddPayLedgerTelemetry();

builder.Services.AddProblemDetails(options =>
    options.CustomizeProblemDetails = context =>
        context.ProblemDetails.Extensions["traceId"] = ProblemTraceId.From(context.HttpContext));
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services
    .AddControllers(options => options.ModelBinderProviders.Insert(0, new UtcTimestampModelBinderProvider()))
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddOpenApi(options => options.AddDocumentTransformer<BearerSecuritySchemeTransformer>());
builder.Services.AddInfrastructure();
builder.Services.AddTrustedProxies();
builder.Services.AddDemoAuth();
builder.Services.AddPayLedgerRateLimiting();
builder.Services.AddScoped<OptimisticRetry>();
builder.Services.AddScoped<TransferExecutor>();
builder.Services.AddScoped<DepositExecutor>();
builder.Services.AddScoped<DepositResolver>();
builder.Services.AddScoped<DepositWebhookProcessor>();
builder.Services.AddReconciliationJob();
builder.Services.AddOutboxDispatcher();
builder.Services.AddDepositRecovery();

var app = builder.Build();

if (args is [DatabaseMigrator.Command])
{
    await app.Services.MigrateAndSeedAsync();
    await app.DisposeAsync();
    return;
}

// First, so everything after it sees the caller's address and scheme instead of the proxy's.
app.UseForwardedHeaders();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

// The rate limiter runs after authentication so it can partition by user.
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapControllers();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains(DependencyInjection.ReadyTag),
});

await app.Services.InitializeDatabaseAsync();

await app.RunAsync();
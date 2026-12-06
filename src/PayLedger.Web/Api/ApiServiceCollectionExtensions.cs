using System.Net;

using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

using PayLedger.Web.Client.History;
using PayLedger.Web.History;

using Polly;

namespace PayLedger.Web.Api;

public static class ApiServiceCollectionExtensions
{
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromSeconds(10);

    public static IServiceCollection AddApiClients(this IServiceCollection services)
    {
        services.AddOptions<ApiOptions>()
            .BindConfiguration(ApiOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(o => o.BaseUrl is { IsAbsoluteUri: true }, $"{ApiOptions.SectionName}:{nameof(ApiOptions.BaseUrl)} must be an absolute URL.")
            .ValidateOnStart();

        // Header logging (Trace level) would show the bearer token, so every header is redacted.
        services.AddHttpClient<AuthApiClient>((sp, client) =>
            {
                client.BaseAddress = BaseUrl(sp);
                client.Timeout = LoginTimeout;
            })
            .RedactLoggedHeaders(_ => true);

        var resilience = services
            .AddHttpClient<PayLedgerApiClient>((sp, client) => client.BaseAddress = BaseUrl(sp))
            .RedactLoggedHeaders(_ => true)
            .AddStandardResilienceHandler();
        resilience.Configure((options, sp) =>
        {
            sp.GetRequiredService<IConfiguration>().GetSection(ApiOptions.ResilienceSectionName).Bind(options);

            // 429 is the API's per-user rate limit. Retrying it would stall a click for up to Retry-After and spend
            // more of the limit, and the circuit breaker is shared by every user of the dashboard, so one user's
            // 429s mustn't open it for everyone. The page shows the 429 instead.
            options.Retry.ShouldHandle = args => ValueTask.FromResult(IsTransientFailure(args.Outcome));
            options.CircuitBreaker.ShouldHandle = args => ValueTask.FromResult(IsTransientFailure(args.Outcome));
        });

        // A transfer's retries all carry the same Idempotency-Key. Keeping the whole call inside the API's claim lease
        // means one click ends with an answer, or "unknown, send again", before another request could take the claim.
        services.AddOptions<HttpStandardResilienceOptions>(resilience.PipelineName)
            .Validate(
                o => o.TotalRequestTimeout.Timeout < ApiOptions.IdempotencyLease,
                $"The API client's total request timeout must be shorter than the {ApiOptions.IdempotencyLease.TotalSeconds:0} second idempotency lease.")
            .ValidateOnStart();

        services.AddScoped<IHistoryClient, ServerHistoryClient>();

        return services;
    }

    public static bool IsTransientFailure(Outcome<HttpResponseMessage> outcome) =>
        HttpClientResiliencePredicates.IsTransient(outcome) && outcome.Result?.StatusCode != HttpStatusCode.TooManyRequests;

    private static Uri BaseUrl(IServiceProvider services) => services.GetRequiredService<IOptions<ApiOptions>>().Value.BaseUrl!;
}
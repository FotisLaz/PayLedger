using System.Diagnostics;

using OpenTelemetry;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

using PayLedger.Infrastructure.Webhooks;

namespace PayLedger.Api.Telemetry;

public static class TelemetryServiceCollectionExtensions
{
    public const string OtlpEndpointKey = "OTEL_EXPORTER_OTLP_ENDPOINT";

    private const string EntityFrameworkCoreMeter = "Microsoft.EntityFrameworkCore";

    // Nothing records headers, bodies or SQL parameters: those are off by default in every instrumentation and stay
    // off. Exceptions aren't recorded on spans either (RecordException is false by default), because their messages
    // can carry data.
    public static WebApplicationBuilder AddPayLedgerTelemetry(this WebApplicationBuilder builder)
    {
        // W3C trace context only. We don't use baggage, and with the SDK's default composite propagator the HttpClient
        // instrumentation injects headers itself, which would get past the webhook handler that keeps them back.
        Sdk.SetDefaultTextMapPropagator(new TraceContextPropagator());

        builder.Logging.AddOpenTelemetry(options =>
        {
            options.IncludeFormattedMessage = true;
            options.IncludeScopes = false;
        });

        var telemetry = builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(PayLedgerTelemetry.ServiceName))
            .WithTracing(tracing => tracing
                .AddSource(PayLedgerTelemetry.SourceName)
                .AddAspNetCoreInstrumentation(options =>
                    options.Filter = context => !context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase))
                .AddHttpClientInstrumentation(options => options.EnrichWithHttpRequestMessage = HideWebhookPath)
                // A command outside any span would be a trace of its own: one per outbox poll every second. Background
                // work shows up in traces only under a span started for it on purpose.
                .AddSqlClientInstrumentation(options => options.Filter = _ => Activity.Current is not null))
            .WithMetrics(metrics => metrics
                .AddMeter(PayLedgerMetrics.MeterName)
                .AddMeter(EntityFrameworkCoreMeter)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddSqlClientInstrumentation());

        builder.Services.AddOptions<TelemetryOptions>()
            .BindConfiguration(TelemetryOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder.Services.AddSingleton<PayLedgerMetrics>();

        // Registered once as a singleton so tests can resolve the monitor and call RefreshAsync directly.
        builder.Services.AddSingleton<OutboxPendingMonitor>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<OutboxPendingMonitor>());

        // Without an endpoint nothing is exported, so tests and a plain dotnet run send telemetry nowhere.
        if (!string.IsNullOrWhiteSpace(builder.Configuration[OtlpEndpointKey]))
        {
            telemetry.UseOtlpExporter();
        }

        return builder;
    }

    // A subscriber's URL path can hold a token, so its spans show only the scheme, host and port.
    private static void HideWebhookPath(Activity activity, HttpRequestMessage request)
    {
        if (request.Options.TryGetValue(WebhookClient.HideUrlPath, out var hide) && hide && request.RequestUri is { } uri)
        {
            activity.SetTag("url.full", uri.GetLeftPart(UriPartial.Authority));
        }
    }
}
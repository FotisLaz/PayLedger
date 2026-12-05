using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;

using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

namespace PayLedger.IntegrationTests.Support;

public sealed record CapturedLogRecord(
    string Category, LogLevel Level, ActivityTraceId TraceId, ActivitySpanId SpanId, string? Message, string Text, bool HasException);

// Sees every span and log record exactly as an exporter would, through processors added to the host's providers.
// The tracer provider listens to the whole process, so spans from other test hosts show up too: filter by trace id.
public sealed class TelemetryCapture
{
    private readonly ConcurrentQueue<Activity> _spans = new();
    private readonly ConcurrentQueue<CapturedLogRecord> _logs = new();

    public IReadOnlyList<Activity> Spans => [.. _spans];

    public IReadOnlyList<CapturedLogRecord> Logs => [.. _logs];

    public WebApplicationFactory<Program> Attach(WebApplicationFactory<Program> factory, Action<IWebHostBuilder>? configure = null) =>
        factory.WithWebHostBuilder(builder =>
        {
            configure?.Invoke(builder);
            builder.ConfigureTestServices(services =>
            {
                services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(new SpanProcessor(_spans)));
                services.ConfigureOpenTelemetryLoggerProvider(logging => logging.AddProcessor(new LogProcessor(_logs)));
            });
        });

    public IReadOnlyList<Activity> InTrace(ActivityTraceId traceId) => [.. _spans.Where(s => s.TraceId == traceId)];

    public IReadOnlyList<Activity> Deliveries(Guid eventId) =>
        [.. _spans.Where(s => s.DisplayName == "webhook deliver" && Equals(s.GetTagItem("payledger.event_id"), eventId.ToString()))];

    // A server span ends a moment after its response reaches the test, so tests wait for the spans they need.
    public async Task<IReadOnlyList<Activity>> WaitForAsync(Func<IReadOnlyList<Activity>, bool> done, TimeSpan? timeout = null)
    {
        var deadline = DateTimeOffset.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!done(Spans) && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        return Spans;
    }

    // Every piece of text a span or log record would export. Spans that belong to someone else, such as a WireMock
    // server running in the test process, can be left out.
    public IReadOnlyList<string> ExportedText(Func<Activity, bool>? notOurs = null)
    {
        var text = new List<string>();
        foreach (var span in _spans.Where(s => notOurs?.Invoke(s) != true))
        {
            text.Add(span.DisplayName);
            text.Add(span.StatusDescription ?? string.Empty);
            text.AddRange(Pairs(span.TagObjects));
            foreach (var e in span.Events)
            {
                text.Add(e.Name);
                text.AddRange(Pairs(e.Tags));
            }

            foreach (var link in span.Links)
            {
                text.AddRange(Pairs(link.Tags ?? []));
            }
        }

        text.AddRange(_logs.Select(l => l.Text));
        return text;
    }

    public IReadOnlyList<string> TagKeys() => [.. _spans.SelectMany(s => s.TagObjects.Select(t => t.Key)).Distinct()];

    private static IEnumerable<string> Pairs(IEnumerable<KeyValuePair<string, object?>> pairs) =>
        pairs.Select(p => $"{p.Key}={Convert.ToString(p.Value, CultureInfo.InvariantCulture)}");

    private sealed class SpanProcessor(ConcurrentQueue<Activity> spans) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data) => spans.Enqueue(data);
    }

    // Log records are pooled and reused after the processors run, so the fields are copied out.
    private sealed class LogProcessor(ConcurrentQueue<CapturedLogRecord> logs) : BaseProcessor<LogRecord>
    {
        public override void OnEnd(LogRecord data)
        {
            var attributes = Pairs(data.Attributes ?? []);
            var text = string.Join(' ', [data.FormattedMessage, data.Body, .. attributes, data.Exception?.ToString()]);
            logs.Enqueue(new CapturedLogRecord(
                data.CategoryName ?? string.Empty,
                data.LogLevel,
                data.TraceId,
                data.SpanId,
                data.FormattedMessage,
                text,
                data.Exception is not null));
        }
    }
}
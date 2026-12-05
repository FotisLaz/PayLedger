using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

using Microsoft.Extensions.DependencyInjection;

using PayLedger.Api.Telemetry;

namespace PayLedger.IntegrationTests.Support;

public sealed record MetricPoint(string Name, long Value, IReadOnlyDictionary<string, string?> Tags);

// Listens only to the PayLedger meter of one host. Test hosts run side by side in one process, each with its own
// IMeterFactory, so the factory is what tells their meters apart.
public sealed class MetricCapture : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly ConcurrentQueue<MetricPoint> _points = new();

    public MetricCapture(IServiceProvider services)
    {
        var meterFactory = services.GetRequiredService<IMeterFactory>();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == PayLedgerMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, meterFactory))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => _points.Enqueue(new MetricPoint(
            instrument.Name,
            value,
            tags.ToArray().ToDictionary(t => t.Key, t => t.Value?.ToString()))));
        _listener.Start();
    }

    public IReadOnlyList<MetricPoint> Points => [.. _points];

    public long Sum(string name, string? tag = null, string? value = null) =>
        _points.Where(p => p.Name == name && (tag is null || (p.Tags.TryGetValue(tag, out var v) && v == value))).Sum(p => p.Value);

    // Reads the observable gauges once and returns what they reported this time.
    public IReadOnlyList<MetricPoint> Observe(string name)
    {
        var before = _points.Count;
        _listener.RecordObservableInstruments();
        return [.. _points.Skip(before).Where(p => p.Name == name)];
    }

    public void Dispose() => _listener.Dispose();
}
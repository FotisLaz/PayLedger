using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace PayLedger.IntegrationTests.Support;

// An OTLP endpoint that is down. A black hole accepts connections and never answers, so every export waits for its
// timeout, which is the worst case. A refused endpoint fails every export at once.
public sealed class DeadCollector : IAsyncDisposable
{
    private readonly TcpListener? _listener;
    private readonly ConcurrentBag<TcpClient> _accepted = [];
    private readonly CancellationTokenSource _stop = new();

    private DeadCollector(TcpListener? listener, int port)
    {
        _listener = listener;
        Endpoint = $"http://127.0.0.1:{port}";
    }

    public string Endpoint { get; }

    public int Connections => _accepted.Count;

    public static DeadCollector BlackHole()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var collector = new DeadCollector(listener, ((IPEndPoint)listener.LocalEndpoint).Port);
        _ = collector.AcceptAsync();
        return collector;
    }

    public static DeadCollector Refusing()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return new DeadCollector(null, port);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener?.Stop();
        foreach (var client in _accepted)
        {
            client.Dispose();
        }

        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                _accepted.Add(await _listener!.AcceptTcpClientAsync(_stop.Token));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
    }
}
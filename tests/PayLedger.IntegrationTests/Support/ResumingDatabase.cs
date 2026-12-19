using System.Globalization;
using System.Net;
using System.Net.Sockets;

using Microsoft.Data.SqlClient;

namespace PayLedger.IntegrationTests.Support;

// Stands in for a paused Azure SQL database. Until Resume, nothing listens on its port, so every connection attempt is
// refused and SqlClient keeps trying inside one open, as it does while Azure resumes a database. After Resume it
// forwards each connection to the real server.
public sealed class ResumingDatabase : IAsyncDisposable
{
    private readonly SqlConnectionStringBuilder _target;
    private readonly string _targetHost;
    private readonly int _targetPort;
    private readonly int _port = FreePort();
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _listener;

    public ResumingDatabase(string connectionString)
    {
        _target = new SqlConnectionStringBuilder(connectionString);
        var dataSource = _target.DataSource.Replace("tcp:", string.Empty, StringComparison.OrdinalIgnoreCase).Split(',');
        _targetHost = dataSource[0];
        _targetPort = dataSource.Length > 1 ? int.Parse(dataSource[1], CultureInfo.InvariantCulture) : 1433;
    }

    public string ConnectionString(int connectTimeoutSeconds) =>
        new SqlConnectionStringBuilder(_target.ConnectionString)
        {
            DataSource = $"127.0.0.1,{_port}",
            ConnectTimeout = connectTimeoutSeconds,
        }.ConnectionString;

    public void Resume()
    {
        _listener = new TcpListener(IPAddress.Loopback, _port);
        _listener.Start();
        _ = AcceptAsync(_listener, _stop.Token);
    }

    public ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener?.Stop();
        _stop.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task AcceptAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            _ = ForwardAsync(client, cancellationToken);
        }
    }

    private async Task ForwardAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        using (var server = new TcpClient())
        {
            try
            {
                await server.ConnectAsync(_targetHost, _targetPort, cancellationToken);
                var fromClient = client.GetStream();
                var fromServer = server.GetStream();
                await Task.WhenAny(fromClient.CopyToAsync(fromServer, cancellationToken), fromServer.CopyToAsync(fromClient, cancellationToken));
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
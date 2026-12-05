using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace PayLedger.Infrastructure.Webhooks;

// The ConnectCallback of the outbound webhook client. It resolves the host once, checks every address, and then
// connects to exactly those addresses, so a DNS answer that changes between the check and the connect can't move
// the request to an internal address. Hosts on the insecure allowlist skip the check but are connected the same way.
public sealed class BlockedAddressConnector(SubscriberUrlPolicy policy)
{
    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var host = context.DnsEndPoint.Host.Trim('[', ']');
        var resolved = await Dns.GetHostAddressesAsync(host, cancellationToken);
        var addresses = resolved.Select(BlockedAddresses.Normalize).Distinct().ToArray();

        if (!policy.IsAllowlisted(host) && addresses.Any(BlockedAddresses.IsBlocked))
        {
            throw new BlockedAddressException(host);
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
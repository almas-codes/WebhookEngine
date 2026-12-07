using System.Net;
using System.Net.Sockets;
using WebhookEngine.Core.Security;

namespace WebhookEngine.Worker;

// http handler for webhook deliveries. it resolves the host itself and only connects to addresses the url policy allows,
// so a host name that resolves (or later re-resolves) to an internal address is refused. redirects are not followed:
// a receiver must answer at its registered url, and a redirect is counted as a failed attempt.
public static class GuardedHttpHandler
{
    public static SocketsHttpHandler Create(EndpointUrlOptions options) => new()
    {
        AllowAutoRedirect = false,
        ConnectCallback = async (context, cancellationToken) =>
        {
            var host = context.DnsEndPoint.Host;
            var addresses = IPAddress.TryParse(host, out var literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(host, cancellationToken);

            var allowed = addresses.Where(a => WebhookUrlPolicy.IsAllowedAddress(a, options)).ToArray();
            if (allowed.Length == 0)
                throw new HttpRequestException($"refusing to connect to {host}: it resolves only to non-public addresses.");

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    };
}

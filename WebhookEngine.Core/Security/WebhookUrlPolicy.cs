using System.Net;
using System.Net.Sockets;

namespace WebhookEngine.Core.Security;

// server-side request forgery guard: an endpoint url must not let callers reach internal services.
// the api checks urls at registration; the worker checks every resolved address again at connect time,
// which also catches host names that resolve to internal addresses.
public static class WebhookUrlPolicy
{
    public const int MaxUrlLength = 2000;

    public static bool TryValidate(string? url, EndpointUrlOptions options, out string error)
    {
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(url) || url.Length > MaxUrlLength || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            error = $"url must be an absolute https url of at most {MaxUrlLength} characters.";
            return false;
        }

        var httpAllowed = options.AllowHttp && uri.Scheme == Uri.UriSchemeHttp;
        if (uri.Scheme != Uri.UriSchemeHttps && !httpAllowed)
        {
            error = "url must use https.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "url must not contain credentials.";
            return false;
        }

        if (options.AllowPrivateNetworks) return true;

        var host = uri.DnsSafeHost;
        var isLocalName = host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
        var isInternalAddress = IPAddress.TryParse(host, out var address) && !IsPublic(address);

        if (uri.IsLoopback || isLocalName || isInternalAddress)
        {
            error = "url must not point to a loopback, private or link-local address.";
            return false;
        }

        return true;
    }

    public static bool IsAllowedAddress(IPAddress address, EndpointUrlOptions options) =>
        options.AllowPrivateNetworks || IsPublic(address);

    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            var isInternal =
                b[0] == 0                                   // "this network"
                || b[0] == 10                               // private
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) // carrier-grade nat
                || (b[0] == 169 && b[1] == 254)             // link-local, includes cloud metadata 169.254.169.254
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) // private
                || (b[0] == 192 && b[1] == 0 && b[2] == 0)  // ietf protocol assignments
                || (b[0] == 192 && b[1] == 168)             // private
                || (b[0] == 198 && (b[1] == 18 || b[1] == 19)) // benchmarking
                || b[0] >= 224;                             // multicast, reserved, broadcast
            return !isInternal;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.Equals(IPAddress.IPv6Any) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
                return false;

            var b = address.GetAddressBytes();
            var isUniqueLocal = (b[0] & 0xFE) == 0xFC;      // fc00::/7
            return !isUniqueLocal;
        }

        return false;
    }
}

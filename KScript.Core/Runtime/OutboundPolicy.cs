using System.Net;
using System.Net.Sockets;

namespace KScript.Runtime
{
    /// <summary>
    /// Which addresses code answering a request may call with @api and @download. kscript serve sets one for each
    /// request: addresses inside this computer or its private network (localhost, 10.x, 192.168.x, 169.254.169.254
    /// where clouds keep their secrets...) are refused unless http.outbound.allow lists the host, so a route that
    /// fetches an address a visitor gave can't be pointed at the server's own services. Scripts run from the command
    /// line have no policy and may call anything.
    /// </summary>
    public sealed class OutboundPolicy
    {
        private static readonly AsyncLocal<OutboundPolicy> current = new AsyncLocal<OutboundPolicy>();

        private readonly HashSet<string> allowed;

        public OutboundPolicy(IEnumerable<string> allowedHosts = null) =>
            allowed = new HashSet<string>((allowedHosts ?? Array.Empty<string>()).Select(h => h.Trim().TrimEnd('.')), StringComparer.OrdinalIgnoreCase);

        /// <summary>The policy of the request this code is answering, or null outside one.</summary>
        public static OutboundPolicy Current => current.Value;

        /// <summary>Makes <paramref name="policy"/> the one for the rest of this request (and the threads it starts).</summary>
        public static void Use(OutboundPolicy policy) => current.Value = policy;

        /// <summary>True when http.outbound.allow lists the host, so even a private address may be called.</summary>
        public bool Allows(string host) => allowed.Contains(host.Trim().TrimEnd('.').Trim('[', ']'));

        /// <summary>
        /// Throws when the host isn't allowed and any of its addresses is private. Every address is checked, so a name
        /// that resolves to both a public and a private address is refused too.
        /// </summary>
        public void Check(string host, IEnumerable<IPAddress> addresses)
        {
            if (Allows(host)) return;
            foreach (IPAddress address in addresses)
                if (IsPrivate(address))
                {
                    string where = IPAddress.TryParse(host.Trim('[', ']'), out _) ? host : $"{host} ({address})";
                    throw new KScriptException($"{where} is an address inside this server's network, so code answering a request can't call it. If the app should reach it, add \"{host}\" to http.outbound.allow in kscript.json.", ErrorTypes.Permission);
                }
        }

        /// <summary>The host's addresses (the address itself for an IP), as the connection will use them.</summary>
        public static IPAddress[] Resolve(string host, CancellationToken stop)
        {
            string bare = host.Trim('[', ']');
            return IPAddress.TryParse(bare, out IPAddress ip) ? new[] { ip } : Dns.GetHostAddressesAsync(bare, stop).GetAwaiter().GetResult();
        }

        /// <summary>
        /// True for an address that isn't on the public internet: loopback, private ranges, link-local (and the cloud
        /// metadata service at 169.254.169.254), shared carrier space, unspecified, multicast and their IPv6 forms.
        /// </summary>
        public static bool IsPrivate(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (IPAddress.IsLoopback(address)) return true;
            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = address.GetAddressBytes();
                return b[0] == 0 || b[0] == 10 || b[0] == 127
                    || b[0] == 100 && b[1] >= 64 && b[1] <= 127
                    || b[0] == 169 && b[1] == 254
                    || b[0] == 172 && b[1] >= 16 && b[1] <= 31
                    || b[0] == 192 && b[1] == 168
                    || b[0] == 192 && b[1] == 0 && b[2] == 0
                    || b[0] == 198 && (b[1] == 18 || b[1] == 19)
                    || b[0] >= 224;
            }
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (address.Equals(IPAddress.IPv6None) || address.Equals(IPAddress.IPv6Any)) return true;
                byte[] b = address.GetAddressBytes();
                return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast
                    || (b[0] & 0xfe) == 0xfc
                    // 64:ff9b::/96 (NAT64) holds an IPv4 address in its last four bytes.
                    || b[0] == 0 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && IsPrivate(new IPAddress(b[12..16]));
            }
            return true;
        }
    }
}

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace KScript.Runtime
{
    /// <summary>Who a request came from, for rate limits and sign-in attempt counts.</summary>
    public static class ClientAddress
    {
        /// <summary>
        /// The address requests are counted under: an IPv4 address as it is (also when mapped into IPv6), and an IPv6
        /// address by its /64, since one machine can move freely within its /64.
        /// </summary>
        public static string Group(string ip)
        {
            if (string.IsNullOrEmpty(ip) || !IPAddress.TryParse(ip.Split('%')[0], out IPAddress address)) return ip;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();
            byte[] bytes = address.GetAddressBytes();
            var parts = new string[4];
            for (int i = 0; i < 4; i++) parts[i] = ((bytes[i * 2] << 8) | bytes[i * 2 + 1]).ToString("x", System.Globalization.CultureInfo.InvariantCulture);
            return string.Join(':', parts) + "::/64";
        }

        /// <summary>
        /// The client's address behind a reverse proxy: the last X-Forwarded-For hop (the one the proxy added), but only
        /// when the request carries the proxy's secret in <paramref name="proofHeader"/>, so nothing that reaches the
        /// server some other way can claim an address. Otherwise the connection's own address.
        /// </summary>
        public static string Of(string peer, Func<string, string> header, string proofHeader, string secret)
        {
            if (!string.IsNullOrEmpty(secret) && proofHeader != null && header(proofHeader) is string proof &&
                CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(proof)), SHA256.HashData(Encoding.UTF8.GetBytes(secret))) &&
                header("X-Forwarded-For") is string forwarded)
            {
                string last = forwarded.Split(',').Select(p => p.Trim()).LastOrDefault(p => p.Length > 0);
                if (last != null && IPAddress.TryParse(last, out _)) return last;
            }
            return peer ?? "127.0.0.1";
        }
    }
}

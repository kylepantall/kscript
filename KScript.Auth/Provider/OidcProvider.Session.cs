using KScript.Runtime;
using System.Net;

namespace KScript.Auth.Provider
{
    public sealed partial class OidcProvider
    {
        #region Signing out (RP-initiated logout)

        /// <summary>
        /// /session/end: an app asks for the person to be signed out. The app's logout page asks them first, with a
        /// form (<c>form</c>, raw HTML holding the one-use xsrf value) that posts to /session/end/confirm.
        /// </summary>
        private ProviderAnswer EndSessionStart(AuthRequest auth, Dictionary<string, object> input)
        {
            string clientId = Text(input, "client_id"), hint = Text(input, "id_token_hint"), back = Text(input, "post_logout_redirect_uri");
            if (hint != null)
            {
                // A hint is checked as ours, though it may have run out; it names the app when client_id doesn't.
                if (Jose.Read(hint) is not { } read || !keys.Any(k => Jose.Verify(hint, k)) || AuthApp.Text(read.Claims.GetValueOrDefault("iss")) != Issuer)
                    return ErrorPage("invalid_request");
                string audience = read.Claims.GetValueOrDefault("aud") switch { string a => a, List<object> l when l.Count == 1 => AuthApp.Text(l[0]), _ => null };
                if (clientId != null && audience != clientId) return ErrorPage("invalid_request");
                clientId ??= audience;
            }
            ProviderClient client = null;
            if (clientId != null && !clients.TryGetValue(clientId, out client)) return ErrorPage("invalid_client");
            if (back != null && (client == null || !client.PostLogoutRedirectUris.Contains(back, StringComparer.Ordinal))) return ErrorPage("invalid_request");

            string xsrf = NewId();
            var record = new Dictionary<string, object> { ["expires"] = Now() + settings.InteractionLifetime };
            if (client != null) record["client_id"] = client.Id;
            if (back != null) record["post_logout_redirect_uri"] = back;
            if (Text(input, "state") is string state) record["state"] = state;
            Logouts.Put(AuthApp.KeyOf(xsrf), record);

            string form = $"<form id=\"op.logoutForm\" method=\"post\" action=\"{EndSessionConfirm}\"><input type=\"hidden\" name=\"xsrf\" value=\"{xsrf}\"/></form>";
            var answer = new ProviderAnswer
            {
                Page = settings.LogoutPage,
                Values = new Dictionary<string, object>
                {
                    ["form"] = form,
                    ["xsrf"] = xsrf,
                    ["client_id"] = client?.Id,
                    ["client_name"] = client?.Name,
                    ["signed_in"] = auth.SessionUser != null,
                    ["ui_locales"] = Text(input, "ui_locales"),
                },
            };
            answer.Headers["Cache-Control"] = "no-store";
            return answer;
        }

        private ProviderAnswer EndSessionFinish(AuthRequest auth, Dictionary<string, object> form)
        {
            string xsrf = Text(form, "xsrf");
            Dictionary<string, object> record = xsrf == null ? null : Logouts.Take(AuthApp.KeyOf(xsrf));
            if (record == null || Expired(record)) return ErrorPage("invalid_request");
            if (Text(form, "logout") is string yes && yes.Length > 0) auth.Logout(everywhere: false);
            string clientId = AuthApp.Text(record.GetValueOrDefault("client_id"));
            if (record.GetValueOrDefault("post_logout_redirect_uri") is string back)
            {
                var values = new List<KeyValuePair<string, string>>();
                if (record.GetValueOrDefault("state") is string state) values.Add(new("state", state));
                return Redirect(WithQuery(back, values));
            }
            return Redirect(EndSessionSuccess + (clientId == null ? string.Empty : "?client_id=" + Uri.EscapeDataString(clientId)));
        }

        private ProviderAnswer LoggedOut(string clientId)
        {
            ProviderClient client = clientId != null && clients.TryGetValue(clientId, out var c) ? c : null;
            var answer = new ProviderAnswer
            {
                Page = settings.LoggedOutPage,
                Values = new Dictionary<string, object> { ["client_id"] = client?.Id, ["client_name"] = client?.Name },
            };
            answer.Headers["Cache-Control"] = "no-store";
            return answer;
        }

        #endregion

        #region Apps' public keys

        private readonly Dictionary<string, (double Fetched, List<EcKey> Keys)> fetchedKeys = new Dictionary<string, (double, List<EcKey>)>(StringComparer.Ordinal);

        /// <summary>How long keys fetched from a jwks_uri are trusted, and how soon a miss may fetch them again.</summary>
        private const double KeysFor = 5 * 60, RefetchAfter = 30;

        /// <summary>Tests replace it: fetches a jwks_uri's text.</summary>
        internal static Func<string, string> FetchKeys = Fetch;

        /// <summary>The keys the app may have signed with: those with <paramref name="kid"/>, or all of them when it gives none.</summary>
        private IEnumerable<EcKey> ClientKeys(ProviderClient client, string kid)
        {
            List<EcKey> all = client.JwksUri == null ? StaticKeys(client) : FetchedKeys(client, kid);
            return all.Where(k => kid == null || k.Kid == kid);
        }

        private readonly Dictionary<string, List<EcKey>> staticKeys = new Dictionary<string, List<EcKey>>(StringComparer.Ordinal);

        private List<EcKey> StaticKeys(ProviderClient client)
        {
            lock (staticKeys)
            {
                if (!staticKeys.TryGetValue(client.Id, out var list))
                    staticKeys[client.Id] = list = client.Jwks.Select(j => EcKey.FromJwk(j, needPrivate: false)).ToList();
                return list;
            }
        }

        private List<EcKey> FetchedKeys(ProviderClient client, string kid)
        {
            lock (fetchedKeys)
            {
                double now = Now();
                bool have = fetchedKeys.TryGetValue(client.Id, out var cached);
                bool stale = !have || now - cached.Fetched > KeysFor;
                // A kid we don't know may be a key the app just added: look again, but not more than twice a minute.
                bool missing = have && kid != null && cached.Keys.All(k => k.Kid != kid) && now - cached.Fetched > RefetchAfter;
                if (stale || missing)
                {
                    try
                    {
                        if (!secure || PublicAddress(new Uri(client.JwksUri)))
                        {
                            object parsed = Runtime.Values.ParseJson(FetchKeys(client.JwksUri));
                            var keys = ProviderClients.PublicKeys(client.Id, parsed).Select(j => EcKey.FromJwk(j, needPrivate: false)).ToList();
                            cached = (now, keys);
                            fetchedKeys[client.Id] = cached;
                            have = true;
                        }
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or Runtime.KScriptException or FormatException or System.Security.Cryptography.CryptographicException or IOException)
                    {
                        // Keep whatever was fetched before; the assertion fails if none of it fits.
                    }
                }
                return have ? cached.Keys : new List<EcKey>();
            }
        }

        private static readonly HttpClient Http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) })
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 64 * 1024,
        };

        private static string Fetch(string uri)
        {
            using var response = Http.GetAsync(uri).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
            return response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        }

        /// <summary>
        /// Whether every address a host has is on the public internet: a key address that resolves to this machine or
        /// its network would let the clients file point the server at itself.
        /// </summary>
        private static bool PublicAddress(Uri uri)
        {
            IPAddress[] addresses = IPAddress.TryParse(uri.Host, out IPAddress literal) ? new[] { literal } : Dns.GetHostAddresses(uri.Host);
            return addresses.Length > 0 && addresses.All(a => !Private(a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a));
        }

        private static bool Private(IPAddress address)
        {
            if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return true;
            byte[] b = address.GetAddressBytes();
            if (b.Length == 4)
                return b[0] == 10 || b[0] == 0 || (b[0] == 172 && (b[1] & 0xF0) == 16) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) ||
                    (b[0] == 100 && (b[1] & 0xC0) == 64) || b[0] >= 224;
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || (b[0] & 0xFE) == 0xFC;
        }

        #endregion
    }
}

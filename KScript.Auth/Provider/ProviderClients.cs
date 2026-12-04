using KScript.Runtime;

namespace KScript.Auth.Provider
{
    /// <summary>One app that may sign people in with the provider: an entry of the clients file.</summary>
    public sealed class ProviderClient
    {
        public string Id { get; init; }
        public string Name { get; init; }
        public List<string> RedirectUris { get; init; } = new List<string>();
        public List<string> PostLogoutRedirectUris { get; init; } = new List<string>();

        /// <summary>client_secret_basic, client_secret_post or private_key_jwt.</summary>
        public string AuthMethod { get; init; }

        /// <summary>The shared secret, for the client_secret_* methods; read from the environment variable the entry names.</summary>
        public string Secret { get; init; }

        /// <summary>The app's public keys, for private_key_jwt: given in the file, or fetched from <see cref="JwksUri"/>.</summary>
        public List<Dictionary<string, object>> Jwks { get; init; }

        public string JwksUri { get; init; }

        /// <summary>Where the app takes a signed notice that an account was deleted (a Security Event Token, RFC 8417 and 8935).</summary>
        public string AccountDeletionUri { get; init; }

        /// <summary>Where the app answers which subscriptions someone has with it, asked before their account is deleted.</summary>
        public string SubscriptionsUri { get; init; }

        /// <summary>The account can't be deleted while the app reports a subscription that still renews.</summary>
        public bool BlockDeletionWithSubscriptions { get; init; }

        /// <summary>Where the app answers with a copy of what it holds about someone, for their data download.</summary>
        public string DataExportUri { get; init; }

        public IEnumerable<string> Origins => RedirectUris.Concat(PostLogoutRedirectUris).Select(u => new Uri(u).GetLeftPart(UriPartial.Authority)).Distinct();
    }

    /// <summary>
    /// The clients file: a JSON list of apps, each with client_id, client_name, redirect_uris and
    /// post_logout_redirect_uris, and how it proves itself at the token endpoint: client_secret_env (the
    /// environment variable holding its secret, never the secret itself), or jwks / jwks_uri (its public keys,
    /// for private_key_jwt). Read when the server starts, and checked so a mistake fails then, not at a sign-in.
    /// </summary>
    public static class ProviderClients
    {
        public static Dictionary<string, ProviderClient> Load(string path, bool localIssuer, Func<string, string> environment)
        {
            if (!File.Exists(path)) throw new KScriptException($"The provider's clients file {path} isn't there. List the apps that sign in here in it.", ErrorTypes.Config);
            object parsed;
            try { parsed = Values.ParseJson(File.ReadAllText(path)); }
            catch (KScriptException ex) { throw new KScriptException($"{path} isn't valid JSON: {ex.Message}", ErrorTypes.Config); }
            if (parsed is not List<object> entries) throw new KScriptException($"{path} must hold a JSON list of clients.", ErrorTypes.Config);
            var clients = new Dictionary<string, ProviderClient>(StringComparer.Ordinal);
            foreach (object item in entries)
            {
                var client = Read(item as Dictionary<string, object> ?? throw new KScriptException($"{path}: each client must be an object.", ErrorTypes.Config), localIssuer, environment);
                if (!clients.TryAdd(client.Id, client)) throw new KScriptException($"client {client.Id} is listed twice.", ErrorTypes.Config);
            }
            return clients;
        }

        private static KScriptException Bad(string id, string message) => new KScriptException($"client {id}: {message}", ErrorTypes.Config);

        private static List<string> Strings(Dictionary<string, object> entry, string field, string id)
        {
            if (entry.GetValueOrDefault(field) is not List<object> list || list.Any(v => v is not string)) throw Bad(id, $"{field} must be a list of addresses.");
            return list.Cast<string>().ToList();
        }

        private static bool Http(Uri uri, bool localIssuer) => uri.Scheme == Uri.UriSchemeHttps || (localIssuer && uri.Scheme == Uri.UriSchemeHttp);

        /// <summary>https (http too while the issuer itself is local), and on one of the client's own origins.</summary>
        private static string OwnUri(Dictionary<string, object> entry, string field, string id, List<string> redirects, bool localIssuer)
        {
            if (entry.GetValueOrDefault(field) is not string text) return null;
            if (!Uri.TryCreate(text, UriKind.Absolute, out Uri uri) || !Http(uri, localIssuer)) throw Bad(id, $"{field} must be https.");
            if (!redirects.Any(r => Uri.TryCreate(r, UriKind.Absolute, out Uri ru) && ru.GetLeftPart(UriPartial.Authority) == uri.GetLeftPart(UriPartial.Authority)))
                throw Bad(id, $"{field} must be on the same origin as a redirect_uri.");
            return uri.ToString();
        }

        private static ProviderClient Read(Dictionary<string, object> e, bool localIssuer, Func<string, string> environment)
        {
            string id = e.GetValueOrDefault("client_id") as string;
            if (string.IsNullOrEmpty(id)) throw new KScriptException("Each client needs a client_id.", ErrorTypes.Config);
            var redirects = Strings(e, "redirect_uris", id);
            if (redirects.Count == 0) throw Bad(id, "redirect_uris must list at least one address.");
            var logouts = e.ContainsKey("post_logout_redirect_uris") ? Strings(e, "post_logout_redirect_uris", id) : new List<string>();
            foreach (string uri in redirects.Concat(logouts))
            {
                if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri parsed) || parsed.Fragment.Length > 0)
                    throw Bad(id, $"{uri} isn't an absolute address without a #fragment.");
            }

            bool keyed = e.ContainsKey("jwks") || e.ContainsKey("jwks_uri");
            string method = e.GetValueOrDefault("token_endpoint_auth_method") as string ?? (keyed ? "private_key_jwt" : "client_secret_basic");
            if (method is not ("client_secret_basic" or "client_secret_post" or "private_key_jwt"))
                throw Bad(id, "token_endpoint_auth_method must be client_secret_basic, client_secret_post or private_key_jwt.");
            string secret = null, jwksUri = null;
            List<Dictionary<string, object>> jwks = null;
            if (method == "private_key_jwt")
            {
                if (e.ContainsKey("client_secret_env")) throw Bad(id, "private_key_jwt takes jwks or jwks_uri, not client_secret_env.");
                if (e.ContainsKey("jwks") && e.ContainsKey("jwks_uri")) throw Bad(id, "give jwks or jwks_uri, not both.");
                if (!keyed) throw Bad(id, "private_key_jwt needs jwks or jwks_uri.");
                jwksUri = OwnUri(e, "jwks_uri", id, redirects, localIssuer);
                if (jwksUri == null) jwks = PublicKeys(id, e.GetValueOrDefault("jwks"));
            }
            else
            {
                if (keyed) throw Bad(id, "jwks and jwks_uri only go with private_key_jwt.");
                string env = e.GetValueOrDefault("client_secret_env") as string;
                secret = env == null ? null : environment(env);
                if (secret == null || secret.Length < 32)
                    throw Bad(id, $"the environment variable {env ?? "(client_secret_env)"} must hold a secret of at least 32 characters.");
            }
            string subscriptionsUri = OwnUri(e, "subscriptions_uri", id, redirects, localIssuer);
            if (e.ContainsKey("block_deletion_with_subscriptions") && e["block_deletion_with_subscriptions"] is not bool)
                throw Bad(id, "block_deletion_with_subscriptions must be true or false.");
            bool blocking = e.GetValueOrDefault("block_deletion_with_subscriptions") is true;
            if (blocking && subscriptionsUri == null) throw Bad(id, "block_deletion_with_subscriptions needs a subscriptions_uri.");
            return new ProviderClient
            {
                Id = id,
                Name = e.GetValueOrDefault("client_name") as string ?? id,
                RedirectUris = redirects,
                PostLogoutRedirectUris = logouts,
                AuthMethod = method,
                Secret = secret,
                Jwks = jwks,
                JwksUri = jwksUri,
                AccountDeletionUri = OwnUri(e, "account_deletion_uri", id, redirects, localIssuer),
                SubscriptionsUri = subscriptionsUri,
                BlockDeletionWithSubscriptions = blocking,
                DataExportUri = OwnUri(e, "data_export_uri", id, redirects, localIssuer),
            };
        }

        /// <summary>A client's keys must be public EC P-256 with a kid: a private key in the file would be a leak.</summary>
        internal static List<Dictionary<string, object>> PublicKeys(string id, object jwks)
        {
            if (jwks is not Dictionary<string, object> set || set.GetValueOrDefault("keys") is not List<object> keys || keys.Count == 0)
                throw Bad(id, "jwks must hold at least one key.");
            var result = new List<Dictionary<string, object>>();
            foreach (object k in keys)
            {
                if (k is not Dictionary<string, object> key || key.GetValueOrDefault("kty") as string != "EC" || key.GetValueOrDefault("crv") as string != "P-256" ||
                    key.GetValueOrDefault("kid") is not string || key.GetValueOrDefault("x") is not string || key.GetValueOrDefault("y") is not string)
                    throw Bad(id, "jwks keys must be EC P-256 with a kid.");
                if (key.ContainsKey("d")) throw Bad(id, "jwks holds a PRIVATE key; give only the public half.");
                result.Add(key);
            }
            return result;
        }
    }
}

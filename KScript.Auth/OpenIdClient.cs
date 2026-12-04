using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using KScript.Projects;
using KScript.Runtime;

namespace KScript.Auth
{
    /// <summary>
    /// Signing people in with another site's account: the app as an OpenID Connect client (http.auth.sign_in_with).
    /// It sends the browser to the provider with a fresh state, nonce and PKCE verifier kept in the session, swaps the
    /// code it comes back with for an ID token from the app's server, and checks that token's signature (ES256, from
    /// the provider's JWKS), issuer, audience, times and nonce. It also checks the signed notices (RFC 8417 security
    /// event tokens) the provider posts when an account is deleted.
    /// </summary>
    internal sealed class OpenIdClient
    {
        /// <summary>RISC: the account is gone for good.</summary>
        public const string AccountPurged = "https://schemas.openid.net/secevent/risc/event-type/account-purged";

        /// <summary>SSF: the provider checking the address works. Checked like a real notice; it deletes nothing.</summary>
        public const string Verification = "https://schemas.openid.net/secevent/ssf/event-type/verification";

        private const string PendingKey = "_openid";
        private const double ClockSkew = 60, NoticeMaxAge = 600, DiscoveryLifetime = 60 * 60, KeyRefetchGap = 60;

        /// <summary>The transport, replaced by tests. Redirects are never followed: a provider answers in place.</summary>
        internal static HttpMessageHandler Handler { get; set; }

        private static readonly ConcurrentDictionary<string, OpenIdClient> Clients = new ConcurrentDictionary<string, OpenIdClient>();

        private readonly SignInWithSettings settings;
        private readonly object gate = new object();
        private (double At, Dictionary<string, object> Document) discovery;
        private (double At, List<EcKey> Keys) keys;

        private OpenIdClient(SignInWithSettings settings) => this.settings = settings;

        /// <summary>The app's client, or an error saying how to set one up.</summary>
        public static OpenIdClient For(AuthApp app)
        {
            SignInWithSettings s = app.Settings.SignInWith
                ?? throw new KScriptException("The app doesn't sign people in with another site: set http.auth.sign_in_with in kscript.json (issuer, client_id, redirect_uri).", ErrorTypes.Config);
            if (s.Issuer == null || string.IsNullOrWhiteSpace(s.ClientId) || s.RedirectUri == null)
                throw new KScriptException("http.auth.sign_in_with needs issuer, client_id and redirect_uri.", ErrorTypes.Config);
            string key = string.Join("\n", s.Issuer, s.ClientId, s.SecretEnv, s.RedirectUri, s.LogoutRedirectUri, string.Join(" ", s.Scopes), s.Lifetime);
            return Clients.GetOrAdd(key, _ => new OpenIdClient(s));
        }

        /// <summary>Forgets every client's discovery and keys, for tests.</summary>
        internal static void Reset() => Clients.Clear();

        private static double Now() => AuthApp.Now();

        #region Signing in

        /// <summary>
        /// Starts a sign-in: keeps a fresh state, nonce and PKCE verifier in the session, with where to go afterwards,
        /// and gives the provider's address to send the browser to.
        /// </summary>
        public string Start(AuthRequest auth, string returnTo, Dictionary<string, object> extra)
        {
            Dictionary<string, object> doc = Discovery();
            string endpoint = Endpoint(doc, "authorization_endpoint");
            string state = AuthApp.NewSecret(), nonce = AuthApp.NewSecret(), verifier = AuthApp.NewSecret();
            auth.Put(PendingKey, new Dictionary<string, object>
            {
                ["state"] = state, ["nonce"] = nonce, ["verifier"] = verifier, ["return_to"] = SafePath(returnTo), ["expires"] = Now() + settings.Lifetime,
            });
            var query = new List<KeyValuePair<string, string>>
            {
                new("response_type", "code"), new("client_id", settings.ClientId), new("redirect_uri", settings.RedirectUri),
                new("scope", string.Join(" ", new[] { "openid" }.Concat(settings.Scopes))), new("state", state), new("nonce", nonce),
                new("code_challenge", Jose.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))), new("code_challenge_method", "S256"),
            };
            foreach (var kv in extra ?? new Dictionary<string, object>())
            {
                if (kv.Value == null || kv.Key is "response_type" or "client_id" or "redirect_uri" or "scope" or "state" or "nonce" or "code_challenge" or "code_challenge_method") continue;
                query.Add(new(kv.Key, Values.ToStr(kv.Value)));
            }
            return endpoint + (endpoint.Contains('?') ? "&" : "?") + string.Join("&", query.Select(q => Uri.EscapeDataString(q.Key) + "=" + Uri.EscapeDataString(q.Value)));
        }

        /// <summary>
        /// Finishes a sign-in on the callback: the outcome as a map. status is signed_in (with sub, name, email and
        /// claims), declined (the person said no at the provider), expired (no sign-in this browser started is
        /// waiting, or it took too long) or failed (anything that didn't check out, with error saying what). return_to
        /// is where the sign-in started, always a path on this site.
        /// </summary>
        public Dictionary<string, object> Finish(AuthRequest auth)
        {
            var pending = auth.Get(PendingKey) as Dictionary<string, object>;
            if (pending != null) auth.Forget(PendingKey);
            Dictionary<string, object> query = auth.Request.GetValueOrDefault("query") as Dictionary<string, object> ?? new Dictionary<string, object>();
            string Query(string name) => AuthApp.Text(query.GetValueOrDefault(name));
            string returnTo = pending?.GetValueOrDefault("return_to") as string ?? "/";
            Dictionary<string, object> Outcome(string status, string error = null, Dictionary<string, object> claims = null) => new Dictionary<string, object>
            {
                ["status"] = status, ["return_to"] = returnTo, ["error"] = error,
                ["sub"] = claims?.GetValueOrDefault("sub"), ["name"] = claims?.GetValueOrDefault("name") as string,
                ["email"] = claims?.GetValueOrDefault("email") as string, ["claims"] = claims,
            };
            if (pending == null || pending.GetValueOrDefault("expires") is not double expires || expires <= Now()) return Outcome("expired");
            if (!FixedEquals(Query("state"), pending.GetValueOrDefault("state") as string)) return Outcome("failed", "state_mismatch");
            if (Query("error") is string error) return Outcome(error == "access_denied" ? "declined" : "failed", error);
            if (Query("code") is not { Length: > 0 } code) return Outcome("failed", "no_code");
            try
            {
                Dictionary<string, object> doc = Discovery();
                Dictionary<string, object> tokens = Exchange(doc, code, (string)pending["verifier"]);
                if (tokens.GetValueOrDefault("id_token") is not string idToken) return Outcome("failed", "no_id_token");
                Dictionary<string, object> claims = Verified(doc, idToken, "JWT", out string problem);
                if (claims == null) return Outcome("failed", problem);
                if (!FixedEquals(claims.GetValueOrDefault("nonce") as string, pending.GetValueOrDefault("nonce") as string)) return Outcome("failed", "nonce_mismatch");
                if (claims.GetValueOrDefault("exp") is not double exp || exp + ClockSkew <= Now()) return Outcome("failed", "id_token_expired");
                if (claims.GetValueOrDefault("sub") is not string { Length: > 0 }) return Outcome("failed", "no_sub");
                return Outcome("signed_in", null, claims);
            }
            catch (ProviderUnavailable ex)
            {
                return Outcome("failed", ex.Message);
            }
        }

        /// <summary>The provider's sign-out address (end_session_endpoint), or null when it has none.</summary>
        public string LogoutUrl(string idTokenHint)
        {
            if (Discovery().GetValueOrDefault("end_session_endpoint") is not string endpoint || !Secure(endpoint)) return null;
            var query = new List<string> { "client_id=" + Uri.EscapeDataString(settings.ClientId) };
            if (settings.LogoutRedirectUri != null) query.Add("post_logout_redirect_uri=" + Uri.EscapeDataString(settings.LogoutRedirectUri));
            if (!string.IsNullOrEmpty(idTokenHint)) query.Add("id_token_hint=" + Uri.EscapeDataString(idTokenHint));
            return endpoint + (endpoint.Contains('?') ? "&" : "?") + string.Join("&", query);
        }

        #endregion

        #region Notices

        /// <summary>
        /// Checks a security event token the provider posted: its signature, typ secevent+jwt, issuer, that it is for
        /// this app alone, that it is recent and can't be an ID token, and that it carries one event. Gives event
        /// (purged, with sub, the account that is gone; or verification, the provider's dry run) and error null, or
        /// error (invalid_request, authentication_failed, invalid_issuer or invalid_audience) and description.
        /// </summary>
        public Dictionary<string, object> Notice(string body)
        {
            static Dictionary<string, object> Refused(string error, string description) =>
                new Dictionary<string, object> { ["event"] = null, ["sub"] = null, ["error"] = error, ["description"] = description };
            body = body?.Trim();
            if (string.IsNullOrEmpty(body) || Jose.Read(body) == null) return Refused("invalid_request", "Expected a signed security event token.");
            Dictionary<string, object> doc;
            try { doc = Discovery(); }
            catch (ProviderUnavailable) { throw new KScriptException("The sign-in provider couldn't be reached to check the notice.", ErrorTypes.Network); }
            Dictionary<string, object> claims;
            try { claims = Verified(doc, body, "secevent+jwt", out string problem); }
            catch (ProviderUnavailable) { throw new KScriptException("The sign-in provider's keys couldn't be fetched to check the notice.", ErrorTypes.Network); }
            if (claims == null) return Refused("authentication_failed", "The notice is not signed by the provider.");
            if (claims.GetValueOrDefault("iss") as string != Issuer(doc)) return Refused("invalid_issuer", "The notice is from another issuer.");
            List<object> audience = claims.GetValueOrDefault("aud") switch { string one => new List<object> { one }, List<object> many => many, _ => new List<object>() };
            if (audience.Count != 1 || audience[0] as string != settings.ClientId) return Refused("invalid_audience", "The notice is for another app.");
            if (claims.GetValueOrDefault("iat") is not double iat || Math.Abs(Now() - iat) > NoticeMaxAge) return Refused("invalid_request", "The notice is too old.");
            if (claims.ContainsKey("nonce") || claims.ContainsKey("exp")) return Refused("invalid_request", "Not a security event token.");
            if (claims.GetValueOrDefault("events") is not Dictionary<string, object> events || events.Count != 1) return Refused("invalid_request", "The notice must carry exactly one event.");
            string type = events.Keys.First();
            if (type == Verification) return new Dictionary<string, object> { ["event"] = "verification", ["sub"] = null, ["error"] = null, ["description"] = null };
            if (type != AccountPurged) return Refused("invalid_request", "Unknown event.");
            if (claims.GetValueOrDefault("sub_id") is not Dictionary<string, object> subject || subject.GetValueOrDefault("format") as string != "iss_sub"
                || subject.GetValueOrDefault("iss") as string != Issuer(doc) || subject.GetValueOrDefault("sub") is not string { Length: > 0 } sub)
                return Refused("invalid_request", "The notice does not name an account of this issuer.");
            return new Dictionary<string, object> { ["event"] = "purged", ["sub"] = sub, ["error"] = null, ["description"] = null };
        }


        /// <summary>The questions a provider asks an app about one person, by the typ it signs them with.</summary>
        private static readonly Dictionary<string, string> Questions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["data-export-query+jwt"] = "data_export",
            ["subscriptions-query+jwt"] = "subscriptions",
        };

        /// <summary>The longest a question may have been signed for: they last a minute, so two allows for clocks.</summary>
        private const double QuestionMaxAge = 120;

        /// <summary>
        /// Checks a question the provider posted about one person (application/jwt): a data-export-query+jwt (what do
        /// you hold about them?) or a subscriptions-query+jwt (what are they subscribed to?). Its signature, issuer,
        /// that it is for this app alone, that it hasn't run out and was signed in the last two minutes, and that it
        /// names an account of the provider. Gives question (data_export or subscriptions) and sub, and error null; or
        /// error (invalid_request, authentication_failed, invalid_issuer or invalid_audience) and description.
        /// </summary>
        public Dictionary<string, object> Question(string body)
        {
            static Dictionary<string, object> Refused(string error, string description) =>
                new Dictionary<string, object> { ["question"] = null, ["sub"] = null, ["error"] = error, ["description"] = description };
            body = body?.Trim();
            if (string.IsNullOrEmpty(body) || Jose.Read(body) is not { } read) return Refused("invalid_request", "Expected a signed question.");
            string typ = (read.Header.GetValueOrDefault("typ") as string ?? string.Empty);
            if (typ.StartsWith("application/", StringComparison.OrdinalIgnoreCase)) typ = typ["application/".Length..];
            if (!Questions.TryGetValue(typ, out string question)) return Refused("invalid_request", "Not a question this app answers.");
            Dictionary<string, object> doc;
            Dictionary<string, object> claims;
            try
            {
                doc = Discovery();
                claims = Verified(doc, body, typ, out _);
            }
            catch (ProviderUnavailable) { throw new KScriptException("The sign-in provider couldn't be reached to check the question.", ErrorTypes.Network); }
            if (claims == null) return Refused("authentication_failed", "The question is not signed by the provider.");
            if (claims.GetValueOrDefault("iss") as string != Issuer(doc)) return Refused("invalid_issuer", "The question is from another issuer.");
            List<object> audience = claims.GetValueOrDefault("aud") switch { string one => new List<object> { one }, List<object> many => many, _ => new List<object>() };
            if (audience.Count != 1 || audience[0] as string != settings.ClientId) return Refused("invalid_audience", "The question is for another app.");
            if (claims.GetValueOrDefault("exp") is not double exp || exp + ClockSkew <= Now()) return Refused("authentication_failed", "The question has run out.");
            if (claims.GetValueOrDefault("iat") is not double iat || Now() - iat > QuestionMaxAge || iat > Now() + ClockSkew) return Refused("authentication_failed", "The question is too old.");
            if (claims.ContainsKey("nonce") || claims.ContainsKey("events")) return Refused("invalid_request", "Not a question.");
            if (claims.GetValueOrDefault("sub_id") is not Dictionary<string, object> subject || subject.GetValueOrDefault("format") as string != "iss_sub"
                || subject.GetValueOrDefault("iss") as string != Issuer(doc) || subject.GetValueOrDefault("sub") is not string { Length: > 0 } sub)
                return Refused("invalid_request", "The question does not name an account of this issuer.");
            return new Dictionary<string, object> { ["question"] = question, ["sub"] = sub, ["error"] = null, ["description"] = null };
        }

        #endregion

        #region Provider

        /// <summary>The provider can't be reached, or answered with something that isn't what OpenID Connect says.</summary>
        private sealed class ProviderUnavailable : Exception
        {
            public ProviderUnavailable(string code) : base(code) { }
        }

        private static HttpClient http;

        private static HttpClient Http
        {
            get
            {
                if (Handler != null) return new HttpClient(Handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(10) };
                return http ??= new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) })
                {
                    Timeout = TimeSpan.FromSeconds(10),
                    MaxResponseContentBufferSize = 256 * 1024,
                };
            }
        }

        /// <summary>https, or http to this machine (a provider run locally while developing).</summary>
        private static bool Secure(string address) =>
            Uri.TryCreate(address, UriKind.Absolute, out Uri uri) && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));

        /// <summary>The issuer exactly as discovery spells it (Discovery has checked it is the configured one).</summary>
        private static string Issuer(Dictionary<string, object> doc) => (string)doc["issuer"];

        private static string Endpoint(Dictionary<string, object> doc, string name) =>
            doc.GetValueOrDefault(name) is string address && Secure(address) ? address : throw new ProviderUnavailable("no_" + name);

        private static Dictionary<string, object> GetJson(string address, string what)
        {
            try
            {
                using HttpResponseMessage response = Http.GetAsync(address).GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode) throw new ProviderUnavailable(what + "_unavailable");
                return Values.ParseJson(response.Content.ReadAsStringAsync().GetAwaiter().GetResult()) as Dictionary<string, object>
                    ?? throw new ProviderUnavailable(what + "_invalid");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or KScriptException or IOException)
            {
                throw new ProviderUnavailable(what + "_unavailable");
            }
        }

        /// <summary>The provider's discovery document, fetched once an hour. Its issuer must be the one configured.</summary>
        private Dictionary<string, object> Discovery()
        {
            lock (gate)
            {
                if (discovery.Document != null && Now() - discovery.At < DiscoveryLifetime) return discovery.Document;
            }
            if (!Secure(settings.Issuer)) throw new ProviderUnavailable("issuer_not_https");
            Dictionary<string, object> doc = GetJson(settings.Issuer + "/.well-known/openid-configuration", "discovery");
            if ((doc.GetValueOrDefault("issuer") as string)?.TrimEnd('/') != settings.Issuer) throw new ProviderUnavailable("issuer_mismatch");
            lock (gate)
            {
                discovery = (Now(), doc);
                return doc;
            }
        }

        /// <summary>The provider's signing keys, fetched again when a token names one it hasn't seen (at most once a minute).</summary>
        private List<EcKey> Keys(Dictionary<string, object> doc, string kid)
        {
            lock (gate)
            {
                bool known = keys.Keys != null && (kid == null || keys.Keys.Any(k => k.Kid == kid));
                if (keys.Keys != null && (known || Now() - keys.At < KeyRefetchGap) && Now() - keys.At < DiscoveryLifetime) return keys.Keys;
            }
            Dictionary<string, object> set = GetJson(Endpoint(doc, "jwks_uri"), "jwks");
            var fetched = new List<EcKey>();
            foreach (object item in set.GetValueOrDefault("keys") as List<object> ?? new List<object>())
            {
                if (item is not Dictionary<string, object> jwk || jwk.GetValueOrDefault("use") is string use && use != "sig") continue;
                try { fetched.Add(EcKey.FromJwk(jwk, needPrivate: false)); }
                catch (Exception ex) when (ex is FormatException or CryptographicException) { }
            }
            lock (gate)
            {
                keys = (Now(), fetched);
                return fetched;
            }
        }

        /// <summary>The token's claims when it is ES256, of the given typ, and signed by one of the provider's keys; else null with why.</summary>
        private Dictionary<string, object> Verified(Dictionary<string, object> doc, string jws, string typ, out string problem)
        {
            problem = "id_token_invalid";
            if (Jose.Read(jws) is not { } read) return null;
            string headerTyp = read.Header.GetValueOrDefault("typ") as string;
            if (typ == "JWT" ? headerTyp is not (null or "JWT") : !string.Equals(headerTyp, typ, StringComparison.OrdinalIgnoreCase) && !string.Equals(headerTyp, "application/" + typ, StringComparison.OrdinalIgnoreCase))
            {
                problem = "wrong_token_type";
                return null;
            }
            string kid = read.Header.GetValueOrDefault("kid") as string;
            List<EcKey> candidates = Keys(doc, kid).Where(k => kid == null || k.Kid == null || k.Kid == kid).ToList();
            if (!candidates.Any(k => Jose.Verify(jws, k)))
            {
                problem = "bad_signature";
                return null;
            }
            Dictionary<string, object> claims = read.Claims;
            if (typ != "JWT") return claims;
            if (claims.GetValueOrDefault("iss") as string != Issuer(doc))
            {
                problem = "wrong_issuer";
                return null;
            }
            List<object> audience = claims.GetValueOrDefault("aud") switch { string one => new List<object> { one }, List<object> many => many, _ => new List<object>() };
            if (!audience.Contains(settings.ClientId) || (audience.Count > 1 && claims.GetValueOrDefault("azp") as string != settings.ClientId))
            {
                problem = "wrong_audience";
                return null;
            }
            if (claims.GetValueOrDefault("iat") is double iat && iat > Now() + ClockSkew)
            {
                problem = "issued_in_future";
                return null;
            }
            return claims;
        }

        /// <summary>Swaps the code for tokens at the token endpoint, proving the app with its secret (client_secret_basic).</summary>
        private Dictionary<string, object> Exchange(Dictionary<string, object> doc, string code, string verifier)
        {
            string secret = Environment.GetEnvironmentVariable(settings.SecretEnv);
            if (string.IsNullOrEmpty(secret))
                throw new KScriptException($"The environment variable {settings.SecretEnv} is empty: it must hold the app's client secret for http.auth.sign_in_with.", ErrorTypes.Config);
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(doc, "token_endpoint"))
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = settings.RedirectUri, ["code_verifier"] = verifier,
                }),
            };
            // RFC 6749 2.3.1: both halves are form-encoded before they are joined.
            string pair = Uri.EscapeDataString(settings.ClientId) + ":" + Uri.EscapeDataString(secret);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(pair)));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            try
            {
                using HttpResponseMessage response = Http.SendAsync(request).GetAwaiter().GetResult();
                string text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode)
                {
                    string error = null;
                    try { error = (Values.ParseJson(text) as Dictionary<string, object>)?.GetValueOrDefault("error") as string; }
                    catch (KScriptException) { }
                    throw new ProviderUnavailable(error is { Length: > 0 and < 64 } ? error : "token_request_failed");
                }
                return Values.ParseJson(text) as Dictionary<string, object> ?? throw new ProviderUnavailable("token_response_invalid");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or KScriptException or IOException)
            {
                throw new ProviderUnavailable("token_request_failed");
            }
        }

        #endregion

        /// <summary>Only a path on this site: anything that could leave it (//host, \, a scheme, control characters) is /.</summary>
        internal static string SafePath(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw[0] != '/' || raw.StartsWith("//", StringComparison.Ordinal) || raw.Contains('\\') || raw.Any(char.IsControl)) return "/";
            if (!Uri.TryCreate(new Uri("https://x.invalid"), raw, out Uri uri) || uri.Host != "x.invalid" || uri.AbsolutePath.StartsWith("//", StringComparison.Ordinal)) return "/";
            return uri.PathAndQuery;
        }

        private static bool FixedEquals(string a, string b) =>
            a != null && b != null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
    }
}

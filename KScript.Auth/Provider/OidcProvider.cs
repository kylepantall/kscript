using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

using KScript.Projects;
using KScript.Runtime;

namespace KScript.Auth.Provider
{
    /// <summary>
    /// What the provider answers a request with: a redirect, JSON, or one of the app's pages (rendered by the HTTP
    /// layer with the given values). Cookies are whole Set-Cookie headers.
    /// </summary>
    public sealed class ProviderAnswer
    {
        public int Status { get; init; } = 200;
        public string Location { get; init; }
        public object Json { get; init; }
        public string Html { get; init; }
        public string Text { get; init; }

        /// <summary>A page file of the site to render, with these values.</summary>
        public string Page { get; init; }
        public Dictionary<string, object> Values { get; init; }

        public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<string> Cookies { get; } = new List<string>();
    }

    /// <summary>
    /// The app as an OpenID provider (OpenID Connect Core 1.0, code flow only): other apps send people to /auth, the
    /// app's own pages sign them in and ask their consent, and the apps swap the code they get back at /token for an
    /// ES256 ID token and an access token for /me. There are no refresh tokens, implicit or hybrid flows, dynamic
    /// registration or request objects: what is left is the part every app needs, with PKCE (S256) required.
    /// The signed-in person is KScript.Auth's session user, so signing in here signs in to the app's own pages too.
    /// </summary>
    public sealed partial class OidcProvider
    {
        public const string Discovery = "/.well-known/openid-configuration", Jwks = "/jwks", Authorize = "/auth", Token = "/token",
            Revocation = "/token/revocation", UserInfo = "/me", EndSession = "/session/end", EndSessionConfirm = "/session/end/confirm",
            EndSessionSuccess = "/session/end/success";

        private static readonly string[] Paths = { Discovery, Jwks, Authorize, Token, Revocation, UserInfo, EndSession, EndSessionConfirm, EndSessionSuccess };

        /// <summary>How long a client assertion's jti is remembered, at most, and how much clocks may disagree.</summary>
        private const double ClockSkew = 15, MaxAssertionLifetime = 60 * 60;

        private readonly AuthApp app;
        private readonly ProviderSettings settings;
        private readonly List<EcKey> keys;
        private readonly Dictionary<string, ProviderClient> clients;
        private readonly bool secure;

        private OidcProvider(AuthApp app)
        {
            this.app = app;
            settings = app.Settings.Provider;
            Issuer = (settings.Issuer ?? app.Settings.PasskeyOrigin)?.TrimEnd('/')
                ?? throw new KScriptException("http.auth.provider needs an issuer: its public origin, such as https://accounts.example.com (or set http.auth.passkey_origin).", ErrorTypes.Config);
            if (!Uri.TryCreate(Issuer, UriKind.Absolute, out Uri issuer) || issuer.PathAndQuery != "/" || issuer.Fragment.Length > 0)
                throw new KScriptException("http.auth.provider.issuer must be an origin, such as https://accounts.example.com.", ErrorTypes.Config);
            secure = issuer.Scheme == Uri.UriSchemeHttps;
            if (!secure && !issuer.IsLoopback) throw new KScriptException("http.auth.provider.issuer must be https (http only for localhost).", ErrorTypes.Config);
            keys = Jose.PrivateKeys(System.Environment.GetEnvironmentVariable(settings.KeysEnv), "The environment variable " + settings.KeysEnv);
            clients = ProviderClients.Load(Path.Combine(app.Root, settings.Clients), !secure, System.Environment.GetEnvironmentVariable);
            Interactions = app.Store("oidc_interactions");
            Codes = app.Store("oidc_codes");
            Tokens = app.Store("oidc_tokens");
            Grants = app.Store("oidc_grants");
            Logouts = app.Store("oidc_logouts");
            Assertions = app.Store("oidc_assertions");
            Notices = app.Store("oidc_notices");
        }

        private static readonly ConcurrentDictionary<AuthApp, OidcProvider> Providers = new ConcurrentDictionary<AuthApp, OidcProvider>();

        /// <summary>The app's provider, or null when http.auth.provider isn't set.</summary>
        public static OidcProvider For(AuthApp app) => app.Settings.Provider == null ? null : Providers.GetOrAdd(app, a => new OidcProvider(a));

        public string Issuer { get; }

        public IReadOnlyDictionary<string, ProviderClient> Clients => clients;

        internal RecordStore Interactions { get; }
        internal RecordStore Codes { get; }
        internal RecordStore Tokens { get; }
        internal RecordStore Grants { get; }
        internal RecordStore Logouts { get; }
        internal RecordStore Assertions { get; }
        internal RecordStore Notices { get; }

        /// <summary>True for the paths the provider answers.</summary>
        public static bool Handles(string path) => Paths.Contains(path) || (path.StartsWith(Authorize + "/", StringComparison.Ordinal) && path.IndexOf('/', Authorize.Length + 1) < 0);

        /// <summary>The origins of every client's addresses: where a page's forms may end up (CSP form-action).</summary>
        public IEnumerable<string> ClientOrigins => clients.Values.SelectMany(c => c.Origins).Distinct();

        #region Answering

        /// <summary>Answers a provider request. <paramref name="auth"/> is the request's sign-in state.</summary>
        public ProviderAnswer Handle(AuthRequest auth)
        {
            var request = auth.Request;
            string path = AuthApp.Text(request.GetValueOrDefault("path")) ?? "/";
            string method = AuthApp.Text(request.GetValueOrDefault("method")) ?? "GET";
            bool get = method is "GET" or "HEAD";
            Dictionary<string, object> input = get ? Map(request, "query") : Map(request, "form");
            try
            {
                return path switch
                {
                    Discovery when get => Json(DiscoveryDocument(), cache: true),
                    Jwks when get => Json(new Dictionary<string, object> { ["keys"] = keys.Select(k => (object)k.PublicJwk()).ToList() }, cache: true),
                    Authorize when get || method == "POST" => Authorization(auth, input),
                    Token when method == "POST" => TokenEndpoint(auth, input),
                    Revocation when method == "POST" => RevocationEndpoint(auth, input),
                    UserInfo when get || method == "POST" => UserInfoEndpoint(auth, input),
                    EndSession when get || method == "POST" => EndSessionStart(auth, input),
                    EndSessionConfirm when method == "POST" => EndSessionFinish(auth, input),
                    EndSessionSuccess when get => LoggedOut(Text(input, "client_id")),
                    _ when path.StartsWith(Authorize + "/", StringComparison.Ordinal) && get => Resume(auth, Uri.UnescapeDataString(path[(Authorize.Length + 1)..])),
                    _ => new ProviderAnswer { Status = 405, Text = "Method Not Allowed", Headers = { ["Allow"] = path == Token || path == Revocation || path == EndSessionConfirm ? "POST" : "GET, POST" } },
                };
            }
            catch (OidcError error)
            {
                return error.Answer;
            }
        }

        private static Dictionary<string, object> Map(Dictionary<string, object> request, string field) =>
            request.GetValueOrDefault(field) as Dictionary<string, object> ?? new Dictionary<string, object>();

        /// <summary>A parameter given once as text; a parameter given twice is a bad request (RFC 6749 3.1).</summary>
        private static string Text(Dictionary<string, object> input, string name)
        {
            object value = input.GetValueOrDefault(name);
            if (value is List<object>) throw new OidcError(BadRequest("invalid_request", $"'{name}' parameter must only be provided once"));
            string text = AuthApp.Text(value);
            return string.IsNullOrEmpty(text) ? null : text;
        }

        private static ProviderAnswer Json(object body, int status = 200, bool cache = false)
        {
            var answer = new ProviderAnswer { Status = status, Json = body };
            if (!cache) answer.Headers["Cache-Control"] = "no-store";
            return answer;
        }

        private static ProviderAnswer BadRequest(string error, string description, int status = 400) =>
            Json(new Dictionary<string, object> { ["error"] = error, ["error_description"] = description }, status);

        /// <summary>An error the provider answers with, thrown from deep in a flow.</summary>
        private sealed class OidcError : Exception
        {
            public OidcError(ProviderAnswer answer) : base("OpenID provider error") => Answer = answer;
            public ProviderAnswer Answer { get; }
        }

        /// <summary>The app's error page, for a request that can't go back to its app. Only the error's code reaches it.</summary>
        private ProviderAnswer ErrorPage(string code, int status = 400)
        {
            var answer = new ProviderAnswer { Status = status, Page = settings.ErrorPage, Values = new Dictionary<string, object> { ["code"] = code, ["status"] = (double)status } };
            answer.Headers["Cache-Control"] = "no-store";
            return answer;
        }

        private Dictionary<string, object> DiscoveryDocument()
        {
            var scopes = new List<object> { "openid" };
            scopes.AddRange(settings.Scopes.Keys);
            var claims = new List<object> { "sub", "amr" };
            claims.AddRange(settings.Scopes.Values.SelectMany(v => v).Distinct());
            var doc = new Dictionary<string, object>
            {
                ["issuer"] = Issuer,
                ["authorization_endpoint"] = Issuer + Authorize,
                ["token_endpoint"] = Issuer + Token,
                ["userinfo_endpoint"] = Issuer + UserInfo,
                ["jwks_uri"] = Issuer + Jwks,
                ["revocation_endpoint"] = Issuer + Revocation,
                ["end_session_endpoint"] = Issuer + EndSession,
                ["scopes_supported"] = scopes,
                ["claims_supported"] = claims,
                ["response_types_supported"] = new List<object> { "code" },
                ["response_modes_supported"] = new List<object> { "query" },
                ["grant_types_supported"] = new List<object> { "authorization_code" },
                ["subject_types_supported"] = new List<object> { "public" },
                ["code_challenge_methods_supported"] = new List<object> { "S256" },
                ["id_token_signing_alg_values_supported"] = new List<object> { "ES256" },
                ["token_endpoint_auth_methods_supported"] = new List<object> { "client_secret_basic", "client_secret_post", "private_key_jwt" },
                ["token_endpoint_auth_signing_alg_values_supported"] = new List<object> { "ES256" },
                ["claim_types_supported"] = new List<object> { "normal" },
                ["claims_parameter_supported"] = false,
                ["request_parameter_supported"] = false,
                ["request_uri_parameter_supported"] = false,
                ["authorization_response_iss_parameter_supported"] = true,
            };
            if (settings.UiLocales.Count > 0) doc["ui_locales_supported"] = settings.UiLocales.Cast<object>().ToList();
            return doc;
        }

        #endregion

        #region Cookies binding an interaction to its browser

        // An interaction is found by the uid in its URL, and works only in the browser holding this host-only
        // cookie: a sibling subdomain can set a Domain cookie, but never a __Host- one, so it can't plant someone
        // else's sign-in in a browser (theirs finished by the victim's passkey, or a finished one of the attacker's).
        private string BindingName(string uid) => (secure ? "__Host-" : string.Empty) + "ixb_" + uid;

        private static string BindingValue(string uid) => AppSecret.Sign("oidc-interaction", uid);

        private string BindingCookie(string uid, double maxAge) =>
            $"{BindingName(uid)}={(maxAge > 0 ? BindingValue(uid) : string.Empty)}; Path=/; HttpOnly; SameSite=Lax; Max-Age={(long)maxAge}" + (secure ? "; Secure" : string.Empty);

        private static readonly System.Text.RegularExpressions.Regex UidPattern = new("^[A-Za-z0-9_-]{10,64}$");

        private bool Holds(AuthRequest auth, string uid) =>
            uid != null && UidPattern.IsMatch(uid) && AppSecret.Verify("oidc-interaction", uid, Cookie(auth, BindingName(uid)));

        private static string Cookie(AuthRequest auth, string name) =>
            auth.Request.GetValueOrDefault("cookies") is Dictionary<string, object> cookies ? AuthApp.Text(cookies.GetValueOrDefault(name)) : null;

        #endregion

        internal static double Now() => AuthApp.Now();

        private static string NewId(int bytes = 32) => AuthApp.Base64Url(RandomNumberGenerator.GetBytes(bytes));

        private static bool Expired(Dictionary<string, object> record) => record.GetValueOrDefault("expires") is not double ends || ends <= Now();

        private static List<string> StringList(object value) => value is List<object> list ? list.Select(AuthApp.Text).ToList() : new List<string>();
    }
}

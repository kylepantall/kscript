using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

using KScript.Auth;
using KScript.Auth.Provider;
using KScript.Http;
using KScript.Pages;
using KScript.Projects;
using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// The app as an OpenID provider (http.auth.provider): the code flow with PKCE, consent kept per person, ES256 ID
/// tokens, apps that prove themselves with a secret or a signed assertion, sign-out, and account-deleted notices.
/// </summary>
public sealed class OidcProviderTests : IDisposable
{
    private const string Issuer = "https://accounts.example.test", Rp = "example.test";
    private const string AppId = "shop", Redirect = "https://shop.example.test/callback", AfterLogout = "https://shop.example.test/";
    private const string KeyAppId = "keyapp", KeyRedirect = "https://keys.example.test/callback";
    private static readonly string Secret = new('s', 40);

    private readonly string keysEnv = "KS_TEST_OIDC_KEYS_" + Guid.NewGuid().ToString("N")[..8];
    private readonly string secretEnv = "KS_TEST_OIDC_SECRET_" + Guid.NewGuid().ToString("N")[..8];
    private readonly ECDsa appKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly TempSite site;
    private readonly HttpApp app;

    public OidcProviderTests()
    {
        Environment.SetEnvironmentVariable(keysEnv, Jose.NewKeySet());
        Environment.SetEnvironmentVariable(secretEnv, Secret);
        var p = appKey.ExportParameters(false);
        var clients = new JsonArray
        {
            new JsonObject
            {
                ["client_id"] = AppId, ["client_name"] = "The Shop", ["client_secret_env"] = secretEnv,
                ["redirect_uris"] = new JsonArray(Redirect), ["post_logout_redirect_uris"] = new JsonArray(AfterLogout),
                ["account_deletion_uri"] = "https://shop.example.test/deleted",
                ["subscriptions_uri"] = "https://shop.example.test/subscriptions", ["block_deletion_with_subscriptions"] = true,
                ["data_export_uri"] = "https://shop.example.test/export",
            },
            new JsonObject
            {
                ["client_id"] = KeyAppId, ["client_name"] = "Key App", ["redirect_uris"] = new JsonArray(KeyRedirect),
                ["jwks"] = new JsonObject
                {
                    ["keys"] = new JsonArray(new JsonObject
                    {
                        ["kty"] = "EC", ["crv"] = "P-256", ["kid"] = "k1", ["x"] = Jose.Encode(p.Q.X), ["y"] = Jose.Encode(p.Q.Y),
                    }),
                },
            },
        };
        site = new TempSite(
            ("kscript.json", "{\"http\":{\"auth\":{\"folder\":\"_private\",\"passkey_origin\":\"" + Issuer + "\",\"passkey_rp_id\":\"" + Rp +
                "\",\"passkey_signup\":true,\"provider\":{\"keys_env\":\"" + keysEnv + "\",\"ui_locales\":[\"en-GB\",\"fr\"]}}}}"),
            ("clients.json", clients.ToJsonString()),
            ("_error.html", "<!doctype html><title>Error</title><p>Something went wrong: <code>{ $code }</code></p>"),
            ("_logout.html", "<!doctype html><title>Sign out</title>{! $form }<p>Sign out of { $client_name ?? 'this site' }?</p><button form=\"op.logoutForm\" name=\"logout\" value=\"yes\">Yes</button>"));
        var project = ProjectConfig.Load(Path.Combine(site.Root, "kscript.json"));
        Assert.Empty(project.Warnings);
        app = new HttpApp(site.Root, project);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(keysEnv, null);
        Environment.SetEnvironmentVariable(secretEnv, null);
        appKey.Dispose();
        site.Dispose();
    }

    private OidcProvider Provider => OidcProvider.For(app.Auth);

    /// <summary>A browser: it keeps the cookies it is sent, and sends them back.</summary>
    private sealed class Browser
    {
        private readonly OidcProviderTests test;
        public Browser(OidcProviderTests test) => this.test = test;
        public Dictionary<string, string> Cookies { get; } = new();

        public Dictionary<string, object> Request(string method, string url, Dictionary<string, object> form = null, Dictionary<string, object> headers = null, string body = null)
        {
            var uri = new Uri(new Uri(Issuer), url);
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query).ToDictionary(q => q.Key, q => (object)q.Value.ToString());
            return new Dictionary<string, object>
            {
                ["method"] = method, ["scheme"] = "https", ["path"] = uri.AbsolutePath, ["url"] = uri.PathAndQuery, ["query"] = query,
                ["form"] = form ?? new Dictionary<string, object>(), ["headers"] = headers ?? new Dictionary<string, object>(),
                ["cookies"] = Cookies.ToDictionary(c => c.Key, c => (object)c.Value), ["body"] = body ?? string.Empty,
            };
        }

        public PageResult Send(Dictionary<string, object> request)
        {
            PageResult result = test.app.Handle(request);
            Keep(result.Cookies);
            return result;
        }

        public PageResult Get(string url) => Send(Request("GET", url));

        public PageResult Post(string url, Dictionary<string, object> form, string origin = Issuer) =>
            Send(Request("POST", url, form, origin == null ? null : new Dictionary<string, object> { ["origin"] = origin }));

        public void Keep(IEnumerable<string> setCookies)
        {
            foreach (string cookie in setCookies)
            {
                string pair = cookie.Split(';')[0];
                int eq = pair.IndexOf('=');
                string name = pair[..eq], value = pair[(eq + 1)..];
                if (value.Length == 0 || cookie.Contains("Max-Age=0", StringComparison.OrdinalIgnoreCase) || cookie.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
                    Cookies.Remove(name);
                else Cookies[name] = value;
            }
        }

        /// <summary>One passkey step as the app's pages run it, with this browser's cookies.</summary>
        public string Passkey(string action, string step, string body)
        {
            var request = Request("POST", "/interaction/x", headers: new Dictionary<string, object> { ["origin"] = Issuer, ["content-type"] = "application/json" });
            var auth = AuthRequest.For(request, test.app.Auth);
            try { return Passkeys.Handle(auth, action, step, body); }
            finally { Keep(auth.Finish()); }
        }

        public AuthRequest Auth() => AuthRequest.For(Request("GET", "/"), test.app.Auth);
    }

    private static (string Verifier, string Challenge) Pkce()
    {
        string verifier = Jose.Encode(RandomNumberGenerator.GetBytes(32));
        return (verifier, Jose.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    private static string AuthorizeUrl(Dictionary<string, string> extra = null, string clientId = AppId, string redirect = Redirect)
    {
        var values = new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["redirect_uri"] = redirect, ["response_type"] = "code", ["scope"] = "openid profile", ["state"] = "st", ["nonce"] = "nn",
        };
        foreach (var kv in extra ?? new()) values[kv.Key] = kv.Value;
        return "/auth?" + string.Join('&', values.Where(kv => kv.Value != null).Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value)));
    }

    private static string Location(PageResult result) => result.Headers.TryGetValue("Location", out string l) ? l : null;

    private static Dictionary<string, string> QueryOf(string url) =>
        Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(url).Query).ToDictionary(q => q.Key, q => q.Value.ToString());

    /// <summary>Starts a sign-in and gives the interaction's uid and the PKCE verifier.</summary>
    private (string Uid, string Verifier) Start(Browser browser, Dictionary<string, string> extra = null, string clientId = AppId, string redirect = Redirect)
    {
        var (verifier, challenge) = Pkce();
        var all = new Dictionary<string, string> { ["code_challenge"] = challenge, ["code_challenge_method"] = "S256" };
        foreach (var kv in extra ?? new()) all[kv.Key] = kv.Value;
        PageResult result = browser.Get(AuthorizeUrl(all, clientId, redirect));
        Assert.Equal(303, result.Status);
        string location = Location(result);
        Assert.StartsWith("/interaction/", location);
        return (location["/interaction/".Length..], verifier);
    }

    /// <summary>Creates an account with a passkey in the browser, then gives the consent step's uid.</summary>
    private string SignUpAndReachConsent(Browser browser, SoftwareAuthenticator device, string uid, string name = "Ada")
    {
        Assert.Equal("login", Provider.Interaction(browser.Auth(), uid)["prompt"]);
        string options = browser.Passkey("signup", "options", $"{{\"name\":\"{name}\"}}");
        Assert.Contains("\"ok\":true", browser.Passkey("signup", "verify", device.Register(options)));
        PageResult resumed = browser.Get("/auth/" + uid);
        Assert.Equal(303, resumed.Status);
        string location = Location(resumed);
        Assert.StartsWith("/interaction/", location);
        string consent = location["/interaction/".Length..];
        Assert.NotEqual(uid, consent);
        return consent;
    }

    private string Consent(Browser browser, string uid, bool allow = true)
    {
        var shown = Provider.Interaction(browser.Auth(), uid);
        Assert.Equal("consent", shown["prompt"]);
        Assert.Equal("The Shop", shown["client_name"]);
        string next = Provider.Consent(browser.Auth(), uid, allow);
        Assert.Equal("/auth/" + uid, next);
        PageResult back = browser.Get(next);
        Assert.Equal(303, back.Status);
        return Location(back);
    }

    private PageResult Exchange(string code, string verifier, string clientId = AppId, string secret = null, string redirect = Redirect, Dictionary<string, object> extra = null)
    {
        var form = new Dictionary<string, object> { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect, ["code_verifier"] = verifier };
        foreach (var kv in extra ?? new()) form[kv.Key] = kv.Value;
        var headers = new Dictionary<string, object> { ["content-type"] = "application/x-www-form-urlencoded" };
        if (extra == null) headers["authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(clientId + ":" + (secret ?? Secret)));
        return app.Handle(new Browser(this).Request("POST", "/token", form, headers));
    }

    private static JsonNode Json(PageResult result) => JsonNode.Parse(result.Body);

    [Fact]
    public void Discovery_and_keys_describe_only_the_code_flow_with_ES256()
    {
        var browser = new Browser(this);
        var doc = Json(browser.Get("/.well-known/openid-configuration"));
        Assert.Equal(Issuer, (string)doc["issuer"]);
        Assert.Equal("[\"code\"]", doc["response_types_supported"].ToJsonString());
        Assert.Equal("[\"S256\"]", doc["code_challenge_methods_supported"].ToJsonString());
        Assert.Equal("[\"openid\",\"profile\"]", doc["scopes_supported"].ToJsonString());
        Assert.Equal("[\"en-GB\",\"fr\"]", doc["ui_locales_supported"].ToJsonString());
        Assert.Equal(Issuer + "/session/end", (string)doc["end_session_endpoint"]);
        Assert.True((bool)doc["authorization_response_iss_parameter_supported"]);
        Assert.Null(doc["registration_endpoint"]);

        var key = Assert.Single(Json(browser.Get("/jwks"))["keys"].AsArray());
        Assert.Equal("ES256", (string)key["alg"]);
        Assert.Null(key["d"]);
    }

    [Theory]
    [InlineData("nope", Redirect, "invalid_client")]
    [InlineData(AppId, "https://evil.example.test/callback", "invalid_redirect_uri")]
    [InlineData(AppId, Redirect + "/extra", "invalid_redirect_uri")]
    [InlineData(AppId, null, "invalid_redirect_uri")]
    public void A_request_for_an_unknown_app_or_address_gets_the_error_page_and_never_a_redirect(string clientId, string redirect, string code)
    {
        PageResult result = new Browser(this).Get(AuthorizeUrl(new() { ["code_challenge"] = Pkce().Challenge, ["code_challenge_method"] = "S256" }, clientId, redirect));
        Assert.Equal(400, result.Status);
        Assert.Null(Location(result));
        Assert.Contains($"<code>{code}</code>", result.Body);
        Assert.DoesNotContain("evil", result.Body);
    }

    [Theory]
    [InlineData(null, null, "code", "invalid_request")]
    [InlineData("plain", null, "code", "invalid_request")]
    [InlineData("S256", null, "id_token", "unsupported_response_type")]
    [InlineData("S256", null, "code id_token", "unsupported_response_type")]
    [InlineData("S256", "none login", "code", "invalid_request")]
    public void A_bad_request_from_a_known_app_goes_back_to_it_with_the_error(string method, string prompt, string responseType, string error)
    {
        var (_, challenge) = Pkce();
        PageResult result = new Browser(this).Get(AuthorizeUrl(new()
        {
            ["code_challenge"] = method == null ? null : challenge, ["code_challenge_method"] = method, ["prompt"] = prompt, ["response_type"] = responseType,
        }));
        Assert.Equal(303, result.Status);
        var query = QueryOf(Location(result));
        Assert.StartsWith(Redirect + "?", Location(result));
        Assert.Equal(error, query["error"]);
        Assert.Equal("st", query["state"]);
        Assert.Equal(Issuer, query["iss"]);
    }

    [Fact]
    public void Signs_up_consents_and_swaps_the_code_for_a_signed_ID_token()
    {
        var browser = new Browser(this);
        using var device = new SoftwareAuthenticator(Rp, Issuer);
        var (uid, verifier) = Start(browser);
        Assert.StartsWith("__Host-ixb_" + uid, browser.Cookies.Keys.Single(k => k.Contains("ixb_")));
        string consent = SignUpAndReachConsent(browser, device, uid);
        string callback = Consent(browser, consent);
        Assert.StartsWith(Redirect + "?", callback);
        var query = QueryOf(callback);
        Assert.Equal("st", query["state"]);
        Assert.Equal(Issuer, query["iss"]);
        Assert.DoesNotContain(browser.Cookies.Keys, k => k.Contains("ixb_"));

        PageResult token = Exchange(query["code"], verifier);
        Assert.Equal(200, token.Status);
        Assert.Equal("no-store", token.Headers["Cache-Control"]);
        var tokens = Json(token);
        Assert.Null(tokens["refresh_token"]);
        Assert.Equal(600, (double)tokens["expires_in"]);
        string idToken = (string)tokens["id_token"];
        var jwk = (Dictionary<string, object>)((List<object>)((Dictionary<string, object>)Values.ParseJson(browser.Get("/jwks").Body))["keys"])[0];
        using var key = EcKey.FromJwk(jwk, needPrivate: false);
        Assert.True(Jose.Verify(idToken, key));
        var claims = Jose.Read(idToken).Value.Claims;
        Assert.Equal(Issuer, claims["iss"]);
        Assert.Equal(AppId, claims["aud"]);
        Assert.Equal("Ada", claims["name"]);
        Assert.Equal("nn", claims["nonce"]);
        Assert.Equal(new List<object> { "pop", "mfa" }, claims["amr"]);
        Assert.Equal(3600.0, (double)claims["exp"] - (double)claims["iat"]);
        Assert.Equal(Jose.Read(idToken).Value.Header["kid"], jwk["kid"]);

        PageResult me = app.Handle(browser.Request("GET", "/me", headers: new() { ["authorization"] = "Bearer " + (string)tokens["access_token"] }));
        Assert.Equal(200, me.Status);
        Assert.Equal(claims["sub"], (string)Json(me)["sub"]);
        Assert.Equal("Ada", (string)Json(me)["name"]);

        // Signed in, with a grant: the next request goes straight back with a code.
        var (verifier2, challenge2) = Pkce();
        PageResult again = browser.Get(AuthorizeUrl(new() { ["code_challenge"] = challenge2, ["code_challenge_method"] = "S256" }));
        Assert.StartsWith(Redirect + "?code=", Location(again));
        string code2 = QueryOf(Location(again))["code"];
        Assert.Equal(400, Exchange(code2, Pkce().Verifier).Status);

        // A code used twice takes back what it bought: the token stops working, and the app must ask again.
        PageResult replay = Exchange(query["code"], verifier);
        Assert.Equal(400, replay.Status);
        Assert.Equal("invalid_grant", (string)Json(replay)["error"]);
        Assert.Equal(401, app.Handle(browser.Request("GET", "/me", headers: new() { ["authorization"] = "Bearer " + (string)tokens["access_token"] })).Status);
        PageResult asks = browser.Get(AuthorizeUrl(new() { ["code_challenge"] = challenge2, ["code_challenge_method"] = "S256" }));
        string next = Location(asks)["/interaction/".Length..];
        Assert.Equal("consent", Provider.Interaction(browser.Auth(), next)["prompt"]);
    }

    [Fact]
    public void Only_the_browser_that_started_a_step_can_finish_it()
    {
        var attacker = new Browser(this);
        var victim = new Browser(this);
        using var device = new SoftwareAuthenticator(Rp, Issuer);
        var (uid, _) = Start(attacker);
        Assert.Null(Provider.Interaction(victim.Auth(), uid));
        Assert.Contains("session_not_found", victim.Get("/auth/" + uid).Body);
        Assert.Equal(400, victim.Get("/auth/" + uid).Status);

        // A finished step planted in another browser doesn't sign that browser in.
        var mallory = new Browser(this);
        var (own, _) = Start(mallory);
        SignUpAndReachConsent(mallory, device, own, "Mallory");
        var planted = new Browser(this);
        foreach (var kv in mallory.Cookies.Where(c => !c.Key.Contains("ixb_"))) planted.Cookies[kv.Key + "-not-sent"] = kv.Value;
        Assert.Equal(400, planted.Get("/auth/" + own).Status);

        // And the step is used up once its browser comes back.
        Assert.Equal(400, mallory.Get("/auth/" + own).Status);
    }

    [Fact]
    public void Prompt_none_and_prompt_login_are_honoured()
    {
        var browser = new Browser(this);
        var (verifier, challenge) = Pkce();
        PageResult none = browser.Get(AuthorizeUrl(new() { ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["prompt"] = "none" }));
        Assert.Equal("login_required", QueryOf(Location(none))["error"]);

        using var device = new SoftwareAuthenticator(Rp, Issuer);
        var (uid, _) = Start(browser);
        Consent(browser, SignUpAndReachConsent(browser, device, uid));

        // Signed in, but the app wants a fresh sign-in: the sign-in step comes back.
        var (login, loginVerifier) = Start(browser, new() { ["prompt"] = "login" });
        Assert.Equal("login", Provider.Interaction(browser.Auth(), login)["prompt"]);
        Assert.Equal(303, browser.Get("/auth/" + login).Status);
        Assert.StartsWith("/interaction/", Location(browser.Get(AuthorizeUrl(new() { ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["prompt"] = "login" }))));
    }

    [Fact]
    public void Denying_or_cancelling_tells_the_app_access_denied()
    {
        var browser = new Browser(this);
        using var device = new SoftwareAuthenticator(Rp, Issuer);
        var (uid, _) = Start(browser);
        string consent = SignUpAndReachConsent(browser, device, uid);
        var query = QueryOf(Consent(browser, consent, allow: false));
        Assert.Equal("access_denied", query["error"]);
        Assert.Equal("st", query["state"]);

        var (abort, _) = Start(browser);
        Assert.Equal("/auth/" + abort, Provider.Abort(browser.Auth(), abort));
        Assert.Equal("access_denied", QueryOf(Location(browser.Get("/auth/" + abort)))["error"]);
        Assert.Null(Provider.Abort(new Browser(this).Auth(), abort));
    }

    [Fact]
    public void Apps_are_listed_and_disconnecting_one_stops_its_tokens()
    {
        var browser = new Browser(this);
        using var device = new SoftwareAuthenticator(Rp, Issuer);
        var (uid, verifier) = Start(browser);
        string code = QueryOf(Consent(browser, SignUpAndReachConsent(browser, device, uid)))["code"];
        string access = (string)Json(Exchange(code, verifier))["access_token"];
        string subject = Provider.SubjectOf(browser.Auth().SessionUser);

        var listed = Assert.IsType<Dictionary<string, object>>(Assert.Single(Provider.Connections(subject)));
        Assert.Equal("The Shop", listed["client_name"]);
        Assert.True(Provider.Disconnect(subject, AppId));
        Assert.Empty(Provider.Connections(subject));
        Assert.Equal(401, app.Handle(browser.Request("GET", "/me", headers: new() { ["authorization"] = "Bearer " + access })).Status);
        var (next, _) = Start(browser);
        Assert.Equal("consent", Provider.Interaction(browser.Auth(), next)["prompt"]);
    }

    [Fact]
    public void The_token_endpoint_checks_who_is_asking()
    {
        Assert.Equal(401, Exchange("nope", Pkce().Verifier, secret: "wrong").Status);
        PageResult noCode = Exchange("nope", Pkce().Verifier);
        Assert.Equal(400, noCode.Status);
        Assert.Equal("invalid_grant", (string)Json(noCode)["error"]);
        // The keyed app can't fall back to a secret.
        Assert.Equal(401, Exchange("nope", Pkce().Verifier, clientId: KeyAppId, secret: Secret, redirect: KeyRedirect).Status);
        var headers = new Dictionary<string, object> { ["authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(AppId + ":" + Secret)) };
        PageResult other = app.Handle(new Browser(this).Request("POST", "/token", new() { ["grant_type"] = "client_credentials" }, headers));
        Assert.Equal("unsupported_grant_type", (string)Json(other)["error"]);
    }

    private string Assertion(string audience = Issuer, string jti = null, ECDsa key = null)
    {
        using var signer = EcKey.FromJwk(Jwk(key ?? appKey), needPrivate: true);
        double now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return Jose.Sign(signer, new Dictionary<string, object>(), new Dictionary<string, object>
        {
            ["iss"] = KeyAppId, ["sub"] = KeyAppId, ["aud"] = audience, ["jti"] = jti ?? Guid.NewGuid().ToString(), ["iat"] = now, ["exp"] = now + 60,
        });
    }

    private static Dictionary<string, object> Jwk(ECDsa key)
    {
        var p = key.ExportParameters(true);
        return new Dictionary<string, object> { ["kty"] = "EC", ["crv"] = "P-256", ["kid"] = "k1", ["x"] = Jose.Encode(p.Q.X), ["y"] = Jose.Encode(p.Q.Y), ["d"] = Jose.Encode(p.D) };
    }

    private PageResult KeyExchange(string code, string verifier, string assertion) =>
        Exchange(code, verifier, KeyAppId, redirect: KeyRedirect, extra: new()
        {
            ["client_id"] = KeyAppId, ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer", ["client_assertion"] = assertion,
        });

    [Fact]
    public void A_keyed_app_proves_itself_with_a_fresh_assertion_signed_by_its_key()
    {
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Equal(401, KeyExchange("nope", Pkce().Verifier, Assertion(key: stranger)).Status);
        Assert.Equal(401, KeyExchange("nope", Pkce().Verifier, Assertion(audience: "https://elsewhere.example.test")).Status);
        string assertion = Assertion();
        Assert.Equal("invalid_grant", (string)Json(KeyExchange("nope", Pkce().Verifier, assertion))["error"]);
        Assert.Equal(401, KeyExchange("nope", Pkce().Verifier, assertion).Status);

        var browser = new Browser(this);
        using var device = new SoftwareAuthenticator(Rp, Issuer);
        var (uid, verifier) = Start(browser, clientId: KeyAppId, redirect: KeyRedirect);
        string consent = SignUpAndReachConsent(browser, device, uid);
        Provider.Consent(browser.Auth(), consent, true);
        string code = QueryOf(Location(browser.Get("/auth/" + consent)))["code"];
        PageResult tokens = KeyExchange(code, verifier, Assertion(audience: Issuer + "/token"));
        Assert.Equal(200, tokens.Status);
    }

    [Fact]
    public void Signing_out_asks_first_and_only_from_this_site()
    {
        var browser = new Browser(this);
        using var device = new SoftwareAuthenticator(Rp, Issuer);
        var (uid, _) = Start(browser);
        Consent(browser, SignUpAndReachConsent(browser, device, uid));
        Assert.NotNull(browser.Auth().SessionUser);

        Assert.Equal(400, browser.Get("/session/end?client_id=shop&post_logout_redirect_uri=" + Uri.EscapeDataString("https://evil.example.test/")).Status);
        PageResult page = browser.Get("/session/end?client_id=shop&post_logout_redirect_uri=" + Uri.EscapeDataString(AfterLogout));
        Assert.Equal(200, page.Status);
        Assert.Contains("id=\"op.logoutForm\"", page.Body);
        Assert.Contains("Sign out of The Shop?", page.Body);
        string xsrf = System.Text.RegularExpressions.Regex.Match(page.Body, "name=\"xsrf\" value=\"([^\"]+)\"").Groups[1].Value;

        Assert.Equal(403, browser.Post("/session/end/confirm", new() { ["xsrf"] = xsrf, ["logout"] = "yes" }, origin: "https://evil.example.test").Status);
        PageResult done = browser.Post("/session/end/confirm", new() { ["xsrf"] = xsrf, ["logout"] = "yes" });
        Assert.Equal(303, done.Status);
        Assert.Equal(AfterLogout, Location(done));
        Assert.Null(browser.Auth().SessionUser);
        Assert.Equal(400, browser.Post("/session/end/confirm", new() { ["xsrf"] = xsrf, ["logout"] = "yes" }).Status);
    }

    [Fact]
    public void A_deleted_account_is_announced_to_each_app_until_it_answers()
    {
        var browser = new Browser(this);
        using var device = new SoftwareAuthenticator(Rp, Issuer);
        var (uid, _) = Start(browser);
        Consent(browser, SignUpAndReachConsent(browser, device, uid));
        string subject = Provider.SubjectOf(browser.Auth().SessionUser);

        var sent = new List<(string Uri, string Set)>();
        int status = 500;
        var post = OidcProvider.PostNotice;
        try
        {
            OidcProvider.PostNotice = (uri, set) => { sent.Add((uri, set)); return status; };
            Assert.Equal(1, Provider.AccountDeleted(subject));
            Assert.Empty(Provider.Connections(subject));
            Assert.Equal(0, Provider.DeliverNotices());
            var waiting = Assert.IsType<Dictionary<string, object>>(Assert.Single(Provider.PendingNotices()));
            Assert.Equal(1.0, waiting["attempts"]);
            Assert.Equal(0, Provider.DeliverNotices());
            Assert.Single(sent);

            var clock = AuthApp.Clock;
            try
            {
                DateTime later = clock().AddMinutes(2);
                AuthApp.Clock = () => later;
                status = 202;
                Assert.Equal(1, Provider.DeliverNotices());
                Assert.Empty(Provider.PendingNotices());
            }
            finally { AuthApp.Clock = clock; }
        }
        finally { OidcProvider.PostNotice = post; }

        var (uri, set) = sent[^1];
        Assert.Equal("https://shop.example.test/deleted", uri);
        var read = Jose.Read(set).Value;
        Assert.Equal("secevent+jwt", read.Header["typ"]);
        Assert.Equal(AppId, read.Claims["aud"]);
        var subId = (Dictionary<string, object>)read.Claims["sub_id"];
        Assert.Equal(subject, subId["sub"]);
        Assert.True(((Dictionary<string, object>)read.Claims["events"]).ContainsKey(OidcProvider.AccountPurged));
    }

    [Fact]
    public void Apps_are_asked_which_subscriptions_someone_has_and_a_renewing_one_holds_deletion()
    {
        var asked = new List<(string Uri, string Query)>();
        string answer = "{\"subscriptions\":[{\"name\":\" Shop Plus \",\"store\":\"app_store\",\"renews\":true,\"ends_at\":\"2027-01-31T10:00:00+01:00\"," +
            "\"manage_url\":\"https://apps.apple.com/account/subscriptions\"},{\"name\":\"Old\",\"renews\":false,\"manage_url\":\"http://plain.example\"},{\"store\":\"x\"},7]}";
        int status = 200;
        var ask = OidcProvider.AskApp;
        try
        {
            OidcProvider.AskApp = (uri, query) => { asked.Add((uri, query)); return (status, answer); };
            var shop = Assert.IsType<Dictionary<string, object>>(Assert.Single(Provider.Subscriptions("person-1")));
            Assert.Equal(AppId, shop["client_id"]);
            Assert.Equal("The Shop", shop["client_name"]);
            Assert.Equal(true, shop["checked"]);
            Assert.Equal(true, shop["blocks"]);
            var found = Assert.IsType<List<object>>(shop["subscriptions"]);
            Assert.Equal(2, found.Count);
            var plus = (Dictionary<string, object>)found[0];
            Assert.Equal("Shop Plus", plus["name"]);
            Assert.Equal("app_store", plus["store"]);
            Assert.Equal("2027-01-31T09:00:00Z", plus["ends_at"]);
            Assert.Equal("https://apps.apple.com/account/subscriptions", plus["manage_url"]);
            var old = (Dictionary<string, object>)found[1];
            Assert.Equal(false, old["renews"]);
            Assert.Null(old["manage_url"]);

            answer = "{\"subscriptions\":[{\"name\":\"Old\",\"renews\":false}]}";
            Assert.Equal(false, ((Dictionary<string, object>)Provider.Subscriptions("person-1", blockingOnly: true)[0])["blocks"]);

            status = 500;
            var failed = (Dictionary<string, object>)Provider.Subscriptions("person-1")[0];
            Assert.Equal(false, failed["checked"]);
            Assert.Equal(false, failed["blocks"]);
            OidcProvider.AskApp = (_, _) => throw new HttpRequestException("refused");
            Assert.Equal(false, ((Dictionary<string, object>)Provider.Subscriptions("person-1")[0])["blocks"]);
        }
        finally { OidcProvider.AskApp = ask; }

        Assert.Null(OidcProvider.ParseSubscriptions("[]"));
        Assert.Null(OidcProvider.ParseSubscriptions("not json"));
        var (uri, query) = asked[0];
        Assert.Equal("https://shop.example.test/subscriptions", uri);
        var read = Jose.Read(query).Value;
        Assert.Equal(OidcProvider.SubscriptionsQueryType, read.Header["typ"]);
        Assert.Equal(AppId, read.Claims["aud"]);
        Assert.Equal(Issuer, read.Claims["iss"]);
        Assert.Equal(60.0, (double)read.Claims["exp"] - (double)read.Claims["iat"]);
        Assert.Equal("person-1", ((Dictionary<string, object>)read.Claims["sub_id"])["sub"]);
    }

    [Fact]
    public void Apps_are_asked_for_a_copy_of_someones_data()
    {
        var asked = new List<(string Uri, string Query)>();
        int status = 200;
        string answer = "{\"orders\":[{\"id\":1,\"total\":9.5}],\"name\":\"Sam\"}";
        var ask = OidcProvider.AskAppForData;
        try
        {
            OidcProvider.AskAppForData = (uri, query) => { asked.Add((uri, query)); return (status, answer); };
            var shop = Assert.IsType<Dictionary<string, object>>(Assert.Single(Provider.DataExports("person-1")));
            Assert.Equal(AppId, shop["client_id"]);
            Assert.Equal("The Shop", shop["client_name"]);
            Assert.Equal(true, shop["included"]);
            var data = Assert.IsType<Dictionary<string, object>>(shop["data"]);
            Assert.Equal("Sam", data["name"]);
            Assert.Single(Assert.IsType<List<object>>(data["orders"]));

            answer = "[1,2]";
            Assert.Equal(false, ((Dictionary<string, object>)Provider.DataExports("person-1")[0])["included"]);
            answer = "{}";
            status = 503;
            var failed = (Dictionary<string, object>)Provider.DataExports("person-1")[0];
            Assert.Equal(false, failed["included"]);
            Assert.Null(failed["data"]);
            OidcProvider.AskAppForData = (_, _) => throw new TaskCanceledException();
            Assert.Equal(false, ((Dictionary<string, object>)Provider.DataExports("person-1")[0])["included"]);
        }
        finally { OidcProvider.AskAppForData = ask; }

        Assert.Null(OidcProvider.ParseDataExport("not json"));
        Assert.Null(OidcProvider.ParseDataExport(null));
        var (uri, query) = asked[0];
        Assert.Equal("https://shop.example.test/export", uri);
        var read = Jose.Read(query).Value;
        Assert.Equal(OidcProvider.DataExportQueryType, read.Header["typ"]);
        Assert.Equal(AppId, read.Claims["aud"]);
        Assert.Equal(Issuer, read.Claims["iss"]);
        Assert.Equal(60.0, (double)read.Claims["exp"] - (double)read.Claims["iat"]);
        Assert.Equal("person-1", ((Dictionary<string, object>)read.Claims["sub_id"])["sub"]);
        Assert.NotEqual(Jose.Read(asked[1].Query).Value.Claims["jti"], read.Claims["jti"]);
    }

    [Theory]
    [InlineData("\"block_deletion_with_subscriptions\":true", "needs a subscriptions_uri")]
    [InlineData("\"subscriptions_uri\":\"https://elsewhere.example/subs\"", "same origin as a redirect_uri")]
    [InlineData("\"subscriptions_uri\":\"https://x.example/s\",\"block_deletion_with_subscriptions\":\"yes\"", "must be true or false")]
    [InlineData("\"data_export_uri\":\"https://elsewhere.example/export\"", "same origin as a redirect_uri")]
    [InlineData("\"data_export_uri\":\"http://x.example/export\"", "must be https")]
    public void Subscription_settings_are_checked_when_the_clients_file_is_read(string extra, string message)
    {
        string path = Path.Combine(site.Root, "bad-clients.json");
        File.WriteAllText(path, "[{\"client_id\":\"a\",\"client_secret_env\":\"S\",\"redirect_uris\":[\"https://x.example/cb\"]," + extra + "}]");
        var ex = Assert.Throws<KScriptException>(() => ProviderClients.Load(path, false, _ => new string('s', 32)));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void One_address_may_ask_auth_sixty_times_a_minute()
    {
        var browser = new Browser(this);
        DateTime now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        app.Clock = () => now;
        PageResult From(string ip, string url)
        {
            var request = browser.Request("GET", url);
            request["ip"] = ip;
            return browser.Send(request);
        }

        for (int i = 0; i < 60; i++) Assert.NotEqual(429, From("203.0.113.7", "/auth?client_id=nobody").Status);
        PageResult refused = From("203.0.113.7", "/auth?client_id=nobody");
        Assert.Equal(429, refused.Status);
        Assert.Equal("60", refused.Headers["Retry-After"]);
        Assert.Equal(429, From("203.0.113.7", "/auth/some-step").Status);

        Assert.NotEqual(429, From("203.0.113.8", "/auth?client_id=nobody").Status);
        Assert.NotEqual(429, From("203.0.113.7", "/.well-known/openid-configuration").Status);
        Assert.NotEqual(429, From("203.0.113.7", "/token").Status);

        now = now.AddSeconds(61);
        Assert.NotEqual(429, From("203.0.113.7", "/auth?client_id=nobody").Status);
    }

    [Fact]
    public void The_auth_limit_can_be_changed_or_turned_off()
    {
        string config = File.ReadAllText(Path.Combine(site.Root, "kscript.json"));
        site.Write("kscript.json", config.Replace("\"provider\":{", "\"provider\":{\"auth_limit\":0,"));
        var off = new HttpApp(site.Root, ProjectConfig.Load(Path.Combine(site.Root, "kscript.json")));
        var browser = new Browser(this);
        for (int i = 0; i < 70; i++) Assert.NotEqual(429, off.Handle(browser.Request("GET", "/auth?client_id=nobody")).Status);

        site.Write("kscript.json", config.Replace("\"provider\":{", "\"provider\":{\"auth_limit\":2,"));
        var two = new HttpApp(site.Root, ProjectConfig.Load(Path.Combine(site.Root, "kscript.json")));
        Assert.NotEqual(429, two.Handle(browser.Request("GET", "/auth?client_id=nobody")).Status);
        Assert.NotEqual(429, two.Handle(browser.Request("GET", "/auth?client_id=nobody")).Status);
        Assert.Equal(429, two.Handle(browser.Request("GET", "/auth?client_id=nobody")).Status);

        site.Write("kscript.json", config.Replace("\"provider\":{", "\"provider\":{\"auth_limit\":-1,"));
        Assert.Contains(ProjectConfig.Load(Path.Combine(site.Root, "kscript.json")).Warnings, w => w.Contains("auth_limit"));
    }

    [Fact]
    public async Task Headers_from_kscript_json_go_with_every_answer_and_name_the_apps_origins()
    {
        site.Write("kscript.json", File.ReadAllText(Path.Combine(site.Root, "kscript.json")).Replace("{\"http\":{",
            "{\"http\":{\"headers\":{\"Content-Security-Policy\":\"form-action 'self' {client_origins}\",\"X-Frame-Options\":\"DENY\"},"));
        site.Write("hello.txt", "hi");
        var project = ProjectConfig.Load(Path.Combine(site.Root, "kscript.json"));
        Assert.Empty(project.Warnings);
        using var stop = new CancellationTokenSource();
        var listening = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = HttpServer.RunAsync(site.Root, project, TestServer.FreePort(), "127.0.0.1", null, stop.Token, started: url => listening.SetResult(url));
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(await listening.Task.WaitAsync(TimeSpan.FromSeconds(10))) };
            foreach (string path in new[] { "hello.txt", ".well-known/openid-configuration", "auth?client_id=nope" })
            {
                using var response = await http.GetAsync(path);
                Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
                Assert.Equal("form-action 'self' https://keys.example.test https://shop.example.test", response.Headers.GetValues("Content-Security-Policy").Single());
            }
        }
        finally
        {
            stop.Cancel();
            await server;
        }
    }

    [Fact]
    public void Missing_keys_or_a_bad_clients_file_stop_the_provider_from_starting()
    {
        Environment.SetEnvironmentVariable(keysEnv, null);
        var error = Assert.Throws<KScriptException>(() => OidcProvider.For(AuthApp.For(Path.Combine(site.Root, "other"), app.Settings.Auth)));
        Assert.Contains(keysEnv, error.Message);
        Assert.Throws<KScriptException>(() => ProviderClients.Load(Path.Combine(site.Root, "missing.json"), false, _ => null));
        site.Write("bad.json", "[{\"client_id\":\"a\",\"redirect_uris\":[\"https://a.example/cb\"],\"jwks\":{\"keys\":[{\"kty\":\"EC\",\"crv\":\"P-256\",\"kid\":\"k\",\"x\":\"x\",\"y\":\"y\",\"d\":\"d\"}]}}]");
        Assert.Contains("PRIVATE", Assert.Throws<KScriptException>(() => ProviderClients.Load(Path.Combine(site.Root, "bad.json"), false, _ => null)).Message);
    }
}

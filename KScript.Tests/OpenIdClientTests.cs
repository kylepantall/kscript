using System.Net;
using System.Security.Cryptography;
using System.Text;

using KScript.Auth;
using KScript.Http;
using KScript.Pages;
using KScript.Projects;
using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// Signing in with another site's account (http.auth.sign_in_with): the code flow with PKCE against a provider served
/// by a fake transport, every check on the ID token, and the account-deleted notices the provider posts.
/// </summary>
[Collection(nameof(OpenIdClientTests))]
public sealed class OpenIdClientTests : IDisposable
{
    private const string ClientId = "game", CallbackUri = "https://game.example.test/auth/callback";
    private static readonly string Secret = new('z', 40);

    private readonly string issuer = "https://accounts-" + Guid.NewGuid().ToString("N")[..8] + ".example.test";
    private readonly string secretEnv = "KS_TEST_RP_SECRET_" + Guid.NewGuid().ToString("N")[..8];
    private readonly EcKey key = EcKey.FromJwk(Values.ParseJson(Jose.NewKeySet()) is Dictionary<string, object> set ? (Dictionary<string, object>)((List<object>)set["keys"])[0] : null, needPrivate: true);
    private readonly FakeProvider provider;
    private readonly TempSite site;
    private readonly HttpApp app;

    public OpenIdClientTests()
    {
        Environment.SetEnvironmentVariable(secretEnv, Secret);
        provider = new FakeProvider(this);
        OpenIdClient.Handler = provider;
        site = new TempSite(
            ("kscript.json", "{\"http\":{\"routes\":[\"routes/web.kscript\",{\"file\":\"routes/notices.kscript\",\"prefix\":\"/auth\",\"api\":true}],\"auth\":{\"folder\":\"_private\",\"sign_in_with\":{\"issuer\":\"" + issuer + "\",\"client_id\":\"" + ClientId +
                "\",\"secret_env\":\"" + secretEnv + "\",\"redirect_uri\":\"" + CallbackUri + "\",\"logout_redirect_uri\":\"https://game.example.test/\"}}}}"),
            ("routes/web.kscript", """
                import KScript.Http
                import KScript.Auth

                fn start(query: map) => @redirect(@openid_start($query.return_to))

                fn callback() {
                  $result = @openid_finish()
                  return { status: $result.status, sub: $result.sub, name: $result.name, return_to: $result.return_to, error: $result.error }
                }

                Routes {
                  Get(path: /auth/login, to: @start)
                  Get(path: /auth/callback, to: @callback)
                }
                """),
            ("routes/notices.kscript", """
                import KScript.Http
                import KScript.Auth

                fn deleted(body: string) => @openid_notice($body)

                fn asked(body: string) => @openid_question($body)

                Routes {
                  Post(path: /account-deleted, to: @deleted)
                  Post(path: /data-export, to: @asked)
                }
                """));
        var project = ProjectConfig.Load(Path.Combine(site.Root, "kscript.json"));
        Assert.Empty(project.Warnings);
        app = new HttpApp(site.Root, project);
    }

    public void Dispose()
    {
        OpenIdClient.Handler = null;
        Environment.SetEnvironmentVariable(secretEnv, null);
        key.Dispose();
        site.Dispose();
    }

    /// <summary>The provider: discovery, its keys, and a token endpoint that hands back whatever ID token the test made.</summary>
    private sealed class FakeProvider : HttpMessageHandler
    {
        private readonly OpenIdClientTests test;
        public FakeProvider(OpenIdClientTests test) => this.test = test;
        public Func<Dictionary<string, string>, string> IdToken { get; set; }
        public Dictionary<string, string> LastTokenForm { get; private set; }
        public string LastAuthorization { get; private set; }
        public int JwksFetches { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            string Json(object value) => Values.ToJson(value);
            if (path == "/.well-known/openid-configuration")
            {
                return Answer(Json(new Dictionary<string, object>
                {
                    ["issuer"] = test.issuer, ["authorization_endpoint"] = test.issuer + "/auth", ["token_endpoint"] = test.issuer + "/token",
                    ["jwks_uri"] = test.issuer + "/jwks", ["end_session_endpoint"] = test.issuer + "/session/end",
                }));
            }
            if (path == "/jwks")
            {
                JwksFetches++;
                return Answer(Json(new Dictionary<string, object> { ["keys"] = new List<object> { test.key.PublicJwk() } }));
            }
            if (path == "/token")
            {
                string body = await request.Content!.ReadAsStringAsync(cancellationToken);
                LastTokenForm = body.Split('&').Select(p => p.Split('=')).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));
                LastAuthorization = request.Headers.Authorization?.ToString();
                if (LastAuthorization != "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(ClientId + ":" + Secret)))
                    return Answer("{\"error\":\"invalid_client\"}", HttpStatusCode.Unauthorized);
                return Answer(Json(new Dictionary<string, object> { ["access_token"] = "at", ["token_type"] = "Bearer", ["id_token"] = IdToken(LastTokenForm) }));
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Answer(string json, HttpStatusCode status = HttpStatusCode.OK) =>
            new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private static double Now() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;

    private string Token(Dictionary<string, object> claims, string typ = "JWT", EcKey signer = null) =>
        Jose.Sign(signer ?? key, new Dictionary<string, object> { ["typ"] = typ }, claims);

    private Dictionary<string, object> IdClaims(string nonce) => new()
    {
        ["iss"] = issuer, ["aud"] = ClientId, ["sub"] = "user-1", ["name"] = "Ada", ["nonce"] = nonce, ["iat"] = Math.Floor(Now()), ["exp"] = Math.Floor(Now()) + 600,
    };

    private readonly Dictionary<string, string> cookies = new();

    private Dictionary<string, object> Request(string method, string url, string body = null, string contentType = null)
    {
        var uri = new Uri(new Uri("https://game.example.test"), url);
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query).ToDictionary(q => q.Key, q => (object)q.Value.ToString());
        var headers = new Dictionary<string, object> { ["host"] = "game.example.test" };
        if (contentType != null) headers["content-type"] = contentType;
        return new Dictionary<string, object>
        {
            ["method"] = method, ["scheme"] = "https", ["path"] = uri.AbsolutePath, ["url"] = uri.PathAndQuery, ["query"] = query,
            ["form"] = new Dictionary<string, object>(), ["headers"] = headers,
            ["cookies"] = cookies.ToDictionary(c => c.Key, c => (object)c.Value), ["body"] = body ?? string.Empty,
        };
    }

    private PageResult Send(Dictionary<string, object> request)
    {
        PageResult result = app.Handle(request);
        foreach (string cookie in result.Cookies)
        {
            string pair = cookie.Split(';')[0];
            int eq = pair.IndexOf('=');
            if (cookie.Contains("Max-Age=0", StringComparison.OrdinalIgnoreCase) || eq == pair.Length - 1) cookies.Remove(pair[..eq]);
            else cookies[pair[..eq]] = pair[(eq + 1)..];
        }
        return result;
    }

    private static Dictionary<string, string> QueryOf(string url) =>
        Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(url).Query).ToDictionary(q => q.Key, q => q.Value.ToString());

    /// <summary>Starts a sign-in and gives the authorize request's query.</summary>
    private Dictionary<string, string> Begin(string returnTo = "/puzzles/3?x=1")
    {
        PageResult started = Send(Request("GET", "/auth/login?return_to=" + Uri.EscapeDataString(returnTo)));
        Assert.Equal(302, started.Status);
        string location = started.Headers["Location"];
        Assert.StartsWith(issuer + "/auth?", location);
        return QueryOf(location);
    }

    private Dictionary<string, object> Callback(string query)
    {
        PageResult result = Send(Request("GET", "/auth/callback?" + query));
        Assert.Equal(200, result.Status);
        return (Dictionary<string, object>)Values.ParseJson(result.Body);
    }

    [Fact]
    public void A_sign_in_round_trip_gives_the_verified_person_and_where_they_started()
    {
        var authorize = Begin();
        Assert.Equal(ClientId, authorize["client_id"]);
        Assert.Equal(CallbackUri, authorize["redirect_uri"]);
        Assert.Equal("openid profile", authorize["scope"]);
        Assert.Equal("S256", authorize["code_challenge_method"]);
        provider.IdToken = form =>
        {
            Assert.Equal(authorize["code_challenge"], Jose.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]))));
            Assert.Equal("authorization_code", form["grant_type"]);
            Assert.Equal("c0de", form["code"]);
            Assert.Equal(CallbackUri, form["redirect_uri"]);
            return Token(IdClaims(authorize["nonce"]));
        };

        var result = Callback("code=c0de&state=" + authorize["state"]);

        Assert.Equal("signed_in", result["status"]);
        Assert.Equal("user-1", result["sub"]);
        Assert.Equal("Ada", result["name"]);
        Assert.Equal("/puzzles/3?x=1", result["return_to"]);
        Assert.Null(result["error"]);
    }

    [Fact]
    public void A_callback_works_once()
    {
        var authorize = Begin();
        provider.IdToken = _ => Token(IdClaims(authorize["nonce"]));
        Assert.Equal("signed_in", Callback("code=c0de&state=" + authorize["state"])["status"]);
        Assert.Equal("expired", Callback("code=c0de&state=" + authorize["state"])["status"]);
    }

    [Fact]
    public void A_callback_with_no_sign_in_started_is_expired()
    {
        Assert.Equal("expired", Callback("code=c0de&state=abc")["status"]);
    }

    [Fact]
    public void Another_state_fails_before_the_code_is_used()
    {
        Begin();
        provider.IdToken = _ => throw new InvalidOperationException("The code must not be swapped.");
        var result = Callback("code=c0de&state=forged");
        Assert.Equal("failed", result["status"]);
        Assert.Equal("state_mismatch", result["error"]);
    }

    [Fact]
    public void Saying_no_at_the_provider_is_declined()
    {
        var authorize = Begin();
        var result = Callback("error=access_denied&state=" + authorize["state"]);
        Assert.Equal("declined", result["status"]);
        Assert.Equal("/puzzles/3?x=1", result["return_to"]);
    }

    [Theory]
    [InlineData("nonce", "nonce_mismatch")]
    [InlineData("iss", "wrong_issuer")]
    [InlineData("aud", "wrong_audience")]
    [InlineData("exp", "id_token_expired")]
    [InlineData("signer", "bad_signature")]
    [InlineData("typ", "wrong_token_type")]
    public void An_id_token_that_does_not_check_out_fails(string spoil, string error)
    {
        var authorize = Begin();
        using EcKey other = EcKey.FromJwk((Dictionary<string, object>)((List<object>)((Dictionary<string, object>)Values.ParseJson(Jose.NewKeySet()))["keys"])[0], needPrivate: true);
        provider.IdToken = _ =>
        {
            var claims = IdClaims(authorize["nonce"]);
            switch (spoil)
            {
                case "nonce": claims["nonce"] = "other"; break;
                case "iss": claims["iss"] = "https://evil.example.test"; break;
                case "aud": claims["aud"] = "another-app"; break;
                case "exp": claims["exp"] = Math.Floor(Now()) - 3600; break;
            }
            return Token(claims, spoil == "typ" ? "secevent+jwt" : "JWT", spoil == "signer" ? other : null);
        };
        var result = Callback("code=c0de&state=" + authorize["state"]);
        Assert.Equal("failed", result["status"]);
        Assert.Equal(error, result["error"]);
        Assert.Null(result["sub"]);
    }

    [Theory]
    [InlineData("https://evil.example.test/")]
    [InlineData("//evil.example.test/")]
    [InlineData("/\\evil.example.test")]
    [InlineData("/.//evil.example.test")]
    [InlineData("javascript:alert(1)")]
    public void Return_to_never_leaves_the_site(string returnTo)
    {
        var authorize = Begin(returnTo);
        var result = Callback("error=access_denied&state=" + authorize["state"]);
        string path = (string)result["return_to"];
        Assert.StartsWith("/", path);
        Assert.False(path.StartsWith("//"), path);
        Assert.DoesNotContain("\\", path);
    }

    [Fact]
    public void A_wrong_client_secret_fails_the_exchange()
    {
        Environment.SetEnvironmentVariable(secretEnv, new string('w', 40));
        var authorize = Begin();
        provider.IdToken = _ => Token(IdClaims(authorize["nonce"]));
        var result = Callback("code=c0de&state=" + authorize["state"]);
        Assert.Equal("failed", result["status"]);
        Assert.Equal("invalid_client", result["error"]);
    }

    [Fact]
    public void The_logout_address_names_the_app_and_where_to_come_back()
    {
        string url = OpenIdClient.For(app.Auth).LogoutUrl(null);
        var query = QueryOf(url);
        Assert.StartsWith(issuer + "/session/end?", url);
        Assert.Equal(ClientId, query["client_id"]);
        Assert.Equal("https://game.example.test/", query["post_logout_redirect_uri"]);
    }

    private Dictionary<string, object> Notice(string set, string contentType = "application/secevent+jwt")
    {
        PageResult result = Send(Request("POST", "/auth/account-deleted", set, contentType));
        Assert.True(result.Status == 200, result.Body);
        return (Dictionary<string, object>)Values.ParseJson(result.Body);
    }

    private Dictionary<string, object> NoticeClaims(string eventType = OpenIdClient.AccountPurged) => new()
    {
        ["iss"] = issuer, ["aud"] = ClientId, ["iat"] = Math.Floor(Now()), ["jti"] = Guid.NewGuid().ToString(),
        ["sub_id"] = new Dictionary<string, object> { ["format"] = "iss_sub", ["iss"] = issuer, ["sub"] = "user-1" },
        ["events"] = new Dictionary<string, object> { [eventType] = new Dictionary<string, object>() },
    };

    [Fact]
    public void An_account_purged_notice_names_the_account()
    {
        var notice = Notice(Token(NoticeClaims(), "secevent+jwt"));
        Assert.Null(notice["error"]);
        Assert.Equal("purged", notice["event"]);
        Assert.Equal("user-1", notice["sub"]);
    }

    [Fact]
    public void The_providers_dry_run_is_a_verification()
    {
        var notice = Notice(Token(NoticeClaims(OpenIdClient.Verification), "secevent+jwt"));
        Assert.Null(notice["error"]);
        Assert.Equal("verification", notice["event"]);
    }

    [Theory]
    [InlineData("unsigned", "authentication_failed")]
    [InlineData("id_token", "authentication_failed")]
    [InlineData("iss", "invalid_issuer")]
    [InlineData("aud", "invalid_audience")]
    [InlineData("two_audiences", "invalid_audience")]
    [InlineData("old", "invalid_request")]
    [InlineData("exp", "invalid_request")]
    [InlineData("two_events", "invalid_request")]
    [InlineData("unknown_event", "invalid_request")]
    [InlineData("other_subject_issuer", "invalid_request")]
    [InlineData("garbage", "invalid_request")]
    public void A_notice_that_does_not_check_out_is_refused(string spoil, string error)
    {
        var claims = NoticeClaims();
        string typ = "secevent+jwt";
        EcKey signer = null;
        using EcKey other = EcKey.FromJwk((Dictionary<string, object>)((List<object>)((Dictionary<string, object>)Values.ParseJson(Jose.NewKeySet()))["keys"])[0], needPrivate: true);
        switch (spoil)
        {
            case "unsigned": signer = other; break;
            case "id_token": typ = "JWT"; break;
            case "iss": claims["iss"] = "https://evil.example.test"; break;
            case "aud": claims["aud"] = "another-app"; break;
            case "two_audiences": claims["aud"] = new List<object> { ClientId, "another-app" }; break;
            case "old": claims["iat"] = Math.Floor(Now()) - 3600; break;
            case "exp": claims["exp"] = Math.Floor(Now()) + 60; break;
            case "two_events": ((Dictionary<string, object>)claims["events"])[OpenIdClient.Verification] = new Dictionary<string, object>(); break;
            case "unknown_event": claims["events"] = new Dictionary<string, object> { ["https://example.test/other"] = new Dictionary<string, object>() }; break;
            case "other_subject_issuer": ((Dictionary<string, object>)claims["sub_id"])["iss"] = "https://evil.example.test"; break;
        }
        string set = spoil == "garbage" ? "not a token" : Token(claims, typ, signer);
        var notice = Notice(set);
        Assert.Equal(error, notice["error"]);
        Assert.Null(notice["event"]);
        Assert.Null(notice["sub"]);
    }

    [Fact]
    public void An_unknown_key_id_fetches_the_keys_again_but_not_every_time()
    {
        Notice(Token(NoticeClaims(), "secevent+jwt"));
        int fetched = provider.JwksFetches;
        Notice(Token(NoticeClaims(), "secevent+jwt"));
        Assert.Equal(fetched, provider.JwksFetches);
    }

    private Dictionary<string, object> Ask(string jwt)
    {
        PageResult result = Send(Request("POST", "/auth/data-export", jwt, "application/jwt"));
        Assert.True(result.Status == 200, result.Body);
        return (Dictionary<string, object>)Values.ParseJson(result.Body);
    }

    private Dictionary<string, object> QuestionClaims() => new()
    {
        ["iss"] = issuer, ["aud"] = ClientId, ["iat"] = Math.Floor(Now()), ["exp"] = Math.Floor(Now()) + 60, ["jti"] = Guid.NewGuid().ToString(),
        ["sub_id"] = new Dictionary<string, object> { ["format"] = "iss_sub", ["iss"] = issuer, ["sub"] = "user-1" },
    };

    [Theory]
    [InlineData("data-export-query+jwt", "data_export")]
    [InlineData("subscriptions-query+jwt", "subscriptions")]
    public void A_question_names_what_is_asked_and_about_whom(string typ, string question)
    {
        var asked = Ask(Token(QuestionClaims(), typ));
        Assert.Null(asked["error"]);
        Assert.Equal(question, asked["question"]);
        Assert.Equal("user-1", asked["sub"]);
    }

    [Theory]
    [InlineData("unsigned", "authentication_failed")]
    [InlineData("notice", "invalid_request")]
    [InlineData("id_token", "invalid_request")]
    [InlineData("iss", "invalid_issuer")]
    [InlineData("aud", "invalid_audience")]
    [InlineData("expired", "authentication_failed")]
    [InlineData("no_exp", "authentication_failed")]
    [InlineData("old", "authentication_failed")]
    [InlineData("events", "invalid_request")]
    [InlineData("other_subject_issuer", "invalid_request")]
    [InlineData("garbage", "invalid_request")]
    public void A_question_that_does_not_check_out_is_refused(string spoil, string error)
    {
        var claims = QuestionClaims();
        string typ = "data-export-query+jwt";
        using EcKey other = EcKey.FromJwk((Dictionary<string, object>)((List<object>)((Dictionary<string, object>)Values.ParseJson(Jose.NewKeySet()))["keys"])[0], needPrivate: true);
        EcKey signer = null;
        switch (spoil)
        {
            case "unsigned": signer = other; break;
            case "notice": typ = "secevent+jwt"; break;
            case "id_token": typ = "JWT"; break;
            case "iss": claims["iss"] = "https://evil.example.test"; break;
            case "aud": claims["aud"] = new List<object> { ClientId, "another-app" }; break;
            case "expired": claims["exp"] = Math.Floor(Now()) - 600; break;
            case "no_exp": claims.Remove("exp"); break;
            case "old": claims["iat"] = Math.Floor(Now()) - 600; claims["exp"] = Math.Floor(Now()) + 600; break;
            case "events": claims["events"] = new Dictionary<string, object> { [OpenIdClient.Verification] = new Dictionary<string, object>() }; break;
            case "other_subject_issuer": ((Dictionary<string, object>)claims["sub_id"])["iss"] = "https://evil.example.test"; break;
        }
        var asked = Ask(spoil == "garbage" ? "not a token" : Token(claims, typ, signer));
        Assert.Equal(error, asked["error"]);
        Assert.Null(asked["question"]);
        Assert.Null(asked["sub"]);
    }

    [Fact]
    public void Missing_settings_are_warned_about()
    {
        using var bad = new TempSite(("kscript.json", "{\"http\":{\"routes\":[\"routes/web.kscript\",{\"file\":\"routes/notices.kscript\",\"prefix\":\"/auth\",\"api\":true}],\"auth\":{\"sign_in_with\":{\"issuer\":\"http://accounts.example.test\",\"redirect\":\"x\"}}}}"));
        var project = ProjectConfig.Load(Path.Combine(bad.Root, "kscript.json"));
        Assert.Contains(project.Warnings, w => w.Contains("sign_in_with.redirect isn't a setting"));
        Assert.Contains(project.Warnings, w => w.Contains("sign_in_with.issuer must be the provider's https address"));
        Assert.Contains(project.Warnings, w => w.Contains("sign_in_with.client_id is needed"));
        Assert.Contains(project.Warnings, w => w.Contains("sign_in_with.redirect_uri must be"));
    }
}

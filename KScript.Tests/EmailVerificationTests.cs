using KScript.Auth;
using KScript.Http;
using KScript.Pages;
using KScript.Projects;
using KScript.Runtime;

namespace KScript.Tests;

/// <summary>KScript.Auth's email verification: @verification_token, @verify_email and the verified middleware.</summary>
public sealed class EmailVerificationTests : IDisposable
{
    private const string Controller = """
        import KScript.Http
        import KScript.Auth

        fn reg(json: map) {
          $user = @register($json.email, 'correct horse battery', name: 'Joan')
          @login($user)
          return $user
        }
        fn token(json: map) => { token: @verification_token(@user(), expires: $json.expires ?? 1h) }
        fn verify(json: map) => { user: @verify_email($json.token) }
        fn change(json: map) => @users()->update(@user().id, email: $json.email)
        fn notice() => 'Check your email'
        fn secret() => { ok: true }
        """;

    private const string Routes = """
        import KScript.Http
        import KScript.Auth
        import "c.kscript" as c

        Routes {
          Post(path: "/reg", to: @c.reg)
          Post(path: "/token", to: @c.token)
          Post(path: "/verify", to: @c.verify)
          Post(path: "/change", to: @c.change)
          Get(path: "/secret", to: @c.secret, middleware: verified)
        }
        """;

    private const string Web = """
        import KScript.Http
        import KScript.Auth
        import "c.kscript" as c

        Routes {
          Get(path: "/email/verify", to: @c.notice, name: "verification.notice")
          Get(path: "/page", to: @c.secret, middleware: [auth, verified])
        }
        """;

    private readonly TempSite site;
    private readonly Func<DateTime> previousClock = AuthApp.Clock;
    private DateTime now = new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

    public EmailVerificationTests()
    {
        site = new TempSite(("c.kscript", Controller), ("api.kscript", Routes), ("routes.kscript", Web));
        AuthApp.Clock = () => now;
    }

    public void Dispose()
    {
        AuthApp.Clock = previousClock;
        site.Dispose();
    }

    private HttpApp App()
    {
        File.WriteAllText(Path.Combine(site.Root, "kscript.json"), """{ "name": "verify", "http": { "auth": { "folder": "storage" } } }""");
        return new HttpApp(site.Root, ProjectConfig.Load(Path.Combine(site.Root, "kscript.json")), new StringWriter());
    }

    private static Dictionary<string, object> Map(PageResult r)
    {
        Assert.True(r.Status == 200, r.Status + " " + r.Body);
        return (Dictionary<string, object>)Values.ParseJson(r.Body);
    }

    private static string Token(Browser b, string expires = "1h") =>
        Values.ToStr(Map(b.Send("POST", "/api/token", json: "{ \"expires\": \"" + expires + "\" }"))["token"]);

    [Fact]
    public void A_token_verifies_the_user_once_and_the_middleware_then_lets_them_through()
    {
        var b = new Browser(App());
        Map(b.Send("POST", "/api/reg", json: """{ "email": "joan@example.com" }"""));
        Assert.Equal(403, b.Get("/api/secret").Status);
        PageResult web = b.Get("/page");
        Assert.Equal(302, web.Status);
        Assert.Equal("/email/verify", web.Headers["Location"]);

        string token = Token(b);
        var user = (Dictionary<string, object>)Map(b.Send("POST", "/api/verify", json: "{ \"token\": \"" + token + "\" }"))["user"];
        Assert.NotNull(user["email_verified_at"]);
        Assert.Equal(200, b.Get("/api/secret").Status);
        Assert.Equal(200, b.Get("/page").Status);

        // Verifying again keeps the first time.
        now = now.AddMinutes(5);
        var again = (Dictionary<string, object>)Map(b.Send("POST", "/api/verify", json: "{ \"token\": \"" + token + "\" }"))["user"];
        Assert.Equal(user["email_verified_at"], again["email_verified_at"]);
    }

    [Fact]
    public void A_wrong_old_or_stale_token_verifies_nobody()
    {
        var b = new Browser(App());
        Map(b.Send("POST", "/api/reg", json: """{ "email": "ada@example.com" }"""));
        string token = Token(b, "10m");
        Assert.Null(Map(b.Send("POST", "/api/verify", json: """{ "token": "not-a-token" }"""))["user"]);
        Assert.Null(Map(b.Send("POST", "/api/verify", json: "{ \"token\": \"" + token.Substring(0, token.Length - 2) + "00\" }"))["user"]);

        now = now.AddMinutes(11);
        Assert.Null(Map(b.Send("POST", "/api/verify", json: "{ \"token\": \"" + token + "\" }"))["user"]);

        // A token made for the old email stops working when the email changes.
        string before = Token(b);
        Map(b.Send("POST", "/api/change", json: """{ "email": "ada.lovelace@example.com" }"""));
        Assert.Null(Map(b.Send("POST", "/api/verify", json: "{ \"token\": \"" + before + "\" }"))["user"]);
        Assert.NotNull(Map(b.Send("POST", "/api/verify", json: "{ \"token\": \"" + Token(b) + "\" }"))["user"]);
    }

    [Fact]
    public void A_guest_meets_the_verified_middleware_as_the_auth_middleware()
    {
        var b = new Browser(App());
        Assert.Equal(401, b.Get("/api/secret").Status);
    }
}

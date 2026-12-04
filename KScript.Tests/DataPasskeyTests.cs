using System.Text.Json.Nodes;

using KScript.Auth;
using KScript.Data;
using KScript.Projects;
using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// Passkeys kept in the project's database (http.auth.passkeys: database), named accounts, and the passkey check
/// that adding or removing one needs (confirm_within). Named Data* so the CI databases job runs them on each server.
/// </summary>
public sealed class DataPasskeyTests : DataFixture
{
    private const string Origin = "https://accounts.example.test", Rp = "example.test";

    private AuthApp App(double? confirmWithin = 300)
    {
        Database.CloseAll();
        if (Server != null) DatabaseServer.Reset(Server);
        FileOf("kscript.json", "{ \"name\": \"pk\", \"packages\": [\"KScript.Data\"] }");
        FileOf("models/user.kscript", "import KScript.Data\n\nmodel User(auto_create, unique: [email], hidden: [password]) extends Timestamps {\n  name: string\n  email?: email\n  password?: password\n}\n");
        return AuthApp.For(Project, new AuthSettings
        {
            Folder = "storage", PasskeyOrigin = Origin, PasskeyRpId = Rp, PasskeySignup = true, Users = "User",
            Passkeys = "database", Sessions = "database", ConfirmWithin = confirmWithin,
        });
    }

    private static AuthRequest Request(AuthApp app, string cookie = null) =>
        AuthRequest.For(new Dictionary<string, object>
        {
            ["method"] = "POST",
            ["headers"] = new Dictionary<string, object> { ["origin"] = Origin, ["content-type"] = "application/json" },
            ["cookies"] = new Dictionary<string, object> { [app.Settings.Cookie] = cookie },
        }, app);

    private static string Cookie(AuthRequest request) => Assert.Single(request.Finish()).Split(';')[0].Split('=')[1];

    /// <summary>Signs up with a passkey, and gives the signed-in session's cookie.</summary>
    private static string SignUp(AuthApp app, SoftwareAuthenticator device, string body)
    {
        var guest = Request(app);
        string options = Passkeys.Handle(guest, "signup", "options", body);
        var verify = Request(app, Cookie(guest));
        Assert.True((bool)JsonNode.Parse(Passkeys.Handle(verify, "signup", "verify", device.Register(options)))["ok"]);
        return Cookie(verify);
    }

    [Fact]
    public void Passkeys_are_kept_in_the_database_with_the_name_given_at_sign_up()
    {
        var app = App();
        using var device = new SoftwareAuthenticator(Rp, Origin, synced: true);
        var guest = Request(app);
        var options = JsonNode.Parse(Passkeys.Handle(guest, "signup", "options", "{\"name\":\"  Bea  \"}"));
        Assert.Equal("Bea", (string)options["user"]["displayName"]);
        Assert.Equal("Bea", (string)options["user"]["name"]);
        var verify = Request(app, Cookie(guest));
        Passkeys.Handle(verify, "signup", "verify", device.Register(options));
        Assert.Equal("Bea", verify.User["name"]);
        Assert.Equal(new[] { "pop", "mfa" }, verify.SignInMethods);
        Assert.False(Directory.Exists(Path.Combine(Project, "storage", "_passkeys")));
        List<string> tables = Database.For(KScriptHost.ForText(new StringWriter()), Project, null).Tables(null);
        Assert.Contains(PasskeyStore.CredentialsTable, tables);
        Assert.Contains(PasskeyStore.AccountsTable, tables);

        string cookie = Cookie(verify);
        var listed = Assert.IsType<Dictionary<string, object>>(Assert.Single(Passkeys.List(Request(app, cookie))));
        Assert.Equal(AuthApp.Base64Url(device.Id), listed["id"]);
        Assert.Equal(true, listed["synced"]);
        Assert.Null(listed["last_used_at"]);

        // A second server of the app, sharing the database, signs the same passkey in.
        var other = AuthApp.For(Path.Combine(Project, "elsewhere"), app.Settings);
        var anonymous = Request(app);
        string challenge = Passkeys.Handle(anonymous, "login", "options", "{}");
        var signIn = Request(other, Cookie(anonymous));
        Passkeys.Handle(signIn, "login", "verify", device.SignIn(challenge));
        Assert.Equal("Bea", signIn.User["name"]);
        listed = Assert.IsType<Dictionary<string, object>>(Assert.Single(Passkeys.List(Request(app, Cookie(signIn)))));
        Assert.NotNull(listed["last_used_at"]);

        Assert.True(new UserStore(app).Delete(AuthApp.Text(signIn.User["id"])));
        Assert.Null(app.PasskeyStore.Find(Rp, AuthApp.Base64Url(device.Id)));
    }

    [Theory]
    [InlineData("{\"name\":\"\"}")]
    [InlineData("{\"name\":\"   \"}")]
    [InlineData("{\"name\":\"An extremely long name that nobody would ever type\"}")]
    [InlineData("{\"name\":\"evil\\u202Egnp.exe\"}")]
    [InlineData("{\"name\":\"two\\nlines\"}")]
    [InlineData("{\"name\":5}")]
    public void A_sign_up_name_must_be_one_that_shows_as_itself(string body)
    {
        var app = App();
        var error = Assert.Throws<KScriptException>(() => Passkeys.Handle(Request(app), "signup", "options", body));
        Assert.Equal(ErrorTypes.Validation, error.Type);
    }

    [Fact]
    public void Adding_or_removing_a_passkey_needs_a_recent_check_and_the_check_must_be_the_same_account()
    {
        var app = App();
        using var first = new SoftwareAuthenticator(Rp, Origin);
        using var stranger = new SoftwareAuthenticator(Rp, Origin);
        string cookie = SignUp(app, first, "{\"name\":\"Bea\"}");
        SignUp(app, stranger, "{\"name\":\"Cal\"}");
        Assert.True(Request(app, cookie).ConfirmedWithin(300));

        var clock = AuthApp.Clock;
        try
        {
            DateTime later = clock().AddMinutes(10);
            AuthApp.Clock = () => later;
            var stale = Request(app, cookie);
            Assert.False(stale.ConfirmedWithin(300));
            Assert.Equal(ErrorTypes.Forbidden, Assert.Throws<KScriptException>(() => Passkeys.Handle(stale, "register", "options", "{}")).Type);
            Assert.Equal(ErrorTypes.Forbidden, Assert.Throws<KScriptException>(() => Passkeys.Revoke(Request(app, cookie), AuthApp.Base64Url(first.Id))).Type);

            // Someone else's passkey doesn't confirm this account, or switch to theirs.
            var ask = Request(app, cookie);
            string options = Passkeys.Handle(ask, "login", "options", "{}");
            Assert.Throws<KScriptException>(() => Passkeys.Handle(Request(app, cookie), "login", "verify", stranger.SignIn(options)));
            var still = Request(app, cookie);
            Assert.Equal("Bea", still.User["name"]);
            Assert.False(still.ConfirmedWithin(300));

            // Their own passkey does, with a new session id.
            options = Passkeys.Handle(Request(app, cookie), "login", "options", "{}");
            var confirm = Request(app, cookie);
            Passkeys.Handle(confirm, "login", "verify", first.SignIn(options));
            string confirmed = Cookie(confirm);
            Assert.NotEqual(cookie, confirmed);
            Assert.Null(Request(app, cookie).User);
            var fresh = Request(app, confirmed);
            Assert.True(fresh.ConfirmedWithin(300));
            Assert.Equal("Bea", fresh.User["name"]);

            using var second = new SoftwareAuthenticator(Rp, Origin);
            string add = Passkeys.Handle(Request(app, confirmed), "register", "options", "{}");
            Assert.Equal("{\"ok\":true}", Passkeys.Handle(Request(app, confirmed), "register", "verify", second.Register(add)));
            Assert.Equal(2, Passkeys.List(Request(app, confirmed)).Count);
            Assert.True(Passkeys.Revoke(Request(app, confirmed), AuthApp.Base64Url(first.Id)));
            // The account's last passkey stays.
            Assert.False(Passkeys.Revoke(Request(app, confirmed), AuthApp.Base64Url(second.Id)));
        }
        finally { AuthApp.Clock = clock; }
    }

    [Fact]
    public void Without_confirm_within_a_signed_in_user_adds_passkeys_at_any_time()
    {
        var app = App(confirmWithin: null);
        using var first = new SoftwareAuthenticator(Rp, Origin);
        string cookie = SignUp(app, first, "{}");
        var clock = AuthApp.Clock;
        try
        {
            DateTime later = clock().AddHours(1);
            AuthApp.Clock = () => later;
            using var second = new SoftwareAuthenticator(Rp, Origin);
            string add = Passkeys.Handle(Request(app, cookie), "register", "options", "{}");
            Assert.Equal("{\"ok\":true}", Passkeys.Handle(Request(app, cookie), "register", "verify", second.Register(add)));
        }
        finally { AuthApp.Clock = clock; }
    }
}

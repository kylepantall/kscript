using System.Globalization;

using KScript.Auth;
using KScript.Caching;
using KScript.Data;
using KScript.Databases;
using KScript.Http;
using KScript.Pages;
using KScript.Projects;
using KScript.Runtime;
using KScript.Scaffolding;

namespace KScript.Tests;

/// <summary>Stores every server of an app can share: database sessions and tokens, the database cache, throttle counts in a cache store, and passkey challenges with the sessions.</summary>
public sealed class SharedStoreTests : StorageFixture
{
    private readonly string app = "shared" + Guid.NewGuid().ToString("N").Substring(0, 8);

    public SharedStoreTests()
    {
        FileOf("c.kscript", """
            import KScript.Http
            import KScript.Auth

            fn put(json: map) {
              $session->set('code', $json.code)
              return { ok: true }
            }
            fn take() => { code: $session->pull('code', 'gone') }
            fn sign_in(json: map) => @login({ id: $json.id, email: "{ $json.id }@example.com" })
            fn hello() => { ok: true }
            """);
        FileOf("api.kscript", """
            import KScript.Http
            import "c.kscript" as c

            Routes {
              Post(path: "/put", to: @c.put)
              Post(path: "/take", to: @c.take)
              Post(path: "/sign-in", to: @c.sign_in)
              Get(path: "/limited", to: @c.hello, middleware: throttle:2)
              Get(path: "/per-user", to: @c.hello, middleware: throttle:2:user)
            }
            """);
    }

    protected override void OnDispose()
    {
        KScript.Data.Database.CloseAll();
        KeyValueTable.ForgetTables();
    }

    private HttpApp App(string http)
    {
        FileOf("kscript.json", "{ \"name\": \"" + app + "\", \"http\": " + http + " }");
        return new HttpApp(Project, ProjectConfig.Load(Path.Combine(Project, "kscript.json")), new StringWriter());
    }

    private static Dictionary<string, object> Json(PageResult r)
    {
        Assert.True(r.Status == 200, r.Status + " " + r.Body);
        return (Dictionary<string, object>)Values.ParseJson(r.Body);
    }

    private static PageResult From(HttpApp app, string ip, string path, string cookie = null) => app.Handle(new Dictionary<string, object>
    {
        ["method"] = "GET",
        ["path"] = path,
        ["ip"] = ip,
        ["cookies"] = new Dictionary<string, object> { ["ks_session"] = cookie },
    });

    [Fact]
    public void Database_sessions_keep_their_values_in_the_sessions_table()
    {
        var b = new Browser(App("{ \"auth\": { \"sessions\": \"database\" } }"));
        Json(b.Send("POST", "/api/put", json: "{ \"code\": 42 }"));
        var table = new KeyValueTable(Project, AuthSettings.SessionsTable);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Assert.Single(table.All("sessions", now));
        Assert.Equal(42d, Json(b.Send("POST", "/api/take", json: "{}"))["code"]);
        Assert.Equal("gone", Json(b.Send("POST", "/api/take", json: "{}"))["code"]);
        Assert.False(Directory.Exists(Path.Combine(AppFolder(app, "state"), "auth", "sessions")));
    }

    [Fact]
    public void Record_stores_hand_a_record_to_one_taker()
    {
        var table = new KeyValueTable(Project, AuthSettings.SessionsTable);
        string folder = Path.Combine(Root, "records");
        foreach (RecordStore store in new RecordStore[] { new MemoryRecordStore(), new FileRecordStore(folder), new DatabaseRecordStore(table, "passkey_challenges") })
        {
            store.Put("abc123", new Dictionary<string, object> { ["options"] = "{}" });
            Assert.Equal("{}", store.Take("abc123")["options"]);
            Assert.Null(store.Take("abc123"));
            Assert.Null(store.Get("abc123"));
        }
    }

    [Fact]
    public void The_database_cache_counts_locks_and_groups_like_the_others()
    {
        FileOf("kscript.json", "{ \"name\": \"" + app + "\" }");
        string output = Run("""
            <let name="shared" value="@cache(database, name: 'shared')" />
            <do>$shared->set('greeting', { text: 'hello' }, ttl: 1h); $shared->increment('visits'); $shared->increment('visits', by: 2)</do>
            <echo>{ $shared.kind } { $shared->get('greeting').text } { $shared->get('visits') } { $shared->ttl('greeting') > 0s }</echo>
            <echo>{ $shared->set_if_absent('lock:x', 'me') } { $shared->set_if_absent('lock:x', 'you') } { $shared->lock('job', ttl: 1m, work: fn() => 'ran') }</echo>
            <do>$shared->group('users')->set('1', 'Joan')</do>
            <echo>{ $shared->group('users')->get('1') } { $shared->get('1', default: 'apart') } { $shared->pull('greeting').text } { $shared->has('greeting') }</echo>
            <echo>{ $shared->keys()->sort() } { $shared->clear() } { $shared->keys()->count() }</echo>
            <let name="limit" value="@rate_limit('reset:ann', limit: 1, per: 1h, store: $shared)" />
            <echo>{ $limit->hit() } { $limit->is_limited() } { @rate_limit('reset:ann', limit: 1, per: 1h, store: @cache(database, name: 'shared'))->is_limited() }</echo>
            """);
        Assert.Equal("database hello 3 true\ntrue false ran\nJoan apart hello false\nlock:x, visits 2 0\n0 true true\n", output);
    }

    [Fact]
    public void Throttle_counts_can_live_in_a_shared_store()
    {
        foreach (string store in new[] { "file", "database" })
        {
            HttpApp first = App("{ \"throttle\": { \"store\": \"" + store + "\" } }");
            string ip = "10.0.0." + store.Length;
            Assert.Equal(200, From(first, ip, "/api/limited").Status);
            Assert.Equal(200, From(first, ip, "/api/limited").Status);
            // Another server (or the same one after a restart) sees the same counts.
            HttpApp second = App("{ \"throttle\": { \"store\": \"" + store + "\" } }");
            PageResult refused = From(second, ip, "/api/limited");
            Assert.Equal(429, refused.Status);
            Assert.True(int.Parse(refused.Headers["Retry-After"], CultureInfo.InvariantCulture) > 0);
            Assert.Equal(200, From(second, "10.0.1.1", "/api/limited").Status);
        }
    }

    [Fact]
    public void Throttle_user_counts_a_signed_in_user_wherever_they_come_from()
    {
        HttpApp server = App("{ \"auth\": { \"folder\": \"storage\" } }");
        var b = new Browser(server);
        PageResult signedIn = b.Send("POST", "/api/sign-in", json: "{ \"id\": \"u1\" }");
        Assert.True(signedIn.Status == 200, signedIn.Body);
        Assert.Equal(200, b.Send("GET", "/api/per-user", ip: "1.1.1.1").Status);
        Assert.Equal(200, b.Send("GET", "/api/per-user", ip: "2.2.2.2").Status);
        Assert.Equal(429, b.Send("GET", "/api/per-user", ip: "3.3.3.3").Status);
        // Visitors are still counted by address.
        Assert.Equal(200, From(server, "3.3.3.3", "/api/per-user").Status);
    }

    [Fact]
    public void Shared_store_settings_are_read_from_kscript_json()
    {
        var config = ProjectConfig.Parse("""{ "http": { "auth": { "sessions": "database", "auto_create": false }, "throttle": { "store": "database" } } }""", "kscript.json");
        Assert.Equal(("database", false, "database"), (config.Http.Auth.Sessions, config.Http.Auth.AutoCreate, config.Http.ThrottleStore));
        var bad = ProjectConfig.Parse("""{ "http": { "auth": { "sessions": "redis" }, "throttle": { "store": "disk" } } }""", "kscript.json");
        Assert.Contains(bad.Warnings, w => w.Contains("should be file, memory or database"));
        Assert.Contains(bad.Warnings, w => w.Contains("http.throttle.store should be memory, file or database"));
    }

    [Fact]
    public void Publish_sessions_writes_the_migration_that_makes_the_table()
    {
        FileOf("kscript.json", "{ \"name\": \"" + app + "\" }");
        var o = new StringWriter();
        var e = new StringWriter();
        Assert.Equal(0, PublishCommand.Run(new[] { "--dir", Project, "sessions" }, o, e));
        Assert.Contains("set http.auth.sessions to database", o.ToString());
        string migration = Assert.Single(Directory.GetFiles(Path.Combine(Project, "database", "migrations")));
        Assert.EndsWith("_create_sessions_table.kscript", migration);
        var config = ProjectConfig.Load(Path.Combine(Project, "kscript.json"));
        Assert.Equal(("database", false), (config.Http.Auth.Sessions, config.Http.Auth.AutoCreate));
        Assert.Contains("already has the sessions table's migration", Publish(e2 => PublishCommand.Run(new[] { "--dir", Project, "sessions" }, new StringWriter(), e2)));

        // Without the migration run, the store says what to do; after it, sessions work.
        var b = new Browser(new HttpApp(Project, config, new StringWriter()));
        Assert.Contains("kscript db migrate", Assert.Throws<KScriptException>(() => b.Send("POST", "/api/put", json: "{ \"code\": 1 }")).Message);
        var migrateOut = new StringWriter();
        var migrateErr = new StringWriter();
        Assert.True(DbCommand.Run(new[] { "migrate" }, migrateOut, migrateErr, Project) == 0, migrateOut + "\n" + migrateErr);
        KeyValueTable.ForgetTables();
        var after = new Browser(new HttpApp(Project, ProjectConfig.Load(Path.Combine(Project, "kscript.json")), new StringWriter()));
        Json(after.Send("POST", "/api/put", json: "{ \"code\": 7 }"));
        Assert.Equal(7d, Json(after.Send("POST", "/api/take", json: "{}"))["code"]);
    }

    private static string Publish(Func<StringWriter, int> run)
    {
        var e = new StringWriter();
        run(e);
        return e.ToString();
    }
}

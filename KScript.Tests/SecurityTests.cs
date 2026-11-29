using System.Globalization;

using KScript.Caching;
using KScript.Http;
using KScript.Pages;
using KScript.Projects;
using KScript.Runtime;

namespace KScript.Tests;

/// <summary>Signed links, encryption with the app's secret, rate limits, cache locks and the session's one-shot reads.</summary>
public sealed class SecurityTests : IDisposable
{
    private readonly TempSite site = new TempSite(
        ("c.kscript", """
            import KScript.Http
            import KScript.Auth

            fn link(json) => { url: @signed_url('unsubscribe', user: $json.user, expires: $json.expires ?? null) }
            fn path_link() => { url: @signed_url('/download/report.pdf'), guarded: @signed_url('/api/guarded/5') }
            fn unsubscribe(user, request) => { user: $user, valid: $request.has_valid_signature }
            fn put(json) {
              $session->set('code', $json.code)
              $session->set('theme', 'dark')
              return { ok: true }
            }
            fn take() => { code: $session->pull('code'), again: $session->pull('code', 'gone'), all: $session->all() }
            fn wipe() => { cleared: $session->clear(), all: $session->all() }
            """),
        ("api.kscript", """
            import KScript.Http
            import "c.kscript" as c

            Routes {
              Post(path: "/link", to: @c.link)
              Get(path: "/path-link", to: @c.path_link)
              Get(path: "/unsubscribe/{user}", to: @c.unsubscribe, name: "unsubscribe")
              Get(path: "/guarded/{user}", to: @c.unsubscribe, middleware: signed)
              Post(path: "/put", to: @c.put)
              Post(path: "/take", to: @c.take)
              Post(path: "/wipe", to: @c.wipe)
            }
            """));

    public void Dispose() => site.Dispose();

    private HttpApp App()
    {
        File.WriteAllText(Path.Combine(site.Root, "kscript.json"), """{ "name": "sec", "http": { "auth": { "folder": "storage" } } }""");
        return new HttpApp(site.Root, ProjectConfig.Load(Path.Combine(site.Root, "kscript.json")), new StringWriter());
    }

    private static Dictionary<string, object> Json(PageResult r)
    {
        Assert.True(r.Status == 200, r.Status + " " + r.Body);
        return (Dictionary<string, object>)Values.ParseJson(r.Body);
    }

    private static string Run(string body)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        new Interpreter(KScriptHost.ForText(output)).RunText("<kscript><import package=\"KScript.Cache\" />" + body + "</kscript>", Path.Combine(Path.GetTempPath(), "security.ks.xml"));
        return output.ToString();
    }

    [Fact]
    public void Signed_urls_are_checked_by_the_request_and_the_signed_middleware()
    {
        var b = new Browser(App());
        string url = Values.ToStr(Json(b.Send("POST", "/api/link", json: "{ \"user\": 42 }"))["url"]);
        Assert.StartsWith("/api/unsubscribe/42?signature=", url);
        Assert.Equal(true, Json(b.Get(url))["valid"]);
        Assert.Equal(false, Json(b.Get(url.Replace("/42?", "/43?")))["valid"]);
        Assert.Equal(false, Json(b.Get("/api/unsubscribe/42"))["valid"]);

        string guarded = url.Replace("/unsubscribe/", "/guarded/");
        Assert.Equal(403, b.Get("/api/guarded/42?signature=abc").Status);
        string signedGuard = Values.ToStr(Json(b.Send("POST", "/api/link", json: "{ \"user\": 7 }"))["url"]).Replace("/unsubscribe/", "/guarded/");
        Assert.Equal(403, b.Get(signedGuard).Status);
        var links = Json(b.Get("/api/path-link"));
        Assert.StartsWith("/download/report.pdf?signature=", Values.ToStr(links["url"]));
        Assert.Equal(403, b.Get(guarded).Status);
        Assert.Equal(200, b.Get(Values.ToStr(links["guarded"])).Status);
    }

    [Fact]
    public void Expired_signed_urls_stop_working()
    {
        var b = new Browser(App());
        string fresh = Values.ToStr(Json(b.Send("POST", "/api/link", json: "{ \"user\": 1, \"expires\": 3600 }"))["url"]);
        Assert.Contains("?expires=", fresh);
        Assert.Equal(true, Json(b.Get(fresh))["valid"]);
        string stale = Values.ToStr(Json(b.Send("POST", "/api/link", json: "{ \"user\": 1, \"expires\": 0.001 }"))["url"]);
        Thread.Sleep(1100);
        Assert.Equal(false, Json(b.Get(stale))["valid"]);
        // Moving expires later breaks the signature.
        int at = fresh.IndexOf("expires=", StringComparison.Ordinal) + 8;
        string later = fresh.Substring(0, at) + "9" + fresh.Substring(at);
        Assert.Equal(false, Json(b.Get(later))["valid"]);
    }

    [Fact]
    public void Values_are_encrypted_and_decrypted_with_the_app_secret()
    {
        Assert.Equal("abc 3 hello\n", Run("<let name=\"e\" value=\"@encrypt({ token: 'abc', n: 3 })\" /><echo>{ @decrypt($e).token } { @decrypt($e).n } { @decrypt(@encrypt('hello')) }</echo>"));
        Assert.NotEqual(AppSecret.Encrypt("x"), AppSecret.Encrypt("x"));
        string text = AppSecret.Encrypt("secret");
        string changed = text.Substring(0, text.Length - 2) + (text[^2] == 'A' ? "B" : "A") + text[^1];
        Assert.Equal("Format", Assert.Throws<KScriptException>(() => AppSecret.Decrypt(changed)).Type);
        Assert.Equal("Format", Assert.Throws<KScriptException>(() => AppSecret.Decrypt("not encrypted")).Type);
    }

    [Fact]
    public void Rate_limits_count_attempts_and_refuse_past_the_limit()
    {
        string output = Run("""
            <let name="limit" value="@rate_limit('reset:ann', limit: 2, per: 1h)" />
            <echo>{ $limit->attempt(fn() => 'one') } { $limit->remaining() } { $limit->is_limited() }</echo>
            <echo>{ $limit->hit() } { $limit->is_limited() } { $limit->available_in() > 0s }</echo>
            <try><do>$limit->attempt(fn() => 'three')</do><catch type="TooManyRequests" as="e"><echo>limited { $e.retry_after > 0 }</echo></catch></try>
            <do>$limit->clear()</do>
            <echo>{ $limit->remaining() } { $limit->available_in() }</echo>
            """);
        Assert.Equal("one 1 false\n0 true true\nlimited true\n2 0s\n", output);
    }

    [Fact]
    public void Cache_locks_run_work_once_and_release_to_their_owner_only()
    {
        string output = Run("""
            <let name="inner" value="null" />
            <let name="result" value="$cache->lock('report', ttl: 1m, work: fn() => $cache->lock('report', ttl: 1m, work: fn() => 'nested') ?? 'busy')" />
            <echo>{ $result } { $cache->has('lock:report') } { $cache->lock('report', ttl: 1m, work: fn() => 'free') }</echo>
            <do>$cache->set('code', 7)</do>
            <echo>{ $cache->pull('code') } { $cache->pull('code', default: 'gone') }</echo>
            """);
        Assert.Equal("busy false free\n7 gone\n", output);

        string folder = Path.Combine(Path.GetTempPath(), "kscript-lock-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileCacheStore("locks", folder);
            Assert.True(store.PutIfAbsent("lock:x", "owner-a", DateTime.UtcNow.AddMinutes(1)));
            Assert.False(store.ForgetIf("lock:x", "owner-b"));
            Assert.True(store.ForgetIf("lock:x", "owner-a"));
            Assert.Equal((1d, (DateTime?)new DateTime(2030, 1, 1)), store.Hit("hits", new DateTime(2030, 1, 1)));
            Assert.Equal(2d, store.Hit("hits", new DateTime(2031, 1, 1)).Count);
            Assert.True(store.Pull("hits", out object hits));
            Assert.Equal(2d, hits);
            Assert.False(store.TryGet("hits", out _, out _));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Sessions_pull_once_and_clear_their_values()
    {
        var b = new Browser(App());
        Json(b.Send("POST", "/api/put", json: "{ \"code\": 123456 }"));
        var taken = Json(b.Send("POST", "/api/take", json: "{}"));
        Assert.Equal(123456d, taken["code"]);
        Assert.Equal("gone", taken["again"]);
        Assert.Equal("dark", ((Dictionary<string, object>)taken["all"])["theme"]);
        var wiped = Json(b.Send("POST", "/api/wipe", json: "{}"));
        Assert.Equal(1d, wiped["cleared"]);
        Assert.Empty((Dictionary<string, object>)wiped["all"]);
    }
}

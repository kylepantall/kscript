using KScript.Auth;
using KScript.Http;
using KScript.Pages;
using KScript.Projects;
using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// What kscript serve does for a site's safety without being asked: visitors who only look leave nothing in the
/// session store, every response carries the browser safety headers, an address a browser would read as another
/// site's names nothing, and the files a project is built and run with are not served.
/// </summary>
public sealed class WebHardeningTests : IDisposable
{
    private const string Controller = """
        import KScript.Http
        import KScript.Auth

        fn t_form() => { token: @csrf_token() }
        fn t_ok() => { ok: true }
        fn t_put() {
          $session->set('basket', 3)
          return { ok: true }
        }
        fn t_peek() => { basket: $session->get('basket') }
        fn t_back(request) => @redirect($request.path)
        """;

    private const string Web = """
        import KScript.Http
        import KScript.Auth
        import "c.kscript" as c

        Routes {
          Get(path: "/form", to: @c.t_form)
          Post(path: "/post", to: @c.t_ok)
          Post(path: "/put", to: @c.t_put, middleware: [])
          Get(path: "/peek", to: @c.t_peek)
          Get(path: "/pages/{slug}", to: @c.t_back)
        }
        """;

    private readonly TempSite site = new TempSite(("c.kscript", Controller), ("routes.kscript", Web), ("index.html", "<p>home</p>"));

    public void Dispose() => site.Dispose();

    private HttpApp App()
    {
        File.WriteAllText(Path.Combine(site.Root, "kscript.json"), """{ "name": "hardening", "http": { "auth": { "folder": "storage" } } }""");
        return new HttpApp(site.Root, ProjectConfig.Load(Path.Combine(site.Root, "kscript.json")), new StringWriter());
    }

    private static Dictionary<string, object> Map(PageResult r)
    {
        Assert.True(r.Status == 200, r.Status + " " + r.Body);
        return (Dictionary<string, object>)Values.ParseJson(r.Body);
    }

    [Fact]
    public void A_visitor_who_only_loads_a_form_leaves_nothing_in_the_session_store()
    {
        HttpApp app = App();
        // Many visitors, each given a session cookie and a CSRF token for the form.
        for (int i = 0; i < 20; i++)
        {
            var visitor = new Browser(app);
            Assert.NotEmpty(Values.ToStr(Map(visitor.Get("/form"))["token"]));
            Assert.True(visitor.Cookies.ContainsKey("ks_session"));
        }
        Assert.Empty(app.Auth.Sessions.All());

        // The cookie alone carries the session: the token is the same on the next request, and the form posts.
        var b = new Browser(app);
        string token = Values.ToStr(Map(b.Get("/form"))["token"]);
        string cookie = b.Cookies["ks_session"];
        Assert.Equal(token, Values.ToStr(Map(b.Get("/form"))["token"]));
        Assert.Equal(cookie, b.Cookies["ks_session"]);
        Assert.Equal(200, b.Send("POST", "/post", form: new Dictionary<string, object> { ["_token"] = token }).Status);
        Assert.Equal(419, b.Send("POST", "/post", form: new Dictionary<string, object> { ["_token"] = "not the token" }).Status);
        Assert.Empty(app.Auth.Sessions.All());
    }

    [Fact]
    public void A_session_is_kept_once_something_is_put_in_it()
    {
        HttpApp app = App();
        var b = new Browser(app);
        string token = Values.ToStr(Map(b.Get("/form"))["token"]);
        Assert.Equal(200, b.Send("POST", "/put", form: new Dictionary<string, object> { ["_token"] = token }).Status);
        Assert.Single(app.Auth.Sessions.All());
        Assert.Equal(3.0, Map(b.Get("/peek"))["basket"]);
    }

    [Fact]
    public void A_session_id_this_app_did_not_make_is_not_a_session()
    {
        HttpApp app = App();
        var b = new Browser(app);
        Map(b.Get("/form"));
        string real = b.Cookies["ks_session"];
        Assert.True(AuthApp.IsSessionId(real));

        // The id with another signature, or a signature alone, is taken away and replaced.
        foreach (string forged in new[] { real[..^1] + (real[^1] == 'A' ? 'B' : 'A'), real.Split('.')[0], AuthApp.NewSecret() + "." + AuthApp.NewSecret() })
        {
            Assert.False(AuthApp.IsSessionId(forged));
            var other = new Browser(app);
            other.Cookies["ks_session"] = forged;
            Map(other.Get("/form"));
            Assert.NotEqual(forged, other.Cookies["ks_session"]);
        }
    }

    [Fact]
    public void Every_response_carries_the_browser_safety_headers()
    {
        var pages = new PageSite(site.Root);
        Dictionary<string, string> headers = pages.HeadersFor(new PageResult());
        Assert.Equal("nosniff", headers["X-Content-Type-Options"]);
        Assert.Equal("strict-origin-when-cross-origin", headers["Referrer-Policy"]);
        Assert.Equal("SAMEORIGIN", headers["X-Frame-Options"]);

        // The response's own header wins, then http.headers; an empty value in http.headers sends none.
        pages.Headers["X-Frame-Options"] = "DENY";
        pages.Headers["Referrer-Policy"] = "";
        var own = new PageResult();
        own.Headers["X-Content-Type-Options"] = "other";
        headers = pages.HeadersFor(own);
        Assert.Equal("DENY", headers["X-Frame-Options"]);
        Assert.Equal("other", headers["X-Content-Type-Options"]);
        Assert.False(headers.ContainsKey("Referrer-Policy"));

        // A Content-Security-Policy that says who may frame the site stands in for X-Frame-Options.
        var framed = new PageSite(site.Root);
        framed.Headers["Content-Security-Policy"] = "frame-ancestors https://app.example.com";
        Assert.False(framed.HeadersFor(new PageResult()).ContainsKey("X-Frame-Options"));
    }

    [Theory]
    [InlineData("/\\evil.example")]
    [InlineData("//evil.example")]
    [InlineData("/pages//evil.example")]
    [InlineData("/pages/\\evil.example")]
    [InlineData("\\")]
    public void An_address_a_browser_reads_as_another_site_names_no_page_and_no_route(string path)
    {
        HttpApp app = App();
        Assert.False(PageSite.IsPlainPath(path));
        Assert.Equal(PageRoute.RouteKind.NotFound, new PageSite(site.Root).Resolve(path).Kind);
        Assert.Equal(PageRoute.RouteKind.NotFound, new PageSite(site.Root).Resolve(Uri.EscapeDataString(path).Replace("%2F", "/")).Kind);
        Assert.Null(app.Table().Match("GET", path));
        Assert.Null(new Browser(app).Get(path));
    }

    [Fact]
    public void Plain_addresses_still_name_their_pages_and_routes()
    {
        HttpApp app = App();
        Assert.True(PageSite.IsPlainPath("/pages/about/"));
        Assert.Equal(PageRoute.RouteKind.Page, new PageSite(site.Root).Resolve("/").Kind);
        PageResult back = new Browser(app).Get("/pages/about");
        Assert.Equal("/pages/about", back.Headers["Location"]);
    }

    [Fact]
    public void A_backslash_in_a_redirect_is_sent_encoded()
    {
        var result = new PageResult { Status = 302 };
        result.Headers["Location"] = "/\\evil.example/page";
        Assert.Null(PageServer.ResponseProblem(result));
        Assert.Equal("/%5Cevil.example/page", result.Headers["Location"]);
    }

    [Theory]
    [InlineData("Dockerfile")]
    [InlineData("Dockerfile.dev")]
    [InlineData("Makefile")]
    [InlineData("package.json")]
    [InlineData("package-lock.json")]
    [InlineData("data/app.sqlite")]
    [InlineData("data/app.sqlite-wal")]
    [InlineData("data/app.db")]
    [InlineData("serve.log")]
    [InlineData("node_modules/left-pad/index.js")]
    [InlineData("node_modules/left-pad/readme.md")]
    [InlineData("README.md")]
    public void Files_a_project_is_built_and_run_with_are_not_served(string file)
    {
        using var project = new TempSite(("index.html", ""), (file, "private"), ("public/" + file, "meant to be public"), ("notes.txt", "fine"));
        var pages = new PageSite(project.Root);
        Assert.Equal(PageRoute.RouteKind.NotFound, pages.Resolve("/" + file).Kind);
        Assert.Equal(PageRoute.RouteKind.NotFound, pages.Resolve("/" + Path.ChangeExtension(file, null)).Kind);
        Assert.Equal(PageRoute.RouteKind.Static, pages.Resolve("/notes.txt").Kind);
    }

    [Fact]
    public void A_file_of_that_kind_in_the_public_folder_is_served_as_it_is()
    {
        using var project = new TempSite(("site/index.html", ""), ("site/app.db", "private"), ("public/app.db", "a download"), ("public/Makefile", "a download"));
        var pages = new PageSite(Path.Combine(project.Root, "site")) { PublicRoot = Path.Combine(project.Root, "public") };
        Assert.Equal(Path.Combine(project.Root, "public"), pages.Resolve("/app.db").Folder);
        Assert.Equal(Path.Combine(project.Root, "public"), pages.Resolve("/Makefile").Folder);
    }

    private static Microsoft.AspNetCore.Http.HttpRequest Post(string path, string contentType, byte[] body, bool withLength = true)
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = path;
        context.Request.ContentType = contentType;
        context.Request.Body = new MemoryStream(body);
        if (withLength) context.Request.ContentLength = body.Length;
        else context.Request.Headers["Transfer-Encoding"] = "chunked";
        return context.Request;
    }

    [Theory]
    [InlineData("text/plain", true)]
    [InlineData("text/plain", false)]
    [InlineData("application/json", true)]
    [InlineData("application/x-www-form-urlencoded", true)]
    [InlineData("application/x-www-form-urlencoded", false)]
    public async Task A_body_without_files_past_the_limit_is_refused_before_it_is_held(string contentType, bool withLength)
    {
        using var project = new TempSite(("index.html", "<p>{$request.body->count()}</p>"));
        var pages = new PageSite(project.Root);

        // One byte over the 1 MiB a body may be, with and without a Content-Length to say so.
        var tooBig = new byte[PageServer.DefaultBodyLimit + 1];
        Array.Fill(tooBig, (byte)'a');
        tooBig[1] = (byte)'=';
        Assert.Equal(413, (await PageServer.HandleAsync(pages, Post("/", contentType, tooBig, withLength))).Status);

        // A body of exactly the limit is read, and http.body_limit moves the line.
        PageResult atLimit = await PageServer.HandleAsync(pages, Post("/", contentType, tooBig[..^1], withLength));
        Assert.Equal("<p>1048576</p>", atLimit.Body);
        pages.BodyLimit = 10;
        Assert.Equal(413, (await PageServer.HandleAsync(pages, Post("/", contentType, "12345678901"u8.ToArray(), withLength))).Status);
        Assert.Equal("<p>10</p>", (await PageServer.HandleAsync(pages, Post("/", contentType, "1234567890"u8.ToArray(), withLength))).Body);
    }

    [Fact]
    public void The_body_limit_is_read_from_kscript_json()
    {
        Assert.Equal(1024L * 1024, ProjectConfig.Parse("{ }", "kscript.json").Http.BodyLimit);
        Assert.Equal(4L * 1024 * 1024, ProjectConfig.Parse("""{ "http": { "body_limit": "4MB" } }""", "kscript.json").Http.BodyLimit);
        Assert.Equal(5000L, ProjectConfig.Parse("""{ "http": { "body_limit": 5000 } }""", "kscript.json").Http.BodyLimit);
        Assert.Contains(ProjectConfig.Parse("""{ "http": { "body_limit": "lots" } }""", "kscript.json").Warnings, w => w.Contains("http.body_limit"));
    }

    [Fact]
    public void A_control_character_in_an_address_is_shown_as_its_code_in_the_log()
    {
        Assert.Equal("/a%1B[31m%0Afake line", PageServer.LogText("/a\u001b[31m\nfake line"));
        Assert.Equal("/plain?x=1", PageServer.LogText("/plain?x=1"));
    }
}

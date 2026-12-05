using KScript.Pages;
using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// What a server does once and every later request finds made: the tables of names a set of packages gives a
/// script, the parsed expressions of a page, and the environment a request's modules read.
/// </summary>
public class RequestSetupTests
{
    private static Interpreter NewInterpreter(bool shortLived = false) =>
        new Interpreter(KScriptHost.ForText(new StringWriter(), ""), options: new InterpreterOptions { ShortLived = shortLived });

    [Fact]
    public void Modules_with_the_same_packages_share_their_tables()
    {
        Module first = NewInterpreter().CreateModule(null, new[] { "KScript.Math" });
        Module second = NewInterpreter().CreateModule(null, new[] { "KScript.Math" });
        Assert.Same(first.Tables, second.Tables);
        Assert.True(first.Tables.Shared);
        Assert.True(first.Commands.ContainsKey("sqrt"));

        // Another import leads on to other tables, and leaves the first module's as they were.
        var interpreter = NewInterpreter();
        Module third = interpreter.CreateModule(null, new[] { "KScript.Math" });
        Assert.False(third.Commands.ContainsKey("read_text"));
        interpreter.ImportPackage(third, "KScript.IO", null);
        Assert.True(third.Commands.ContainsKey("read_text"));
        Assert.NotSame(first.Tables, third.Tables);
        Assert.False(first.Commands.ContainsKey("read_text"));

        // A package imported under an alias gives its methods, but its commands only through the alias.
        Module aliased = NewInterpreter().CreateModule(null);
        aliased.Interpreter.ImportPackage(aliased, "KScript.IO", "io");
        Assert.False(aliased.Commands.ContainsKey("read_text"));
        Assert.Same(aliased.Tables, ((Func<Module>)(() =>
        {
            Module again = NewInterpreter().CreateModule(null);
            again.Interpreter.ImportPackage(again, "KScript.IO", "io");
            return again;
        }))().Tables);
    }

    [Fact]
    public void A_module_changes_only_its_own_copy_of_the_tables()
    {
        Module shared = NewInterpreter().CreateModule(null);
        Module own = NewInterpreter().CreateModule(null);
        own.OwnTables();
        PackageTables copy = own.Tables;
        Assert.False(copy.Shared);
        Assert.NotSame(shared.Tables, copy);
        own.OwnTables();
        Assert.Same(copy, own.Tables);

        own.Methods.Remove("string:upper");
        Assert.True(shared.Methods.ContainsKey("string:upper"));

        // Its own copy takes later imports itself, rather than leading to shared tables.
        own.Interpreter.ImportPackage(own, "KScript.Math", null);
        Assert.Same(copy, own.Tables);
        Assert.True(own.Commands.ContainsKey("sqrt"));
        Assert.False(shared.Commands.ContainsKey("sqrt"));

        // A module made without an interpreter starts from tables of its own.
        var bare = new Module(null, null, new KScript.Syntax.Text.SourceText(string.Empty), null);
        Assert.Empty(bare.Commands);
    }

    [Fact]
    public void A_short_lived_interpreter_reads_the_environment_once()
    {
        var request = NewInterpreter(shortLived: true);
        Assert.Same(request.ProcessEnvironment(), request.ProcessEnvironment());
        var script = NewInterpreter();
        Assert.NotSame(script.ProcessEnvironment(), script.ProcessEnvironment());
        Assert.Contains(script.ProcessEnvironment(), pair => pair.Key == "PATH");
    }

    [Fact]
    public void A_pages_expressions_are_parsed_once_for_every_request()
    {
        using var site = new TempSite(("index.html", "<h1>{ 1 + 2 }</h1>\n<p title=\"{ 'a' + 'b' }\">{ 2 * 3 }</p>"));
        string path = Path.GetFullPath(Path.Combine(site.Root, "index.html"));
        Assert.Contains("<h1>3</h1>", site.Render("index.html").Body);
        int kept = PageParses.Count(path);
        Assert.True(kept > 0);
        PageParses first = PageParses.For(path);
        Assert.Contains("<p title=\"ab\">6</p>", site.Render("index.html").Body);
        Assert.Equal(kept, PageParses.Count(path));
        Assert.Same(first, PageParses.For(path));
        Assert.Same(first.Text(0, "1 + 2"), first.Text(0, "1 + 2"));
        Assert.NotSame(first.Text(0, "1 + 2"), first.Text(2, "1 + 2"));

        // An edited page's new expressions are parsed when they are first rendered.
        site.Write("index.html", "<h1>{ 4 + 5 }</h1>");
        Assert.Contains("<h1>9</h1>", site.Render("index.html").Body);
        Assert.True(PageParses.Count(path) > kept);
    }

    [Fact]
    public void A_script_components_expressions_are_kept_once_however_many_requests_draw_it()
    {
        // The interpreter shares a script's parses between requests. The page side used to make new text objects for
        // each request, so every request added its own copies to them and the server's memory grew until it ran out.
        using var site = new TempSite(
            ("index.html", "<tag-list />"),
            ("_components/tag-list.kscript", "import KScript.Web\n\ntype TagList extends Component {\n  fn render() {\n    $tags = ['a', 'b']\n    return ```html\n    <ul class=\"tags-{ $tags->count() }\">\n      <for each=\"tag\" in=\"$tags\" at=\"n\"><li>{$n}: {$tag}</li></for>\n    </ul>\n    ```\n  }\n}\n"));
        string path = Path.GetFullPath(Path.Combine(site.Root, "_components", "tag-list.kscript"));
        Assert.Contains("<li>1: b</li>", site.Render("index.html").Body);
        Assert.Contains("class=\"tags-2\"", site.Render("index.html").Body);
        int kept = KScript.Runtime.Dependencies.ScriptCache.Server.Kept(path);
        Assert.True(kept > 0);
        for (int i = 0; i < 5; i++) Assert.Contains("<li>0: a</li>", site.Render("index.html").Body);
        Assert.Equal(kept, KScript.Runtime.Dependencies.ScriptCache.Server.Kept(path));
    }

    [Fact]
    public void A_request_is_let_go_once_it_is_answered()
    {
        // A script's parse is shared by every request, and a request's compiled blocks hold its interpreter. Kept by
        // the shared statements they were compiled from, they held every request's interpreter, modules and values
        // for as long as the server ran.
        using var site = new TempSite(
            ("index.html", "<count-up />"),
            ("_components/count-up.kscript", "import KScript.Web\n\ntype CountUp extends Component {\n  fn total(upto: int) {\n    $sum = 0\n    for n in 1..$upto {\n      if $n % 2 == 0 {\n        $sum += $n\n      }\n    }\n    return $sum\n  }\n\n  fn render() {\n    $all = .total(10)\n    return ```html\n    <p>{$all}</p>\n    ```\n  }\n}\n"));
        var requests = new List<WeakReference>();
        for (int i = 0; i < 4; i++) requests.Add(RenderOnce(site));
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.DoesNotContain(requests, r => r.IsAlive);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference RenderOnce(TempSite site)
    {
        var ctx = new PageContext(site.Root, null);
        Assert.Contains("<p>20</p>", PageRenderer.RenderFile(ctx, "index.html", null).Body);
        return new WeakReference(ctx);
    }

    [Fact]
    public void Kept_parses_start_again_past_their_limits()
    {
        PageParses.Clear();
        Assert.Equal(0, PageParses.Count("/site/busy.html"));
        PageParses busy = PageParses.For("/site/busy.html");
        for (int i = 0; i < PageParses.TextLimit; i++) busy.Text(0, "$n + " + i);
        Assert.Equal(PageParses.TextLimit, PageParses.Count("/site/busy.html"));
        Assert.NotSame(busy, PageParses.For("/site/busy.html"));
        Assert.Equal(0, PageParses.Count("/site/busy.html"));

        PageParses.Clear();
        for (int i = 0; i < PageParses.FileLimit; i++) PageParses.For("/site/page-" + i + ".html").Text(0, "1");
        Assert.Equal(1, PageParses.Count("/site/page-0.html"));
        PageParses.For("/site/one-more.html");
        Assert.Equal(0, PageParses.Count("/site/page-0.html"));
        PageParses.Clear();
    }
}

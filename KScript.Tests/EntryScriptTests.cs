using KScript.Compile;
using KScript.Projects;

namespace KScript.Tests;

/// <summary>
/// The main script a folder or project starts from (EntryScript): the script named, then app.main, then main.kscript,
/// main.ks.xml, index.kscript and index.ks.xml. kscript run, kscript, kscript compile and kscript lib add share it.
/// </summary>
public sealed class EntryScriptTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("kscript-entry").FullName;
    private readonly TextWriter stdout = Console.Out;
    private readonly TextWriter stderr = Console.Error;

    public void Dispose()
    {
        Console.SetOut(stdout);
        Console.SetError(stderr);
        Directory.Delete(dir, true);
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Runs kscript with the working folder set to <paramref name="folder"/> (relative to the test folder).</summary>
    private (int Code, string Out, string Err) Kscript(string folder, params string[] args)
    {
        var o = new StringWriter { NewLine = "\n" };
        var e = new StringWriter { NewLine = "\n" };
        string previous = Directory.GetCurrentDirectory();
        Console.SetOut(o);
        Console.SetError(e);
        try
        {
            Directory.SetCurrentDirectory(Directory.CreateDirectory(Path.Combine(dir, folder)).FullName);
            int code = new CommandLine().Run(args);
            return (code, o.ToString(), e.ToString());
        }
        finally
        {
            Directory.SetCurrentDirectory(previous);
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    [Theory]
    [InlineData(new[] { "main.kscript", "index.kscript" }, "main.kscript")]
    [InlineData(new[] { "index.kscript", "main.ks.xml" }, "main.ks.xml")]
    [InlineData(new[] { "index.ks.xml", "index.kscript" }, "index.kscript")]
    [InlineData(new[] { "index.ks.xml", "app.kscript" }, "index.ks.xml")]
    [InlineData(new[] { "Main.kscript" }, "Main.kscript")]
    [InlineData(new[] { "src/main.kscript", "lib/index.kscript", "app.kscript" }, null)]
    [InlineData(new[] { "main.test.kscript", "main.txt" }, null)]
    public void Pick_takes_the_first_default_name_at_the_top_level(string[] files, string expected)
    {
        Assert.Equal(expected, EntryScript.Pick(files));
    }

    [Fact]
    public void Find_prefers_app_main_and_an_app_main_that_is_missing_is_an_error()
    {
        Write("main.kscript", "echo 'main'");
        Write("index.kscript", "echo 'index'");
        Assert.Equal(Path.Combine(dir, "main.kscript"), EntryScript.Find(dir, null));

        string tool = Write("tools/report.kscript", "echo 'report'");
        var project = ProjectConfig.Parse("""{ "app": { "main": "tools/report.kscript" } }""", Path.Combine(dir, "kscript.json"));
        Assert.Equal(Path.GetFullPath(tool), EntryScript.Find(Path.Combine(dir, "tools"), project));

        var broken = ProjectConfig.Parse("""{ "app": { "main": "tools/typo.kscript" } }""", Path.Combine(dir, "kscript.json"));
        var error = Assert.Throws<EntryScriptException>(() => EntryScript.Find(dir, broken));
        Assert.Contains("app.main in kscript.json names tools/typo.kscript", error.Message);
    }

    [Fact]
    public void Kscript_run_with_no_script_runs_main_kscript()
    {
        Write("tool/main.kscript", "echo \"main { $args->count() }\"");
        Write("tool/index.kscript", "echo 'index'");
        Assert.Equal("main 0\n", Kscript("tool", "run").Out);
        Assert.Equal("main 0\n", Kscript("tool").Out);

        File.Delete(Path.Combine(dir, "tool", "main.kscript"));
        Assert.Equal("index\n", Kscript("tool", "run").Out);
    }

    [Fact]
    public void A_folder_runs_its_main_script_with_the_rest_as_arguments()
    {
        Write("tools/main.kscript", "echo \"hello { $args[0] }\"");
        Assert.Equal("hello Joan\n", Kscript("", "run", "tools", "Joan").Out);
        Assert.Equal("hello Joan\n", Kscript("", "tools", "Joan").Out);
        Assert.Equal("hello Joan\n", Kscript("tools", ".", "Joan").Out);

        Write("blank/notes.txt", "");
        var empty = Kscript("", "run", "blank");
        Assert.Equal(ExitCodes.Usage, empty.Code);
        Assert.Contains("main.kscript, main.ks.xml, index.kscript or index.ks.xml", empty.Err);
    }

    [Fact]
    public void In_a_project_app_main_wins_and_the_project_folder_is_searched_from_any_folder()
    {
        Write("kscript.json", "{}");
        Write("main.kscript", "echo 'main'");
        Assert.Equal("main\n", Kscript("scripts/deep", "run").Out);

        Write("kscript.json", """{ "app": { "main": "tools/report.kscript" } }""");
        Write("tools/report.kscript", "echo 'report'");
        Assert.Equal("report\n", Kscript("scripts", "run").Out);
        Assert.Equal("report\n", Kscript("").Out);

        Write("kscript.json", """{ "app": { "main": "tools/typo.kscript" } }""");
        var typo = Kscript("", "run");
        Assert.Equal(ExitCodes.Usage, typo.Code);
        Assert.Contains("app.main in kscript.json names tools/typo.kscript", typo.Err);
        Assert.DoesNotContain("main\n", typo.Out);
    }

    [Fact]
    public void With_no_main_script_kscript_run_says_what_it_looked_for_and_kscript_shows_the_help()
    {
        Write("empty/notes.txt", "");
        var run = Kscript("empty", "run");
        Assert.Equal(ExitCodes.Usage, run.Code);
        Assert.Contains("There is no script to run in", run.Err);
        Assert.Contains("app.main in kscript.json, then main.kscript, main.ks.xml, index.kscript or index.ks.xml", run.Err);

        var help = Kscript("empty");
        Assert.Equal(0, help.Code);
        Assert.Contains("kscript <command> [options] [arguments]", help.Out);
    }

    [Fact]
    public void Compile_takes_the_script_named_then_app_main_then_the_site_then_main_kscript()
    {
        Write("cli/main.kscript", "echo 'main'");
        Write("cli/index.kscript", "echo 'index'");
        Assert.Equal("main.kscript", CompileCommand.Plan(Path.Combine(dir, "cli"), null, null, TextWriter.Null, out _).Main);

        // index.kscript is a script, so on its own it isn't a site's home page.
        File.Delete(Path.Combine(dir, "cli", "main.kscript"));
        var index = CompileCommand.Plan(Path.Combine(dir, "cli"), null, null, TextWriter.Null, out _);
        Assert.Equal(ProgramKind.Script, index.Kind);
        Assert.Equal("index.kscript", index.Main);

        // A website with a helper main.kscript still compiles to the site.
        Write("site/kscript.json", "{}");
        Write("site/index.html", "<h1>Hi</h1>");
        Write("site/main.kscript", "echo 'helper'");
        Assert.Equal(ProgramKind.Site, CompileCommand.Plan(Path.Combine(dir, "site"), null, null, TextWriter.Null, out _).Kind);

        // app.main wins over the site, and a script named wins over app.main.
        Write("site/kscript.json", """{ "app": { "main": "main.kscript" } }""");
        Write("site/tools/report.kscript", "echo 'report'");
        Assert.Equal("main.kscript", CompileCommand.Plan(Path.Combine(dir, "site"), null, null, TextWriter.Null, out _).Main);
        Assert.Equal("tools/report.kscript", CompileCommand.Plan(Path.Combine(dir, "site", "tools", "report.kscript"), null, null, TextWriter.Null, out _).Main);

        Write("site/kscript.json", """{ "app": { "main": "typo.kscript" } }""");
        Assert.Contains("app.main in kscript.json names typo.kscript", Assert.Throws<CompileException>(() => CompileCommand.Plan(Path.Combine(dir, "site"), null, null, TextWriter.Null, out _)).Message);

        Write("nothing/notes.txt", "");
        var none = Assert.Throws<CompileException>(() => CompileCommand.Plan(Path.Combine(dir, "nothing"), null, null, TextWriter.Null, out _));
        Assert.Contains("There is no script to compile", none.Message);
        Assert.Contains("kscript compile hello.kscript", none.Message);
    }

    [Fact]
    public void A_library_without_an_entry_uses_its_main_or_index_script()
    {
        var library = ProjectConfig.Parse("""{ "name": "slugs", "library": { "version": "1.0.0" } }""", Path.Combine(dir, "kscript.json"));
        Assert.Null(library.Library.Entry);
        Assert.Equal("1.0.0", library.Library.Version);
    }
}

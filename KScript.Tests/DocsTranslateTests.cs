using System.Text.Json;

using KScript.Docs;
using KScript.Docs.Translation;


using Xunit;

namespace KScript.Tests;

/// <summary><c>kscript docs --translate</c>: an exported copy of the docs in other languages, from locale files.</summary>
public sealed class DocsTranslateTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "kscript-docs-translate-test-" + Guid.NewGuid().ToString("N"));

    private string Docs => Path.Combine(root, "docs");

    private string Locales => Path.Combine(root, "locales");

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    private const string Guide =
        "<!DOCTYPE html><html lang=\"en\"><head><title>Getting started</title>"
        + "<meta name=\"description\" content=\"How to start\"></head>"
        + "<body><header><a href=\"index.html\">KScript</a></header><main>"
        + "<p>Run <code>kscript new</code> to make a <a href=\"projects.html\">project</a>.<br/>Then serve it.</p>"
        + "<img src=\"a.png\" alt=\"A picture\"><pre>print('kept')</pre></main></body></html>";

    private void Write(string file, string text)
    {
        string path = Path.Combine(root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
    }

    private void Export()
    {
        Write("docs/guide/start.html", Guide);
        Write("docs/guide/start/next.html", "<html><body><header></header><p>Next steps</p></body></html>");
        Write("docs/index.html", "<html><body><header></header><p>Next steps</p><p>Home page</p></body></html>");
        Write("docs/assets/search.js", "window.KS_SEARCH = [{\"t\":\"Getting started\",\"u\":\"guide/start.html\"}];\n");
        Directory.CreateDirectory(Path.Combine(Locales, "de"));
    }

    private (int Code, string Output, string Error) Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int code = DocsCommand.Run(new[] { "--translate", Docs, "--locales", Locales }.Concat(args).ToArray(), output, error);
        return (code, output.ToString(), error.ToString());
    }

    // Fills in the pieces --missing wrote with a German stand-in, keeping each placeholder.
    private void FillIn(string todo, Func<string, string> translate)
    {
        var doc = JsonDocument.Parse(File.ReadAllText(todo));
        var filled = new Dictionary<string, object>();
        foreach (JsonProperty lang in doc.RootElement.EnumerateObject())
        {
            var pieces = lang.Value.GetProperty("pieces").EnumerateArray().Select(p =>
            {
                string english = p.TryGetProperty("html", out JsonElement h) ? h.GetString() : p.GetProperty("text").GetString();
                return new Dictionary<string, string> { ["id"] = p.GetProperty("id").GetString(), ["t"] = translate(english) };
            }).ToList();
            filled[lang.Name] = new Dictionary<string, object> { ["pieces"] = pieces };
        }
        File.WriteAllText(todo, JsonSerializer.Serialize(filled));
    }

    [Fact]
    public void Missing_import_and_publish_translate_the_words_and_keep_code_and_links()
    {
        Export();
        string todo = Path.Combine(root, "todo.json");

        var (code, output, _) = Run("--check");
        Assert.Equal(1, code);
        Assert.Contains("de: 6 of 6 pieces have no translation", output);

        Assert.Equal(0, Run("--missing", todo).Code);
        string written = File.ReadAllText(todo);
        Assert.Contains("Run <c1/> to make a <2>project</2>.<3/>Then serve it.", written);
        Assert.Contains("German, addressing the reader as du", written);

        FillIn(todo, english => english switch
        {
            "Run <c1/> to make a <2>project</2>.<3/>Then serve it." => "Führe <c1/> aus, um ein <2>Projekt</2> anzulegen.<3/>Dann starte es.",
            _ => "DE " + english,
        });
        (code, output, _) = Run("--import", todo);
        Assert.Equal(0, code);
        Assert.Contains("Added 6 translations", output);
        Assert.Equal(0, Run("--check").Code);

        // Each translation is in the file for the pages it is on.
        Assert.True(File.Exists(Path.Combine(Locales, "de", "guide-start.json")));
        Assert.True(File.Exists(Path.Combine(Locales, "de", "index.json")));
        Assert.True(File.Exists(Path.Combine(Locales, "de", "shared.json")), "Next steps is on two groups' pages");
        Assert.True(File.Exists(Path.Combine(Locales, "de", "search.json")) || File.ReadAllText(Path.Combine(Locales, "de", "guide-start.json")).Contains("DE Getting started"));

        Assert.Equal(0, Run().Code);
        string german = File.ReadAllText(Path.Combine(Docs, "de", "guide", "start.html"));
        Assert.Contains("<html lang=\"de\">", german);
        Assert.Contains("<title>DE Getting started</title>", german);
        Assert.Contains("content=\"DE How to start\"", german);
        Assert.Contains("<p>Führe <code>kscript new</code> aus, um ein <a href=\"projects.html\">Projekt</a> anzulegen.<br>Dann starte es.</p>", german);
        Assert.Contains("<pre>print('kept')</pre>", german);
        Assert.Contains("class=\"lang-menu\"", german);
        Assert.Contains("href=\"../../guide/start.html\" hreflang=\"en\"", german);
        Assert.Contains("\"t\":\"DE Getting started\"", File.ReadAllText(Path.Combine(Docs, "de", "assets", "search.js")));

        // The English page gets the menu and the script that follows a reader's language.
        string english = File.ReadAllText(Path.Combine(Docs, "guide", "start.html"));
        Assert.Contains("class=\"lang-menu\"", english);
        Assert.Contains("orimovo_lang", english);
        Assert.Contains("<title>Getting started</title>", english);
    }

    [Fact]
    public void The_version_picker_keeps_the_language_and_the_not_found_page_cannot_loop()
    {
        Export();
        Write("docs/404.html", "<html><head><title>Page not found</title></head><body><header></header><p>Next steps</p></body></html>");
        Assert.Equal(0, Run().Code);

        // A language's copy is a folder deeper, so its picker starts from two folders up and stays in the language.
        string german = File.ReadAllText(Path.Combine(Docs, "de", "guide", "start.html"));
        Assert.Contains("p.id!=='version-picker'", german);
        Assert.Contains("new URL(\"../../\",location.href),lang=\"de/\"", german);
        Assert.Contains("new URL(\"../\",location.href),lang=\"\"", File.ReadAllText(Path.Combine(Docs, "guide", "start.html")));
        Assert.Contains("new URL(\"./\",location.href),lang=\"\"", File.ReadAllText(Path.Combine(Docs, "index.html")));

        // A server shows 404.html at the missing page's address, where "de/404.html" is missing too: it only
        // moves to the reader's language at its own address, and a language's copy never moves.
        string missing = File.ReadAllText(Path.Combine(Docs, "404.html"));
        Assert.Contains("if(!/\\/404(\\.html)?$/.test(location.pathname))return;", missing);
        Assert.Contains("location.replace(''+l+'/404.html'", missing);
        Assert.DoesNotContain("location.replace", File.ReadAllText(Path.Combine(Docs, "de", "404.html")));
        Assert.DoesNotContain("test(location.pathname)", File.ReadAllText(Path.Combine(Docs, "guide", "start.html")));
    }

    [Fact]
    public void A_translation_that_loses_a_placeholder_is_refused()
    {
        Export();
        string todo = Path.Combine(root, "todo.json");
        Assert.Equal(0, Run("--missing", todo).Code);
        FillIn(todo, english => english.StartsWith("Run ", StringComparison.Ordinal) ? "Führe kscript new aus." : "DE " + english);
        var (code, output, _) = Run("--import", todo);
        Assert.Equal(1, code);
        Assert.Contains("the placeholders don't match the English", output);
        Assert.Contains("de: 1 of 6 pieces have no translation", Run("--check").Output);
    }

    [Fact]
    public void Markup_and_code_become_numbered_placeholders_and_come_back()
    {
        string source = "Use <code>x</code> in <a href=\"y.html\"><em>this</em></a> file.<br>";
        var (masked, _) = DocsTranslator.Mask(source);
        Assert.Equal("Use <c1/> in <2><3>this</3></2> file.<4/>", masked);
        Assert.Equal("Nutze <code>x</code> in <a href=\"y.html\"><em>dieser</em></a> Datei.<br>", DocsTranslator.Unmask("Nutze <c1/> in <2><3>dieser</3></2> Datei.<4/>", source));
        Assert.Null(DocsTranslator.Unmask("Nutze in <2><3>dieser</3></2> Datei.<4/>", source));
        Assert.Null(DocsTranslator.Unmask("Nutze <c1/> <b>in</b> <2><3>dieser</3></2> Datei.<4/>", source));
    }

    [Fact]
    public void Keys_are_the_language_kind_and_english_hashed()
    {
        // The key the docs' translations have always used: sha256 of lang, kind and source, base64url, 22 characters.
        Assert.Equal(22, DocsTranslator.Key("de", "text", "Hello").Length);
        Assert.NotEqual(DocsTranslator.Key("de", "text", "Hello"), DocsTranslator.Key("fr", "text", "Hello"));
        Assert.Equal(DocsTranslator.Key("de", "html", "a"), DocsTranslator.Key("de", "html", "a"));
    }

    [Fact]
    public void The_options_go_together()
    {
        Export();
        Assert.Equal(ExitCodes.Usage, DocsCommand.Run(new[] { "--translate", Docs }, new StringWriter(), new StringWriter()));
        Assert.Equal(ExitCodes.Usage, DocsCommand.Run(new[] { "--check" }, new StringWriter(), new StringWriter()));
        Assert.Equal(ExitCodes.Usage, Run("--check", "--missing", "x.json").Code);
        Assert.Equal(ExitCodes.Usage, Run("--prune").Code);
        var error = new StringWriter();
        Assert.Equal(ExitCodes.Usage, DocsCommand.Run(new[] { "--translate", Docs, "--locales", Locales, "--langs", "xx" }, new StringWriter(), error));
        Assert.Contains("can't describe xx", error.ToString());
    }
}

using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

using KScript.Docs;

using Xunit;

namespace KScript.Tests;

/// <summary><c>kscript docs --export-to</c>: the docs as plain files that work offline.</summary>
public sealed class DocsExportTests : IDisposable
{
    private static readonly Lazy<(DocsSite Site, string Folder)> Exported = new Lazy<(DocsSite, string)>(() =>
    {
        string folder = Path.Combine(Path.GetTempPath(), "kscript-docs-export-test-" + Guid.NewGuid().ToString("N"));
        DocsSite site = DocsSite.Build();
        site.Export(folder);
        return (site, folder);
    });

    private readonly List<string> folders = new List<string>();

    public void Dispose()
    {
        foreach (string folder in folders)
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    private string NewFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "kscript-docs-export-test-" + Guid.NewGuid().ToString("N"));
        folders.Add(folder);
        return folder;
    }

    private static string Folder => Exported.Value.Folder;

    private static IEnumerable<string> PageFiles => Directory.EnumerateFiles(Folder, "*.html", SearchOption.AllDirectories);

    [Fact]
    public void Every_page_is_written_as_its_own_html_file()
    {
        DocsSite site = Exported.Value.Site;
        foreach (DocPage page in site.Pages)
            Assert.True(File.Exists(Path.Combine(Folder, DocsSite.PageFile(page.Path))), page.Path);
        Assert.True(File.Exists(Path.Combine(Folder, "index.html")));
        Assert.True(File.Exists(Path.Combine(Folder, "guide", "language.html")));
        foreach (string asset in new[] { "docs.css", "docs.js", "favicon.svg", "search.js" })
            Assert.True(File.Exists(Path.Combine(Folder, "assets", asset)), asset);
        // An export is plain files: nothing for kscript serve.
        Assert.False(File.Exists(Path.Combine(Folder, "routes.ks.xml")));
        Assert.False(Directory.Exists(Path.Combine(Folder, "_pages")));
    }

    [Fact]
    public void Every_link_is_relative_and_leads_to_a_file_in_the_export()
    {
        var link = new Regex(@" (?:href|src)=""([^""]*)""");
        foreach (string file in PageFiles)
        {
            string html = File.ReadAllText(file);
            foreach (Match m in link.Matches(html))
            {
                string url = WebUtility.HtmlDecode(m.Groups[1].Value);
                Assert.False(url.StartsWith("/", StringComparison.Ordinal), $"{file} links to {url}, which needs a server");
                if (url.StartsWith('#') || Regex.IsMatch(url, "^[a-z]+:")) continue;
                string path = url.Split('#', '?')[0];
                string target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file), path));
                Assert.True(File.Exists(target), $"{file} links to {url}, which isn't in the export");
            }
        }
    }

    [Fact]
    public void Each_page_says_where_the_top_of_the_export_is()
    {
        Assert.Contains("<html lang=\"en\" data-root=\"\"", File.ReadAllText(Path.Combine(Folder, "index.html")));
        Assert.Contains("<html lang=\"en\" data-root=\"../\"", File.ReadAllText(Path.Combine(Folder, "guide", "language.html")));
        Assert.Contains("href=\"../assets/docs.css\"", File.ReadAllText(Path.Combine(Folder, "guide", "language.html")));
        Assert.Equal("", DocsSite.RootFrom("/"));
        Assert.Equal("../../", DocsSite.RootFrom("/reference/methods/map"));
    }

    [Fact]
    public void Site_urls_become_files_and_unknown_pages_go_to_the_not_found_page()
    {
        DocsSite site = Exported.Value.Site;
        Assert.Equal("index.html", site.ExportedUrl("/"));
        Assert.Equal("guide/language.html#types", site.ExportedUrl("/guide/language#types"));
        Assert.Equal("index.html?q=map", site.ExportedUrl("/?q=map"));
        Assert.Equal("assets/docs.css", site.ExportedUrl("/assets/docs.css"));
        Assert.Equal("404.html", site.ExportedUrl("/guide/no-such-page"));
    }

    [Fact]
    public void Search_works_without_a_server()
    {
        string script = File.ReadAllText(Path.Combine(Folder, "assets", "search.js"));
        Assert.StartsWith("window.KScriptDocsSearch = [", script);
        string json = script.Substring(script.IndexOf('['), script.LastIndexOf(']') - script.IndexOf('[') + 1);
        var entries = JsonDocument.Parse(json).RootElement.EnumerateArray().ToList();
        Assert.Equal(Exported.Value.Site.Search.Count, entries.Count);
        foreach (JsonElement entry in entries)
        {
            string url = entry.GetProperty("u").GetString();
            Assert.False(url.StartsWith("/", StringComparison.Ordinal), url);
            Assert.True(File.Exists(Path.Combine(Folder, url.Split('#', '?')[0])), url);
        }
        Assert.Contains(entries, e => e.GetProperty("t").GetString() == "list->map()" && e.GetProperty("u").GetString() == "reference/methods/list.html#m-map");
        // The page script reads the index from search.js when the page says it's an exported copy.
        string js = File.ReadAllText(Path.Combine(Folder, "assets", "docs.js"));
        Assert.Contains("SITE_ROOT + 'assets/search.js'", js);
    }

    [Fact]
    public void Try_it_boxes_become_code_with_a_hidden_placeholder()
    {
        string html = File.ReadAllText(Path.Combine(Folder, "guide", "getting-started.html"));
        Assert.DoesNotContain("class=\"try\"", html);
        Assert.DoesNotContain("open-playground", html);
        Assert.Contains("<div class=\"kscript-example\" data-example=\"guide-getting-started-1\">", html);
        Assert.Contains($"<template class=\"{DocsSite.ExamplePlaceholderClass}\" data-example=\"guide-getting-started-1\" data-format=\"kscript\"", html);
        foreach (string file in PageFiles)
        {
            string page = File.ReadAllText(file);
            Assert.DoesNotContain("class=\"try\"", page);
            Assert.DoesNotContain(DocsSite.TryItIntro, page);
            Assert.DoesNotContain("Open in playground", page);
        }
    }

    [Fact]
    public void A_placeholder_carries_the_example_in_both_formats()
    {
        string html = File.ReadAllText(Path.Combine(Folder, "index.html"));
        Assert.Contains(DocsSite.ExportedTryItIntro, html);
        Match placeholder = Regex.Match(html, @"<template class=""kscript-try"" data-example=""index-1""([^>]*)></template>");
        Assert.True(placeholder.Success);
        var data = Regex.Matches(placeholder.Groups[1].Value, @"data-([a-z]+)=""([^""]*)""").ToDictionary(m => m.Groups[1].Value, m => WebUtility.HtmlDecode(m.Groups[2].Value));
        Assert.Equal("xml", data["format"]);
        Assert.Equal(DocsSite.HelloExample, data["xml"]);
        Assert.Contains("echo \"Hello, { $name }!\"", data["kscript"]);
        // The code is still there to read, in the reader's format.
        Assert.Contains("<div class=\"kscript-example\" data-example=\"index-1\"><div class=\"code-pair\">", html);
    }

    [Fact]
    public void The_playground_page_says_how_to_run_scripts()
    {
        string html = File.ReadAllText(Path.Combine(Folder, "playground.html"));
        Assert.Contains("needs <code>kscript docs</code>", html);
        Assert.Contains("data-example=\"playground\" data-format=\"xml\"", html);
        Assert.Contains("data-title=\"playground\"", html);
        Assert.DoesNotContain("class=\"try\"", html);
    }

    [Fact]
    public void The_served_site_keeps_its_try_it_boxes()
    {
        DocsSite site = Exported.Value.Site;
        string served = site.Render(site.Find("/guide/getting-started"));
        Assert.Contains("class=\"try\"", served);
        Assert.Contains("Open in playground", served);
        Assert.DoesNotContain("data-root", served);
        Assert.DoesNotContain("kscript-try", served);
    }

    [Fact]
    public void Docs_export_to_writes_the_folder()
    {
        string folder = NewFolder();
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, DocsCommand.Run(new[] { "--export-to", folder, "--syntax", "xml" }, output, error));
        Assert.Contains($"Wrote {DocsSite.Build().Pages.Count} pages of KScript docs to {folder}", output.ToString());
        Assert.Contains("data-format=\"xml\"", File.ReadAllText(Path.Combine(folder, "index.html")));
        Assert.True(File.Exists(Path.Combine(folder, "guide", "install.html")));

        // Exporting again replaces the pages and keeps anything else in the folder.
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "mine");
        Assert.Equal(0, DocsCommand.Run(new[] { $"--export-to={folder}" }, output, error));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(folder, "notes.txt")));
        Assert.Contains("data-format=\"kscript\"", File.ReadAllText(Path.Combine(folder, "index.html")));
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public void Docs_export_to_problems()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(2, DocsCommand.Run(new[] { "--export-to" }, output, error));
        Assert.Contains("--export-to needs a folder, e.g. --export-to kscript-docs", error.ToString());
        Assert.Equal(2, DocsCommand.Run(new[] { "--export-to", NewFolder(), "--project" }, output, error));
        Assert.Contains("use one at a time", error.ToString());

        string file = Path.Combine(NewFolder(), "taken");
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, "a file");
        Assert.Equal(1, DocsCommand.Export(file, "kscript", output, error));
        Assert.Contains("is a file. --export-to needs a folder", error.ToString());

        Assert.Equal(0, DocsCommand.Run(new[] { "--help" }, output, error));
        Assert.Contains("--export-to folder", output.ToString());
    }

    [Fact]
    public void A_copy_on_a_website_gets_a_version_picker_and_the_site_s_stylesheet()
    {
        string folder = NewFolder();
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, DocsCommand.Run(new[] { "--export-to", folder, "--versions", "/docs/versions.json", "--stylesheet", "/assets/theme.css" }, output, error));
        Assert.Equal(string.Empty, error.ToString());

        foreach (string file in new[] { "index.html", "guide/language.html" })
        {
            string html = File.ReadAllText(Path.Combine(folder, file));
            Assert.Contains("<select id=\"version-picker\" data-versions=\"/docs/versions.json\">", html);
            Assert.Contains("<link rel=\"stylesheet\" href=\"/assets/theme.css\"></head>", html);
            Assert.DoesNotContain("<span class=\"version\">", html);
        }
        Assert.DoesNotContain("version-picker", File.ReadAllText(Path.Combine(Folder, "index.html")));
    }

    [Fact]
    public void Versions_and_stylesheet_need_export_to()
    {
        foreach (string option in new[] { "--versions", "--stylesheet" })
        {
            var output = new StringWriter();
            var error = new StringWriter();
            Assert.Equal(2, DocsCommand.Run(new[] { option, "/x" }, output, error));
            Assert.Contains($"{option} goes with --export-to", error.ToString());
        }
    }

    [Fact]
    public void A_published_copy_has_no_playground_edit_links_or_notes_about_the_export()
    {
        string folder = NewFolder();
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, DocsCommand.Run(new[] { "--export-to", folder, "--published" }, output, error));
        Assert.Equal(string.Empty, error.ToString());

        Assert.False(File.Exists(Path.Combine(folder, "playground.html")));
        foreach (string page in Directory.GetFiles(folder, "*.html", SearchOption.AllDirectories))
        {
            string html = File.ReadAllText(page);
            Assert.DoesNotContain("Edit this page on GitHub</a>", html);
            Assert.DoesNotContain("playground.html", html);
            Assert.DoesNotContain("written by <code>kscript docs --export-to</code>", html);
        }
        string home = File.ReadAllText(Path.Combine(folder, "index.html"));
        Assert.Contains("run it with <code>kscript</code>", home);
        Assert.DoesNotContain(">Playground<", home);
        Assert.DoesNotContain("playground", File.ReadAllText(Path.Combine(folder, "assets", "search.js")));

        // The served docs and a plain export keep them.
        Assert.Contains("Edit this page on GitHub", File.ReadAllText(Path.Combine(Folder, "guide", "language.html")));
        Assert.True(File.Exists(Path.Combine(Folder, "playground.html")));
    }

    [Fact]
    public void Hide_leaves_out_pages_paths_and_entries_with_every_link_to_them()
    {
        string folder = NewFolder();
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, DocsCommand.Run(new[] { "--export-to", folder, "--hide", "guide/roadmap, /reference/methods/*,/reference/ai#cmd-chat,edit-links" }, output, error));
        Assert.Equal(string.Empty, error.ToString());

        Assert.False(File.Exists(Path.Combine(folder, "guide", "roadmap.html")));
        Assert.False(Directory.Exists(Path.Combine(folder, "reference", "methods")));
        Assert.True(File.Exists(Path.Combine(folder, "playground.html")));
        string ai = File.ReadAllText(Path.Combine(folder, "reference", "ai.html"));
        Assert.DoesNotContain("id=\"cmd-chat\"", ai);
        Assert.Contains("id=\"el-llm\"", ai);
        Assert.DoesNotContain("Roadmap", File.ReadAllText(Path.Combine(folder, "guide.html")));
        foreach (string page in Directory.GetFiles(folder, "*.html", SearchOption.AllDirectories))
        {
            string html = File.ReadAllText(page);
            Assert.DoesNotContain("roadmap.html", html);
            Assert.DoesNotContain("href=\"reference/methods/", html.Replace("../", string.Empty));
            Assert.DoesNotContain("#cmd-chat\"", html);
            Assert.DoesNotContain("Edit this page on GitHub</a>", html);
        }
        string search = File.ReadAllText(Path.Combine(folder, "assets", "search.js"));
        Assert.DoesNotContain("roadmap", search);
        Assert.DoesNotContain("#cmd-chat", search);
    }

    [Fact]
    public void A_config_file_replaces_pages_adds_content_and_copies_files()
    {
        string config = NewFolder();
        Directory.CreateDirectory(Path.Combine(config, "files", "illustrations"));
        File.WriteAllText(Path.Combine(config, "files", "illustrations", "flow.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        File.WriteAllText(Path.Combine(config, "install.md"), "# Install\n\nDownload it from our site.\n");
        File.WriteAllText(Path.Combine(config, "hero.md"), "![How a script runs](/illustrations/flow.svg)\n\n## Before you start\n\nRead this.\n");
        File.WriteAllText(Path.Combine(config, "end.md"), "Questions? Ask us.\n");
        File.WriteAllText(Path.Combine(config, "docs.json"), """
            { "published": true, "hide": ["/guide/roadmap"], "pages": { "/guide/install": "install.md" },
              "before": { "/guide/language": "hero.md" }, "after": { "/": "end.md" }, "files": "files",
              "stylesheet": "/assets/site.css", "syntax": "xml" }
            """);
        string folder = NewFolder();
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, DocsCommand.Run(new[] { "--export-to", folder, "--config", Path.Combine(config, "docs.json") }, output, error));
        Assert.Equal(string.Empty, error.ToString());

        Assert.False(File.Exists(Path.Combine(folder, "playground.html")));
        Assert.False(File.Exists(Path.Combine(folder, "guide", "roadmap.html")));
        Assert.True(File.Exists(Path.Combine(folder, "illustrations", "flow.svg")));
        string install = File.ReadAllText(Path.Combine(folder, "guide", "install.html"));
        Assert.Contains("Download it from our site.", install);
        Assert.DoesNotContain("kscript update", install);
        string language = File.ReadAllText(Path.Combine(folder, "guide", "language.html"));
        Assert.Contains("<img src=\"../illustrations/flow.svg\" alt=\"How a script runs\"", language);
        Assert.Contains("href=\"#before-you-start\">Before you start</a>", language);
        Assert.True(language.IndexOf("Before you start", StringComparison.Ordinal) > language.IndexOf("</h1>", StringComparison.Ordinal));
        string home = File.ReadAllText(Path.Combine(folder, "index.html"));
        Assert.Contains("Questions? Ask us.", home);
        Assert.Contains("data-format=\"xml\"", home);
        Assert.Contains("<link rel=\"stylesheet\" href=\"/assets/site.css\"></head>", home);
    }

    [Fact]
    public void Export_settings_that_match_nothing_write_nothing()
    {
        string folder = NewFolder();
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(2, DocsCommand.Run(new[] { "--export-to", folder, "--hide", "/guide/nope,/reference/ai#nope" }, output, error));
        Assert.Contains("The docs have no /guide/nope, /reference/ai#nope", error.ToString());
        Assert.False(Directory.Exists(folder));

        string config = Path.Combine(NewFolder(), "docs.json");
        Directory.CreateDirectory(Path.GetDirectoryName(config));
        File.WriteAllText(config, "{ \"hidden\": [] }");
        Assert.Equal(2, DocsCommand.Run(new[] { "--export-to", folder, "--config", config }, output, error));
        Assert.Contains("\"hidden\", which isn't a docs export setting", error.ToString());
        File.WriteAllText(config, "{ \"pages\": { \"/guide/install\": \"missing.md\" } }");
        Assert.Equal(2, DocsCommand.Run(new[] { "--export-to", folder, "--config", config }, output, error));
        Assert.Contains("there's no", error.ToString());

        foreach (string option in new[] { "--hide", "--config", "--published" })
        {
            error = new StringWriter();
            Assert.Equal(2, DocsCommand.Run(option == "--published" ? new[] { option } : new[] { option, "x" }, output, error));
            Assert.Contains($"{option} goes with --export-to", error.ToString());
        }
    }
}

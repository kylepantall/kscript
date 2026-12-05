using System.Text;
using System.Text.Json.Nodes;

using KScript.Docs;

using KScript.LanguageServer;
using KScript.Runtime;
using KScript.Syntax;

namespace KScript.Tests;

/// <summary>
/// Cmd-click on a built-in in the editor: the links the language server puts on built-ins, the popup's and full page's
/// entry for each, the KScript Docs pane's search, and the page's Run and format tabs, as the VS Code extension asks
/// for them.
/// </summary>
public sealed class EditorDocsTests
{
    private static readonly Lazy<EditorDocs> Docs = new Lazy<EditorDocs>(() => new EditorDocs());

    private const string Uri = "file:///work/main.kscript";
    private const string Popup = "kscript.docs.popup";

    private const string Script = """
        type Repo {
          name: string
        }

        fn load(path: string): Repo {
          try {
            return @read_json($path, as: Repo)
          } catch Shape {
            throw Validation(message: "{ $path } doesn't fit Repo")
          }
        }

        try {
          $repo = @load('./repo.json')
          echo $repo.name->upper()
        } catch Validation as err {
          echo $err.message
        }
        """;

    private static EditorDocsSource Source() => new EditorDocsSource
    {
        Entry = Docs.Value.Entry,
        Search = Docs.Value.Search,
        Run = Docs.Value.Run,
        Convert = Docs.Value.Convert,
        Assets = Docs.Value.Assets,
    };

    #region Conversation

    private static byte[] Frame(JsonObject message)
    {
        message["jsonrpc"] = "2.0";
        byte[] body = Encoding.UTF8.GetBytes(message.ToJsonString());
        return Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n").Concat(body).ToArray();
    }

    private static JsonObject Req(int id, string method, JsonNode p = null) => new JsonObject { ["id"] = id, ["method"] = method, ["params"] = p };

    private static JsonObject Init(string popup = Popup) => Req(1, "initialize", new JsonObject
    {
        ["capabilities"] = new JsonObject(),
        ["initializationOptions"] = popup == null ? null : new JsonObject { ["docsPopupCommand"] = popup },
    });

    private static JsonObject Open(string text = Script) => new JsonObject
    {
        ["method"] = "textDocument/didOpen",
        ["params"] = new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = Uri, ["languageId"] = "kscript", ["version"] = 1, ["text"] = text } },
    };

    private static JsonObject Doc() => new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = Uri } };

    /// <summary>The server's answers to the requests, by id, after an initialize (with the popup command unless null) and the script opened.</summary>
    private static Dictionary<int, JsonNode> Ask(EditorDocsSource docs, string popup, params JsonObject[] requests)
    {
        var messages = new[] { Init(popup), new JsonObject { ["method"] = "initialized", ["params"] = new JsonObject() }, Open() }.Concat(requests)
            .Append(Req(999, "shutdown")).Append(new JsonObject { ["method"] = "exit" });
        using var input = new MemoryStream(messages.SelectMany(Frame).ToArray());
        using var output = new MemoryStream();
        new KScriptLanguageServer(input, output, null, docs).RunAsync().GetAwaiter().GetResult();
        var answers = new Dictionary<int, JsonNode>();
        string text = Encoding.UTF8.GetString(output.ToArray());
        for (int at = 0; at < text.Length;)
        {
            int headerEnd = text.IndexOf("\r\n\r\n", at, StringComparison.Ordinal);
            int length = int.Parse(text.Substring(at, headerEnd - at).Split(':')[1].Trim());
            var message = (JsonObject)JsonNode.Parse(text.Substring(headerEnd + 4, length));
            if (message["id"] is JsonValue id && message.ContainsKey("result")) answers[id.GetValue<int>()] = message["result"];
            at = headerEnd + 4 + length;
        }
        return answers;
    }

    private static (int Line, int Character) Where(string word, int nth = 0)
    {
        int offset = -1;
        for (int i = 0; i <= nth; i++) offset = Script.IndexOf(word, offset + 1, StringComparison.Ordinal);
        string before = Script.Substring(0, offset);
        return (before.Count(c => c == '\n'), offset - before.LastIndexOf('\n') - 1);
    }

    private static string WordAt(JsonNode range)
    {
        string line = Script.Split('\n')[range["start"]["line"].GetValue<int>()];
        int start = range["start"]["character"].GetValue<int>();
        return line.Substring(start, range["end"]["character"].GetValue<int>() - start);
    }

    #endregion

    [Fact]
    public void Built_ins_are_links_that_show_their_docs_and_the_scripts_own_names_are_not()
    {
        JsonArray links = Ask(Source(), Popup, Req(2, "textDocument/documentLink", Doc()))[2].AsArray();
        var docsLinks = links.Where(l => l["target"].GetValue<string>().StartsWith("command:" + Popup + "?", StringComparison.Ordinal)).ToList();
        var words = docsLinks.Select(l => WordAt(l["range"])).ToList();

        foreach (string word in new[] { "Shape", "Validation", "echo", "@read_json", "upper", "try", "catch", "throw", "string" })
            Assert.True(words.Contains(word), word + " is not a link: " + string.Join(", ", words));
        Assert.Equal(2, words.Count(w => w == "Validation"));
        // The script's own type and function go to their definitions, as before; variables and fields aren't built-ins.
        foreach (string word in new[] { "Repo", "load", "@load", "path", "repo", "name", "message", "err" })
            Assert.DoesNotContain(word, words);

        // The link carries what the popup needs: the name to look up and where the word is.
        JsonNode shape = docsLinks.Single(l => WordAt(l["range"]) == "Shape");
        var args = JsonNode.Parse(System.Uri.UnescapeDataString(shape["target"].GetValue<string>().Split('?', 2)[1])).AsArray();
        var (line, character) = Where("Shape");
        Assert.Equal(new object[] { "Shape", Uri, line, character }, new object[] { args[0].GetValue<string>(), args[1].GetValue<string>(), args[2].GetValue<int>(), args[3].GetValue<int>() });
        Assert.Equal("Show the KScript docs for Shape", shape["tooltip"].GetValue<string>());

        JsonNode method = docsLinks.Single(l => WordAt(l["range"]) == "upper");
        Assert.Equal("string->upper", JsonNode.Parse(System.Uri.UnescapeDataString(method["target"].GetValue<string>().Split('?', 2)[1]))[0].GetValue<string>());
    }

    [Fact]
    public void A_built_in_error_type_has_a_hover_with_what_it_extends_and_its_status()
    {
        JsonObject At(string word, int nth)
        {
            var (line, character) = Where(word, nth);
            var p = Doc();
            p["position"] = new JsonObject { ["line"] = line, ["character"] = character + 2 };
            return p;
        }
        var answers = Ask(Source(), Popup,
            Req(2, "textDocument/hover", At("Shape", 0)),
            Req(3, "textDocument/hover", At("Validation", 0)),
            Req(4, "textDocument/hover", At("Validation", 1)));
        string shape = answers[2]["contents"]["value"].GetValue<string>();
        Assert.Contains("error Shape extends Type", shape);
        Assert.Equal("Shape", WordAt(answers[2]["range"]));
        foreach (int id in new[] { 3, 4 })
        {
            string validation = answers[id]["contents"]["value"].GetValue<string>();
            Assert.Contains("error Validation extends Error", validation);
            Assert.Contains("422", validation);
        }
    }

    [Fact]
    public void An_editor_without_the_popup_gets_no_docs_links()
    {
        JsonArray withoutPopup = Ask(Source(), null, Req(2, "textDocument/documentLink", Doc()))[2].AsArray();
        Assert.DoesNotContain(withoutPopup, l => l["target"].GetValue<string>().StartsWith("command:", StringComparison.Ordinal));
        JsonArray withoutDocs = Ask(null, Popup, Req(2, "textDocument/documentLink", Doc()))[2].AsArray();
        Assert.DoesNotContain(withoutDocs, l => l["target"].GetValue<string>().StartsWith("command:", StringComparison.Ordinal));
    }

    [Fact]
    public void Docs_at_a_position_names_the_built_in_there()
    {
        var at = (string word, int nth) =>
        {
            var (line, character) = Where(word, nth);
            var p = Doc();
            p["position"] = new JsonObject { ["line"] = line, ["character"] = character + 1 };
            return p;
        };
        var answers = Ask(Source(), Popup,
            Req(2, "kscript/docsAt", at("Shape", 0)),
            Req(3, "kscript/docsAt", at("Validation", 0)),
            Req(4, "kscript/docsAt", at("echo", 0)),
            Req(5, "kscript/docsAt", at("Repo", 1)));
        Assert.Equal("Shape", answers[2]["name"].GetValue<string>());
        Assert.Equal("Shape", WordAt(answers[2]["range"]));
        Assert.Equal("Validation", answers[3]["name"].GetValue<string>());
        Assert.Equal("echo", answers[4]["name"].GetValue<string>());
        Assert.False(answers.TryGetValue(5, out JsonNode repo) && repo != null, "the script's own type has no docs entry");
    }

    [Fact]
    public void An_error_type_entry_has_its_signature_docs_and_a_runnable_example()
    {
        JsonNode shape = Ask(Source(), Popup, Req(2, "kscript/docs", new JsonObject { ["name"] = "Shape" }))[2];
        Assert.Equal("Shape", shape["title"].GetValue<string>());
        Assert.Equal("error type", shape["kind"].GetValue<string>());
        Assert.Equal("error Shape extends Type", shape["signature"].GetValue<string>());
        string markdown = shape["markdown"].GetValue<string>();
        Assert.True(markdown.Contains("`catch Shape` catches it"), markdown);
        Assert.Contains("```kscript-code", markdown);
        Assert.DoesNotContain("```kscript\n", markdown);
        Assert.DoesNotContain(DocsMarkdownUri, markdown);
        // On the full page every example is a playground.
        Assert.Contains("try", shape["html"].GetValue<string>());
        Assert.Contains("data-format", shape["html"].GetValue<string>());
    }

    private const string DocsMarkdownUri = "kscript://docs/";

    [Theory]
    [InlineData("echo", "echo", "statement", null)]
    [InlineData("@read_json", "@read_json()", "function", "@read_json(")]
    [InlineData("string->upper", "->upper()", "method", "->upper(")]
    [InlineData("string", "string", "type", null)]
    [InlineData("email", "email", "type", null)]
    [InlineData("Validation", "Validation", "error type", "error Validation extends Error")]
    public void Each_kind_of_built_in_has_an_entry(string name, string title, string kind, string signature)
    {
        JsonObject entry = Docs.Value.Entry(name);
        Assert.NotNull(entry);
        Assert.Equal(title, entry["title"]!.GetValue<string>());
        Assert.Equal(kind, entry["kind"]!.GetValue<string>());
        string actual = entry["signature"]?.GetValue<string>();
        if (signature == null) Assert.Null(actual);
        else Assert.StartsWith(signature, actual);
        Assert.False(string.IsNullOrWhiteSpace(entry["markdown"]!.GetValue<string>()));
        // The retired @string doesn't stand in for the string type.
        Assert.DoesNotContain("retired", entry["markdown"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_guide_section_is_an_entry_too()
    {
        JsonObject section = Docs.Value.Entry("/guide/language/errors#error-types");
        Assert.NotNull(section);
        Assert.Equal("guide", section["kind"]!.GetValue<string>());
        Assert.Equal("/guide/language/errors#error-types", section["path"]!.GetValue<string>());
        JsonObject page = Docs.Value.Entry("/guide/language/errors");
        Assert.True(page["markdown"]!.GetValue<string>().Length > section["markdown"]!.GetValue<string>().Length, "the anchor picks out one section");
        Assert.Null(Docs.Value.Entry("/guide/no-such-page"));
        Assert.Null(Docs.Value.Entry("NoSuchThing"));
        Assert.Null(Docs.Value.Entry(" "));
    }

    [Fact]
    public void Links_in_the_popup_open_in_the_editor()
    {
        string markdown = Docs.Value.Entry("Shape")!["markdown"]!.GetValue<string>();
        Assert.Contains("](command:kscript.docs.open?", markdown);
        Assert.DoesNotContain("](" + DocsMarkdownUri, markdown);
    }

    [Fact]
    public void The_pane_searches_names_and_guides()
    {
        var answers = Ask(Source(), Popup,
            Req(2, "kscript/searchDocs", new JsonObject { ["query"] = "Shape", ["limit"] = 10 }),
            Req(3, "kscript/searchDocs", new JsonObject { ["query"] = "errors" }),
            Req(4, "kscript/searchDocs", new JsonObject { ["query"] = "  " }));
        var shape = answers[2].AsArray();
        Assert.InRange(shape.Count, 1, 10);
        Assert.Equal("Shape", shape[0]["name"].GetValue<string>());
        Assert.All(shape, r => Assert.NotNull(r["title"]));
        Assert.Contains(answers[3].AsArray(), r => r["name"].GetValue<string>().StartsWith("/guide/", StringComparison.Ordinal));
        Assert.Empty(answers[4].AsArray());
        // Every result opens: its name is something the entry request knows.
        foreach (JsonNode result in answers[3].AsArray().Take(5))
            Assert.NotNull(Docs.Value.Entry(result["name"].GetValue<string>()));
    }

    [Fact]
    public void The_page_runs_and_converts_examples_through_the_server()
    {
        var answers = Ask(Source(), Popup,
            Req(2, "kscript/runExample", new JsonObject { ["code"] = "$fruit = ['plum', 'fig']\necho $fruit->count()", ["format"] = "kscript" }),
            Req(3, "kscript/convertExample", new JsonObject { ["code"] = "echo 'hi'", ["to"] = "xml" }),
            Req(4, "kscript/convertExample", new JsonObject { ["code"] = "<kscript><echo", ["to"] = "kscript" }),
            Req(5, "kscript/docsAssets", new JsonObject()));
        Assert.Equal("2\n", answers[2]["output"].GetValue<string>().Replace("\r\n", "\n"));
        Assert.Equal(0, answers[2]["exit_code"].GetValue<int>());
        Assert.Contains("<echo", answers[3]["code"].GetValue<string>());
        Assert.Contains("can't be converted", answers[4]["error"].GetValue<string>());
        Assert.Contains("try", answers[5]["js"].GetValue<string>());
        Assert.False(string.IsNullOrEmpty(answers[5]["css"].GetValue<string>()));

        // A kscript without the docs says so instead of failing.
        var none = Ask(null, Popup, Req(2, "kscript/runExample", new JsonObject { ["code"] = "echo 1" }), Req(3, "kscript/docs", new JsonObject { ["name"] = "Shape" }));
        Assert.Contains("can't run examples", none[2]["error"].GetValue<string>());
        Assert.Null(none[3]);
    }

    [Fact]
    public void An_example_too_long_to_run_is_refused()
    {
        JsonObject result = Docs.Value.Run(new string('x', Playground.MaxCode + 1));
        Assert.Contains("too long", result["error"]!.GetValue<string>());
    }

    [Fact]
    public void Every_error_type_example_runs_and_passes_check()
    {
        var problems = new List<string>();
        foreach (var (name, example) in ErrorExamples.All)
        {
            if (!ErrorTypes.BuiltIn.ContainsKey(name)) problems.Add($"{name}: not a built-in error type");
            var analysis = KScript.Language.Analysis.Analyzer.Analyze(example, Path.Combine(Path.GetTempPath(), "example.kscript"));
            var wrong = analysis.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ToList();
            if (wrong.Count > 0) problems.Add($"{name} (check): {string.Join("; ", wrong.Select(d => d.Code + " " + d.Message))}");
            PlaygroundResult run = Playground.Run(example, "kscript", null);
            if (run.Error != null || run.ExitCode != 0) problems.Add($"{name} (run): {run.Error} {run.Output}");
            else if (string.IsNullOrWhiteSpace(run.Output)) problems.Add($"{name} (run): printed nothing");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }
}

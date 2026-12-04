using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Syntax.Text;

using static KScript.Language.Tests.TestHelpers;

namespace KScript.Language.Tests
{
    public class FeatureTests
    {
        private static readonly LanguageService Service = new LanguageService(files: EmptyFileSystem.Instance);

        private static (DocumentAnalysis Analysis, int Offset) At(string textWithCaret, string path = "test.ks.xml")
        {
            (string text, int offset) = WithCaret(textWithCaret);
            return (Service.Analyze(text, path), offset);
        }

        private static List<CompletionItem> Complete(string textWithCaret, string path = "test.ks.xml")
        {
            (DocumentAnalysis a, int offset) = At(textWithCaret, path);
            return Service.GetCompletions(a, offset);
        }

        private static List<string> Labels(string textWithCaret, string path = "test.ks.xml") => Complete(textWithCaret, path).Select(c => c.Label).ToList();

        #region Completion

        [Fact]
        public void CompletesElementNames()
        {
            List<CompletionItem> items = Complete(Script("<‸"));
            Assert.Contains(items, i => i.Label == "echo" && i.Kind == CompletionKind.Element);
            Assert.Contains(items, i => i.Label == "let");
            Assert.Contains(items, i => i.Label == "for");
            Assert.DoesNotContain(items, i => i.Label == "def");     // retired
            Assert.DoesNotContain(items, i => i.Label == "case");    // only inside <match>
            CompletionItem forItem = items.Single(i => i.Label == "for");
            Assert.True(forItem.IsSnippet);
            Assert.Contains("each=", forItem.InsertText);
        }

        [Fact]
        public void CompletesContextualElements()
        {
            Assert.Contains("case", Labels(Script("<match value=\"1\"><‸</match>")));
            Assert.Contains("catch", Labels(Script("<try><‸</try>")));
            Assert.Contains("return", Labels(Script("<fn name=\"f\"><‸</fn>")));
            Assert.Contains("break", Labels(Script("<while test=\"true\"><‸</while>")));
            Assert.DoesNotContain("break", Labels(Script("<‸")));
            Assert.Contains("elif", Labels(Script("<if test=\"true\"></if><‸")));
        }

        [Fact]
        public void CompletesPartialElementNamesAndReplacesTheWord()
        {
            (DocumentAnalysis a, int offset) = At(Script("<ec‸"));
            CompletionItem echo = Service.GetCompletions(a, offset).Single(i => i.Label == "echo");
            Assert.Equal("ec", a.Source[echo.ReplaceSpan]);
        }

        [Fact]
        public void CompletesAttributes()
        {
            List<CompletionItem> items = Complete(Script("<for each=\"i\" ‸></for>"));
            Assert.Contains(items, i => i.Label == "in" && i.Kind == CompletionKind.Attribute);
            Assert.Contains(items, i => i.Label == "at");
            Assert.DoesNotContain(items, i => i.Label == "each"); // already present
        }

        [Fact]
        public void CompletesAttributeValues()
        {
            Assert.Equal(new[] { "json", "markdown", "text" }, Labels(Script("<echo format=\"‸\">x</echo>")).OrderBy(x => x));
            Assert.Contains("true", Labels(Script("<let name=\"x\" value=\"1\" const=\"‸\" />")));
            Assert.Contains("greet", Labels(Script("<fn name=\"greet\" /><call fn=\"‸\" />")));
        }

        [Fact]
        public void CompletesVariablesInScope()
        {
            List<string> labels = Labels(Script("<let name=\"total\" value=\"1\" /><for each=\"item\" in=\"0..2\"><echo>{ $‸ }</echo></for><let name=\"later\" value=\"1\" />"));
            Assert.Contains("total", labels);
            Assert.Contains("item", labels);
            Assert.Contains("args", labels);
            Assert.DoesNotContain("later", labels);
        }

        [Fact]
        public void CompletesBareVariablesInText()
        {
            Assert.Contains("name", Labels(Script("<let name=\"name\" value=\"'x'\" /><echo>Hi $na‸</echo>")));
        }

        [Fact]
        public void CompletesCommandsAndScriptFunctions()
        {
            List<CompletionItem> items = Complete(Script("<import package=\"KScript.IO\" /><fn name=\"greet\" params=\"who\" value=\"$who\" /><echo>@‸</echo>"));
            Assert.Contains(items, i => i.Label == "join_path" && i.Kind == CompletionKind.Command);
            Assert.Contains(items, i => i.Label == "greet" && i.Kind == CompletionKind.Function);
            Assert.DoesNotContain(items, i => i.Label == "more_less");
        }

        [Theory]
        [InlineData("'abc'", "upper", "push")]
        [InlineData("[1, 2]", "push", "upper")]
        [InlineData("{ a: 1 }", "keys", "push")]
        [InlineData("1.5", "round", "push")]
        public void CompletesMethodsForTheReceiverType(string receiver, string expected, string unexpected)
        {
            List<string> labels = Labels(Script("<echo>{ " + receiver + "->‸ }</echo>"));
            Assert.Contains(expected, labels);
            Assert.DoesNotContain(unexpected, labels);
            Assert.Contains("type", labels); // 'any' methods are always offered
        }

        [Fact]
        public void CompletesMethodsForInferredVariables()
        {
            List<string> labels = Labels(Script("<let name=\"xs\" value=\"'a,b'->split(',')\" /><echo>{ $xs->‸ }</echo>"));
            Assert.Contains("join", labels);
            Assert.DoesNotContain("upper", labels);
        }

        [Fact]
        public void CompletesMethodsAfterNegatedArrow()
        {
            List<CompletionItem> items = Complete(Script("<echo>{ 'a'->!is_‸ }</echo>"));
            Assert.Contains(items, i => i.Label == "is_blank");
            Assert.DoesNotContain(items, i => i.Label == "push");
        }

        [Fact]
        public void CompletesAfterPipe()
        {
            List<string> labels = Labels(Script("<fn name=\"twice\" params=\"x\" value=\"$x * 2\" /><echo>{ 'a' |> ‸ }</echo>"));
            Assert.Contains("upper", labels);
            Assert.Contains("twice", labels);
        }

        [Fact]
        public void CompletesFields()
        {
            Assert.Equal(new[] { "age", "name" }, Labels(Script("<let name=\"p\" value=\"{ name: 'J', age: 2 }\" /><echo>{ $p.‸ }</echo>")).OrderBy(x => x));
            Assert.Contains("query", Labels("<p>{ $request.‸ }</p>", "page.html"));
            Assert.Contains("message", Labels(Script("<try><catch as=\"e\"><echo>{ $e.‸ }</echo></catch></try>")));
        }

        [Theory]
        [InlineData("for item in ['x'] {\n  echo $loop.‸\n}", "test.kscript", true)]
        [InlineData("<kscript><for each=\"item\" in=\"[1]\"><echo>{ $loop.‸ }</echo></for></kscript>", "test.ks.xml", true)]
        [InlineData("<for each=\"item\" in=\"[1]\"><p>{ $loop.‸ }</p></for>", "page.html", false)]
        public void LoopMetadataCompletionMatchesItsRuntime(string text, string path, bool script)
        {
            var fields = Complete(text, path).Select(item => item.Label + ": " + item.Detail).OrderBy(item => item);
            Assert.Equal(script ? new[] { "count: number", "first: bool", "index: number", "last: bool" }
                : new[] { "first: bool", "index: number" }, fields);
        }

        [Fact]
        public void LoopMetadataOnlyShadowsAnOuterVariableInsideTheBody()
        {
            const string code = "$loop = { items: [1] }\nfor item in $loop.items {\n  echo [$item, $loop.index]\n}\necho $loop.‸";
            Assert.Equal(new[] { "items" }, Labels(code, "test.kscript"));

            const string unbound = "for item in $loop {\n  echo [$item, $loop.count]\n}\necho $loop";
            var analysis = Service.Analyze(unbound, "test.kscript");
            Assert.Equal(new[] { unbound.IndexOf("$loop", StringComparison.Ordinal) + 1, unbound.LastIndexOf("$loop", StringComparison.Ordinal) + 1 },
                analysis.Diagnostics.Where(d => d.Code == DiagnosticCodes.UndefinedVariable).Select(d => d.Span.Start));
        }

        [Fact]
        public void CompletesKeywordsInExpressions()
        {
            List<string> labels = Labels(Script("<if test=\"$args ‸\"></if>"));
            Assert.Contains("and", labels);
            Assert.Contains("gt", labels);
        }

        [Fact]
        public void CompletesClosingTags()
        {
            CompletionItem close = Assert.Single(Complete(Script("<for each=\"i\" in=\"0..1\"></‸")));
            Assert.Equal("for", close.Label);
            Assert.Equal("for>", close.InsertText);
        }

        [Fact]
        public void CompletesFrontMatterKeys()
        {
            Assert.Contains("layout", Labels("---\nla‸\n---\n# Hi", "page.md"));
        }

        [Fact]
        public void CompletesNothingInComments() => Assert.Empty(Complete(Script("<!-- $‸ -->")));

        #endregion

        #region Hover

        private static HoverResult HoverAt(string textWithCaret, string path = "test.ks.xml")
        {
            (DocumentAnalysis a, int offset) = At(textWithCaret, path);
            return Service.GetHover(a, offset);
        }

        [Theory]
        [InlineData("<ec‸ho>x</echo>", "<echo>")]
        [InlineData("<for ea‸ch=\"i\" in=\"0..1\"></for>", "each")]
        [InlineData("<echo>@join_p‸ath('a', 'b')</echo>", "join_path")]
        [InlineData("<echo>{ 'a'->up‸per() }</echo>", "upper")]
        [InlineData("<let name=\"total\" value=\"1\" /><echo>$to‸tal</echo>", "total")]
        [InlineData("<fn name=\"greet\" params=\"who\" value=\"$who\" /><echo>@gr‸eet('a')</echo>", "greet(who)")]
        [InlineData("<if test=\"1 g‸t 2\"></if>", "greater than")]
        [InlineData("<if test=\"1 ==‸= 2\"></if>", "strict")]
        [InlineData("<de‸f id=\"x\" />", "KScript 2")]
        public void HoversShowDocumentation(string body, string expected)
        {
            HoverResult hover = HoverAt(Script(body));
            Assert.NotNull(hover);
            Assert.Contains(expected, hover.Markdown, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void HoverShowsInferredTypes()
        {
            HoverResult hover = HoverAt(Script("<let name=\"xs\" value=\"[1, 2]\" /><echo>$x‸s</echo>"));
            Assert.Contains("$xs: number[]", hover.Markdown);
        }

        [Fact]
        public void HoverOnPlainTextIsNull() => Assert.Null(HoverAt(Script("<echo>hel‸lo</echo>")));

        #endregion

        #region Signature help

        [Fact]
        public void SignatureHelpTracksTheActiveParameter()
        {
            (DocumentAnalysis a, int offset) = At(Script("<echo>@join_path('a', ‸)</echo>"));
            SignatureHelpResult help = Service.GetSignatureHelp(a, offset);
            Assert.NotNull(help);
            Assert.Contains("join_path", help.Signatures[help.ActiveSignature].Label);
            Assert.Equal(1, help.ActiveParameter);
        }

        [Fact]
        public void SignatureHelpForMethodsAndFunctions()
        {
            (DocumentAnalysis a, int offset) = At(Script("<echo>{ 'a'->replace(‸) }</echo>"));
            Assert.Contains("replace(old, new", Service.GetSignatureHelp(a, offset).Signatures[0].Label);

            (a, offset) = At(Script("<fn name=\"f\" params=\"x, y\" value=\"$x\" /><echo>@f(1, ‸)</echo>"));
            SignatureHelpResult help = Service.GetSignatureHelp(a, offset);
            Assert.Contains("f(x, y)", help.Signatures[0].Label);
            Assert.Equal(1, help.ActiveParameter);
        }

        [Fact]
        public void SignatureHelpOutsideCallsIsNull()
        {
            (DocumentAnalysis a, int offset) = At(Script("<echo>@join_path('a') ‸</echo>"));
            Assert.Null(Service.GetSignatureHelp(a, offset));
        }

        #endregion

        #region Navigation

        [Theory]
        [InlineData("<let name=\"total\" value=\"1\" /><echo>$to‸tal</echo>", "total")]
        [InlineData("<fn name=\"greet\" params=\"who\" value=\"$who\" /><echo>@gr‸eet('a')</echo>", "greet")]
        [InlineData("<fn name=\"greet\" params=\"who\" value=\"$w‸ho\" />", "who")]
        [InlineData("<fn name=\"greet\" /><call fn=\"gre‸et\" />", "greet")]
        [InlineData("<for each=\"item\" in=\"0..1\"><echo>$it‸em</echo></for>", "item")]
        [InlineData("<let name=\"f\" value=\"fn(n) => $‸n\" />", "n")]
        public void GoesToDefinition(string body, string declared)
        {
            (DocumentAnalysis a, int offset) = At(Script(body));
            SourceLocation location = Assert.Single(Service.GetDefinition(a, offset));
            Assert.Equal(declared, a.Source[location.Span]);
            Assert.True(location.Span.Start < offset);
        }

        [Fact]
        public void DefinitionOfBuiltInsIsEmpty()
        {
            (DocumentAnalysis a, int offset) = At(Script("<echo>@join_p‸ath('a')</echo>"));
            Assert.Empty(Service.GetDefinition(a, offset));
        }

        [Fact]
        public void FindsReferencesAndRenames()
        {
            (DocumentAnalysis a, int offset) = At(Script("<let name=\"n\" value=\"1\" /><set name=\"n\" value=\"$n + 1\" /><echo>$‸n { $n }</echo><for each=\"n2\" in=\"0..1\" />"));
            Assert.Equal(5, Service.GetReferences(a, offset, includeDeclaration: true).Count);
            Assert.Equal(4, Service.GetReferences(a, offset, includeDeclaration: false).Count);

            TextSpan? span = Service.PrepareRename(a, offset);
            Assert.NotNull(span);
            Assert.Equal("n", a.Source[span.Value]);

            RenameResult rename = Service.Rename(a, offset, "count");
            Assert.Null(rename.Error);
            string renamed = AnalyzerTests.Apply(a.Source.Text, rename.Changes);
            DocumentAnalysis after = WithoutUnused(Service.Analyze(renamed, "test.ks.xml"));
            AssertClean(after);
            Assert.Equal(5, after.Symbols.Single(s => s.Name == "count").Let(s => after.ReferencesTo(s).Count()));
            Assert.Contains("n2", renamed);
        }

        [Theory]
        [InlineData("2x")]
        [InlineData("and")]
        [InlineData("total")]
        public void RenameRejectsBadNames(string name)
        {
            (DocumentAnalysis a, int offset) = At(Script("<let name=\"total\" value=\"1\" /><let name=\"n\" value=\"1\" /><echo>$‸n</echo>"));
            Assert.NotNull(Service.Rename(a, offset, name).Error);
        }

        [Fact]
        public void BuiltInsCannotBeRenamed()
        {
            (DocumentAnalysis a, int offset) = At(Script("<echo>$ar‸gs</echo>"));
            Assert.Null(Service.PrepareRename(a, offset));
        }

        [Fact]
        public void RenamesFunctionsEverywhere()
        {
            (DocumentAnalysis a, int offset) = At(Script("<fn name=\"gr‸eet\" params=\"x: int\" value=\"$x\" /><call fn=\"greet\" args=\"1\" /><echo>@greet(1) { 1 |> greet() }</echo>"));
            RenameResult rename = Service.Rename(a, offset, "hello");
            Assert.Equal(4, rename.Changes.Count);
            string renamed = AnalyzerTests.Apply(a.Source.Text, rename.Changes);
            Assert.DoesNotContain("greet", renamed);
            AssertClean(Service.Analyze(renamed, "test.ks.xml"));
        }

        [Fact]
        public void OutlineListsDeclarations()
        {
            DocumentAnalysis a = Service.Analyze(Script("<let name=\"a\" value=\"1\" const=\"yes\" /><fn name=\"f\" params=\"x\"><let name=\"inner\" value=\"1\" /></fn>"), "test.ks.xml");
            List<OutlineItem> outline = Service.GetOutline(a);
            List<OutlineItem> all = Flatten(outline).ToList();
            Assert.Contains(all, o => o.Name == "$a" && o.Kind == OutlineKind.Constant);
            OutlineItem f = all.Single(o => o.Name == "f");
            Assert.Equal(OutlineKind.Function, f.Kind);
            Assert.Contains(Flatten(f.Children), o => o.Name == "$inner");
        }

        private static IEnumerable<OutlineItem> Flatten(IEnumerable<OutlineItem> items) => items.SelectMany(i => new[] { i }.Concat(Flatten(i.Children)));

        [Fact]
        public void KeysAreMarkedSoEditorsColourThemLikeNamedArguments()
        {
            string text = "let $account = { id: 1, name: 'Ada' }\nlet $row = {\n  id: $account.id,\n  label: \"{ $account.name }\",\n}\n";
            DocumentAnalysis a = Service.Analyze(text, "test.kscript");
            List<SemanticToken> tokens = Service.GetSemanticTokens(a);
            List<string> keys = tokens.Where(t => t.Modifiers.HasFlag(SemanticTokenModifiers.Key)).Select(t => a.Source[t.Span]).ToList();
            Assert.Equal(new[] { "id", "name", "id", "label" }, keys);
            // .id and .name are field access, not keys.
            Assert.Equal(2, tokens.Count(t => t.Type == SemanticTokenType.Property && !t.Modifiers.HasFlag(SemanticTokenModifiers.Key)));
            Assert.Contains("key", KScript.LanguageServer.KScriptLanguageServer.TokenModifiers);
        }

        [Fact]
        public void NativeValuesAreMarkedSoEditorsColourThemApartFromText()
        {
            string text = "let $mime = 'application/octet-stream'\nlet $page = /api/health\nlet $docs = '/docs'\nlet $v = '1.4.2'\nlet $greeting = 'hello'\n";
            DocumentAnalysis a = Service.Analyze(text, "test.kscript");
            List<SemanticToken> tokens = Service.GetSemanticTokens(a);
            List<string> natives = tokens.Where(t => t.Modifiers.HasFlag(SemanticTokenModifiers.Native)).Select(t => a.Source[t.Span]).ToList();
            Assert.Equal(new[] { "'application/octet-stream'", "/api/health", "'/docs'", "'1.4.2'" }, natives);
            Assert.Contains(tokens, t => a.Source[t.Span] == "'hello'" && t.Type == SemanticTokenType.String && t.Modifiers == SemanticTokenModifiers.None);
            Assert.Equal("native", KScript.LanguageServer.KScriptLanguageServer.TokenModifiers[6]);
        }

        [Theory]
        [InlineData("application/octet-stream", true)]
        [InlineData("text/html; charset=utf-8", true)]
        [InlineData("/people/{id}/edit", true)]
        [InlineData("https://kscript.dev/docs", true)]
        [InlineData("ada@example.com", true)]
        [InlineData("1.4.2", true)]
        [InlineData("10.0.0.0/8", true)]
        [InlineData("2026-11-30", true)]
        [InlineData("#ff8800", true)]
        [InlineData("5m", true)]
        [InlineData("board_notes", false)]
        [InlineData("GET /api/health says the API is up", false)]
        [InlineData("a/b", false)]
        [InlineData("", false)]
        public void NativeLiteralsKnowANativeValueFromText(string text, bool native)
        {
            Assert.Equal(native, NativeLiterals.IsNative(text));
        }

        [Fact]
        public void MigrationColumnTypesAreColouredAsTypes()
        {
            string text = "Migration {\n  CreateTable(name: 'notes') {\n    Field(name: 'title', type: string, max: 200)\n  }\n}\n";
            DocumentAnalysis a = Service.Analyze(text, "database/migrations/2026_11_30_000000_create_notes.kscript");
            Assert.Contains(Service.GetSemanticTokens(a), t => a.Source[t.Span] == "string" && t.Type == SemanticTokenType.Type);
        }

        [Fact]
        public void SemanticTokensAreOrderedAndClassified()
        {
            DocumentAnalysis a = Service.Analyze(Script("<let name=\"n\" value=\"1 + @length('ab')\" const=\"yes\" /><echo>{ $n->round() gt 2 }</echo>"), "test.ks.xml");
            List<SemanticToken> tokens = Service.GetSemanticTokens(a);
            Assert.Equal(tokens.OrderBy(t => t.Span.Start), tokens);
            for (int i = 1; i < tokens.Count; i++)
            {
                Assert.True(tokens[i].Span.Start >= tokens[i - 1].Span.End, "Tokens overlap: " + tokens[i - 1] + " / " + tokens[i]);
            }
            Assert.Contains(tokens, t => a.Source[t.Span] == "n" && t.Type == SemanticTokenType.Variable && t.Modifiers.HasFlag(SemanticTokenModifiers.Declaration) && t.Modifiers.HasFlag(SemanticTokenModifiers.Readonly));
            Assert.Contains(tokens, t => a.Source[t.Span].Contains("length") && t.Type == SemanticTokenType.Function);
            Assert.Contains(tokens, t => a.Source[t.Span] == "round" && t.Type == SemanticTokenType.Method);
            Assert.Contains(tokens, t => a.Source[t.Span] == "gt" && t.Type == SemanticTokenType.Keyword);
        }

        [Theory]
        [InlineData("index.html")]
        [InlineData("_components/actions.kscript")]
        public void LiveDirectiveNamesHaveExactKeywordSpans(string path)
        {
            const string markup = """
                <live id="board">
                  <span title="live-action" @live-action('move-note') on-action="@skip_render()" hidden></span>
                  <button live-action="restore" on-action="@skip_render()" live-disable>live-disable</button>
                  <input @bind($draft, on: blur)>
                  <button @on-click(count += (')'->count() + (1 + 2))) @live-disable()>Run</button>
                </live>
                """;
            string text = path.EndsWith(".html") ? markup : """
                import KScript.Web
                type Actions extends Component {
                  fn render(): Component {
                    return ```html
                    MARKUP
                    ```
                  }
                }
                """.Replace("MARKUP", markup.Replace("\n", "\n    "));
            var analysis = Service.Analyze(text, path);
            var tokens = Service.GetSemanticTokens(analysis);
            string[] directiveNames = { "@live-action", "on-action", "live-action", "on-action", "live-disable",
                "@bind", "@on-click", "@live-disable" };
            Assert.Equal(directiveNames, tokens.Where(t => t.Type == SemanticTokenType.Keyword
                && t.Modifiers.HasFlag(SemanticTokenModifiers.DefaultLibrary) && analysis.Source[t.Span] != "live")
                .Select(t => analysis.Source[t.Span]));
            Assert.DoesNotContain(tokens, t => analysis.Source[t.Span] is "hidden" or "title" or "id");
            Assert.DoesNotContain(tokens, t => t.Span.Contains(text.IndexOf("live-action\"", StringComparison.Ordinal))
                || t.Span.Contains(text.IndexOf(">live-disable", StringComparison.Ordinal) + 1));
            Assert.Contains(tokens, t => t.Type == SemanticTokenType.Function && analysis.Source[t.Span] == "@skip_render");
            Assert.Contains(tokens, t => t.Type == SemanticTokenType.Method && analysis.Source[t.Span] == "count");
            Assert.True(tokens.Zip(tokens.Skip(1), (left, right) => left.Span.End <= right.Span.Start).All(ordered => ordered));
        }

        [Fact]
        public void ComponentInputsArePropertiesAndLiveIdIsADirective()
        {
            var site = Path.Combine(Path.GetTempPath(), "kscript-prop-tokens");
            var service = new LanguageService(files: new MemoryFiles()
                .Add(Path.Combine(site, "_components", "note-card.html"), "<prop name='title' />"));
            var analysis = service.Analyze("<note-card title='Draft' live-id='note' /><button title='Draft'></button>", Path.Combine(site, "index.html"));
            var tokens = service.GetSemanticTokens(analysis);
            Assert.Single(tokens, t => t.Type == SemanticTokenType.Property && analysis.Source[t.Span] == "title");
            Assert.Contains(tokens, t => t.Type == SemanticTokenType.Keyword && analysis.Source[t.Span] == "live-id");
        }

        [Fact]
        public void QuickFixesAreOfferedForTheRange()
        {
            DocumentAnalysis a = Service.Analyze(Script("<ehco>x</ehco>"), "test.ks.xml");
            var fixes = Service.GetQuickFixes(a, a.Diagnostics[0].Span);
            Assert.Contains(fixes, f => f.Fix.Title.Contains("echo"));
            // Renaming the start tag also renames the end tag.
            string fixedText = AnalyzerTests.Apply(a.Source.Text, fixes[0].Fix.Changes);
            AssertClean(Service.Analyze(fixedText, "test.ks.xml"));
        }

        #endregion

        [Fact]
        public void FeaturesNeverThrowOnBrokenInput()
        {
            string[] broken =
            {
                "<kscript><echo>{ $a->",
                "<kscript><for each=\"",
                "<kscript><let>x = [1, {",
                "<kscript><echo>@join_path('a', </echo>",
                "<kscript><<<>>></kscript>",
                "<kscript><if test=\"(((\"></if><elif",
                "---\ntitle: x",
                "<div class=\"{ $x",
                "",
            };
            foreach (string text in broken)
            {
                foreach (string path in new[] { "t.ks.xml", "t.html", "t.md" })
                {
                    DocumentAnalysis a = Service.Analyze(text, path);
                    for (int offset = 0; offset <= text.Length; offset++)
                    {
                        Service.GetCompletions(a, offset);
                        Service.GetHover(a, offset);
                        Service.GetSignatureHelp(a, offset);
                        Service.GetDefinition(a, offset);
                        Service.PrepareRename(a, offset);
                    }
                    Service.GetSemanticTokens(a);
                    Service.GetOutline(a);
                }
            }
        }
    }

    /// <summary>The disk, read once: for tests whose files don't change while they run.</summary>
    internal sealed class CachedDisk : IFileSystem
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> files = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> directories = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> texts = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string[]> listed = new();

        public bool FileExists(string path) =>
            !string.IsNullOrEmpty(path) && files.GetOrAdd(path, DiskFileSystem.Instance.FileExists);

        public bool DirectoryExists(string path) =>
            !string.IsNullOrEmpty(path) && directories.GetOrAdd(path, DiskFileSystem.Instance.DirectoryExists);

        public string ReadText(string path) => path == null ? null : texts.GetOrAdd(path, DiskFileSystem.Instance.ReadText);

        public IEnumerable<string> ListFiles(string directory, string pattern) =>
            listed.GetOrAdd("f|" + pattern + "|" + directory, _ => DiskFileSystem.Instance.ListFiles(directory, pattern).ToArray());

        public IEnumerable<string> ListDirectories(string directory) =>
            listed.GetOrAdd("d|" + directory, _ => DiskFileSystem.Instance.ListDirectories(directory).ToArray());
    }

    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class SampleSweepCollection
    {
        public const string Name = "Sample sweep";
    }

    [Collection(SampleSweepCollection.Name)]
    public class SampleFeatureSweepTests
    {
        /// <summary>
        /// Every editor feature at every offset of every sample. That is millions of calls, so the files are checked in
        /// parallel, largest first so no big file is left running alone at the end: one at a time it took over four
        /// minutes and held up the whole test run in CI. Each file has its own LanguageService, as each open file has in
        /// the editor. A failure names the file and the offset.
        /// </summary>
        /// <remarks>
        /// The samples don't change while it runs, so the disk is read once (<see cref="CachedDisk"/>): completion reads
        /// the project's type and constant files on each request, and re-reading them was most of the time. It uses
        /// every core, so it runs alone (<see cref="SampleSweepCollection"/>): beside the language server and debug
        /// adapter tests it starved their timeouts on a 4-core runner.
        /// </remarks>
        [Fact]
        public void FeaturesNeverThrowAnywhereInTheSamples()
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "samples");
            string[] files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .OrderByDescending(file => new FileInfo(file).Length)
                .ToArray();
            var failures = new System.Collections.Concurrent.ConcurrentBag<string>();
            var disk = new CachedDisk();
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, file =>
            {
                string text = File.ReadAllText(file);
                var service = new LanguageService(files: disk);
                int offset = -1;
                try
                {
                    DocumentAnalysis a = service.Analyze(text, file);
                    for (offset = 0; offset <= text.Length; offset++)
                    {
                        service.GetCompletions(a, offset);
                        service.GetHover(a, offset);
                        service.GetSignatureHelp(a, offset);
                        service.GetDefinition(a, offset);
                        service.GetReferences(a, offset, true);
                        service.PrepareRename(a, offset);
                    }
                    offset = -1;
                    service.GetOutline(a);
                    service.GetSemanticTokens(a);
                }
                catch (Exception e)
                {
                    string where = offset >= 0 ? $" at offset {offset}" : "";
                    failures.Add($"{Path.GetRelativePath(dir, file)}{where}: {e}");
                }
            });
            Assert.Empty(failures);
        }
    }

    internal static class LetExtensions
    {
        public static TResult Let<T, TResult>(this T value, Func<T, TResult> f) => f(value);
    }
}

using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// The block of a declaration (type, native type, model, job, error, extend, enum) holds members, not statements.
    /// At every caret in it (straight after the {, after spaces or a tab on that line, on a blank line, between blank
    /// lines, after a member, with a letter typed) VS Code must show only what the block can hold: never echo, if,
    /// @commands or $variables. A statement written there is an error that says what the block holds, and the hovers
    /// on the declaration's words link to the docs.
    /// </summary>
    public static class DeclarationBlockScenarios
    {
        /// <summary>What a statement start shows, none of which may appear inside a declaration's block.</summary>
        private static readonly string[] Statements = { "echo", "if", "for", "while", "match", "try", "const", "collection", "config", "enum", "@now", "$log" };

        /// <summary>
        /// A declaration: its id, the file it is in, the text before its body, a member a body may already have, and
        /// what a new line offers. A rule or function the member writes isn't offered again (<see cref="Written"/>).
        /// </summary>
        private sealed record Block(string Id, string File, string Head, string Member, string[] Offers, string Written = null);

        private static readonly Block[] Blocks =
        {
            new("native", "natives/line-values.kscript", "/// Line Values: a native type built on int.\ntype LineValues with [int]", "min: 0",
                new[] { "min", "max", "pattern", "one_of", "not", "variants", "validate", "normalize", "value", "fn" }, "min"),
            new("native-string", "natives/sku.kscript", "type Sku with [string]", "pattern: /^[A-Z]{3}$/",
                new[] { "min", "max", "pattern", "one_of", "not", "variants", "validate", "normalize", "value", "fn" }, "pattern"),
            new("record", "types/point.kscript", "type Point", "x: int", new[] { "pattern", "parse", "validate", "fn", "construct" }),
            new("model", "models/note.kscript", "import KScript.Data\n\nmodel Note", "title: string",
                new[] { "validate", "fn", "fn saving", "fn saved", "fn creating", "fn created", "fn deleting", "fn deleted" }),
            new("job", "lib/send.kscript", "import KScript.Queue\n\njob Send", "fn handle() { }", new[] { "fn handle", "fn failed", "fn middleware" }, "fn handle"),
            new("extend", "extensions/date.kscript", "extend date", "fn payday() => $this.day == 25", new[] { "fn", "override fn" }),
            new("error", "lib/oops.kscript", "error Oops", "code: int", Array.Empty<string>()),
            new("enum", "lib/size.kscript", "enum Size", "small", Array.Empty<string>()),
        };

        /// <summary>Where the caret is in the block: a name, then the body with ‸ (the member line is {0}).</summary>
        private static readonly (string Name, string Body)[] Carets =
        {
            ("after-brace", " {‸\n  {0}\n}"),
            ("tight-brace", "{‸\n  {0}\n}"),
            ("wide-brace", "    {‸\n  {0}\n}"),
            ("tab-brace", "\t{‸\n  {0}\n}"),
            ("space-after-brace", " { ‸\n  {0}\n}"),
            ("spaces-after-brace", " {   ‸\n  {0}\n}"),
            ("tab-after-brace", " {\t‸\n  {0}\n}"),
            ("empty-body", " {‸\n}"),
            ("blank-line", " {\n  ‸\n}"),
            ("blank-line-no-indent", " {\n‸\n}"),
            ("tab-indent", " {\n\t‸\n}"),
            ("between-blank-lines", " {\n\n  ‸\n\n}"),
            ("after-member", " {\n  {0}\n  ‸\n}"),
            ("after-member-blank-line", " {\n  {0}\n\n  ‸\n}"),
            ("before-member", " {\n  ‸\n  {0}\n}"),
            ("one-line", " { ‸ }"),
            ("before-close", " {\n  {0}\n‸}"),
        };

        private static EditorScenario Scenario(string id, Block block, string body, EditorCheck check) =>
            new EditorScenario(id, block.File, null, block.Head + body + "\n", check);

        public static IEnumerable<EditorScenario> All()
        {
            foreach (Block block in Blocks)
            {
                foreach ((string name, string body) in Carets)
                {
                    string at = body.Replace("{0}", block.Member);
                    string id = $"decl-{block.Id}-{name}";
                    string[] offers = body.Contains("{0}") ? block.Offers.Where(o => o != block.Written).ToArray() : block.Offers;
                    yield return Scenario(id + "-offers", block, at, CompletesOnly(offers));
                    yield return Scenario(id + "-no-statements", block, at, CompletesNone(Statements));
                }
                // A letter typed on a new line: VS Code filters the members by it.
                if (block.Offers.Length > 0)
                {
                    string first = block.Offers[0];
                    string typed = first.StartsWith("fn ", StringComparison.Ordinal) ? first.Substring(3, 1) : first.Substring(0, 1);
                    yield return Scenario($"decl-{block.Id}-typed-letter", block, " {\n  " + typed + "‸\n}", ShowsAfterTyping(null, first));
                    yield return Scenario($"decl-{block.Id}-typed-letter-on-brace-line", block, " { " + typed + "‸\n}", ShowsAfterTyping(null, first));
                }
                yield return Scenario($"decl-{block.Id}-clean", block, " {\n  " + block.Member + "‸\n}", ReportsNoErrors());
            }

            // Inside a method of the block, statements are back.
            yield return new EditorScenario("decl-native-fn-body-has-statements", "natives/line-values.kscript", null,
                "type LineValues with [int] {\n  fn passes() {\n    ‸\n  }\n}\n", Completes("echo", "if", "return"));
            yield return new EditorScenario("decl-native-fn-brace-has-statements", "natives/line-values.kscript", null,
                "type LineValues with [int] {\n  fn passes() {‸\n  }\n}\n", Completes("echo", "if", "return"));
            // A rule already written isn't offered again.
            yield return new EditorScenario("decl-native-written-rule-not-offered", "natives/line-values.kscript", null,
                "type LineValues with [int] {\n  min: 0\n  max: 10\n  ‸\n}\n", CompletesNone("min", "max"));
            // A field may share a statement's name.
            yield return new EditorScenario("decl-record-statement-named-fields", "types/point.kscript", null,
                "type Point {\n  value: int\n  log?: string\n  config: string = 'x'‸\n}\n", ReportsNoErrors());

            // A statement written in a block is an error that says what the block holds.
            foreach ((string id, string file, string text, string holds) in new[]
            {
                ("native", "natives/line-values.kscript", "type LineValues with [int] {\n  min: 0\n  echo 'x'‸\n}", "its rules (min:"),
                ("native-if", "natives/line-values.kscript", "type LineValues with [int] {\n  if $value > 1 {‸\n    echo 'x'\n  }\n}", "its rules (min:"),
                ("record", "types/point.kscript", "type Point {\n  x: int\n  return 3‸\n}", "its fields (x: int)"),
                ("record-for", "types/point.kscript", "type Point {\n  x: int\n  for i in [1, 2] {‸\n    echo $i\n  }\n}", "its fields (x: int)"),
                ("model", "models/note.kscript", "import KScript.Data\n\nmodel Note {\n  title: string\n  echo 'x'‸\n}", "validate: rules and fn methods"),
                ("job", "lib/send.kscript", "import KScript.Queue\n\njob Send {\n  fn handle() { }\n  echo 'x'‸\n}", "fn handle()"),
                ("error", "lib/oops.kscript", "error Oops {\n  code: int\n  echo 'x'‸\n}", "its fields (code: int)"),
            })
            {
                yield return new EditorScenario($"decl-{id}-statement-is-an-error", file, null, text + "\n",
                    Reports("KS3007", DiagnosticSeverity.Error, "is a statement, and a "));
                yield return new EditorScenario($"decl-{id}-statement-says-what-it-holds", file, null, text + "\n", ReportsError(holds));
            }
            yield return new EditorScenario("decl-record-command-line-says-what-it-holds", "types/point.kscript", null,
                "type Point {\n  x: int\n  @log('x')‸\n}\n", ReportsError("A type's block holds only its fields"));
            yield return new EditorScenario("decl-extend-statement-is-an-error", "extensions/date.kscript", null,
                "extend date {\n  echo 'x'‸\n}\n", ReportsError("holds fn methods only"));

            // Hovers on the declaration's words open the docs.
            foreach ((string id, string text, string shows, string docs) in new[]
            {
                ("type", "typ‸e LineValues with [int] {\n  min: 0\n}", "**type**", "type"),
                ("with", "type LineValues wi‸th [int] {\n  min: 0\n}", "**with**", "type"),
                ("base", "type LineValues with [in‸t] {\n  min: 0\n}", "A whole number", "int"),
                ("rule", "type LineValues with [int] {\n  mi‸n: 0\n}", "**min** (rule)", "type"),
                ("validate", "type LineValues with [int] {\n  validat‸e: $value > 0, 'too small'\n}", "**validate**", "validate"),
                ("fn", "type LineValues with [int] {\n  f‸n passes() => $value > 1\n}", "**fn**", "fn"),
                ("extends", "error Missing ext‸ends NotFound", "**extends**", "type"),
                ("enum", "en‸um Size {\n  small\n}", "**enum**", "enum"),
                ("error", "err‸or Oops {\n  code: int\n}", "**error**", "error"),
                ("extend", "exte‸nd date {\n  fn payday() => $this.day == 25\n}", "**extend**", "extend"),
                ("override", "extend date {\n  overr‸ide fn format() => 'x'\n}", "**override**", "extend"),
                ("const", "con‸st limit = 10\necho $limit", "**const**", "const"),
                ("for-in", "for x i‸n [1] {\n  echo $x\n}", "**in**", "for"),
            })
            {
                yield return new EditorScenario($"decl-hover-{id}-links-docs", "lib/scratch.kscript", null, text + "\n", HoverLinksDocs(shows, docs));
            }
            yield return new EditorScenario("decl-hover-model-links-docs", "models/note.kscript", null,
                "import KScript.Data\n\nmod‸el Note {\n  title: string\n}\n", HoverLinksDocs("**model**", "model"));
            yield return new EditorScenario("decl-hover-job-links-docs", "lib/send.kscript", null,
                "import KScript.Queue\n\nj‸ob Send {\n  fn handle() { }\n}\n", HoverLinksDocs("**job**", "job"));
        }
    }
}

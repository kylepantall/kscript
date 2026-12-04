using System.Globalization;

using KScript.Language.Analysis;
using KScript.Runtime;
using KScript.Syntax.Text;

using static KScript.Language.Tests.AnalyzerCoverageTests;

namespace KScript.Language.Tests
{
    /// <summary>
    /// Each rule has one reader in the core, and every consumer (the runtime, the editor's checks, the converter, the ORM)
    /// calls it. These tests hold the consumers to that: for each way of writing something, they all read the same thing.
    /// </summary>
    public class CoreAgreementTests
    {
        private static string Run(string body)
        {
            var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
            new Interpreter(KScriptHost.ForText(output, string.Empty), options: new InterpreterOptions { Timeout = TimeSpan.FromSeconds(20) })
                .RunText("<kscript>" + body + "</kscript>", null);
            return output.ToString().Replace("\r\n", "\n").TrimEnd('\n');
        }

        public static TheoryData<string> EnumSpellings => new TheoryData<string>
        {
            "small, medium, large",
            "[small, medium, large]",
            "[ small,medium , large ]",
            "small,medium,large",
            "['small', 'medium', 'large']",
        };

        [Theory]
        [MemberData(nameof(EnumSpellings))]
        public void An_enum_has_the_same_values_in_the_runtime_and_the_editor(string values)
        {
            string body = $"<enum name=\"Size\" values=\"{values}\" /><echo>{{ Size->keys()->join(',') }}</echo>";
            string runtime = Run(body);
            DocumentAnalysis analysis = Check(body);
            Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Symbol size = analysis.Symbols.First(s => s.Name == "Size");
            Assert.Equal("small,medium,large", runtime);
            Assert.Equal(runtime, string.Join(",", size.EnumValues));
        }

        [Theory]
        [InlineData("a, 2b", "'2b' can't be an enum value")]
        [InlineData("[a, A]", "'A' is listed twice.")]
        [InlineData("[a, b-c]", "'b-c' can't be an enum value")]
        public void A_bad_enum_value_is_the_same_error_in_the_runtime_and_the_editor(string values, string message)
        {
            string body = $"<enum name=\"E\" values=\"{values}\" /><echo>{{ E }}</echo>";
            KScriptException error = Assert.Throws<KScriptException>(() => Run(body));
            Assert.Contains(message, error.Message);
            Assert.Contains(Check(body).Diagnostics, d => d.Code == DiagnosticCodes.InvalidAttributeValue && d.Message == EnumValues.Check(values).First(v => v.Problem != null).Problem.Xml);
        }

        [Theory]
        [InlineData("[email, [team, slug]]", "email|team,slug")]
        [InlineData("email, [team, slug]", "email|team,slug")]
        [InlineData("[[team, slug], email]", "team,slug|email")]
        [InlineData("['email', ['team', 'slug']]", "email|team,slug")]
        [InlineData("[ email ]", "email")]
        [InlineData("", "")]
        public void Name_groups_read_nested_arrays(string text, string expected)
        {
            Assert.Equal(expected, string.Join("|", NameList.Groups(text).Select(g => string.Join(",", g.Select(n => n.Name)))));
            // Each group's names are the names the flat reader sees, so the editor's column checks and the ORM agree.
            Assert.Equal(NameList.Names(text), NameList.Groups(text).SelectMany(g => g.Select(n => n.Name)).ToList());
        }

        [Fact]
        public void The_converter_keeps_every_enum_value()
        {
            var doc = KScript.Syntax.Markup.MarkupParser.Parse("<kscript><enum name=\"Size\" values=\"[small, medium, large]\" /></kscript>", KScript.Syntax.Markup.DocumentKind.Script);
            string code = KScript.Syntax.Markup.ScriptConverter.ToCode(doc).Text;
            Assert.Contains("enum Size { small, medium, large }", code);
        }

        [Theory]
        [InlineData("<let name=\"total\" value=\"1\" /><echo>{ $totla }</echo>", "total")]
        [InlineData("<let name=\"colour\" value=\"1\" /><echo>{ $COLUOR }</echo>", "colour")]
        [InlineData("<fn name=\"greet\" value=\"1\" /><echo>{ @gerte() }</echo>", null)]
        [InlineData("<fn name=\"greet\" value=\"1\" /><echo>{ @geret() }</echo>", "greet")]
        public void A_typo_gets_the_same_suggestion_in_the_runtime_and_the_editor(string body, string suggestion)
        {
            KScriptException error = Assert.Throws<KScriptException>(() => Run(body));
            Diagnostic d = Assert.Single(Check(body).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            if (suggestion == null)
            {
                Assert.DoesNotContain("Did you mean", error.Message);
                Assert.DoesNotContain("Did you mean", d.Message);
                return;
            }
            Assert.Contains($"Did you mean {suggestion}", error.Message.Replace("$", string.Empty).Replace("@", string.Empty));
            Assert.Contains($"Did you mean {suggestion}", d.Message.Replace("$", string.Empty).Replace("@", string.Empty));
        }

        [Fact]
        public void The_picker_counts_a_swap_as_one_edit_and_ignores_case()
        {
            Assert.Equal("echo", Spelling.Closest("ehco", new[] { "echo", "each" }));
            Assert.Equal("Large", Spelling.Closest("LARGE", new[] { "Large" }));
            Assert.Null(Spelling.Closest("echo", new[] { "echo" }));
            Assert.Null(Spelling.Closest("abc", new[] { "xyz" }));
        }

        public static TheoryData<string> Names => new TheoryData<string>
        {
            "HeroBanner", "hero-banner", "hero_banner", "about us", "FAQPage", "Step2Form", "maxTokens", "HTTPQuery", "userID", "_privateThing", "OrderStatus",
        };

        [Theory]
        [MemberData(nameof(Names))]
        public void Every_case_conversion_is_the_core_one(string name)
        {
            // kscript make, the conventions engine, the naming check's quick fix and the file rename all spell a name alike.
            Assert.Equal(NameCase.Snake(name), KScript.Runtime.Conventions.ToSnakeCase(name));
            Assert.Equal(NameCase.Pascal(name), KScript.Runtime.Conventions.ToPascalCase(name));
            Assert.Equal(NameCase.Snake(name), Analyzer.ToSnakeCase(name));
            Assert.Equal(NameCase.Pascal(name), Analyzer.ToPascalCase(name));
            Assert.Equal(NameCase.Kebab(name), KScript.Scaffolding.StubNames.Kebab(name));
            Assert.Equal(NameCase.Snake(name).TrimStart('_'), KScript.Scaffolding.StubNames.Snake(name).TrimStart('_'));
            Assert.Equal(NameCase.Pascal(name), KScript.Scaffolding.StubNames.Pascal(name));
        }

        [Theory]
        [InlineData("yes", true)]
        [InlineData("y", true)]
        [InlineData("true", true)]
        [InlineData("1", true)]
        [InlineData("on", true)]
        [InlineData("no", false)]
        [InlineData("n", false)]
        [InlineData("false", false)]
        [InlineData("0", false)]
        [InlineData("off", false)]
        public void Every_yes_no_word_reads_the_same_everywhere(string word, bool yes)
        {
            Assert.Equal(yes, FlagText.Read(word));
            Assert.True(KScript.Syntax.Markup.CodeArguments.IsBoolWord(word));
            // The converter writes an optional field from the same reader.
            var doc = KScript.Syntax.Markup.MarkupParser.Parse($"<kscript><type name=\"T\"><field name=\"a\" type=\"int\" optional=\"{word}\" /></type></kscript>", KScript.Syntax.Markup.DocumentKind.Script);
            string code = KScript.Syntax.Markup.ScriptConverter.ToCode(doc).Text;
            Assert.Contains(yes ? "a?: int" : "a: int", code);
        }

        [Fact]
        public void The_editor_replays_every_migration_step_the_core_registers()
        {
            // A new step must be replayed by the editor, or listed here as one that leaves the columns as they are.
            var leavesColumns = new HashSet<string>(StringComparer.Ordinal) { "AddIndex", "DropIndex", "Down" };
            List<string> steps = KScript.Language.Catalog.LanguageCatalog.Default.Elements
                .Where(e => e.MustBeInside != null && e.MustBeInside.Contains("Migration"))
                .Select(e => ElementInfo.BareName(e.Name)).Distinct().ToList();
            Assert.Contains("ChangeField", steps);
            Assert.DoesNotContain(steps, s => !ColumnNames.ColumnSteps.Contains(s) && !leavesColumns.Contains(s));
        }

        [Fact]
        public void A_migration_open_in_the_editor_has_the_columns_the_migrator_gives_it()
        {
            const string Steps = "  CreateTable(name: 'people') {\n    Field(name: 'id', type: int, key, auto)\n    Field(name: 'nick', type: string)\n    Field(name: 'age', type: int)\n    Field(name: 'gone', type: string)\n  }\n"
                + "  AddField(table: 'people', name: 'score', type: number, optional)\n"
                + "  RenameField(table: 'people', from: 'nick', to: 'handle')\n"
                + "  ChangeField(table: 'people', name: 'age', type: string, optional)\n"
                + "  DropField(table: 'people', name: 'gone')\n"
                + "  RenameTable(from: 'people', to: 'users')\n";
            string root = Path.Combine(Path.GetTempPath(), "kscript-agree-" + Guid.NewGuid().ToString("N"));
            try
            {
                string migrations = Path.Combine(root, "database", "migrations");
                Directory.CreateDirectory(migrations);
                File.WriteAllText(Path.Combine(root, "kscript.json"), "{ \"name\": \"agree\" }");
                // Saved: the migrator runs it, and the next migration sees what it made.
                File.WriteAllText(Path.Combine(migrations, "2026_01_01_000000_people.kscript"), "import KScript.Data\n\nMigration {\n" + Steps + "}\n");
                string next = Path.Combine(migrations, "2026_01_02_000000_next.kscript");
                const string Index = "  AddIndex(table: 'users', columns: [id])\n";
                File.WriteAllText(next, "import KScript.Data\n\nMigration {\n" + Index + "}\n");
                var known = KScript.Data.Migrations.KnownColumns.Before(next);
                Assert.True(known.Complete && known.Tables.ContainsKey("users"), "The saved migration ran: " + string.Join(", ", known.Tables.Keys) + " complete=" + known.Complete);
                string core = Describe(TablesAt("import KScript.Data\n\nMigration {\n" + Index + "}\n", next)["users"]);

                // Open: the same steps above the index, in the file being edited, which the editor replays.
                string open = Path.Combine(migrations, "2025_12_31_000000_open.kscript");
                string editor = Describe(TablesAt("import KScript.Data\n\nMigration {\n" + Steps + Index + "}\n", open)["users"]);

                Assert.Equal("id:int, handle:string, age:string, score:number", core);
                Assert.Equal(core, editor);
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }

            static string Describe(IEnumerable<(string Name, string Type)> columns) => string.Join(", ", columns.Select(c => c.Name + ":" + c.Type));
        }

        private static Dictionary<string, List<(string Name, string Type)>> TablesAt(string text, string path)
        {
            DocumentAnalysis analysis = Check(text, path);
            KScript.Syntax.Markup.MarkupElement at = analysis.Markup.DescendantElements().Last(e => ElementInfo.BareName(e.Name) == "AddIndex");
            return ColumnNames.TablesAt(at, path, true, out _, out _).ToDictionary(t => t.Key, t => t.Value.Select(c => (c.Name, c.Type)).ToList());
        }

        private const string Blog = """
            import KScript.Data

            model User {
              name: string
              posts: Post[]
              profile?: Profile
            }

            model Profile {
              user: User
              bio: string
            }

            model Post {
              author: User
              title: string
              tags: Tag[]
            }

            model Tag {
              name: string
              posts: Post[]
            }

            model Country(key: 'code', table: 'lands') {
              code: string
              name: string
            }

            model Office {
              country: Country
              city: string
            }

            """;

        [Fact]
        public void The_editor_gives_each_model_the_columns_the_ORM_gives_it()
        {
            string root = Path.Combine(Path.GetTempPath(), "kscript-models-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "models"));
                File.WriteAllText(Path.Combine(root, "kscript.json"), "{ \"name\": \"blog\" }");
                string file = Path.Combine(root, "models", "blog.kscript");
                File.WriteAllText(file, Blog);
                var migrator = new KScript.Data.Migrations.Migrator(root, KScriptHost.ForText(new StringWriter()), KScript.Projects.ProjectConfig.FindAndLoad(root));
                KScript.Data.Migrations.Schema core = KScript.Data.Migrations.Schema.FromModels(migrator.Models());

                DocumentAnalysis analysis = Check(Blog, file);
                Dictionary<string, List<FieldInfo>> editor = DataTables.Known(analysis, Blog.Length - 1, out _);
                foreach (string table in new[] { "users", "profiles", "posts", "tags", "lands", "offices" })
                {
                    Assert.True(editor.ContainsKey(table), $"The editor knows no table {table}: {string.Join(", ", editor.Keys)}");
                    string Columns(IEnumerable<string> names) => string.Join(", ", names.OrderBy(n => n, StringComparer.Ordinal));
                    Assert.Equal(Columns(core.Table(table).Columns.Select(c => c.Name)), Columns(editor[table].Where(f => !f.Generated || f.Name == "id").Select(f => f.Name)));
                }
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public void The_formatter_reads_the_same_blocks_as_the_parser()
        {
            // The formatter scans the text to lay it out; whether a '{' opens a block or a map is the parser's call.
            // Across every .kscript file in the repository that parses, the scan agrees: it finds each block the
            // parser reads, and beyond them only a match used as a value (x = match $n { ... }), which it lays out as one.
            string root = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(root, "KScript.sln"))) root = Path.GetDirectoryName(root);
            var wrong = new List<string>();
            int checkedFiles = 0;
            foreach (string file in Directory.EnumerateFiles(root, "*.kscript", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains("node_modules")
                    && !f.Replace('\\', '/').Contains("/tests/mistakes/sad-path/", StringComparison.Ordinal)))
            {
                string text = File.ReadAllText(file).Replace("\r\n", "\n");
                if (text.Contains("{{", StringComparison.Ordinal)) continue; // a stub's template, not KScript yet
                HashSet<int> parser = KScript.Language.Formatting.CodeFormatter.ParserBlocks(text);
                if (parser == null) continue;
                checkedFiles++;
                HashSet<int> scanned = KScript.Language.Formatting.CodeFormatter.ScannedBlocks(text);
                foreach (int i in parser.Except(scanned)) wrong.Add($"{file.Substring(root.Length)}: the parser reads a block at '{LineAt(text, i)}', the formatter doesn't");
                foreach (int i in scanned.Except(parser).Where(i => !System.Text.RegularExpressions.Regex.IsMatch(LineAt(text, i), @"\bmatch\b")))
                    wrong.Add($"{file.Substring(root.Length)}: the formatter reads a block at '{LineAt(text, i)}', the parser doesn't");
            }
            Assert.True(checkedFiles > 100, $"Only {checkedFiles} files parsed: the check no longer covers the samples.");
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));

            static string LineAt(string t, int i)
            {
                int start = t.LastIndexOf('\n', Math.Max(0, i - 1)) + 1;
                int end = t.IndexOf('\n', i);
                return t.Substring(start, (end < 0 ? t.Length : end) - start).Trim();
            }
        }
    }
}

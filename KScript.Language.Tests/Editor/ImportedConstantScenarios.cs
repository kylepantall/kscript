using KScript.Language.Features;
using KScript.Syntax;
using KScript.Syntax.Text;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// Constants from other scripts in the project, as VS Code shows them: lib/puzzle-input.kscript declares
    /// <c>const $puzzle_input</c>, and main.kscript at the project's root uses it. Imported, typing <c>puz</c> or
    /// <c>$puz</c> offers it; not imported, the same suggestion adds the import when picked, and a written
    /// <c>$puzzle_input</c> says where it is declared, with a fix that imports it. Every case runs at each caret
    /// position and with each spacing.
    /// </summary>
    public static class ImportedConstantScenarios
    {
        private const string File = "main.kscript";
        private const string Import = "import \"lib/puzzle-input.kscript\"\n\n";
        private const string ImportLine = "import \"lib/puzzle-input.kscript\"";

        /// <summary>The ways the space before a word is written.</summary>
        private static readonly (string Name, string Gap)[] Gaps =
        {
            ("one", " "),
            ("many", "    "),
            ("tab", "\t"),
        };

        private static EditorScenario S(string id, string body, EditorCheck check) => new EditorScenario(id, File, null, body + "\n", check);

        /// <summary>Each prefix of <paramref name="word"/> with the caret after it, from its first letter to the whole word.</summary>
        private static IEnumerable<(int Length, string Typed)> Prefixes(string word) =>
            Enumerable.Range(1, word.Length).Select(n => (n, word.Substring(0, n)));

        /// <summary>The document's text after the quick fix titled <paramref name="title"/> on the caret's line is applied.</summary>
        private static EditorCheck FixWrites(string title, string expected) => c =>
        {
            int at = c.RequireCaret();
            int line = c.LineOf(at);
            QuickFix fix = c.Analysis.Diagnostics.Where(d => c.LineOf(d.Span.Start) == line)
                .SelectMany(d => d.Fixes ?? Array.Empty<QuickFix>()).FirstOrDefault(f => f.Title == title);
            if (fix == null) return $"no fix '{title}' on line {line}: {c.DescribeDiagnostics()}";
            string text = c.Text;
            foreach (TextChange change in fix.Changes.OrderByDescending(x => x.Span.Start))
                text = text.Substring(0, change.Span.Start) + change.NewText + text.Substring(change.Span.End);
            return text == expected ? null : $"'{title}' writes:\n{text}\nexpected:\n{expected}";
        };

        public static IEnumerable<EditorScenario> All()
        {
            // Imported: every prefix of the name, with and without its $, at a statement's start and in a value.
            foreach ((int n, string typed) in Prefixes("puzzle_input"))
            {
                yield return S($"const-imported-dollar-{n}", Import + "echo $" + typed + "‸",
                    Expect.All(ShowsAfterTyping(null, "puzzle_input"), PickAddsNothing("puzzle_input")));
                yield return S($"const-imported-statement-{n}", Import + typed + "‸",
                    Expect.All(ShowsAfterTyping(null, "$puzzle_input"), EnterWrites(null, "$puzzle_input", "$puzzle_input"), PickAddsNothing("$puzzle_input")));
                yield return S($"const-imported-value-{n}", Import + "echo " + typed + "‸",
                    Expect.All(ShowsAfterTyping(null, "$puzzle_input"), PickAddsNothing("$puzzle_input")));
            }
            yield return S("const-imported-after-sigil", Import + "echo $‸", ShowsAfterTyping("$", "puzzle_input", "route_pattern"));
            yield return S("const-imported-in-function", Import + "fn show() {\n  puz‸\n}", ShowsAfterTyping(null, "$puzzle_input"));
            yield return S("const-imported-assigned", Import + "$colours = $puzzle_input->tr‸", ShowsAfterTyping(null, "trim"));
            yield return S("const-imported-no-errors", Import + "echo $puzzle_input->trim()\necho $route_pattern", ReportsNoErrors());

            // Not imported: the same suggestions, and picking one imports the file.
            foreach ((int n, string typed) in Prefixes("puzzle_input"))
            {
                yield return S($"const-import-dollar-{n}", "echo 1\necho $" + typed + "‸",
                    Expect.All(ShowsAfterTyping(null, "puzzle_input"), PickAdds("puzzle_input", ImportLine)));
                yield return S($"const-import-statement-{n}", "echo 1\n" + typed + "‸",
                    Expect.All(ShowsAfterTyping(null, "$puzzle_input"), EnterWrites(null, "$puzzle_input", "$puzzle_input"), PickAdds("$puzzle_input", ImportLine)));
                yield return S($"const-import-value-{n}", "echo 1\n$x = " + typed + "‸\necho $x",
                    Expect.All(ShowsAfterTyping(null, "$puzzle_input"), PickAdds("$puzzle_input", ImportLine)));
            }
            foreach ((string name, string gap) in Gaps)
            {
                yield return S($"const-import-gap-{name}-dollar", "echo 1\necho" + gap + "$puz‸", PickAdds("puzzle_input", ImportLine));
                yield return S($"const-import-gap-{name}-statement", "echo 1\n" + gap + "puz‸", PickAdds("$puzzle_input", ImportLine));
                yield return S($"const-import-gap-{name}-assign", "echo 1\n$x =" + gap + "$puz‸\necho $x", PickAdds("puzzle_input", ImportLine));
                yield return S($"const-import-gap-{name}-call", "echo 1\necho @upper(" + gap + "$puz‸" + gap + ")", PickAdds("puzzle_input", ImportLine));
                yield return S($"const-import-gap-{name}-function", "fn show() {\n" + gap + "puz‸\n}", PickAdds("$puzzle_input", ImportLine));
            }
            yield return S("const-import-after-other-imports", "import KScript.IO\n\necho $puz‸", PickAdds("puzzle_input", "\nimport \"lib/puzzle-input.kscript\""));
            yield return S("const-import-after-sigil", "echo 1\necho $‸", ShowsAfterTyping("$", "puzzle_input", "route_pattern"));
            yield return S("const-import-from-subfolder", "echo 1\necho $max_li‸", PickAdds("max_links", "import \"lib/posts.kscript\""));
            // What isn't offered: the file's own constants twice, and a constant inside a function of another file.
            yield return new EditorScenario("const-import-not-own-file", "lib/puzzle-input.kscript", "const $route_pattern", "echo $puz‸\nconst $route_pattern",
                PickAddsNothing("puzzle_input"));
            yield return S("const-import-not-locals", "echo 1\necho $to‸", CompletesNone("top", "tags", "post"));

            // Errors: $puzzle_input without the import says where it is, at every caret position in it.
            for (int i = 0; i <= "$puzzle_input".Length; i++)
            {
                string written = "$puzzle_input".Insert(i, "‸");
                // Before the $ is outside the name the error marks, so the light bulb starts after it.
                yield return S($"const-error-undefined-{i}", "echo " + written,
                    Expect.All(ReportsError("$puzzle_input is not defined here. puzzle_input is declared in lib/puzzle-input.kscript. Import it to use it here."),
                        i == 0 ? ReportsCount(1) : Offers("Import lib/puzzle-input.kscript"),
                        FixWrites("Import lib/puzzle-input.kscript", "import \"lib/puzzle-input.kscript\"\n\necho $puzzle_input\n")));
            }
            yield return S("const-error-undefined-after-import", "import KScript.IO\necho $puzzle_‸input",
                FixWrites("Import lib/puzzle-input.kscript", "import KScript.IO\nimport \"lib/puzzle-input.kscript\"\necho $puzzle_input\n"));
            yield return S("const-error-alias", "import \"lib/puzzle-input.kscript\" as day\necho $puzzle_‸input\necho $day.route_pattern",
                Expect.All(ReportsError("imported as day: write $day.puzzle_input"), FixWrites("Change to $day.puzzle_input",
                    "import \"lib/puzzle-input.kscript\" as day\necho $day.puzzle_input\necho $day.route_pattern\n")));
            yield return S("const-error-misspelt", "echo $puzzle_inptu‸", Expect.All(ReportsError("$puzzle_inptu is not defined."), NeverOffers("Import")));

            // A line that is only the name, without its $.
            for (int i = 0; i <= "puzzle_input".Length; i++)
            {
                string written = "puzzle_input".Insert(i, "‸");
                yield return S($"const-error-bare-imported-{i}", Import + written,
                    Expect.All(ReportsError("Unknown statement 'puzzle_input'. A value is written with its $: $puzzle_input."),
                        FixWrites("Change to $puzzle_input", Import + "$puzzle_input\n")));
                yield return S($"const-error-bare-unimported-{i}", "echo 1\n" + written,
                    Expect.All(ReportsError("It is declared in lib/puzzle-input.kscript."),
                        FixWrites("Change to $puzzle_input and import lib/puzzle-input.kscript", "import \"lib/puzzle-input.kscript\"\n\necho 1\n$puzzle_input\n")));
            }
            foreach ((string name, string gap) in Gaps)
            {
                yield return S($"const-error-bare-gap-{name}", Import + "fn show() {\n" + gap + "puzzle_‸input\n}",
                    FixWrites("Change to $puzzle_input", Import + "fn show() {\n" + gap + "$puzzle_input\n}\n"));
            }
            yield return S("const-error-bare-local", "const $limit = 3\nlim‸it", FixWrites("Change to $limit", "const $limit = 3\n$limit\n"));
            yield return S("const-error-bare-unknown", "echo 1\nsomething_els‸e", Expect.All(ReportsError("Unknown statement 'something_else'."), NeverOffers("$")));

            // A constant of this file at a statement's start is used, not assigned: $limit, not limit.
            yield return S("const-local-statement", "const $limit = 3\nlim‸", Expect.All(ShowsAfterTyping(null, "$limit"), CompletesNone("limit")));
            yield return S("const-local-variable-statement", "$total = 3\ntot‸", ShowsAfterTyping(null, "total"));
        }
    }

    /// <summary>Runs <see cref="ImportedConstantScenarios"/> as <see cref="EditorScenarioTests"/> runs the others.</summary>
    public class ImportedConstantScenarioTests
    {
        public static IEnumerable<object[]> Ids() => ImportedConstantScenarios.All().Select(s => new object[] { s.Id });

        [Fact]
        public void IdsAreUniqueAcrossAllScenarios() =>
            Assert.Empty(ImportedConstantScenarios.All().Select(s => s.Id).Intersect(EditorScenarios.All.Select(s => s.Id))
                .Concat(ImportedConstantScenarios.All().GroupBy(s => s.Id).Where(g => g.Count() > 1).Select(g => g.Key)));

        [Theory]
        [MemberData(nameof(Ids))]
        public void Scenario(string id)
        {
            EditorScenario scenario = ImportedConstantScenarios.All().Single(s => s.Id == id);
            string failure = scenario.Check(new EditorContext(scenario));
            Assert.True(failure == null, $"{id} ({scenario.File}): {failure}");
        }
    }
}

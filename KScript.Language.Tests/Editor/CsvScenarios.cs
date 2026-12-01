using KScript.Syntax;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// The csv type as VS Code shows it: a <c>```csv</c> block's members after <c>.</c> and <c>-&gt;</c>, its hover,
    /// a block that isn't CSV, and csv text given to <c>@read_csv</c>, at every caret position and in every spacing,
    /// with the quick fix that reads the csv instead.
    /// </summary>
    public static class CsvScenarios
    {
        private const string File = "lib/scratch.kscript";
        private const string Prices = "import KScript.IO\n\nconst prices = ```csv\n  fruit,price\n  apple,3\n  ```\n";

        /// <summary>The ways the space inside a call's brackets is written.</summary>
        private static readonly (string Name, string Open, string Close)[] Spacings =
        {
            ("tight", "(", ")"),
            ("spaced", "( ", " )"),
            ("wide", "(   ", "   )"),
            ("tab", "(\t", "\t)"),
        };

        private static EditorScenario Script(string id, string body, EditorCheck check) => new EditorScenario(id, File, null, Prices + body + "\n", check);

        /// <summary>A script with the prices csv and no imports, so nothing else is reported.</summary>
        private static EditorScenario Typed(string id, string body, EditorCheck check) =>
            new EditorScenario(id, File, null, Prices.Substring("import KScript.IO\n\n".Length) + body + "\n", check);

        /// <summary>Each caret position in <paramref name="text"/> marked with |, as a separate case.</summary>
        private static IEnumerable<(int Index, string Text)> Carets(string text)
        {
            string[] parts = text.Split('|');
            for (int i = 1; i < parts.Length; i++)
                yield return (i, string.Concat(parts.Take(i)) + "‸" + string.Concat(parts.Skip(i)));
        }

        /// <summary>The fix, applied: the document's text after its one change.</summary>
        private static EditorCheck FixWrites(string title, string expected) => c =>
        {
            QuickFix fix = c.Analysis.Diagnostics.SelectMany(d => d.Fixes ?? Array.Empty<QuickFix>()).FirstOrDefault(f => f.Title == title);
            if (fix == null) return $"no '{title}' fix";
            TextChange change = fix.Changes.Single();
            string text = c.Text.Substring(0, change.Span.Start) + change.NewText + c.Text.Substring(change.Span.End);
            return text.Contains(expected, StringComparison.Ordinal) ? null : $"the fix wrote: {text}";
        };

        public static IEnumerable<EditorScenario> All()
        {
            const string NotAFile = "The 'path' argument needs a file_path, but this is csv text, not a file. Read its cells with ->rows() or ->column().";
            foreach ((string spacing, string open, string close) in Spacings)
            {
                string id = "csv-read-csv-" + spacing;
                foreach ((int at, string text) in Carets($"echo @read_csv{open}|$pri|ces|{close}"))
                    yield return Script($"{id}-{at}", text, Expect.All(
                        Expect.Reports("KS5005", DiagnosticSeverity.Error, NotAFile),
                        Expect.ReportsCount(1),
                        Expect.Offers("Read the csv with ->rows()"),
                        FixWrites("Read the csv with ->rows()", "echo $prices->rows()\n")));
                yield return Script($"{id}-path", $"echo @read_csv{open}'prices.csv'‸{close}", Expect.ReportsNoErrors());
                yield return Script($"{id}-rows", $"echo $prices->rows{open}not header‸{close}", Expect.ReportsNoErrors());
            }
            yield return Script("csv-markdown-is-not-a-path", "notes = ```md\n  # Notes\n  ```\necho @read_text($no‸tes)",
                Expect.Reports("KS5005", DiagnosticSeverity.Error, "The 'path' argument needs a file_path, but this is Markdown text."));
            yield return Script("csv-methods-after-arrow", "echo $prices->‸",
                Expect.ShowsAfterTyping(">", "rows", "column", "save"));
            yield return Script("csv-methods-filtered", "echo $prices->co‸", Expect.ShowsFirst("o", "column"));
            yield return Script("csv-headers-after-dot", "echo $prices.‸", Expect.ShowsAfterTyping(".", "headers"));
            yield return Script("csv-hover", "echo $pri‸ces", Expect.Hovers("csv"));
            yield return Script("csv-rows-hover-example", "echo $prices->ro‸ws()", Expect.Hovers("// 'apple': the header line names each row's keys\necho $prices->rows()->first().fruit"));
            yield return Script("csv-rows-as-type-is-a-list", "type Price {\n  fruit: string\n  price: int\n}\n\necho $prices->rows(as: Price)->last().pri‸ce",
                Expect.ReportsNoErrors());
            foreach ((int at, string text) in Carets("bad = ```csv\n  a,|\"b|\n  ```\necho $bad"))
                yield return new EditorScenario($"csv-block-not-csv-{at}", File, null, text + "\n",
                    Expect.All(Expect.Reports("KS5005", DiagnosticSeverity.Error, "This ```csv block isn't csv: it is malformed CSV near line 1."), Expect.ReportsCount(1)));
            const string Numbers = "type LineValues with [int] {\n}\n\n";
            const string Readings = "```csv\n  387\n  942\n  ```";
            foreach ((string spacing, string colon) in new[] { ("tight", ":"), ("spaced", ": "), ("wide", ":   "), ("space-before", " : ") })
            {
                const string Read = "Read the cells with ->column(0, not header, as: LineValues[])";
                // The opening ```csv carries the error: before it, inside its tag and at the end of its line.
                foreach ((int at, string text) in Carets($"const data{colon}LineValues = |```c|sv|{Readings.Substring(6)}\necho $data"))
                    yield return new EditorScenario($"csv-declared-type-{spacing}-{at}", File, null, Numbers + text + "\n",
                        Expect.All(Expect.Reports("KS5005", DiagnosticSeverity.Error, "This ```csv block is csv text, not LineValues: its 2 lines are rows of text cells. Read them with ->column(0, not header, as: LineValues[]), or declare it as csv."),
                            Expect.Offers(Read), Expect.ReportsCount(1)));
                yield return new EditorScenario($"csv-declared-type-fix-{spacing}", File, null, Numbers + $"const data{colon}LineValues = {Readings}‸\necho $data\n",
                    FixWrites("Read the cells with ->column(0, not header, as: LineValues[])", "  ```->column(0, not header, as: LineValues[])\n"));
                yield return new EditorScenario($"csv-declared-csv-{spacing}", File, null, $"const data{colon}csv = {Readings}‸\necho $data\n", Expect.ReportsNothing());
                yield return new EditorScenario($"csv-declared-records-{spacing}", File, null,
                    $"type Price {{\n  fruit: string\n  price: int\n}}\n\nconst data{colon}Price[] = ```csv‸\n  fruit,price\n  apple,3\n  ```\necho $data\n",
                    Expect.All(Expect.Reports("KS5005", DiagnosticSeverity.Error, "Read them with ->rows(as: Price), or declare it as csv."), Expect.Offers("Read the cells with ->rows(as: Price)")));
            }
            // as: takes a type as a declaration writes it: int, Price, int[], Price[].
            const string Price = "type Price {\n  fruit: string\n  price: int\n}\n\n";
            foreach ((string spacing, string colon) in new[] { ("tight", ":"), ("spaced", ": "), ("wide", ":   "), ("space-before", " : ") })
            {
                string id = "type-argument-" + spacing;
                foreach (string type in new[] { "int", "int[]", "Price", "Price[]", "int[][]" })
                    yield return Typed($"{id}-{type.Replace("[]", "-list")}", Price + $"echo $prices->rows(as{colon}{type}‸)", Expect.ReportsNoErrors());
                foreach ((int at, string text) in Carets($"echo $prices->rows(as{colon}|'Pr|ice[]'|)"))
                    yield return Typed($"{id}-quoted-{at}", Price + text, Expect.All(
                        Expect.Reports("KS5005", DiagnosticSeverity.Error, "A type is written without quotes: as: Price[]."), Expect.Offers("Change to Price[]"), Expect.ReportsCount(1),
                        FixWrites("Change to Price[]", "->rows(as" + colon + "Price[])")));
                foreach ((int at, string text) in Carets($"echo $prices->rows(as{colon}|[Pr|ice]|)"))
                    yield return Typed($"{id}-brackets-{at}", Price + text, Expect.All(
                        Expect.Reports("KS5005", DiagnosticSeverity.Error, "A list type is written as a declaration writes it: as: Price[]."), Expect.Offers("Change to Price[]"), Expect.ReportsCount(1)));
                foreach ((int at, string text) in Carets($"echo $prices->rows(as{colon}|Pri|cey|[]|)"))
                    yield return Typed($"{id}-unknown-{at}", Price + text,
                        Expect.All(Expect.Reports("KS3006", DiagnosticSeverity.Error, "Unknown type 'Pricey[]'."), Expect.ReportsCount(1)));
                yield return Typed($"{id}-completes", Price + $"echo $prices->rows(as{colon}Pr‸)", Expect.ShowsAfterTyping("r", "Price"));
            }
            yield return Typed("type-argument-hover", Price + "x = $prices->rows(as: Price[])\necho $x->first().fr‸uit", Expect.ReportsNoErrors());
            foreach ((string spacing, string open, string close) in Spacings)
                yield return Script($"csv-quoted-not-csv-{spacing}", $"broken: csv = 'a,\"b'‸\necho $broken->rows{open}{close}",
                    Expect.Reports("KS5012", DiagnosticSeverity.Error, "isn't valid csv: it is malformed CSV near line 1."));
        }
    }
}

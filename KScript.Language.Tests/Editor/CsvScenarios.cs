using KScript.Language.Features;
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
        private const string Prices = "import KScript.IO\n\nconst $prices = ```csv\n  fruit,price\n  apple,3\n  ```\n";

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

        /// <summary>Every fence in the hover closes with the same fence it opened with, so no code spills into prose.</summary>
        private static EditorCheck HoverFencesClose() => c =>
        {
            c.Service.DocsCommand = "kscript.openDocs";
            HoverResult hover = c.Service.GetHover(c.Analysis, c.RequireCaret());
            if (hover == null) return "no hover";
            string open = null;
            foreach (string line in hover.Markdown.Split('\n'))
            {
                int ticks = line.TakeWhile(ch => ch == '`').Count();
                if (ticks < 3) continue;
                if (open == null) open = new string('`', ticks);
                else if (line == open) open = null;
            }
            if (open != null) return $"a {open} fence never closes: {hover.Markdown}";
            return hover.Markdown.Contains("\n\n[Open docs](command:kscript.openDocs", StringComparison.Ordinal)
                ? null : $"the docs link isn't on its own after the example: {hover.Markdown}";
        };

        public static IEnumerable<EditorScenario> All()
        {
            const string NotAFile = "The 'path' argument needs a file_path, but this is csv text, not a file. Read its cells with ->cells().";
            foreach ((string spacing, string open, string close) in Spacings)
            {
                string id = "csv-read-csv-" + spacing;
                foreach ((int at, string text) in Carets($"echo @read_csv{open}|$pri|ces|{close}"))
                    yield return Script($"{id}-{at}", text, Expect.All(
                        Expect.Reports("KS5005", DiagnosticSeverity.Error, NotAFile),
                        Expect.ReportsCount(1),
                        Expect.Offers("Read the csv with ->cells()"),
                        FixWrites("Read the csv with ->cells()", "echo $prices->cells()\n")));
                yield return Script($"{id}-path", $"echo @read_csv{open}'prices.csv'‸{close}", Expect.ReportsNoErrors());
                yield return Script($"{id}-cells", $"echo $prices->cells{open}not header‸{close}", Expect.ReportsNoErrors());
                yield return Script($"{id}-cell", $"echo $prices->cells{open}row: 0, column: 'price'‸{close}", Expect.ReportsNoErrors());
            }
            yield return Script("csv-markdown-is-not-a-path", "$notes = ```md\n  # Notes\n  ```\necho @read_text($no‸tes)",
                Expect.Reports("KS5005", DiagnosticSeverity.Error, "The 'path' argument needs a file_path, but this is Markdown text."));
            yield return Script("csv-methods-after-arrow", "echo $prices->‸",
                Expect.All(Expect.ShowsAfterTyping(">", "cells", "save"), Expect.CompletesNone("rows", "column")));
            yield return Script("csv-methods-filtered", "echo $prices->ce‸", Expect.ShowsFirst("e", "cells"));
            yield return Script("csv-headers-after-dot", "echo $prices.‸", Expect.ShowsAfterTyping(".", "headers"));
            yield return Script("csv-hover", "echo $pri‸ces", Expect.Hovers("csv"));
            yield return Script("csv-cells-hover-example", "echo $prices->ce‸lls()", Expect.Hovers("// 'apple': the header line names each row's keys\necho $prices->cells(row: 0).fruit"));
            yield return Script("csv-rows-as-type-is-a-list", "type Price {\n  fruit: string\n  price: int\n}\n\necho $prices->cells(as: Price)->last().pri‸ce",
                Expect.ReportsNoErrors());
            foreach ((int at, string text) in Carets("$bad = ```csv\n  a,|\"b|\n  ```\necho $bad"))
                yield return new EditorScenario($"csv-block-not-csv-{at}", File, null, text + "\n",
                    Expect.All(Expect.Reports("KS5005", DiagnosticSeverity.Error, "This ```csv block isn't csv: it is malformed CSV near line 1."), Expect.ReportsCount(1)));
            const string Numbers = "type LineValues with [int] {\n}\n\n";
            const string Readings = "```csv\n  387\n  942\n  ```";
            foreach ((string spacing, string colon) in new[] { ("tight", ":"), ("spaced", ": "), ("wide", ":   "), ("space-before", " : ") })
            {
                const string Read = "Read the cells with ->cells(column: 0, as: LineValues[])";
                // The opening ```csv carries the error: before it, inside its tag and at the end of its line.
                foreach ((int at, string text) in Carets($"const $data{colon}LineValues = |```c|sv|{Readings.Substring(6)}\necho $data"))
                    yield return new EditorScenario($"csv-declared-type-{spacing}-{at}", File, null, Numbers + text + "\n",
                        Expect.All(Expect.Reports("KS5005", DiagnosticSeverity.Error, "This ```csv block is csv text, not LineValues: its 2 lines are rows of cells. Read them with ->cells(column: 0, as: LineValues[]), or declare it as csv."),
                            Expect.Offers(Read), Expect.ReportsCount(1)));
                yield return new EditorScenario($"csv-declared-type-fix-{spacing}", File, null, Numbers + $"const $data{colon}LineValues = {Readings}‸\necho $data\n",
                    FixWrites("Read the cells with ->cells(column: 0, as: LineValues[])", "  ```->cells(column: 0, as: LineValues[])\n"));
                yield return new EditorScenario($"csv-declared-csv-{spacing}", File, null, $"const $data{colon}csv = {Readings}‸\necho $data\n", Expect.ReportsNothing());
                yield return new EditorScenario($"csv-declared-records-{spacing}", File, null,
                    $"type Price {{\n  fruit: string\n  price: int\n}}\n\nconst $data{colon}Price[] = ```csv‸\n  fruit,price\n  apple,3\n  ```\necho $data\n",
                    Expect.All(Expect.Reports("KS5005", DiagnosticSeverity.Error, "Read them with ->cells(as: Price), or declare it as csv."), Expect.Offers("Read the cells with ->cells(as: Price)")));
            }
            // ->rows() and ->column() are folded into ->cells(), with fixes that keep the arguments.
            foreach ((string spacing, string open, string close) in Spacings)
            {
                yield return Script($"csv-rows-retired-{spacing}", $"echo $prices->ro‸ws{open}not header{close}", Expect.All(
                    Expect.Reports("KS5003", DiagnosticSeverity.Error, "->rows() is no longer part of KScript. Use ->cells(), or ->cells(row: 0) for one row."),
                    FixWrites("Change to cells", $"echo $prices->cells{open}not header{close}\n")));
                yield return Script($"csv-column-retired-{spacing}", $"echo $prices->col‸umn{open}'price'{close}", Expect.All(
                    Expect.Reports("KS5003", DiagnosticSeverity.Error, "->column() is no longer part of KScript."),
                    FixWrites("Change to ->cells(column: ...)", $"echo $prices->cells{open.TrimEnd(' ', '\t')}column: 'price'{close}\n")));
            }
            // A yes/no option given false or true by name is written as a flag (KS6024), at every caret and spacing.
            foreach ((string spacing, string colon) in new[] { ("tight", ":"), ("spaced", ": "), ("wide", ":   "), ("space-before", " : "), ("tab", ":\t") })
            {
                foreach ((int at, string text) in Carets($"echo $prices->cells(|hea|der{colon}fal|se|)"))
                    yield return Typed($"csv-flag-false-{spacing}-{at}", text, Expect.All(
                        Expect.Reports("KS6024", DiagnosticSeverity.Warning, "'header' is a yes/no option, so write it as a flag: not header."),
                        Expect.Offers("Write not header"), Expect.ReportsCount(1),
                        FixWrites("Write not header", "echo $prices->cells(not header)\n")));
                yield return Typed($"csv-flag-true-{spacing}", $"echo $prices->cells(row: 0, header{colon}true‸)", Expect.All(
                    Expect.Reports("KS6024", DiagnosticSeverity.Warning, "write it as a flag: header."),
                    FixWrites("Write header", "echo $prices->cells(row: 0, header)\n")));
                yield return Typed($"csv-flag-variable-{spacing}", $"$wanted = false\necho $prices->cells(header{colon}$wanted‸)", Expect.DoesNotReport("KS6024"));
            }
            yield return Typed("csv-flag-bare", "echo $prices->cells(not hea‸der)", Expect.ReportsNothing());
            // Kyle's chain: space-split numbers, the first row, and the numbers in it.
            yield return new EditorScenario("csv-spaced-numbers-chain", File, null,
                "const $numbers = ```csv\n  -903 -642 -518 -585 446\n  692 853\n  ```\n\necho $numbers->cells(row: 0)->numbers()->sum()‸\necho $numbers->cells()->first()->numbers()\n",
                Expect.ReportsNothing());
            // The hover's example holds ```csv blocks, so its fence is longer: one code block, ending before the docs link.
            yield return Script("csv-cells-hover-fence", "echo $prices->ce‸lls()", Expect.All(
                Expect.Hovers("**Example**\n````kscript-code\n$prices = ```csv\n  fruit,price"),
                Expect.Hovers("echo $puzzle->cells(columns)\n````"), Expect.HoverLinksDocs("cells", "cells"),
                HoverFencesClose()));
            // Every row with rows, every column with columns; one of each pair, at every spacing.
            foreach ((string spacing, string open, string close) in Spacings)
            {
                yield return Typed($"csv-cells-rows-{spacing}", $"echo $prices->cells{open}rows‸{close}", Expect.ReportsNothing());
                yield return Typed($"csv-cells-columns-{spacing}", $"echo $prices->cells{open}columns‸{close}", Expect.ReportsNothing());
                yield return Typed($"csv-cells-rows-column-{spacing}", $"echo $prices->cells{open}rows, column: 'price'‸{close}", Expect.ReportsNothing());
                yield return Typed($"csv-cells-rows-and-row-{spacing}", $"echo $prices->cells{open}rows, row: 0‸{close}", Expect.All(
                    Expect.Reports("KS5008", DiagnosticSeverity.Error, "->cells() takes row: or rows:, not both."), Expect.ReportsCount(1)));
                yield return Typed($"csv-cells-columns-and-column-{spacing}", $"echo $prices->cells{open}column: 1, columns‸{close}", Expect.All(
                    Expect.Reports("KS5008", DiagnosticSeverity.Error, "->cells() takes column: or columns:, not both."), Expect.ReportsCount(1)));
                foreach ((int at, string text) in Carets($"echo $prices->cells{open}|r|ow|{close}"))
                    yield return Typed($"csv-cells-bare-row-{spacing}-{at}", text, Expect.All(
                        Expect.Reports("KS5008", DiagnosticSeverity.Error, "'row' picks one row, so it needs a value: row: 0. For every row, write rows."),
                        Expect.ReportsCount(1), Expect.Offers("Change to rows"),
                        FixWrites("Change to rows", $"echo $prices->cells{open}rows{close}\n")));
                foreach ((int at, string text) in Carets($"echo $prices->cells{open}|colu|mn|{close}"))
                    yield return Typed($"csv-cells-bare-column-{spacing}-{at}", text, Expect.All(
                        Expect.Reports("KS5008", DiagnosticSeverity.Error, "For every column, write columns."), Expect.Offers("Change to columns")));
            }
            yield return Typed("csv-cells-not-rows", "echo $prices->cells(not rows, row: 0‸)", Expect.ReportsNothing());
            // as: takes a type as a declaration writes it: int, Price, int[], Price[].
            const string Price = "type Price {\n  fruit: string\n  price: int\n}\n\n";
            foreach ((string spacing, string colon) in new[] { ("tight", ":"), ("spaced", ": "), ("wide", ":   "), ("space-before", " : ") })
            {
                string id = "type-argument-" + spacing;
                foreach (string type in new[] { "int", "int[]", "Price", "Price[]", "int[][]" })
                    yield return Typed($"{id}-{type.Replace("[]", "-list")}", Price + $"echo $prices->cells(as{colon}{type}‸)", Expect.ReportsNoErrors());
                foreach ((int at, string text) in Carets($"echo $prices->cells(as{colon}|'Pr|ice[]'|)"))
                    yield return Typed($"{id}-quoted-{at}", Price + text, Expect.All(
                        Expect.Reports("KS5005", DiagnosticSeverity.Error, "A type is written without quotes: as: Price[]."), Expect.Offers("Change to Price[]"), Expect.ReportsCount(1),
                        FixWrites("Change to Price[]", "->cells(as" + colon + "Price[])")));
                foreach ((int at, string text) in Carets($"echo $prices->cells(as{colon}|[Pr|ice]|)"))
                    yield return Typed($"{id}-brackets-{at}", Price + text, Expect.All(
                        Expect.Reports("KS5005", DiagnosticSeverity.Error, "A list type is written as a declaration writes it: as: Price[]."), Expect.Offers("Change to Price[]"), Expect.ReportsCount(1)));
                foreach ((int at, string text) in Carets($"echo $prices->cells(as{colon}|Pri|cey|[]|)"))
                    yield return Typed($"{id}-unknown-{at}", Price + text,
                        Expect.All(Expect.Reports("KS3006", DiagnosticSeverity.Error, "Unknown type 'Pricey[]'."), Expect.ReportsCount(1)));
                yield return Typed($"{id}-completes", Price + $"echo $prices->cells(as{colon}Pr‸)", Expect.ShowsAfterTyping("r", "Price"));
            }
            yield return Typed("type-argument-hover", Price + "$x = $prices->cells(as: Price[])\necho $x->first().fr‸uit", Expect.ReportsNoErrors());
            foreach ((string spacing, string open, string close) in Spacings)
                yield return Script($"csv-quoted-not-csv-{spacing}", $"$broken: csv = 'a,\"b'‸\necho $broken->cells{open}{close}",
                    Expect.Reports("KS5012", DiagnosticSeverity.Error, "isn't valid csv: it is malformed CSV near line 1."));
        }
    }
}

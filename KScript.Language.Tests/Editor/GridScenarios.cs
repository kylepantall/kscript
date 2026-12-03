using KScript.Language.Features;
using KScript.Syntax;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// A <c>-&gt;grid()</c>'s rows and columns as VS Code shows them: <c>-&gt;cells()</c> after <c>-&gt;</c>, the type
    /// each form gives, the yes/no flags and the one-of pairs, and the retired <c>-&gt;transpose()</c> with its fix, at
    /// every caret position and in every spacing.
    /// </summary>
    public static class GridScenarios
    {
        private const string File = "lib/scratch.kscript";
        private const string Garden = "$garden = ```text\n  #.#\n  ..#\n  ```\n$plot = $garden->grid()\n";

        /// <summary>The ways the space inside a call's brackets is written.</summary>
        private static readonly (string Name, string Open, string Close)[] Spacings =
        {
            ("tight", "(", ")"),
            ("spaced", "( ", " )"),
            ("wide", "(   ", "   )"),
            ("tab", "(\t", "\t)"),
        };

        /// <summary>The ways a named argument's colon is written.</summary>
        private static readonly (string Name, string Colon)[] Colons =
        {
            ("tight", ":"), ("spaced", ": "), ("wide", ":   "), ("space-before", " : "), ("tab", ":\t"),
        };

        private static EditorScenario Script(string id, string body, EditorCheck check) => new EditorScenario(id, File, null, Garden + body + "\n", check);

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
            // ->cells is offered on a grid, and filtered as it is typed.
            yield return Script("grid-cells-offered", "echo $plot->‸", Expect.ShowsAfterTyping(">", "cells"));
            yield return Script("grid-cells-filtered", "echo $plot->ce‸", Expect.ShowsFirst("e", "cells"));
            yield return Script("grid-cells-hover", "echo $plot->ce‸lls(columns)", Expect.All(
                Expect.Hovers("The cells of a list of lists, such as a ->grid()."), Expect.HoverLinksDocs("cells", "cells")));

            foreach ((string spacing, string open, string close) in Spacings)
            {
                // Every row and every column are lists of rows: a string[][], so each one in a loop is a string[].
                yield return Script($"grid-rows-type-{spacing}", $"$ro‸ws = $plot->cells{open}rows{close}\necho $rows", Expect.All(Expect.Hints(": string[][]"), Expect.ReportsNothing()));
                yield return Script($"grid-columns-type-{spacing}", $"$col‸umns = $plot->cells{open}columns{close}\necho $columns", Expect.All(Expect.Hints(": string[][]"), Expect.ReportsNothing()));
                yield return Script($"grid-cells-type-{spacing}", $"$al‸l = $plot->cells{open}{close}\necho $all", Expect.All(Expect.Hints(": string[][]"), Expect.ReportsNothing()));
                yield return Script($"grid-columns-loop-{spacing}", $"for column in $plot->cells{open}columns{close} {{\n  echo $column->jo‸in('')\n}}", Expect.ReportsNothing());
                // The two of a pair can't go together, and a bare row or column needs its value.
                yield return Script($"grid-rows-and-row-{spacing}", $"echo $plot->cells{open}rows, row: 0‸{close}", Expect.All(
                    Expect.Reports("KS5008", DiagnosticSeverity.Error, "->cells() takes row: or rows:, not both."), Expect.ReportsCount(1)));
                yield return Script($"grid-columns-and-column-{spacing}", $"echo $plot->cells{open}column: 1, columns‸{close}", Expect.All(
                    Expect.Reports("KS5008", DiagnosticSeverity.Error, "->cells() takes column: or columns:, not both."), Expect.ReportsCount(1)));
                foreach ((int at, string text) in Carets($"echo $plot->cells{open}|r|ow|{close}"))
                    yield return Script($"grid-bare-row-{spacing}-{at}", text, Expect.All(
                        Expect.Reports("KS5008", DiagnosticSeverity.Error, "'row' picks one row, so it needs a value: row: 0. For every row, write rows."),
                        Expect.ReportsCount(1), FixWrites("Change to rows", $"echo $plot->cells{open}rows{close}\n")));
                foreach ((int at, string text) in Carets($"echo $plot->cells{open}|colu|mn|{close}"))
                    yield return Script($"grid-bare-column-{spacing}-{at}", text, Expect.All(
                        Expect.Reports("KS5008", DiagnosticSeverity.Error, "For every column, write columns."),
                        FixWrites("Change to columns", $"echo $plot->cells{open}columns{close}\n")));
                // ->transpose() is retired into ->cells(columns), and its fix writes the new call.
                foreach ((int at, string text) in Carets($"echo $plot->|tran|spose|{open}{close}"))
                    yield return Script($"grid-transpose-retired-{spacing}-{at}", text, Expect.All(
                        Expect.Reports("KS5003", DiagnosticSeverity.Error, "->transpose() is no longer part of KScript. Use ->cells(columns)"),
                        FixWrites("Change to ->cells(columns)", "echo $plot->cells(columns)\n")));
            }

            foreach ((string spacing, string colon) in Colons)
            {
                // One row or one column is a row's shape; a row and a column together are one cell.
                yield return Script($"grid-row-type-{spacing}", $"$fir‸st = $plot->cells(row{colon}0)\necho $first", Expect.All(Expect.Hints(": string[]"), Expect.ReportsNothing()));
                yield return Script($"grid-column-type-{spacing}", $"$la‸st = $plot->cells(column{colon}-1)\necho $last", Expect.All(Expect.Hints(": string[]"), Expect.ReportsNothing()));
                foreach ((int at, string text) in Carets($"|$sp|ot| = $plot->cells(row{colon}1, column{colon}2)\necho $spot"))
                    yield return Script($"grid-cell-type-{spacing}-{at}", text, Expect.ReportsNothing());
                yield return Script($"grid-cell-hint-{spacing}", $"$sp‸ot = $plot->cells(row{colon}1, column{colon}2)\necho $spot", Expect.Hints(": string"));
                yield return Script($"grid-cell-text-methods-{spacing}", $"echo $plot->cells(row{colon}1, column{colon}2)->‸", Expect.ShowsAfterTyping(">", "upper", "is_blank"));
            }
            // ->positions_of() gives points, and a pair of them fills fn(left, right), so each side completes .row and .column.
            yield return Script("grid-positions-offered", "echo $plot->posi‸", Expect.ShowsFirst("i", "positions_of"));
            const string Trees = "$trees = $plot->positions_of('#')\n";
            yield return Script("grid-points-fields", Trees + "echo $trees->first().‸", Expect.ShowsAfterTyping(".", "row", "column"));
            foreach ((string spacing, string open, string close) in Spacings)
            {
                string call = $"echo $trees->combinations{open}2{close}->count_of{open}fn{open}left, right{close} => $left.row == $right.‸";
                yield return Script($"grid-pair-right-fields-{spacing}", Trees + call + $"row{close}", Expect.ShowsAfterTyping(".", "row", "column"));
                foreach ((int at, string text) in Carets($"echo $trees->combinations{open}2{close}->count_of{open}fn{open}left, right{close} => $le|ft.r|ow| == $right.column{close}"))
                    yield return Script($"grid-pair-checks-{spacing}-{at}", Trees + text, Expect.ReportsNothing());
                yield return Script($"grid-pair-left-hover-{spacing}", Trees + $"echo $trees->combinations{open}2{close}->count_of{open}fn{open}left, right{close} => $le‸ft.row == $right.row{close}",
                    Expect.Hovers("row: number"));
                yield return Script($"grid-pair-one-param-{spacing}", Trees + $"echo $trees->combinations{open}2{close}->map{open}fn{open}pair{close} => $pair->cou‸nt(){close}", Expect.ReportsNothing());
            }
            // Picks of three fill three parameters, each one of the list's items.
            foreach ((string spacing, string open, string close) in Spacings)
            {
                const string Sides = "$sides = [3, 4, 5]\n";
                foreach ((int at, string text) in Carets($"echo $sides->combinations{open}3{close}->filter{open}fn{open}a, b, c{close} => $a + $b > $|c|{close}"))
                    yield return Script($"grid-three-picks-{spacing}-{at}", Sides + text + "\necho $plot", Expect.ReportsNothing());
                yield return Script($"grid-three-picks-hover-{spacing}", Sides + $"echo $sides->combinations{open}3{close}->filter{open}fn{open}a, b, c{close} => $a + $b > $‸c{close}", Expect.Hovers("number"));
                yield return Script($"grid-four-params-on-three-{spacing}", Sides + $"echo $sides->combinations{open}3{close}->filter{open}fn{open}a, b, c, d{close} => $a‸{close}", Expect.Reports("KS5005"));
            }
            // ->shapes(): a grid needs of:, with a fix that adds it; matches complete .kind and .points.
            foreach ((string spacing, string open, string close) in Spacings)
            {
                foreach ((int at, string text) in Carets($"echo $plot->shapes{open}|squ|are|{close}"))
                    yield return Script($"grid-shapes-needs-of-{spacing}-{at}", text, Expect.All(
                        Expect.Reports("KS3005", DiagnosticSeverity.Error, "Say which cells of the grid make the square: ->shapes(square, of: '#')."),
                        Expect.ReportsCount(1), FixWrites("Add of:", $"echo $plot->shapes{open}square, of: '#'{close}\n")));
                yield return Script($"grid-shapes-several-need-of-{spacing}", $"echo $plot->shapes{open}square, circle‸{close}",
                    FixWrites("Add of:", $"echo $plot->shapes{open}square, circle, of: '#'{close}\n"));
                yield return Script($"grid-shapes-with-of-{spacing}", $"echo $plot->shapes{open}square, rectangle, of: '#', rotated‸{close}", Expect.ReportsNothing());
                yield return Script($"grid-shapes-match-fields-{spacing}", $"echo $plot->shapes{open}square, of: '#'{close}->first().‸", Expect.ShowsAfterTyping(".", "kind", "points"));
                yield return Script($"grid-shapes-cell-fields-{spacing}", $"echo $plot->shapes{open}square, of: '#'{close}->first().points->first().‸", Expect.ShowsAfterTyping(".", "row", "column", "value"));
            }
            yield return Script("grid-shapes-flags-offered", "echo $plot->shapes(‸)", Expect.ShowsAfterTyping("(", "square", "rectangle", "line", "circle"));
            yield return Script("grid-shapes-points-need-no-of", "$trees = $plot->positions_of('#')\necho $trees->shapes(square, rota‸ted)", Expect.ReportsNothing());
            // A mask's layout characters must each be in its symbols.
            const string Mask = "type Fork {\n  layout: string = ```text\n    t~t\n    ~t‸z\n    ```\n  symbols: map = { t: '#', '~': null }\n}\n";
            yield return new EditorScenario("grid-mask-unlisted-symbol", File, null, Mask, Expect.All(
                Expect.Reports("KS5005", DiagnosticSeverity.Error, "The mask's layout has 'z', but its symbols don't say what it matches. Add it to symbols, such as 'z': null for anything."),
                Expect.ReportsCount(1)));
            yield return new EditorScenario("grid-mask-all-listed", File, null, Mask.Replace("‸z", "‸~"), Expect.ReportsNothing());
            yield return Script("grid-not-columns", "echo $plot->cells(not columns, row: 0‸)", Expect.ReportsNothing());
        }
    }
}

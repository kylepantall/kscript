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
            const string Mask = "type Fork extends Mask {\n  layout: ```text\n    t~t\n    ~t‸z\n    ```\n  symbols: { t: '#', '~': null }\n}\n";
            yield return new EditorScenario("grid-mask-unlisted-symbol", File, null, Mask, Expect.All(
                Expect.Reports("KS5005", DiagnosticSeverity.Error, "The mask's layout has 'z', but its symbols don't say what it matches. Add it to symbols, such as 'z': null for anything."),
                Expect.ReportsCount(1)));
            yield return new EditorScenario("grid-mask-all-listed", File, null, Mask.Replace("‸z", "‸~"), Expect.ReportsNothing());
            foreach (EditorScenario scenario in KylesTree()) yield return scenario;
            yield return Script("grid-not-columns", "echo $plot->cells(not columns, row: 0‸)", Expect.ReportsNothing());
        }
        /// <summary>
        /// A mask written the short way, as Kyle wrote it in lib/input.kscript: no types, the closing ``` indented less
        /// than the layout, blank lines between the members. It parses in every indentation and spacing, its shared
        /// indentation isn't part of the layout, and an empty symbols map names each character it's missing.
        /// </summary>
        private static IEnumerable<EditorScenario> KylesTree()
        {
            const string Exact = "type Tree extends Mask {\n    layout: ```text\n        #.#\n        ...\n        #.#\n    ```\n\n    symbols: {\n        \n    }\n}\n";
            const string Missing = "The mask's layout has '{0}', but its symbols don't say what it matches. Add it to symbols, such as '{0}': null for anything.";
            EditorCheck BothMissing() => Expect.All(
                Expect.Reports("KS5005", DiagnosticSeverity.Error, string.Format(Missing, "#")),
                Expect.Reports("KS5005", DiagnosticSeverity.Error, string.Format(Missing, ".")),
                Expect.ReportsCount(2));
            yield return new EditorScenario("grid-mask-kyles-tree-exact", "lib/input.kscript", null, Exact, BothMissing());
            yield return new EditorScenario("grid-mask-kyles-tree-exact-caret", "lib/input.kscript", null, Exact.Replace("        #.#\n        ...", "        ‸#.#\n        ..."),
                Expect.Reports("KS5005", DiagnosticSeverity.Error, string.Format(Missing, "#")));
            var indents = new[] { ("two", "  "), ("four", "    "), ("tab", "\t") };
            var gaps = new[] { ("no-gap", ""), ("gap", "\n"), ("two-gaps", "\n\n") };
            var empties = new[] { ("inline", "{}"), ("spaced", "{ }"), ("lines", "{\n\n{i}}") };
            var fences = new[] { ("fence-less", false), ("fence-level", true) };
            foreach ((string indentName, string i) in indents)
            foreach ((string gapName, string gap) in gaps)
            foreach ((string fenceName, bool level) in fences)
            {
                string content = level ? i + i : i + i + i;
                string fence = level ? i + i : i;
                string Tree(string symbols, string colon = ": ") =>
                    $"type Tree extends Mask {{\n{i}layout{colon}```text\n{content}#.#\n{content}...\n{content}#.#\n{fence}```\n{gap}{i}symbols{colon}{symbols.Replace("{i}", i)}\n}}\n";
                string id = $"{indentName}-{gapName}-{fenceName}";
                foreach ((string emptyName, string empty) in empties)
                    yield return new EditorScenario($"grid-mask-short-empty-{emptyName}-{id}", File, null, Tree(empty), BothMissing());
                foreach ((string colonName, string colon) in Colons)
                {
                    string filled = Tree($"{{ '#'{colon}'#', '.'{colon}null }}", colon);
                    yield return new EditorScenario($"grid-mask-short-filled-{colonName}-{id}", File, null, filled, Expect.ReportsNothing());
                }
                yield return new EditorScenario($"grid-mask-short-one-missing-{id}", File, null, Tree("{ '#': '#' }"), Expect.All(
                    Expect.Reports("KS5005", DiagnosticSeverity.Error, string.Format(Missing, ".")), Expect.ReportsCount(1)));
            }
            foreach (EditorScenario scenario in MaskEditing()) yield return scenario;
            yield return new EditorScenario("grid-mask-short-layout-hover", File, null,
                "type Tree extends Mask {\n    lay‸out: ```text\n        #\n    ```\n    symbols: { '#': '#' }\n}\n", Expect.Hovers("string"));
            yield return new EditorScenario("grid-mask-short-symbols-hover", File, null,
                "type Tree extends Mask {\n    layout: ```text\n        #\n    ```\n    sym‸bols: { '#': '#' }\n}\n", Expect.Hovers("map"));
        }
        /// <summary>
        /// A mask feels like part of the language: hovers say what each layout character and symbol matches, completion
        /// writes layout and symbols and the keys the layout still needs, and the layout is coloured by its symbols.
        /// </summary>
        private static IEnumerable<EditorScenario> MaskEditing()
        {
            const string Layout = "type Tree extends Mask {\n    layout: ```text\n        #.#\n        ...\n        #.#\n    ```\n\n";
            string Tree(string symbols) => Layout + "    symbols: " + symbols + "\n}\n";
            string filled = Tree("{\n        '#': '#',\n        '.': null\n    }");
            EditorScenario At(string id, string text, EditorCheck check) => new EditorScenario(id, File, null, text, check);

            // Hovers, at every caret position of the word or character.
            foreach ((int at, string text) in Carets(filled.Replace("    layout:", "    |l|a|y|o|u|t|:")))
                yield return At($"mask-hover-layout-{at}", text, Expect.All(Expect.Hovers("Tree.layout: string"), Expect.Hovers("The mask's picture")));
            foreach ((int at, string text) in Carets(filled.Replace("    symbols:", "    |s|y|m|b|o|l|s|:")))
                yield return At($"mask-hover-symbols-{at}", text, Expect.All(Expect.Hovers("Tree.symbols: map"), Expect.Hovers("What each character of the layout matches")));
            yield return At("mask-hover-symbols-still-to-add", Tree("{}").Replace("    symbols:", "    sym‸bols:"), Expect.Hovers("Still to add: '#', '.'."));
            yield return At("mask-hover-layout-hash", filled.Replace("        #.#\n        ...", "        ‸#.#\n        ..."),
                Expect.All(Expect.Hovers("line 1, column 1"), Expect.Hovers("'#' matches a cell holding `'#'`."), Expect.Hovers("uses '#' 4 times")));
            yield return At("mask-hover-layout-dot", filled.Replace("        ...", "        .‸.."),
                Expect.All(Expect.Hovers("line 2, column 2"), Expect.Hovers("'.' matches anything"), Expect.Hovers("uses '.' 5 times")));
            yield return At("mask-hover-layout-unmapped", Tree("{ '#': '#' }").Replace("        ...", "        ‸..."), Expect.Hovers("'.' isn't in symbols yet"));
            foreach ((int at, string text) in Carets(filled.Replace("'#': '#'", "|'|#|'|: '#'")))
                yield return At($"mask-hover-symbol-key-{at}", text, Expect.All(Expect.Hovers("symbol '#'"), Expect.Hovers("The layout uses it 4 times.")));
            yield return At("mask-hover-symbol-regex", Tree("{ '‸#': /[#@]/, '.': null }"), Expect.Hovers("whose text fits `/[#@]/`"));
            yield return At("mask-hover-symbol-fn", Tree("{ '‸#': fn(cell) => cell == '#', '.': null }"), Expect.Hovers("when `fn(cell) => cell == '#'` gives true"));
            yield return At("mask-hover-symbol-unused", Tree("{ '#': '#', '.': null, 'x': null }").Replace("'x'", "'‸x'"), Expect.Hovers("The layout doesn't use it, so it can go."));

            // The keys the layout still needs, wherever a key starts, in every spacing.
            foreach ((string spacing, string open, string close) in new[] { ("tight", "{", "}"), ("spaced", "{ ", " }"), ("wide", "{   ", "   }"), ("lines", "{\n        ", "\n    }"), ("tab", "{\t", "\t}") })
            {
                yield return At($"mask-keys-empty-{spacing}", Tree(open + "‸" + close), Expect.All(
                    Expect.ShowsFirst(null, "'#'", "'.'"), Expect.EnterWrites(null, "'#'", "'#': ${1:null}")));
                yield return At($"mask-keys-after-one-{spacing}", Tree(open + "'#': '#', ‸" + close), Expect.All(Expect.ShowsOnly(" ", "'.'")));
                yield return At($"mask-keys-before-one-{spacing}", Tree(open + "‸, '.': null" + close), Expect.All(Expect.ShowsOnly(null, "'#'")));
                yield return At($"mask-keys-quote-typed-{spacing}", Tree(open + "'‸'" + close), Expect.All(Expect.ShowsFirst("'", "'#'", "'.'")));
                yield return At($"mask-keys-quote-typed-after-one-{spacing}", Tree(open + "'#': '#', '‸'" + close), Expect.ShowsOnly("'", "'.'"));
                yield return At($"mask-keys-all-written-{spacing}", Tree(open + "'#': '#', '.': null, ‸" + close), Expect.ShowsNothingAfterTyping(" "));
                yield return At($"mask-keys-not-in-value-{spacing}", Tree(open + "'#': ‸" + close), Expect.CompletesNone("'#'", "'.'"));
            }
            yield return At("mask-keys-after-brace", Tree("{‸}"), Expect.ShowsFirst("{", "'#'", "'.'"));
            yield return At("mask-keys-new-line", Tree("{\n        '#': '#',\n        ‸\n    }"), Expect.ShowsOnly(null, "'.'"));
            yield return At("mask-keys-quote-closed-by-editor", Tree("{ '‸' }"), Expect.All(Expect.ShowsFirst("'", "'#'", "'.'"), Expect.EnterWrites("'", "'#'", "'#': ${1:null}")));

            // New lines in a type: layout makes it a mask, then symbols comes written out with the layout's keys.
            foreach ((int at, string text) in Carets("type Tree extends Mask {\n    |l|a|y|\n}\n"))
                yield return At($"mask-line-layout-{at}", text, Expect.All(Expect.ShowsAfterTyping(null, "layout"),
                    Expect.EnterWrites(null, "layout", "layout: ```text\n\t${1:#.#}\n```")));
            foreach ((int at, string text) in Carets(Layout + "    |s|y|m|\n}\n"))
                yield return At($"mask-line-symbols-{at}", text, Expect.All(Expect.ShowsAfterTyping(null, "symbols"), Expect.CompletesNone("layout"),
                    Expect.EnterWrites(null, "symbols", "symbols: {\n\t'#': ${1:null},\n\t'.': ${2:null},\n}")));
            yield return At("mask-line-no-symbols-without-layout", "type Tree extends Mask {\n    ‸\n}\n", Expect.CompletesNone("symbols"));
            yield return At("mask-line-no-symbols-twice", filled.Replace("\n}\n", "\n    ‸\n}\n"), Expect.CompletesNone("symbols", "layout"));

            // The layout is coloured by what symbols says each character matches.
            yield return At("mask-colours-value", filled.Replace("        #.#\n        ...", "        ‸#.#\n        ..."), Expect.Colours("#", SemanticTokenType.String));
            yield return At("mask-colours-anything", filled.Replace("        ...", "        ‸..."), Expect.Colours(".", SemanticTokenType.Keyword));
            yield return At("mask-colours-regex", Tree("{ '#': /[#@]/, '.': null }").Replace("        #.#\n        ...", "        ‸#.#\n        ..."), Expect.Colours("#", SemanticTokenType.Regexp));
            yield return At("mask-colours-no-overlap", filled, Expect.TokensDoNotOverlap());

            // Only a type that extends Mask is a mask: it needs layout and symbols, and like: takes nothing else.
            yield return At("mask-needs-both", "type Tree extends M‸ask {\n    size: int\n}\n",
                Expect.Reports("KS3005", DiagnosticSeverity.Error, "Tree extends Mask, so it needs layout and symbols"));
            yield return At("mask-needs-symbols", "type Tree extends M‸ask {\n    layout: ```text\n        #\n    ```\n}\n",
                Expect.Reports("KS3005", DiagnosticSeverity.Error, "Tree extends Mask, so it needs symbols:"));
            yield return At("mask-hover-contract", filled.Replace("extends Mask", "extends Ma‸sk"), Expect.Hovers("A shape you draw, for ->shapes(like:)"));
            yield return At("mask-colours-contract", filled.Replace("extends Mask", "extends ‸Mask"), Expect.Colours("Mask", SemanticTokenType.Type));
            const string Plain = "type Tree {\n    layout: ```text\n        #.#\n    ```\n    symbols: { '#': '#', '.': null }\n}\n";
            foreach ((string spacing, string open, string close) in Spacings)
            {
                yield return At($"mask-like-plain-type-{spacing}", Plain + $"$grid = [['#']]\necho $grid->shapes{open}like: Tr‸ee{close}\n", Expect.All(
                    Expect.Reports("KS5005", DiagnosticSeverity.Error, "like: takes a mask, a type that extends Mask"),
                    FixWrites("Make Tree extend Mask", "type Tree extends Mask {\n")));
                yield return At($"mask-like-plain-in-list-{spacing}", Plain + $"$grid = [['#']]\necho $grid->shapes{open}like: [Tr‸ee]{close}\n",
                    Expect.Reports("KS5005", DiagnosticSeverity.Error, "like: takes a mask"));
                yield return At($"mask-like-mask-{spacing}", filled + $"$grid = [['#']]\necho $grid->shapes{open}like: Tr‸ee{close}\n", Expect.ReportsNothing());
            }
            yield return At("mask-plain-type-no-layout-line", "type Tree {\n    ‸\n}\n", Expect.CompletesNone("layout", "symbols"));
            foreach ((int at, string text) in Carets("type Tree extends |M|a|s|\n"))
                yield return At($"mask-extends-offers-mask-{at}", text, Expect.ShowsAfterTyping(null, "Mask"));
            yield return At("mask-extends-after-space", "type Tree extends ‸", Expect.ShowsAfterTyping(" ", "Mask", "Component"));

            // Mask as a type: a parameter takes any type that extends Mask, Mask[] a list of them.
            string Counting(string colon, string type, string call) => filled + Plain.Replace("type Tree {", "type Plain {")
                + $"fn count_in(grid: string[][], shape{colon}{type}): int => $grid->shapes(like: $shape)->count()\n$grid = [['#']]\necho {call}\n";
            foreach ((string colonName, string colon) in Colons)
            {
                yield return At($"mask-param-type-{colonName}", Counting(colon, "Mask", "@count_in($grid, Tree)"), Expect.ReportsNoErrors());
                yield return At($"mask-param-made-{colonName}", Counting(colon, "Mask", "@count_in($grid, Tree(symbols: { '#': '#', '.': null }))"), Expect.ReportsNoErrors());
                yield return At($"mask-param-list-{colonName}", Counting(colon, "Mask[]", "@count_in($grid, [Tree])"), Expect.ReportsNoErrors());
                yield return At($"mask-param-plain-{colonName}", Counting(colon, "Mask", "@count_in($grid, Pla‸in)"),
                    Expect.All(Expect.Reports("KS5005", DiagnosticSeverity.Error, "The 'shape' argument takes a mask, a type that extends Mask"),
                        FixWrites("Make Plain extend Mask", "type Plain extends Mask {\n")));
                yield return At($"mask-param-plain-in-list-{colonName}", Counting(colon, "Mask[]", "@count_in($grid, [Pla‸in])"),
                    Expect.Reports("KS5005", DiagnosticSeverity.Error, "The 'shape' argument takes a mask"));
                foreach ((int at, string text) in Carets($"fn count_in(shape{colon}|M|a|s|): int => 1\n"))
                    yield return At($"mask-param-completes-{colonName}-{at}", text, Expect.ShowsAfterTyping(null, "Mask"));
                foreach ((int at, string text) in Carets($"fn count_in(shape{colon}|M|a|s|k|): int => 1\n"))
                    yield return At($"mask-param-hover-{colonName}-{at}", text, Expect.Hovers("takes any type that extends Mask"));
            }

            // The type hint of a map with keys that aren't names shows them quoted.
            yield return new EditorScenario("mask-hint-quoted-keys", File, null, "$symbols = { '#': '#', '.': null }\necho $sym‸bols\n", Expect.Hovers("{ '#': string, '.': null }"));
        }
    }
}

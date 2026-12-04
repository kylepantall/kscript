using KScript.Language.Features;
using KScript.Syntax;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// Masks as VS Code shows them, from the masks plan (docs/language.md, "Masks"): declaring one (a layout, symbols only
    /// for the characters that aren't themselves, any for cells that aren't part of the shape, layers split by a blank
    /// line) and using one (<c>$input-&gt;shapes(Tree, rotated)</c> on text, a list, a grid or a 3D list). Each case runs
    /// at the caret it marks, in every spacing and indentation it lists.
    /// </summary>
    public static class MaskScenarios
    {
        private const string File = "lib/scratch.kscript";

        /// <summary>The ways the space inside a call's brackets is written.</summary>
        private static readonly (string Name, string Open, string Close)[] Spacings =
        {
            ("tight", "(", ")"), ("spaced", "( ", " )"), ("wide", "(   ", "   )"), ("tab", "(\t", "\t)"),
        };

        /// <summary>The ways a member's or a key's colon is written.</summary>
        private static readonly (string Name, string Colon)[] Colons =
        {
            ("tight", ":"), ("spaced", ": "), ("wide", ":   "), ("space-before", " : "), ("tab", ":\t"),
        };

        /// <summary>The ways the inside of a map's braces is written.</summary>
        private static readonly (string Name, string Open, string Close)[] Braces =
        {
            ("tight", "{", "}"), ("spaced", "{ ", " }"), ("wide", "{   ", "   }"), ("lines", "{\n        ", "\n    }"), ("tab", "{\t", "\t}"),
        };

        private const string Layout = "type Tree extends Mask {\n    layout: ```text\n        #.#\n        ...\n        #.#\n    ```\n";

        /// <summary>Kyle's Tree with <paramref name="symbols"/> written after its layout.</summary>
        private static string Tree(string symbols) => Layout + "    symbols: " + symbols + "\n}\n";

        private static readonly string Filled = Tree("{ '.': any }");

        private const string Text = "$orchard = ```text\n  #.#.#\n  .#...\n  #.#.#\n  ```\n";

        private const string Step = "type Step extends Mask {\n    layout: ```text\n        #.\n\n        ##\n    ```\n    symbols: { '.': any }\n}\n";

        private const string Plain = "type Plain {\n    layout: string = '#'\n}\n";

        private static EditorScenario At(string id, string text, EditorCheck check) => new EditorScenario(id, File, null, text, check);

        /// <summary>Each caret position in <paramref name="text"/> marked with |, as a separate case.</summary>
        private static IEnumerable<(int Index, string Text)> Carets(string text)
        {
            string[] parts = text.Split('|');
            for (int i = 1; i < parts.Length; i++)
                yield return (i, string.Concat(parts.Take(i)) + "‸" + string.Concat(parts.Skip(i)));
        }

        /// <summary>The fix, applied: the document's text after its changes.</summary>
        private static EditorCheck FixWrites(string title, string expected) => c =>
        {
            QuickFix fix = c.Analysis.Diagnostics.SelectMany(d => d.Fixes ?? Array.Empty<QuickFix>()).FirstOrDefault(f => f.Title == title);
            if (fix == null) return $"no '{title}' fix, got {c.DescribeDiagnostics()}";
            string text = c.Text;
            foreach (TextChange change in fix.Changes.OrderByDescending(ch => ch.Span.Start))
                text = text.Substring(0, change.Span.Start) + change.NewText + text.Substring(change.Span.End);
            return text.Contains(expected, StringComparison.Ordinal) ? null : $"the fix wrote: {text}";
        };

        public static IEnumerable<EditorScenario> All() =>
            Declaring().Concat(Checks()).Concat(Hovers()).Concat(Completion()).Concat(Colours()).Concat(Using()).Concat(Parameters()).Concat(Forms()).Concat(Rows()).Concat(CookieCutters());

        /// <summary>
        /// Kyle's Tree in every indentation, gap and fence placement, with symbols left out, empty or saying any: none of
        /// it is a problem, as every character matches itself unless symbols says otherwise.
        /// </summary>
        private static IEnumerable<EditorScenario> Declaring()
        {
            var indents = new[] { ("two", "  "), ("four", "    "), ("tab", "\t") };
            var gaps = new[] { ("no-gap", ""), ("gap", "\n"), ("two-gaps", "\n\n") };
            var fences = new[] { ("fence-less", false), ("fence-level", true) };
            foreach ((string indentName, string i) in indents)
            foreach ((string gapName, string gap) in gaps)
            foreach ((string fenceName, bool level) in fences)
            {
                string content = level ? i + i : i + i + i;
                string fence = level ? i + i : i;
                string Written(string symbols, string colon = ": ") =>
                    $"type Tree extends Mask {{\n{i}layout{colon}```text\n{content}#.#\n{content}...\n{content}#.#\n{fence}```\n"
                    + (symbols == null ? string.Empty : $"{gap}{i}symbols{colon}{symbols.Replace("{i}", i)}\n") + "}\n";
                string id = $"{indentName}-{gapName}-{fenceName}";
                yield return At($"mask-declare-layout-only-{id}", Written(null), Expect.ReportsNothing());
                foreach ((string emptyName, string empty) in new[] { ("inline", "{}"), ("spaced", "{ }"), ("lines", "{\n\n{i}}") })
                    yield return At($"mask-declare-empty-symbols-{emptyName}-{id}", Written(empty), Expect.ReportsNothing());
                foreach ((string colonName, string colon) in Colons)
                    yield return At($"mask-declare-any-{colonName}-{id}", Written($"{{ '.'{colon}any }}", colon), Expect.ReportsNothing());
            }
            yield return At("mask-declare-quoted-layout", "type Pair extends Mask {\n    layout: 'tt'\n    symbols: { t: '#' }\n}\n", Expect.ReportsNothing());
            yield return At("mask-declare-layers", Step, Expect.ReportsNothing());
            yield return At("mask-declare-method", Filled.Replace("\n}\n", "\n\n    fn size(): int => 4\n}\n"), Expect.ReportsNoErrors());
            yield return At("mask-declare-needs-layout", "type Tree extends M‸ask {\n}\n",
                Expect.All(Expect.Reports("KS3005", DiagnosticSeverity.Error, "Tree extends Mask, so it needs a layout"), Expect.ReportsCount(1)));
        }

        /// <summary>What the editor says about a mask written wrong, with the fix that puts it right.</summary>
        private static IEnumerable<EditorScenario> Checks()
        {
            // = is the old way to write a member.
            foreach ((string name, string spacing) in new[] { ("tight", "="), ("spaced", " = "), ("wide", "   =   ") })
            {
                yield return At($"mask-check-layout-equals-{name}", Filled.Replace("layout: ", "layout" + spacing), Expect.All(
                    Expect.Reports("KS3004", DiagnosticSeverity.Error, "Write layout: with a colon."), Expect.ReportsCount(1),
                    FixWrites("Write layout:", "    layout: ```text\n")));
                yield return At($"mask-check-symbols-equals-{name}", Filled.Replace("symbols: ", "symbols" + spacing), Expect.All(
                    Expect.Reports("KS3004", DiagnosticSeverity.Error, "Write symbols: with a colon."), Expect.ReportsCount(1),
                    FixWrites("Write symbols:", "    symbols: { '.': any }")));
            }
            foreach ((string name, string open, string close) in Braces)
            {
                yield return At($"mask-check-null-{name}", Tree(open + "'.': null" + close), Expect.All(
                    Expect.Reports("KS3004", DiagnosticSeverity.Error, "null was renamed to any"), Expect.ReportsCount(1),
                    FixWrites("Write any", "'.': any")));
                yield return At($"mask-check-itself-last-{name}", Tree(open + "'#': '#'" + close), Expect.All(
                    Expect.Reports("KS6025", DiagnosticSeverity.Warning, "'#' already matches '#'."), Expect.ReportsCount(1),
                    FixWrites("Remove symbols", "    ```\n}\n")));
                yield return At($"mask-check-itself-{name}", Tree(open + "'#': '#', '.': any" + close), Expect.All(
                    Expect.Reports("KS6025", DiagnosticSeverity.Warning, "'#' already matches '#'."), Expect.ReportsCount(1),
                    FixWrites("Remove '#'", "symbols: " + open + "'.': any" + close)));
                yield return At($"mask-check-unused-{name}", Tree(open + "'.': any, 'x': any" + close), Expect.All(
                    Expect.Reports("KS6026", DiagnosticSeverity.Warning, "The layout has no 'x'."), Expect.ReportsCount(1),
                    FixWrites("Remove 'x'", "symbols: " + open + "'.': any" + close)));
                yield return At($"mask-check-twice-{name}", Tree(open + "'.': any, '.': '#'" + close), Expect.All(
                    Expect.Reports("KS4004", DiagnosticSeverity.Error, "'.' is listed twice."), Expect.ReportsCount(1)));
                yield return At($"mask-check-long-key-{name}", Tree(open + "'.': any, 'ab': any" + close), Expect.All(
                    Expect.Reports("KS3006", DiagnosticSeverity.Error, "A symbol is one character"), Expect.ReportsCount(1)));
            }
            yield return At("mask-check-other-field", Filled.Replace("\n}\n", "\n    size: int\n}\n"), Expect.All(
                Expect.Reports("KS3007", DiagnosticSeverity.Error, "A mask holds only layout, symbols and methods."), Expect.ReportsCount(1)));
            yield return At("mask-check-empty-layout", "type Tree extends Mask {\n    layout: ```text\n    ```\n}\n", Expect.All(
                Expect.Reports("KS3006", DiagnosticSeverity.Error, "The layout is empty."), Expect.ReportsCount(1)));
            yield return At("mask-check-layout-not-text", "type Tree extends Mask {\n    layout: 4\n}\n", Expect.All(
                Expect.Reports("KS5005", DiagnosticSeverity.Error, "layout is a text block"), Expect.ReportsCount(1)));
            yield return At("mask-check-all-any", Tree("{ '#': any, '.': any }"), Expect.All(
                Expect.Reports("KS3006", DiagnosticSeverity.Error, "Every character of Tree's layout is any"), Expect.ReportsCount(1)));
            yield return At("mask-check-tab", Filled.Replace("        ...\n", "        .\t.\n"), Expect.All(
                Expect.Reports("KS3006", DiagnosticSeverity.Error, "A tab is not a cell."), Expect.ReportsCount(1)));
            yield return At("mask-check-short-layer", Step.Replace("        ##\n", "        ##\n        ##\n"), Expect.All(
                Expect.Reports("KS3006", DiagnosticSeverity.Error, "Layer 2 has 2 rows and layer 1 has 1."), Expect.ReportsCount(1)));
            yield return At("mask-check-symbols-not-map", Tree("'#'"), Expect.All(
                Expect.Reports("KS5005", DiagnosticSeverity.Error, "A mask's symbols is a map"), Expect.ReportsCount(1)));
            // any is a word only a mask's symbols know.
            yield return At("mask-check-any-elsewhere", "$value = an‸y\necho $value\n", Expect.Reports("KS2004", DiagnosticSeverity.Error, "'any' isn't a value."));
        }

        /// <summary>Hovers on the parts of a mask, at every caret position of the word or character.</summary>
        private static IEnumerable<EditorScenario> Hovers()
        {
            foreach ((int at, string text) in Carets(Filled.Replace("    layout:", "    |l|a|y|o|u|t|:")))
                yield return At($"mask-hover-layout-{at}", text, Expect.All(Expect.Hovers("Tree.layout: string"), Expect.Hovers("A blank line starts the next layer.")));
            foreach ((int at, string text) in Carets(Filled.Replace("    symbols:", "    |s|y|m|b|o|l|s|:")))
                yield return At($"mask-hover-symbols-{at}", text, Expect.All(Expect.Hovers("Tree.symbols: map"), Expect.Hovers("What a layout character matches, when it is not itself")));
            yield return At("mask-hover-itself", Filled.Replace("        #.#\n        ...", "        ‸#.#\n        ..."),
                Expect.All(Expect.Hovers("row 1, column 1"), Expect.Hovers("'#' matches a cell holding '#'."), Expect.Hovers("Used 4 times.")));
            yield return At("mask-hover-any", Filled.Replace("        ...", "        .‸.."),
                Expect.All(Expect.Hovers("row 2, column 2"), Expect.Hovers("'.' is any: not part of the shape."), Expect.Hovers("Used 5 times.")));
            yield return At("mask-hover-layer", Step.Replace("        ##\n", "        #‸#\n"), Expect.All(Expect.Hovers("layer 2, row 1, column 2")));
            foreach ((int at, string text) in Carets(Filled.Replace("'.': any", "|'|.|'|: any")))
                yield return At($"mask-hover-symbol-key-{at}", text, Expect.All(Expect.Hovers("symbol '.'"), Expect.Hovers("The layout uses it 5 times.")));
            yield return At("mask-hover-symbol-regex", Tree("{ '‸#': /[#@]/, '.': any }"), Expect.Hovers("whose text fits `/[#@]/`"));
            yield return At("mask-hover-symbol-fn", Tree("{ '‸#': fn(cell) => $cell == '#', '.': any }"), Expect.Hovers("when `fn(cell) => $cell == '#'` gives true"));
            yield return At("mask-hover-symbol-unused", Tree("{ '.': any, 'x': any }").Replace("'x'", "'‸x'"), Expect.Hovers("The layout has no 'x'."));
            yield return At("mask-hover-contract", Filled.Replace("extends Mask", "extends Ma‸sk"), Expect.Hovers("A shape you draw, for ->shapes()"));
        }

        /// <summary>Completion inside a mask: the keys of symbols, the layout and symbols lines, and Mask after extends.</summary>
        private static IEnumerable<EditorScenario> Completion()
        {
            foreach ((string spacing, string open, string close) in Braces)
            {
                yield return At($"mask-keys-empty-{spacing}", Tree(open + "‸" + close), Expect.All(
                    Expect.ShowsFirst(null, "'#'", "'.'"), Expect.EnterWrites(null, "'.'", "'.': ${1:any}")));
                yield return At($"mask-keys-after-one-{spacing}", Tree(open + "'.': any, ‸" + close), Expect.ShowsOnly(" ", "'#'"));
                yield return At($"mask-keys-before-one-{spacing}", Tree(open + "‸, '.': any" + close), Expect.ShowsOnly(null, "'#'"));
                yield return At($"mask-keys-quote-typed-{spacing}", Tree(open + "'‸'" + close), Expect.ShowsFirst("'", "'#'", "'.'"));
                yield return At($"mask-keys-all-written-{spacing}", Tree(open + "'#': /#/, '.': any, ‸" + close), Expect.ShowsNothingAfterTyping(" "));
                yield return At($"mask-keys-not-in-value-{spacing}", Tree(open + "'.': ‸" + close), Expect.CompletesNone("'#'", "'.'"));
            }
            yield return At("mask-keys-quote-closed-by-editor", Tree("{ '‸' }"), Expect.EnterWrites("'", "'.'", "'.': ${1:any}"));

            foreach ((int at, string text) in Carets("type Tree extends Mask {\n    |l|a|y|\n}\n"))
                yield return At($"mask-line-layout-{at}", text, Expect.All(Expect.ShowsAfterTyping(null, "layout"),
                    Expect.EnterWrites(null, "layout", "layout: ```text\n\t${1:#.#}\n```")));
            foreach ((int at, string text) in Carets(Layout + "    |s|y|m|\n}\n"))
                yield return At($"mask-line-symbols-{at}", text, Expect.All(Expect.ShowsAfterTyping(null, "symbols"), Expect.CompletesNone("layout"),
                    Expect.EnterWrites(null, "symbols", "symbols: { '${1:.}': ${2:any} }")));
            yield return At("mask-line-no-symbols-without-layout", "type Tree extends Mask {\n    ‸\n}\n", Expect.CompletesNone("symbols"));
            yield return At("mask-line-no-symbols-twice", Filled.Replace("\n}\n", "\n    ‸\n}\n"), Expect.CompletesNone("symbols", "layout"));
            yield return At("mask-line-not-in-plain-type", "type Tree {\n    ‸\n}\n", Expect.CompletesNone("layout", "symbols"));
            foreach ((int at, string text) in Carets("type Tree extends |M|a|s|\n"))
                yield return At($"mask-extends-offers-mask-{at}", text, Expect.ShowsAfterTyping(null, "Mask"));
            yield return At("mask-extends-after-space", "type Tree extends ‸", Expect.ShowsAfterTyping(" ", "Mask", "Component"));
        }

        /// <summary>The layout is coloured by what each character matches; any cells are dimmed.</summary>
        private static IEnumerable<EditorScenario> Colours()
        {
            yield return At("mask-colours-itself", Filled.Replace("        #.#\n        ...", "        ‸#.#\n        ..."), Expect.Colours("#", SemanticTokenType.String));
            yield return At("mask-colours-any", Filled.Replace("        ...", "        ‸..."), Expect.Colours(".", SemanticTokenType.Comment));
            yield return At("mask-colours-regex", Tree("{ '#': /[#@]/, '.': any }").Replace("        #.#\n        ...", "        ‸#.#\n        ..."), Expect.Colours("#", SemanticTokenType.Regexp));
            yield return At("mask-colours-no-overlap", Filled, Expect.TokensDoNotOverlap());
            yield return At("mask-colours-contract", Filled.Replace("extends Mask", "extends ‸Mask"), Expect.Colours("Mask", SemanticTokenType.Type));
        }

        /// <summary>
        /// <c>-&gt;shapes(Tree, rotated)</c> on text, a grid, a list and a 3D list: the mask goes first, like: and the
        /// built-in shapes' arguments are errors with fixes, and the matches' fields follow the input.
        /// </summary>
        private static IEnumerable<EditorScenario> Using()
        {
            foreach ((string spacing, string open, string close) in Spacings)
            {
                yield return At($"mask-use-text-{spacing}", Filled + Text + $"echo $orchard->shapes{open}Tr‸ee, rotated{close}->count()\n", Expect.ReportsNothing());
                yield return At($"mask-use-grid-{spacing}", Filled + Text + $"echo $orchard->grid()->shapes{open}Tr‸ee{close}->count()\n", Expect.ReportsNothing());
                yield return At($"mask-use-list-{spacing}", Filled + Text + $"echo $orchard->shapes{open}[Tr‸ee]{close}->count()\n", Expect.ReportsNothing());
                yield return At($"mask-use-with-shape-{spacing}", Filled + Text + $"echo $orchard->shapes{open}Tree, square, of: '#'‸{close}->count()\n", Expect.ReportsNothing());
                yield return At($"mask-use-like-{spacing}", Filled + Text + $"echo $orchard->shapes{open}li‸ke: Tree, rotated{close}\n", Expect.All(
                    Expect.Reports("KS3004", DiagnosticSeverity.Error, "like: was removed. Write the mask first: ->shapes(Tree)"), Expect.ReportsCount(1),
                    FixWrites("Write ->shapes(Tree)", $"$orchard->shapes{open}Tree, rotated{close}")));
                yield return At($"mask-use-like-after-{spacing}", Filled + Text + $"echo $orchard->shapes{open}rotated, li‸ke: Tree{close}\n",
                    FixWrites("Write ->shapes(Tree)", $"$orchard->shapes{open}Tree, rotated{close}"));
                foreach (string extra in new[] { "of: '#'", "size: 2", "radius: 1", "distance: steps" })
                {
                    string name = extra.Substring(0, extra.IndexOf(':'));
                    yield return At($"mask-use-{name}-{spacing}", Filled + Text + $"echo $orchard->shapes{open}Tree, {extra}‸{close}\n", Expect.All(
                        Expect.Reports("KS5007", DiagnosticSeverity.Error, $"{name}: is for the built-in shapes. Tree's own characters say what it matches."),
                        FixWrites($"Remove {name}:", $"$orchard->shapes{open}Tree{close}")));
                }
                yield return At($"mask-use-plain-{spacing}", Plain + Text + $"echo $orchard->shapes{open}Pla‸in{close}\n", Expect.All(
                    Expect.Reports("KS5005", DiagnosticSeverity.Error, "->shapes() takes a mask, a type that extends Mask"),
                    FixWrites("Make Plain extend Mask", "type Plain extends Mask {\n")));
                yield return At($"mask-use-plain-in-list-{spacing}", Plain + Text + $"echo $orchard->shapes{open}[Pla‸in]{close}\n",
                    Expect.Reports("KS5005", DiagnosticSeverity.Error, "->shapes() takes a mask"));
                yield return At($"mask-use-empty-list-{spacing}", Text + $"echo $orchard->shapes{open}[‸]{close}\n",
                    Expect.Reports("KS5009", DiagnosticSeverity.Error, "Name at least one mask"));
                yield return At($"mask-use-made-{spacing}", Tree("{ '.': any }") + Text + $"echo $orchard->shapes{open}Tree(symbols: {{ '#': /[#@]/, '.': an‸y }}){close}\n", Expect.ReportsNothing());
                yield return At($"mask-use-point-fields-{spacing}", Filled + Text + $"echo $orchard->shapes{open}Tree{close}->first().points->first().‸\n",
                    Expect.ShowsAfterTyping(".", "row", "column", "value", "symbol"));
                yield return At($"mask-use-no-layer-flat-{spacing}", Filled + Text + $"echo $orchard->shapes{open}Tree{close}->first().points->first().‸\n",
                    Expect.CompletesNone("layer"));
                yield return At($"mask-use-layer-from-mask-{spacing}", Step + Text + $"echo $orchard->shapes{open}Step{close}->first().points->first().‸\n",
                    Expect.ShowsAfterTyping(".", "layer", "row", "column", "value", "symbol"));
                yield return At($"mask-use-layer-from-cube-{spacing}", Filled + $"$cube = [[['#']]]\necho $cube->shapes{open}Tree{close}->first().points->first().‸\n",
                    Expect.ShowsAfterTyping(".", "layer", "row", "column"));
                // Where the mask goes, the script's masks come first, then the built-in shapes; not its other values.
                string masks = Filled + Step + Plain + Text;
                yield return At($"mask-use-offers-masks-{spacing}", masks + $"echo $orchard->shapes{open}‸{close}\n", Expect.All(
                    Expect.ShowsFirst(spacing == "tight" ? "(" : null, "Step", "Tree", "square", "rectangle", "line", "circle"), Expect.CompletesNone("Plain", "$orchard", "mask:", "like:")));
                yield return At($"mask-use-offers-typed-{spacing}", masks + $"echo $orchard->shapes{open}Tr‸{close}\n", Expect.ShowsOnly("r", "Tree"));
                yield return At($"mask-use-list-offers-rest-{spacing}", masks + $"echo $orchard->shapes{open}[Tree, ‸]{close}\n",
                    Expect.All(Expect.ShowsOnly(" ", "Step"), Expect.CompletesNone("circle", "$orchard")));
                yield return At($"mask-use-after-mask-{spacing}", masks + $"echo $orchard->shapes{open}Tree, ‸{close}\n",
                    Expect.All(Expect.CompletesNone("Step", "Tree", "$orchard"), Expect.ShowsAfterTyping(" ", "rotated", "repeated", "blank:")));
                yield return At($"mask-use-match-fields-{spacing}", Filled + Text + $"echo $orchard->shapes{open}Tree{close}->first().‸\n", Expect.ShowsAfterTyping(".", "kind", "points"));
            }
        }

        /// <summary>Mask as a type: a parameter takes any type that extends Mask, Mask[] a list of them.</summary>
        private static IEnumerable<EditorScenario> Parameters()
        {
            string Counting(string colon, string type, string call) => Filled + Plain
                + $"fn count_in(input: string, shape{colon}{type}): int => $input->shapes($shape)->count()\necho {call}\n";
            foreach ((string colonName, string colon) in Colons)
            {
                yield return At($"mask-param-type-{colonName}", Counting(colon, "Mask", "@count_in('#', Tree)"), Expect.ReportsNoErrors());
                yield return At($"mask-param-made-{colonName}", Counting(colon, "Mask", "@count_in('#', Tree(symbols: { '.': any }))"), Expect.ReportsNoErrors());
                yield return At($"mask-param-list-{colonName}", Counting(colon, "Mask[]", "@count_in('#', [Tree])"), Expect.ReportsNoErrors());
                yield return At($"mask-param-plain-{colonName}", Counting(colon, "Mask", "@count_in('#', Pla‸in)"), Expect.All(
                    Expect.Reports("KS5005", DiagnosticSeverity.Error, "The 'shape' argument takes a mask, a type that extends Mask"),
                    FixWrites("Make Plain extend Mask", "type Plain extends Mask {\n")));
                yield return At($"mask-param-offers-masks-{colonName}", Counting(colon, "Mask", "@count_in('#', ‸)"), Expect.All(
                    Expect.ShowsOnly(" ", "Tree"), Expect.CompletesNone("Plain")));
                foreach ((int at, string text) in Carets($"fn count_in(shape{colon}|M|a|s|): int => 1\n"))
                    yield return At($"mask-param-completes-{colonName}-{at}", text, Expect.ShowsAfterTyping(null, "Mask"));
                foreach ((int at, string text) in Carets($"fn count_in(shape{colon}|M|a|s|k|): int => 1\n"))
                    yield return At($"mask-param-hover-{colonName}-{at}", text, Expect.Hovers("takes any type that extends Mask"));
            }
            yield return At("mask-hint-quoted-keys", "$symbols = { '#': '#', '.': 1 }\necho $sym‸bols\n", Expect.Hovers("{ '#': string, '.': number }"));
        }

        private const string MaskForm = "->shapes(mask: Mask | Mask[], rotated?: bool, repeated?: bool, blank?: any)";
        private const string SquareForm = "->shapes(square | rectangle, of: any, rotated?: bool, blank?: any)";
        private const string LineForm = "->shapes(line, of: any, size: number, rotated?: bool, blank?: any)";
        private const string CircleForm = "->shapes(circle, of: any, radius: number, distance?: straight|steps|moves, blank?: any)";

        /// <summary>The helper shows the four forms, with <paramref name="label"/> the one in front.</summary>
        private static EditorCheck ShowsForm(string label) => c =>
        {
            SignatureHelpResult help = c.Service.GetSignatureHelp(c.Analysis, c.RequireCaret());
            if (help == null || help.Signatures.Count == 0) return "signature help closed";
            string[] labels = help.Signatures.Select(s => s.Label).ToArray();
            string[] expected = { MaskForm, SquareForm, LineForm, CircleForm };
            if (!expected.All(e => labels.Any(l => l.EndsWith(e, StringComparison.Ordinal)))) return $"expected the four forms, got {string.Join(" || ", labels)}";
            string shown = labels[help.ActiveSignature];
            return shown.EndsWith(label, StringComparison.Ordinal) ? null : $"expected {label} in front, got {shown}";
        };

        /// <summary>
        /// ->shapes() shows one form at a time: the mask's while the brackets are empty or a mask is written, else the
        /// form of the shape word written, at every caret and in every spacing.
        /// </summary>
        private static IEnumerable<EditorScenario> Forms()
        {
            string Script(string call) => Filled + Text + "echo $orchard->shapes" + call + "->count()\n";
            foreach ((string name, string open, string close) in Spacings)
            {
                yield return At($"form-empty-{name}", Script(open + "‸" + close), Expect.All(ShowsForm(MaskForm), Expect.SignatureHighlights("mask")));
                yield return At($"form-mask-{name}", Script(open + "Tree,‸" + close), Expect.All(ShowsForm(MaskForm), Expect.SignatureHighlights("rotated")));
                yield return At($"form-mask-list-{name}", Script(open + "[Tree], ‸" + close), Expect.All(ShowsForm(MaskForm), Expect.SignatureHighlights("rotated")));
                yield return At($"form-mask-named-{name}", Script(open + "mask: Tree, ‸" + close), ShowsForm(MaskForm));
                yield return At($"form-square-{name}", Script(open + "square, ‸" + close), Expect.All(ShowsForm(SquareForm), Expect.SignatureHighlights(null)));
                // rotated and blank: are both left, so neither is the one a value here would fill.
                yield return At($"form-rectangle-{name}", Script(open + "rectangle, of: '#', ‸" + close), Expect.All(ShowsForm(SquareForm), Expect.SignatureHighlights(null)));
                yield return At($"form-rectangle-blank-{name}", Script(open + "rectangle, of: '#', blank: '?', ‸" + close), Expect.All(ShowsForm(SquareForm), Expect.SignatureHighlights("rotated")));
                yield return At($"form-line-{name}", Script(open + "line, of: '#', ‸" + close), ShowsForm(LineForm));
                yield return At($"form-circle-{name}", Script(open + "circle, of: '#', ‸" + close), ShowsForm(CircleForm));
                yield return At($"form-radius-first-{name}", Script(open + "radius: 2, ‸" + close), ShowsForm(CircleForm));
                yield return At($"form-size-first-{name}", Script(open + "size: 2, ‸" + close), ShowsForm(LineForm));
                yield return At($"form-circle-distance-{name}", Script(open + "circle, of: '#', distance: ‸" + close), Expect.All(ShowsForm(CircleForm), Expect.SignatureHighlights("distance")));
                yield return At($"form-rotated-only-{name}", Script(open + "rotated, ‸" + close), ShowsForm(MaskForm));
            }
            // The caret anywhere in the arguments keeps the form the words pick.
            foreach ((int at, string text) in Carets("echo $orchard->shapes(|Tr|ee|,| |rot|ated|)"))
                yield return At($"form-mask-caret-{at}", Filled + Text + text + "\n", ShowsForm(MaskForm));
            foreach ((int at, string text) in Carets("echo $orchard->shapes(|ci|rcle|,| |of|:| |'#'|,| |radius|:| |2|)"))
                yield return At($"form-circle-caret-{at}", Filled + Text + text + "\n", ShowsForm(CircleForm));
            foreach ((int at, string text) in Carets("echo $orchard->shapes(|sq|uare|,| |of|:| |'#'|)"))
                yield return At($"form-square-caret-{at}", Filled + Text + text + "\n", ShowsForm(SquareForm));
            yield return At("form-square-highlight", Script("(squ‸are, of: '#')"), Expect.SignatureHighlights("square"));
            yield return At("form-circle-radius-highlight", Script("(circle, of: '#', radius: 2‸)"), Expect.SignatureHighlights("radius"));
        }

        /// <summary>The rest of the plan's caret rows (6.1 and 6.2), each in every spacing it lists.</summary>
        private static IEnumerable<EditorScenario> Rows()
        {
            string masks = Filled + Step + Text;
            // Declaring.
            yield return At("row-after-name", "type Tree ‸\n", Expect.ShowsOnly(" ", "extends", "with", "{"));
            yield return At("row-extends-writes-block", "type Tree extends ‸\n", Expect.EnterWrites(" ", "Mask", "Mask {\n\tlayout: ```text\n\t\t${1:#.#}\n\t```\n}"));
            yield return At("row-extends-unfinished", "type Tree extends Ma‸s\n", Expect.ReportsError("Did you mean Mask?"));
            yield return At("row-empty-body", "type Tree extends Mask {\n    ‸\n}\n", Expect.CompletesOnly("layout"));
            yield return At("row-empty-body-error", "type Tr‸ee extends Mask {\n}\n", Expect.ReportsError("Tree extends Mask, so it needs a layout"));
            yield return At("row-layout-fn", Filled.Replace("\n}\n", "\n    ‸\n}\n"), Expect.CompletesOnly("fn"));
            foreach ((string colonName, string colon) in Colons)
            {
                yield return At($"row-layout-value-{colonName}", $"type Tree extends Mask {{\n    layout{colon}‸\n}}\n", Expect.All(
                    Expect.CompletesFirst("```text"), Expect.Completes("/…/"), Expect.CompletesNone("$orchard", "Tree", "string")));
                yield return At($"row-symbols-value-{colonName}", Layout + $"    symbols{colon}‸\n}}\n", Expect.CompletesOnly("{ }"));
                yield return At($"row-symbol-value-{colonName}", Tree($"{{ '.'{colon}‸ }}"), Expect.All(
                    Expect.CompletesFirst("any"), Expect.Completes("same", "same(/…/)", "'…'", "/…/", "fn(cell) =>"), Expect.CompletesNone("$orchard", "true")));
            }
            yield return At("row-symbol-value-typed", Tree("{ '.': an‸ }"), Expect.ShowsOnly("n", "any"));
            foreach ((int at, string text) in Carets("{ '.': |a|n|y| }"))
                yield return At($"row-hover-any-{at}", Tree(text), Expect.Hovers("Not part of the shape. Can hold anything, and can hang over the edge."));
            yield return At("row-hover-blank-layer", Step.Replace("        #.\n\n", "        #.\n‸\n"), Expect.Hovers("Layer 2 starts here."));
            foreach ((int at, string text) in Carets("echo $orchard->shapes(|Tr|ee|)\n"))
                yield return At($"row-hover-mask-{at}", masks + text, Expect.All(Expect.Hovers("#.#"), Expect.Hovers("'.' any"), Expect.Defines(File, 1)));

            // Using.
            yield return At("row-empty-call", masks + "echo $orchard->shapes(‸)\n", Expect.ReportsError("->shapes() needs a mask or a shape"));
            yield return At("row-rotated-twice", masks + "echo $orchard->shapes(Tree, rotated, rotated‸)\n", Expect.ReportsError("'rotated' is given twice"));
            yield return At("row-rotated-true", masks + "echo $orchard->shapes(Tree, rotated: true‸)\n", Expect.Offers("Write rotated"));
            foreach ((string spacing, string open, string close) in Spacings)
            {
                yield return At($"row-kind-names-{spacing}", masks + $"echo $orchard->shapes{open}[Tree, Step]{close}->filter(fn(found) => $found.kind == '‸')\n",
                    Expect.ShowsOnly("'", "Tree", "Step"));
                yield return At($"row-made-offers-{spacing}", masks + $"echo $orchard->shapes{open}Tree‸{close}\n$t = Tree{open}‸{close}\n".Replace("Tree‸", "Tree"),
                    Expect.ShowsOnly(spacing == "tight" ? "(" : null, "symbols:", "layout:"));
                yield return At($"row-made-keys-{spacing}", masks + $"$t = Tree{open}symbols: {{ ‸ }}{close}\n", Expect.ShowsFirst(null, "'#'", "'.'"));
                yield return At($"row-made-checks-{spacing}", masks + $"$t = Tree{open}symbols: {{ 'x‸': any }}{close}\n", Expect.Reports("KS6026"));
                yield return At($"row-flat-layered-{spacing}", masks + $"$row = ['#', '#']\necho $row->shapes{open}St‸ep{close}\n",
                    Expect.ReportsError("Step has 2 layers, and this is one row."));
                yield return At($"row-flat-layer-field-{spacing}", masks + $"echo $orchard->shapes{open}Tree{close}->first().points->first().la‸yer\n",
                    Expect.ReportsError("layer"));
            }
        }

        private const string Instructions = "type Instructions extends Mask {\n    layout: /[roygbv]+/\n}\n";

        private const string Mirror = "type Mirror extends Mask {\n    layout: ```text\n        xyyx\n    ```\n    symbols: { x: same(/[a-z]/), y: same }\n}\n";

        private const string Barcode = "$barcode = 'o??v???y'\n";

        /// <summary>
        /// Cookie cutters: a regex layout, same symbols, ->shapes(..., repeated, blank: '?'), and the mistakes around
        /// them, each in every spacing it lists and at every caret of the words.
        /// </summary>
        private static IEnumerable<EditorScenario> CookieCutters()
        {
            foreach ((string colonName, string colon) in Colons)
            {
                yield return At($"cutter-regex-layout-{colonName}", Instructions.Replace("layout: ", "layout" + colon), Expect.ReportsNothing());
                yield return At($"cutter-regex-named-{colonName}", $"type Part extends Mask {{\n    layout{colon}/(?<digit>\\d)+/\n}}\n", Expect.ReportsNothing());
                yield return At($"cutter-regex-symbols-{colonName}", Instructions.Replace("\n}\n", $"\n    symbols{colon}{{ r: 'red' }}\n}}\n"), Expect.All(
                    Expect.Reports("KS3006", DiagnosticSeverity.Error, "A regex layout has no characters to give meanings to. Name a part with (?<name>...) instead."),
                    Expect.ReportsCount(1), FixWrites("Remove symbols", "layout: /[roygbv]+/\n}\n")));
            }
            foreach ((string name, string open, string close) in Braces)
            {
                yield return At($"cutter-same-{name}", Tree(open + "'#': same, '.': any" + close), Expect.ReportsNothing());
                yield return At($"cutter-same-narrowed-{name}", Tree(open + "'#': same(/[#@]/), '.': any" + close), Expect.ReportsNothing());
                yield return At($"cutter-same-quoted-{name}", Tree(open + "'#': 'same', '.': any" + close), Expect.All(
                    Expect.Reports("KS3006", DiagnosticSeverity.Warning, "Write same without quotes"), Expect.ReportsCount(1),
                    FixWrites("Write same", "'#': same,")));
            }
            yield return At("cutter-mirror", Mirror, Expect.ReportsNothing());
            yield return At("cutter-same-elsewhere", "$value = sa‸me\necho $value\n", Expect.Reports("KS2004", DiagnosticSeverity.Error, "'same' isn't a value."));
            yield return At("cutter-same-call-elsewhere", "$value = sa‸me(/a/)\necho $value\n", Expect.ReportsError("Unknown function 'same'"));
            foreach ((int at, string text) in Carets("{ x: |s|a|m|e|(/[a-z]/), y: same }"))
                yield return At($"cutter-hover-same-{at}", Mirror.Replace("{ x: same(/[a-z]/), y: same }", text), Expect.Hovers("Every cell drawn with this character holds one value"));
            yield return At("cutter-hover-same-cell", Mirror.Replace("        xyyx", "        x‸yyx"), Expect.Hovers("'y' is same: every 'y' cell holds one value"));
            yield return At("cutter-hover-narrowed-cell", Mirror.Replace("        xyyx", "        ‸xyyx"), Expect.Hovers("every 'x' cell holds one value that fits it"));
            yield return At("cutter-symbol-value-typed", Tree("{ '.': sa‸ }"), Expect.ShowsFirst("a", "same"));
            foreach ((int at, string text) in Carets("echo $barcode->shapes(|Instr|uctions|)\n"))
                yield return At($"cutter-hover-regex-mask-{at}", Instructions + Barcode + text, Expect.Hovers("A regex: it reads cells along a row, any length."));

            foreach ((string spacing, string open, string close) in Spacings)
            {
                string call(string args) => Instructions + Barcode + $"echo $barcode->shapes{open}{args}{close}->first().points->count()\n";
                yield return At($"cutter-use-repeated-{spacing}", call("Instructions, repeated, blank: '?'‸"), Expect.ReportsNothing());
                yield return At($"cutter-use-blank-regex-{spacing}", call("Instructions, repeated, blank: /[?]/‸"), Expect.ReportsNothing());
                yield return At($"cutter-use-blank-fn-{spacing}", call("Instructions, blank: fn(cell) => $cell == '?'‸"), Expect.ReportsNothing());
                yield return At($"cutter-use-rotated-repeated-{spacing}", call("Instructions, rotated, repeated‸"), Expect.ReportsNothing());
                yield return At($"cutter-use-blank-on-square-{spacing}", Text + $"echo $orchard->shapes{open}square, of: '#', blank: '?'‸{close}\n", Expect.ReportsNothing());
                yield return At($"cutter-use-of-fn-{spacing}", Text + $"echo $orchard->shapes{open}square, of: fn(cell) => $cell == '#'‸{close}\n", Expect.ReportsNothing());
                yield return At($"cutter-use-repeated-square-{spacing}", Text + $"echo $orchard->shapes{open}square, of: '#', rep‸eated{close}\n", Expect.All(
                    Expect.Reports("KS5009", DiagnosticSeverity.Error, "repeated is for a mask: ->shapes(Checker, repeated)."),
                    FixWrites("Remove repeated", $"->shapes{open}square, of: '#'{close}")));
                yield return At($"cutter-use-repeated-alone-{spacing}", Text + $"echo $orchard->shapes{open}rep‸eated{close}\n",
                    Expect.ReportsError("repeated is for a mask"));
                yield return At($"cutter-use-after-repeated-{spacing}", call("Instructions, repeated, ‸"),
                    Expect.All(Expect.ShowsAfterTyping(" ", "blank:", "rotated"), Expect.CompletesNone("Instructions", "$barcode")));
                yield return At($"cutter-form-repeated-{spacing}", call("Instructions, repeated, ‸"), Expect.All(ShowsForm(MaskForm)));
                yield return At($"cutter-form-blank-{spacing}", call("Instructions, blank: ‸"), Expect.All(ShowsForm(MaskForm), Expect.SignatureHighlights("blank")));
                yield return At($"cutter-form-square-blank-{spacing}", Text + $"echo $orchard->shapes{open}square, of: '#', blank: ‸{close}\n",
                    Expect.All(ShowsForm(SquareForm), Expect.SignatureHighlights("blank")));
                foreach (string method in new[] { "find_all", "matches" })
                    yield return At($"cutter-use-{method}-{spacing}", Instructions + Barcode + $"echo $barcode->{method}{open}Instr‸uctions{close}\n", Expect.All(
                        Expect.Reports("KS5005", DiagnosticSeverity.Error, $"->{method}() takes a regex. To look for a mask, write ->shapes(Instructions)."),
                        FixWrites("Write ->shapes(Instructions)", $"$barcode->shapes{open}Instructions{close}")));
                yield return At($"cutter-use-copies-{spacing}", call("Instructions, repeated").Replace("->first().points->count()", "->first().‸"),
                    Expect.ShowsAfterTyping(".", "kind", "points"));
            }
            foreach ((int at, string text) in Carets("echo $barcode->shapes(Instructions, |rep|eated|, |bl|ank|: '?')\n"))
                yield return At($"cutter-form-caret-{at}", Instructions + Barcode + text, ShowsForm(MaskForm));
        }
    }
}
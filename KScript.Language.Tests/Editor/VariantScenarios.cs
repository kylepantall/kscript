using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// A type's ordered variants as VS Code shows them, in the variants fixture project (Fixtures/variants), where
    /// MicrowaveButton and each of its variants has its own native type file: <c>variants: [...]</c> offered as a rule
    /// line of a type made from one other type (and not of a record), the types made from it offered inside the list at
    /// every caret position and in every spacing, the list's mistakes reported where they are, the parent's hover
    /// listing its variants in order, and each name in the list a link to its own file.
    /// </summary>
    public static class VariantScenarios
    {
        private const string Parent = "../variants/natives/microwave-button.kscript";
        private const string Main = "../variants/main.kscript";

        private static string Button(string list) =>
            "/// A button on the microwave's keypad, read from its label.\ntype MicrowaveButton with [string] {\n  variants: " + list +
            "\n\n  /// The total after pressing this button.\n  fn apply(total: int): int => $total\n}\n";

        private static EditorScenario Script(string id, string file, string text, EditorCheck check) => new EditorScenario(id, file, null, text, check);

        /// <summary>The ways the list's commas and brackets are spaced, one name per line included.</summary>
        private static readonly (string Name, string Open, string Comma, string Close)[] Spacings =
        {
            ("tight", "[", ",", "]"),
            ("spaced", "[", ", ", "]"),
            ("wide", "[  ", "  ,  ", "  ]"),
            ("tab", "[\t", ",\t", "\t]"),
            ("lines", "[\n    ", ",\n    ", "\n  ]"),
        };

        /// <summary>Each caret position in <paramref name="text"/> marked with |, as a separate case.</summary>
        private static IEnumerable<(int Index, string Text)> Carets(string text)
        {
            string[] parts = text.Split('|');
            for (int i = 1; i < parts.Length; i++)
                yield return (i, string.Concat(parts.Take(i)) + "‸" + string.Concat(parts.Skip(i)));
        }

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string spacing, string open, string comma, string close) in Spacings)
            {
                // A clean list: each name a type made from MicrowaveButton in another native type file.
                yield return Script($"variants-clean-{spacing}", Parent, Button(open + "NumberEntry" + comma + "MultiplierEntry" + comma + "BackspaceEntry" + close), ReportsNothing());

                // Inside the list: the types made from MicrowaveButton that it doesn't name yet, and nothing else.
                foreach ((int at, string text) in Carets(Button(open + "Number|Entry" + comma + "|" + close)))
                    yield return Script($"variants-offers-children-{spacing}-{at}", Parent, text, at == 1
                        ? Expect.All(ShowsAfterTyping(null, "NumberEntry"), CompletesNone("Unrelated", "string", "MicrowaveButton"))
                        : ShowsOnly(null, "MultiplierEntry", "BackspaceEntry"));
                foreach ((int at, string text) in Carets(Button(open + "|Mul|" + close)))
                    yield return Script($"variants-filters-children-{spacing}-{at}", Parent, text, at == 1
                        ? ShowsOnly(null, "NumberEntry", "MultiplierEntry", "BackspaceEntry")
                        : ShowsOnly(null, "MultiplierEntry"));

                // The list's mistakes, each reported once, on the name that is wrong.
                foreach ((int at, string text) in Carets(Button(open + "NumberEntry" + comma + "Unrel|ated|" + close)))
                    yield return Script($"variants-not-a-child-{spacing}-{at}", Parent, text, Expect.All(
                        Reports("KS3006", DiagnosticSeverity.Error, "Unrelated is made from string, not MicrowaveButton, so it can't be a variant of MicrowaveButton. Declare it as type Unrelated with [MicrowaveButton] { ... }."),
                        ReportsCount(1)));
                foreach ((int at, string text) in Carets(Button(open + "NumberEntry" + comma + "Multiplier|Entri|" + close)))
                    yield return Script($"variants-unknown-{spacing}-{at}", Parent, text, Expect.All(
                        Reports("KS3006", DiagnosticSeverity.Error, "MicrowaveButton lists MultiplierEntri as a variant, but no type MultiplierEntri is declared. Did you mean MultiplierEntry?"),
                        ReportsCount(1)));
                foreach ((int at, string text) in Carets(Button(open + "NumberEntry" + comma + "Number|Entry|" + close)))
                    yield return Script($"variants-twice-{spacing}-{at}", Parent, text, Expect.All(
                        Reports("KS3006", DiagnosticSeverity.Error, "NumberEntry is listed twice in variants. Each variant is tried once, in the order written."),
                        ReportsCount(1)));
            }

            // The rule line is offered in a type made from one other type, and Enter goes straight on to the list.
            const string Bare = "type MicrowaveButton with [string] {\n  var‸\n}\n";
            yield return Script("variants-rule-offered", Parent, Bare, ShowsFirst(null, "variants"));
            yield return Script("variants-rule-writes-list", Parent, Bare, Expect.All(EnterWrites(null, "variants", "variants: [$1]"), EnterSuggestsAgain("variants")));
            yield return Script("variants-rule-not-on-record", "lib/scratch.kscript", "type Order {\n  id: int\n  var‸\n}\necho Order(id: 1)\n", CompletesNone("variants"));
            yield return Script("variants-on-record", "lib/scratch.kscript", "type Order {\n  id: int\n  variants: [Small‸]\n}\necho Order(id: 1)\n",
                Reports("KS3007", DiagnosticSeverity.Error, "variants goes on a type made from one other type, such as type MicrowaveButton with [string] { variants: [NumberEntry, MultiplierEntry] }. Order has fields"));
            yield return Script("variants-empty-slot", Parent, Button("[NumberEntry, ,‸ BackspaceEntry]"),
                Reports("KS3006", DiagnosticSeverity.Error, "variants of MicrowaveButton has a comma with no type before it."));

            // The parent's hover lists its variants in order, where it is declared and where it is called.
            const string Listed = "variants: [NumberEntry, MultiplierEntry, BackspaceEntry]";
            yield return Script("variants-hover-declaration", Parent, Button("[NumberEntry, MultiplierEntry, BackspaceEntry]").Replace("type MicrowaveButton", "type Microwave‸Button"), Hovers(Listed));
            yield return new EditorScenario("variants-hover-use", Main, "MicrowaveButton($label)", "Microwave‸Button($label)", Hovers(Listed));

            // Each name in the list goes to its own file, and renames with its type.
            yield return Script("variants-name-defines", Parent, Button("[NumberEntry, Multiplier‸Entry, BackspaceEntry]"), Defines("../variants/natives/multiplier-entry.kscript", 1));
            yield return Script("variants-name-renames", Parent, Button("[NumberEntry, Multiplier‸Entry, BackspaceEntry]"),
                RenameRewrites("TimesEntry", "  variants: [NumberEntry, TimesEntry, BackspaceEntry]"));

            // A variant's method that replaces its parent's runs when the parent's is called, so neither is unused.
            yield return new EditorScenario("variants-child-method-used", "../variants/natives/number-entry.kscript", null, null, ReportsNothing());
            yield return new EditorScenario("variants-parent-method-used", Parent, null, null, ReportsNothing());
            yield return new EditorScenario("variants-main-clean", Main, null, null, ReportsNothing());

            // Types that share a method without a parent (the shared-methods fixture): a function giving back one of
            // several of them, and an item of an untyped list, both have the method, as they do when the script runs.
            const string Microwave = "../shared-methods/lib/microwave.kscript";
            yield return new EditorScenario("shared-methods-union-clean", Microwave, null, null, ReportsNothing());
            yield return new EditorScenario("shared-methods-parse-clean", "../shared-methods/lib/parse-button.kscript", null, null, ReportsNothing());
            foreach (string entry in new[] { "number-entry", "multiplier-entry", "backspace-entry" })
                yield return new EditorScenario($"shared-methods-{entry}-used", $"../shared-methods/natives/{entry}.kscript", null, null, ReportsNothing());
            yield return new EditorScenario("shared-methods-main-clean", "../shared-methods/main.kscript", null, null, ReportsNothing());
            yield return new EditorScenario("shared-methods-union-typo", Microwave, "@parse_button($button)\n  ->apply_to(", "@parse_button($button)\n  ->apply_t‸oo(",
                Expect.All(Reports("KS5003", DiagnosticSeverity.Error, "Unknown method ->apply_too(). Did you mean ->apply_to()?"), ReportsCount(1)));
            yield return new EditorScenario("shared-methods-list-item-typo", Microwave, "$button->apply_to(", "$button->apply_t‸oo(",
                Expect.All(Reports("KS5003", DiagnosticSeverity.Error, "Unknown method ->apply_too()."), ReportsCount(1)));
        }
    }
}

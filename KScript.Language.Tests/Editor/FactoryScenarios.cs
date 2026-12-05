using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// A type's factory as VS Code shows it, in the factory fixture project (Fixtures/factory), where MicrowaveButton and
    /// each type made from it has its own native type file: <c>factory</c> offered as a rule line of a type made from one
    /// other type (and not of a record), the types made from it offered after the <c>try each</c>'s |&gt; and commas at
    /// every caret position and in every spacing, the factory's mistakes reported where they are, and each type it names
    /// a link to its own file. The variants list it replaced is reported where it is written.
    /// </summary>
    public static class FactoryScenarios
    {
        private const string Parent = "../factory/natives/microwave-button.kscript";
        private const string Main = "../factory/main.kscript";

        private static string Button(string factory) =>
            "/// A button on the microwave's keypad, read from its label.\ntype MicrowaveButton with [string] {\n  " + factory +
            "\n\n  /// The total after pressing this button.\n  fn apply(total: int): int => $total\n}\n";

        private static string Factory(string pipe, string items) => "factory(label) => try each $label" + pipe + items;

        private static EditorScenario Script(string id, string file, string text, EditorCheck check) => new EditorScenario(id, file, null, text, check);

        /// <summary>The ways the |&gt; and the commas between the types are spaced, one type per line included.</summary>
        private static readonly (string Name, string Pipe, string Comma)[] Spacings =
        {
            ("tight", " |>", ","),
            ("spaced", " |> ", ", "),
            ("wide", "  |>   ", "  ,   "),
            ("tab", "\t|>\t", ",\t"),
            ("lines", " |>\n    ", ",\n    "),
        };

        /// <summary>Each caret position in <paramref name="text"/> marked with |, as a separate case.</summary>
        private static IEnumerable<(int Index, string Text)> Carets(string text)
        {
            string[] parts = text.Split('¦');
            for (int i = 1; i < parts.Length; i++)
                yield return (i, string.Concat(parts.Take(i)) + "‸" + string.Concat(parts.Skip(i)));
        }

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string spacing, string pipe, string comma) in Spacings)
            {
                // A clean factory: each type made from MicrowaveButton in another native type file.
                yield return Script($"factory-clean-{spacing}", Parent, Button(Factory(pipe, "NumberEntry" + comma + "MultiplierEntry" + comma + "BackspaceEntry")), ReportsNothing());
                yield return Script($"factory-value-clean-{spacing}", Parent, Button("factory: try each $value" + pipe + "NumberEntry" + comma + "BackspaceEntry"), ReportsNothing());

                // After the |> and each comma: the types made from MicrowaveButton it doesn't try yet, and nothing else.
                foreach ((int at, string text) in Carets(Button(Factory(pipe, "Number¦Entry" + comma + "¦"))))
                    yield return Script($"factory-offers-children-{spacing}-{at}", Parent, text, at == 1
                        ? Expect.All(ShowsAfterTyping(null, "NumberEntry"), CompletesNone("Unrelated", "MicrowaveButton"))
                        : ShowsOnly(null, "MultiplierEntry", "BackspaceEntry"));
                foreach ((int at, string text) in Carets(Button(Factory(pipe, "¦Mul¦"))))
                    yield return Script($"factory-filters-children-{spacing}-{at}", Parent, text, at == 1
                        ? ShowsOnly(null, "NumberEntry", "MultiplierEntry", "BackspaceEntry")
                        : ShowsOnly(null, "MultiplierEntry"));

                // The factory's mistakes, each reported once, on the name that is wrong.
                foreach ((int at, string text) in Carets(Button(Factory(pipe, "NumberEntry" + comma + "Unrel¦ated¦"))))
                    yield return Script($"factory-not-a-child-{spacing}-{at}", Parent, text, Expect.All(
                        Reports("KS3006", DiagnosticSeverity.Error, "Unrelated is made from string, not MicrowaveButton, so MicrowaveButton's factory can't give it back. Declare it as type Unrelated with [MicrowaveButton] { ... }."),
                        ReportsCount(1)));
                foreach ((int at, string text) in Carets(Button(Factory(pipe, "NumberEntry" + comma + "Microwave¦Button¦"))))
                    yield return Script($"factory-calls-itself-{spacing}-{at}", Parent, text, Expect.All(
                        Reports("KS3006", DiagnosticSeverity.Error, "MicrowaveButton's factory calls MicrowaveButton, which runs the factory again, forever. Call the types made from MicrowaveButton instead."),
                        ReportsCount(1)));
                foreach ((int at, string text) in Carets(Button(Factory(pipe, "NumberEntry" + comma + "Multiplier¦Entri¦"))))
                    yield return Script($"factory-unknown-{spacing}-{at}", Parent, text, Expect.All(
                        Reports("KS4001", DiagnosticSeverity.Error, "MultiplierEntri"),
                        ReportsCount(1)));
            }

            // The rule line is offered in a type made from one other type, and Enter goes straight on to the types.
            const string Bare = "type MicrowaveButton with [string] {\n  fac‸\n}\n";
            yield return Script("factory-rule-offered", Parent, Bare, ShowsFirst(null, "factory"));
            yield return Script("factory-rule-writes-function", Parent, Bare, Expect.All(EnterWrites(null, "factory", "factory(${1:value}) => try each \\$$1 |> $2"), EnterSuggestsAgain("factory")));
            yield return Script("factory-rule-not-on-record", "lib/scratch.kscript", "type Order {\n  id: int\n  fac‸\n}\necho Order(id: 1)\n", CompletesNone("factory"));
            yield return Script("factory-on-record", "lib/scratch.kscript", "type Order {\n  id: int\n  factory: $val‸ue\n}\necho Order(id: 1)\n",
                Expect.All(Reports("KS3007", DiagnosticSeverity.Error, "factory goes on a type made from one other type, such as type MicrowaveButton with [string] { factory(label) => try each $label |> NumberEntry, MultiplierEntry }. Order has fields"), ReportsCount(1)));

            // What the factory gives back must be a value of the type, and it takes the one value.
            yield return Script("factory-gives-text", Parent, Button("factory: $value->up‸per()"),
                Reports("KS5005", DiagnosticSeverity.Error, "MicrowaveButton's factory gave back a string, but it must give a value of MicrowaveButton or of a type made from it"));
            yield return Script("factory-two-parameters", Parent, Button("factory(label, ex‸tra) => try each $label |> NumberEntry"),
                Reports("KS5004", DiagnosticSeverity.Error, "A factory takes one parameter, the value being made"));
            yield return Script("factory-dot-value", Parent, Button("factory: try each .val‸ue |> NumberEntry"),
                Reports("KS2001", DiagnosticSeverity.Error, ".value needs a type here"));

            // The list of variants the factory replaced says what to write instead.
            yield return Script("factory-variants-retired", Parent, Button("vari‸ants: [NumberEntry, MultiplierEntry]"), Expect.All(
                Reports("KS3006", DiagnosticSeverity.Error, "variants was replaced by factory: write factory(value) => try each $value |> NumberEntry, MultiplierEntry."),
                ReportsCount(1)));

            // Each type the factory names goes to its own file, and renames with its type.
            yield return Script("factory-name-defines", Parent, Button(Factory(" |> ", "NumberEntry, Multiplier‸Entry, BackspaceEntry")), Defines("../factory/natives/multiplier-entry.kscript", 1));
            yield return Script("factory-name-renames", Parent, Button(Factory(" |> ", "NumberEntry, Multiplier‸Entry, BackspaceEntry")),
                RenameRewrites("TimesEntry", "  factory(label) => try each $label |> NumberEntry, TimesEntry, BackspaceEntry"));

            // A child's method that replaces its parent's runs when the parent's is called, so neither is unused.
            yield return new EditorScenario("factory-child-method-used", "../factory/natives/number-entry.kscript", null, null, ReportsNothing());
            yield return new EditorScenario("factory-parent-method-used", Parent, null, null, ReportsNothing());
            yield return new EditorScenario("factory-main-clean", Main, null, null, ReportsNothing());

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

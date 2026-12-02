using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// A variable of a declared type, <c>x: LineValues = 123</c>, and the type's own rules. After <c>x-&gt;</c> (with or
    /// without its $, in every spacing of the arrow) the editor suggests the methods of x's type and never the list of
    /// everything a new value could start with; a bare <c>x</c> is an error whose fix writes <c>$x</c>. The type's rules are
    /// checked against its base by the same checker the runtime uses: one_of and not values, a pattern, min and max, and
    /// options that only suit records. Every case is checked as VS Code shows it.
    /// </summary>
    public static class TypedVariableScenarios
    {
        private const string File = "lib/scratch.kscript";

        private const string LineValues = "type LineValues with [int] {\n    min: 0\n}\n\n$x: LineValues = 123\n";

        /// <summary>The ways an arrow is written after a name, with the caret where the method name goes.</summary>
        public static readonly (string Name, string Arrow, string Trigger)[] Arrows =
        {
            ("tight", "->‸", ">"),
            ("space-before", " ->‸", ">"),
            ("space-after", "-> ‸", " "),
            ("spaces-both", " -> ‸", " "),
            ("many-spaces", "  ->   ‸", " "),
            ("tab-before", "\t->‸", ">"),
            ("tab-after", "->\t‸", null),
        };

        /// <summary>What the start of a new value offers: none of it belongs after an arrow.</summary>
        private static readonly string[] GlobalList = { "$x", "LineValues", "$args", "$config", "$env", "@char_of", "@decrypt", "echo", "if" };

        private static EditorScenario Script(string id, string body, EditorCheck check) => new EditorScenario(id, File, null, body, check);

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string spacing, string arrow, string trigger) in Arrows)
            {
                foreach ((string form, string name) in new[] { ("bare", "x"), ("sigil", "$x"), ("echo-bare", "echo x"), ("echo-sigil", "echo $x") })
                {
                    string id = $"typed-variable-{form}-{spacing}";
                    string code = LineValues + name + arrow + "\n";
                    yield return Script($"{id}-methods", code, ShowsAfterTyping(trigger, "round", "abs", "is_even", "to_string"));
                    yield return Script($"{id}-not-global", code, CompletesNone(GlobalList));
                    if (form.EndsWith("bare", StringComparison.Ordinal))
                        yield return Script($"{id}-adds-sigil", code, PickAdds("round", "$"));
                    else
                        yield return Script($"{id}-adds-nothing", code, PickAddsNothing("round"));
                }
            }

            // Kyle's file: x on its own line, then x->.
            yield return Script("typed-variable-kyles-file",
                "type LineValues with [int] {\n    one_of: [1, 2, 123]\n}\n\n$x: LineValues = 123\nx->‸\n", ShowsAfterTyping(">", "round", "abs"));
            // A method the type itself declares is offered too.
            yield return Script("typed-variable-own-method",
                "type LineValues with [int] {\n    min: 0\n    fn doubled() => $value * 2\n}\n\n$x: LineValues = 123\nx->‸\n", ShowsAfterTyping(">", "doubled", "round"));
            // Once written in full: a bare x is one error, at x, with the fix to $x, and no unknown statement.
            foreach (string call in new[] { "x->round()‸", "x ->round()‸", "x -> round()‸", "x->round() |> @abs‸" })
            {
                string id = "typed-variable-bare-call-" + call.Replace(" ", "_").Replace("->", "arrow").Replace("|>", "pipe").Replace("@", "").Replace("(", "").Replace(")", "").Replace("‸", "");
                yield return Script(id + "-error", LineValues + call + "\n", Reports("KS2004", DiagnosticSeverity.Error, "Did you mean $x?"));
                yield return Script(id + "-no-unknown-statement", LineValues + call + "\n", DoesNotReport("KS3001"));
            }
            yield return Script("typed-variable-bare-call-fix", LineValues + "‸x->round()\n", Offers("Change to $x"));
            // A word that names nothing: the methods every value has, never the start of a new value.
            yield return Script("typed-variable-unknown-word", LineValues + "nope->‸\n", CompletesNone(GlobalList));

            // The type's rules, checked against int.
            yield return Script("type-rules-one-of-text-on-int",
                "type LineValues with [int] {\n    one_of: ['abc', 'def']‸\n}\n", Reports("KS3006", DiagnosticSeverity.Error, "one_of on LineValues lists 'abc' and 'def', which aren't ints."));
            yield return Script("type-rules-one-of-quoted-numbers",
                "type LineValues with [int] {\n    one_of: ['1', 2]\n}\n$x: LineValues = 2\necho $x‸\n", ReportsNothing());
            yield return Script("type-rules-one-of-value-not-listed",
                "type LineValues with [int] {\n    one_of: [1, 2]\n}\n$x: LineValues = 123‸\necho $x\n", Reports("KS5012", DiagnosticSeverity.Error, "it must be one of 1, 2."));
            yield return Script("type-rules-one-of-missing-commas",
                "type LineValues with [int] {\n    one_of: [‸\n        'abc'\n        'def'\n    ]\n}\n", Reports("KS3006", DiagnosticSeverity.Error, "separated by commas"));
            yield return Script("type-rules-not-decimal-on-int",
                "type LineValues with [int] {\n    not: [1.5]‸\n}\n", Reports("KS3006", DiagnosticSeverity.Error, "not on LineValues lists 1.5, which isn't an int."));
            yield return Script("type-rules-min-text-on-int",
                "type LineValues with [int] {\n    min: 'x'‸\n}\n", Reports("KS3006", DiagnosticSeverity.Error, "min on LineValues must be a number"));
            yield return Script("type-rules-pattern-letters-on-int",
                "type LineValues with [int] {\n    pattern: /^[a-z]+$/‸\n}\n", Reports("KS3006", DiagnosticSeverity.Error, "never matches an int's text"));
            yield return Script("type-rules-pattern-digits-on-int",
                "type LineValues with [int] {\n    pattern: /^[0-9]{3}$/\n}\n$x: LineValues = 123\necho $x‸\n", ReportsNothing());
            yield return Script("type-rules-pattern-card-on-int",
                "type Card with [int] {\n    pattern: /^4\\d{15}$/\n}\n$x: Card = 4000000000000000\necho $x‸\n", ReportsNothing());
            yield return Script("type-rules-pattern-letters-on-string",
                "type Word with [string] {\n    pattern: /^[a-z]+$/\n}\n$x: Word = 'abc'\necho $x‸\n", ReportsNothing());

            // extra only suits a type with fields.
            foreach (string value in new[] { "'error'", "error", "\"error\"", "keep" })
            {
                string id = "type-extra-" + value.Trim('\'', '"') + (value[0] == '\'' ? "-single-quoted" : value[0] == '"' ? "-double-quoted" : string.Empty);
                yield return Script(id + "-on-int",
                    $"type LineValues with [int] {{\n    pattern: /^[0-9]+$/\n    extra: {value}‸\n}}\n", Reports("KS3007", DiagnosticSeverity.Error, "extra is for types with fields, and LineValues is made from int"));
                yield return Script(id + "-on-int-one-error",
                    $"type LineValues with [int] {{\n    pattern: /^[0-9]+$/\n    extra: {value}\n}}\n", ReportsCount(1));
                yield return Script(id + "-in-record-body",
                    $"type Repo {{\n    name: string\n    extra: {value}‸\n}}\n", Reports("KS3007", DiagnosticSeverity.Error, "Write it in brackets after the name: type Repo(extra: "));
                yield return Script(id + "-in-record-body-fix",
                    $"type Repo {{\n    name: string\n    ‸extra: {value}\n}}\n", Offers($"Move to type Repo(extra: {value.Trim('\'', '"')})"));
                yield return Script(id + "-in-brackets", $"type Repo(extra: {value}) {{\n    name: string\n}}\n$r = Repo(name: 'a')\necho $r.name‸\n", ReportsNoErrors());
            }
            yield return Script("type-extra-field-of-a-type", "type Repo {\n    name: string\n    extra: string\n}\n$r = Repo(name: 'a', extra: 'b')\necho $r.extra‸\n", ReportsNothing());
            yield return Script("type-min-on-record",
                "type Repo {\n    name: string\n    min: 3‸\n}\n", Reports("KS3007", DiagnosticSeverity.Error, "put min on a field instead: name: string(min: 3)"));

            // A text block is one piece of text: not one LineValues, and not a list of them. (A ```csv block says it is csv
            // instead: see CsvScenarios.)
            yield return Script("typed-variable-text-block",
                "type LineValues with [int] {\n    min: 0\n}\nconst $data: LineValues = ```‸\n  387\n  942\n  ```\necho $data\n", Reports("KS5012", DiagnosticSeverity.Error, "This text block has 2 lines, so it isn't one LineValues"));
            yield return Script("typed-variable-text-block-list",
                "type LineValues with [int] {\n    min: 0\n}\nconst $data: LineValues[] = ```‸\n  387\n  942\n  ```\necho $data\n", Reports("KS5012", DiagnosticSeverity.Error, "not a list of LineValues"));
            yield return Script("typed-variable-text-not-a-number",
                "type LineValues with [int] {\n    min: 0\n}\nconst $data: LineValues = 'abc'‸\necho $data\n", Reports("KS5012", DiagnosticSeverity.Error, "'abc' isn't an int"));
            yield return Script("typed-variable-quoted-number",
                "type LineValues with [int] {\n    min: 0\n}\nconst $data: LineValues = '12'\necho $data‸\n", ReportsNothing());
        }
    }
}

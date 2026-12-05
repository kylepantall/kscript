using KScript.Metadata;
using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// <c>value:</c> in a type made from one other type, as VS Code shows it: the rule line offered in the type's block,
    /// <c>$value</c> and <c>.group()</c> in the rule reading the checked text, values of the type reading as what the
    /// rule gives (a number's methods after <c>-></c>, text methods reported), <c>$value</c> in a method being that result,
    /// and a value: rule on a type with fields or written twice reported at every caret position, in every spacing.
    /// </summary>
    public static class ComputedValueScenarios
    {
        private const string File = "lib/scratch.kscript";

        private static EditorScenario Script(string id, string text, EditorCheck check) => new EditorScenario(id, File, null, text, check);

        /// <summary>The ways a rule line is spaced after its colon: none, one space, many, a tab.</summary>
        private static readonly (string Name, string Gap)[] Spacings =
        {
            ("tight", ""),
            ("spaced", " "),
            ("wide", "   "),
            ("tab", "\t"),
        };

        /// <summary>A Multiplier, 'x11' reading as 11, with <paramref name="rule"/> as its value: rule and <paramref name="after"/> below the type.</summary>
        private static string Multiplier(string gap, string rule = ".group(1)->to_int()", string method = "$value * 2", string after = "echo $entry + $entry->doubled()") =>
            "type Multiplier with [string] {\n  pattern: /^x(\\d+)$/\n  value:" + gap + rule + "\n\n  fn doubled(): int => " + method + "\n}\n$entry = Multiplier('x11')\n" + after + "\n";

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string spacing, string gap) in Spacings)
            {
                yield return Script($"computed-clean-{spacing}", Multiplier(gap), ReportsNothing());
                yield return Script($"computed-callback-clean-{spacing}", Multiplier(gap, "fn(text) => $text->count()"), ReportsNothing());

                // The value reads as a number: a number's methods are offered after ->, and text methods are reported.
                yield return Script($"computed-number-methods-{spacing}", Multiplier(gap, after: "echo $entry->‸"), ShowsAfterTyping(">", "round", "doubled"));
                yield return Script($"computed-no-text-methods-{spacing}", Multiplier(gap, after: "echo $entry->‸"), CompletesNone("upper", "trim"));
                yield return Script($"computed-text-method-reported-{spacing}", Multiplier(gap, after: "echo $entry->up‸per()"),
                    Reports("KS5005", DiagnosticSeverity.Error, "->upper() works on strings, but this value is declared as a number"));

                // In the rule, $value is the checked text and .group() reads the pattern.
                yield return Script($"computed-rule-group-{spacing}", Multiplier(gap, ".gro‸"), ShowsAfterTyping(null, "group"));
                yield return Script($"computed-rule-group-numbers-{spacing}", Multiplier(gap, ".group(‸)"), ShowsOnly("(", "0", "1"));
                yield return Script($"computed-rule-text-methods-{spacing}", Multiplier(gap, "$value->‸"), ShowsAfterTyping(">", "upper", "trim"));
                yield return Script($"computed-rule-value-hover-{spacing}", Multiplier(gap, "$val‸ue->count()"), Hovers(ComputedValues.CheckedValue("string")));

                // In a method, $value is what the value reads as.
                yield return Script($"computed-method-value-hover-{spacing}", Multiplier(gap, method: "$val‸ue * 2"), Hovers(ComputedValues.ReadValue("number")));
                yield return Script($"computed-method-text-reported-{spacing}", Multiplier(gap, method: "$value->up‸per()"), Reports("KS5005"));

                // The rule line itself, offered in the type's block with the others.
                yield return Script($"computed-rule-offered-{spacing}", "type Multiplier with [string] {\n" + (spacing == "tab" ? "\t" : "  ") + "val‸\n}\n",
                    ShowsAfterTyping(null, "value"));

                // On a type with fields, or written twice: one error, wherever the caret is in the word.
                foreach (string at in new[] { "‸value", "va‸lue", "value‸" })
                {
                    yield return Script($"computed-on-record-{spacing}-{at.IndexOf('‸')}", "type Point {\n  x: int\n  " + at + ":" + gap + "$x + 1\n}\necho Point(x: 1).x\n",
                        Expect.All(Reports("KS3007", DiagnosticSeverity.Error, ComputedValues.OnlyOnRefinement), ReportsCount(1)));
                    yield return Script($"computed-twice-{spacing}-{at.IndexOf('‸')}", "type Shout with [string] {\n  value: $value->upper()\n  " + at + ":" + gap + "$value->lower()\n}\necho Shout('a')\n",
                        Expect.All(Reports("KS4004", DiagnosticSeverity.Error, ComputedValues.OnlyOne), ReportsCount(1)));
                }
            }

            // A type made from one with value: reads as its base's result, and its validate: sees .group() too.
            yield return Script("computed-inherited", "type Multiplier with [string] {\n  pattern: /^x(\\d+)$/\n  value: .group(1)->to_int()\n}\n"
                + "type BigMultiplier with [Multiplier] {\n  validate: .group(1)->to_int() > 10, 'must be over 10'\n}\n$big = BigMultiplier('x12')\necho $big->‸\n",
                Expect.All(ShowsAfterTyping(">", "round"), CompletesNone("upper")));
            yield return Script("computed-inherited-clean", "type Multiplier with [string] {\n  pattern: /^x(\\d+)$/\n  value: .group(1)->to_int()\n}\n"
                + "type BigMultiplier with [Multiplier] {\n  validate: .group(1)->to_int() > 10, 'must be over 10'\n}\n$big = BigMultiplier('x12')\necho $big->round() + 1\n",
                Expect.All(ReportsNoErrors(), Reports("KS6008"), ReportsCount(1)));
            // A field named value in a type with fields is still a field.
            yield return Script("computed-field-named-value", "type Box {\n  value: int\n}\necho Box(value: 3).value\n", ReportsNothing());
        }
    }

    /// <summary>Runs <see cref="ComputedValueScenarios"/> as <see cref="EditorScenarioTests"/> runs the others.</summary>
    public class ComputedValueScenarioTests
    {
        public static IEnumerable<object[]> Ids() => ComputedValueScenarios.All().Select(s => new object[] { s.Id });

        [Fact]
        public void IdsAreUnique() =>
            Assert.Empty(ComputedValueScenarios.All().GroupBy(s => s.Id).Where(g => g.Count() > 1).Select(g => g.Key));

        [Theory]
        [MemberData(nameof(Ids))]
        public void Scenario(string id)
        {
            EditorScenario scenario = ComputedValueScenarios.All().Single(s => s.Id == id);
            string failure = scenario.Check(new EditorContext(scenario));
            Assert.True(failure == null, $"{id} ({scenario.File}): {failure}");
        }
    }
}

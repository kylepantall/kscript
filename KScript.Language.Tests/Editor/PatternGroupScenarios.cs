using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// <c>.group()</c> inside a type with a pattern, as VS Code shows it: the pattern's groups offered inside the brackets
    /// (0, each number, then each name quoted) at every caret position and in every spacing, a number or name the pattern
    /// hasn't reported on the argument with the groups it has, a misspelt name fixed to the closest one, and the method
    /// offered after the dot inside the type and after -> on its values, but not on a type without a pattern.
    /// </summary>
    public static class PatternGroupScenarios
    {
        private const string File = "lib/scratch.kscript";

        private static string Measure(string body) =>
            "type Measure with [string] {\n  pattern: /^(?<amount>[0-9]+) *(cm|mm|m)$/\n\n  fn read(): string? => " + body + "\n}\necho Measure('12 cm')->read()\n";

        private static EditorScenario Script(string id, string text, EditorCheck check) => new EditorScenario(id, File, null, text, check);

        /// <summary>The ways the brackets are spaced: none, one space, many, a tab.</summary>
        private static readonly (string Name, string Open, string Close)[] Spacings =
        {
            ("tight", "(", ")"),
            ("spaced", "( ", " )"),
            ("wide", "(   ", "   )"),
            ("tab", "(\t", "\t)"),
        };

        private const string Groups = "Measure's pattern /^(?<amount>[0-9]+) *(cm|mm|m)$/ has 2 groups: .group(0) is the whole match, .group(1) to .group(2) the groups, and .group('amount') by name.";

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string spacing, string open, string close) in Spacings)
            {
                yield return Script($"groups-clean-{spacing}", Measure(".group" + open + "1" + close), ReportsNothing());
                yield return Script($"groups-clean-name-{spacing}", Measure(".group" + open + "'amount'" + close), ReportsNothing());
                yield return Script($"groups-clean-raw-{spacing}", Measure(".group" + open + "2, raw" + close), ReportsNothing());

                // Inside the brackets: the groups the pattern has, and nothing else.
                yield return Script($"groups-offered-{spacing}", Measure(".group" + open + "‸" + close),
                    ShowsOnly(null, "0", "1", "2", "amount"));
                yield return Script($"groups-offered-after-bracket-{spacing}", Measure(".group" + open + "‸" + close),
                    ShowsAfterTyping("(", "0", "1", "2", "amount"));
                yield return Script($"groups-name-filtered-{spacing}", Measure(".group" + open + "'am‸'" + close), ShowsOnly(null, "amount"));

                // A group the pattern hasn't, wherever the caret is in it.
                foreach ((int at, string text) in Carets(Measure(".group" + open + "¦3¦" + close)))
                    yield return Script($"groups-past-last-{spacing}-{at}", text, Expect.All(
                        Reports("KS5009", DiagnosticSeverity.Error, ".group(3) is past the last group. " + Groups), ReportsCount(1)));
                foreach ((int at, string text) in Carets(Measure(".group" + open + "'amo¦unt¦s'" + close)))
                    yield return Script($"groups-unknown-name-{spacing}-{at}", text, Expect.All(
                        Reports("KS5009", DiagnosticSeverity.Error, "There is no group named 'amounts'. Did you mean 'amount'? " + Groups), ReportsCount(1)));
                yield return Script($"groups-negative-{spacing}", Measure(".group" + open + "-‸1" + close),
                    Reports("KS5009", DiagnosticSeverity.Error, ".group(-1) needs a whole number from 0 up. " + Groups));
            }

            yield return Script("groups-misspelt-fix", Measure(".group('amo‸unts')"), FixWrites("Change to 'amount'", "  fn read(): string? => .group('amount')"));

            // The method itself: after the dot in the type, after -> on a value, with its own help.
            yield return Script("groups-method-after-dot", Measure(".gro‸"), ShowsAfterTyping(null, "group"));
            yield return Script("groups-method-after-arrow", Measure("$this->gro‸"), ShowsAfterTyping(null, "group"));
            yield return Script("groups-hover", Measure(".gr‸oup(1)"), Hovers("->group('divisor')"));
            yield return Script("groups-signature", Measure(".group(‸)"), SignatureShows("raw"));
            yield return Script("groups-no-pattern", "type Label with [string] {\n  max: 20\n\n  fn read(): string => .group‸(1)\n}\necho Label('hi')->read()\n",
                Reports("KS5005"));
        }

        /// <summary>Each caret position in <paramref name="text"/> marked with ¦ (the pattern has | in it), as a separate case.</summary>
        private static IEnumerable<(int Index, string Text)> Carets(string text)
        {
            string[] parts = text.Split('¦');
            for (int i = 1; i < parts.Length; i++)
                yield return (i, string.Concat(parts.Take(i)) + "‸" + string.Concat(parts.Skip(i)));
        }
    }

    /// <summary>Runs <see cref="PatternGroupScenarios"/> as <see cref="EditorScenarioTests"/> runs the others.</summary>
    public class PatternGroupScenarioTests
    {
        public static IEnumerable<object[]> Ids() => PatternGroupScenarios.All().Select(s => new object[] { s.Id });

        [Fact]
        public void IdsAreUnique() =>
            Assert.Empty(PatternGroupScenarios.All().GroupBy(s => s.Id).Where(g => g.Count() > 1).Select(g => g.Key));

        [Theory]
        [MemberData(nameof(Ids))]
        public void Scenario(string id)
        {
            EditorScenario scenario = PatternGroupScenarios.All().Single(s => s.Id == id);
            string failure = scenario.Check(new EditorContext(scenario));
            Assert.True(failure == null, $"{id} ({scenario.File}): {failure}");
        }
    }
}

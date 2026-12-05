using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// <c>.ahead</c> and <c>.behind</c> inside a type's methods, as VS Code shows them: offered after the dot inside the
    /// methods of a type whose values keep their type (and after <c>.behind?.</c>), in every spacing; typed as the top
    /// type with <c>?</c>, so a method on them without <c>?.</c> or <c>??</c> is a maybe-null warning; and an error,
    /// in the run's words, wherever the run wouldn't keep them: on a value outside the type, in a loop, in another
    /// type's method. Never offered in those places either.
    /// </summary>
    public static class NeighbourScenarios
    {
        private const string File = "lib/scratch.kscript";

        private const string Outside = ".ahead is read inside Key's own methods, such as fn next(): Key? => .ahead, where a value knows the list it was read into.";

        private const string MadeAlone = "->show() reads .behind, but this Back was made on its own, not read into a typed list, so it has no neighbours.";

        /// <summary>A Key family whose Back type's show() is <paramref name="body"/>, then <paramref name="after"/> at the end of the script.</summary>
        private static string Keys(string body, string after = "") =>
            "type Key with [string] {\n  factory(label) => try each $label |> Digit, Back\n\n  fn show(): string => $value\n}\n"
            + "type Digit with [Key] {\n  pattern: /^[0-9]$/\n}\n"
            + "type Back with [Key] {\n  one_of: ['<']\n\n  fn show(): string => " + body + "\n}\n"
            + "$keys = '1 <'->split(' ') as Key[]\necho $keys[1]->show()\n" + after;

        private static EditorScenario Script(string id, string text, EditorCheck check) => new EditorScenario(id, File, null, text, check);

        /// <summary>The ways the gaps are spaced: none, one space, many, a tab.</summary>
        private static readonly (string Name, string Gap)[] Spacings =
        {
            ("tight", ""),
            ("spaced", " "),
            ("wide", "    "),
            ("tab", "\t"),
        };

        /// <summary>One error and no more: the mistake isn't reported twice (the one-type-per-file warnings aside).</summary>
        private static EditorCheck OneError() => c =>
            c.Analysis.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error) == 1 ? null : $"expected one error, got {c.DescribeDiagnostics()}";

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string spacing, string gap) in Spacings)
            {
                string pad = gap.Length == 0 ? " " : gap;
                // Read in a method: clean, whatever the spacing.
                yield return Script($"neighbours-clean-default-{spacing}", Keys($"(.behind?.show(){pad}??{pad}'start'){gap}+{gap}$value"), ReportsNoErrors());
                yield return Script($"neighbours-clean-brackets-{spacing}", Keys($"({gap}.ahead{gap}?.show(){gap}){pad}??{pad}'end'"), ReportsNoErrors());
                yield return Script($"neighbours-no-null-warning-{spacing}", Keys($"(.behind?.show(){pad}??{pad}'start'){gap}+{gap}$value"), DoesNotReport("KS5018"));

                // Offered after the dot in the method, and after .behind?. on what it reads.
                yield return Script($"neighbours-offered-{spacing}", Keys($"({gap}.‸{gap})"), ShowsAfterTyping(".", "ahead", "behind"));
                yield return Script($"neighbours-filtered-{spacing}", Keys($"({gap}.beh‸{gap})"), ShowsOnly(null, "behind"));
                yield return Script($"neighbours-chain-offered-{spacing}", Keys($"({gap}.behind?.‸{gap})"), ShowsAfterTyping(".", "ahead", "behind"));
                yield return Script($"neighbours-chain-plain-offered-{spacing}", Keys($"({gap}.behind.‸{gap})"), ShowsAfterTyping(".", "ahead", "behind"));

                // A method on a neighbour without ?. may be called on null.
                yield return Script($"neighbours-maybe-null-{spacing}", Keys($"{gap}.behind->show()"),
                    Reports("KS5018", DiagnosticSeverity.Warning, ".behind may be null (Back.behind is Key?)"));

                // Outside the family's methods: an error at the name, wherever the caret is in it, and not offered.
                foreach (int at in new[] { 0, 3, 5 })
                {
                    string word = "ahead".Insert(at, "‸");
                    yield return Script($"neighbours-outside-{spacing}-{at}", Keys("$value", $"echo{pad}$keys[0]{gap}.{word}\n"),
                        Expect.All(Reports("KS5010", DiagnosticSeverity.Error, Outside), OneError()));
                }
                yield return Script($"neighbours-outside-not-offered-{spacing}", Keys("$value", $"echo{pad}$keys[0].‸\n"), CompletesNone("ahead", "behind"));
                // A value made on its own has no list: a method that reads a neighbour on it stops the run.
                foreach (int at in new[] { 0, 2, 4 })
                {
                    string name = "show".Insert(at, "‸");
                    yield return Script($"neighbours-made-alone-{spacing}-{at}", Keys(".behind ?? $value", $"$alone{pad}={pad}Back('<')\necho{pad}$alone{gap}->{name}()\n"),
                        Expect.All(Reports("KS5005", DiagnosticSeverity.Error, MadeAlone), OneError()));
                }
                yield return Script($"neighbours-made-alone-direct-{spacing}", Keys(".behind ?? $value", $"echo{pad}Back('<'){gap}->sh‸ow()\n"),
                    Reports("KS5005", DiagnosticSeverity.Error, MadeAlone));
                yield return Script($"neighbours-in-list-clean-{spacing}", Keys(".behind ?? $value", $"$back{pad}={pad}$keys[1]{pad}as{pad}Back\necho{pad}$back{gap}->sh‸ow()\n"),
                    ReportsNoErrors());
                yield return Script($"neighbours-loop-{spacing}", Keys("$value", $"for key in $keys {{\n  echo{pad}.ahead‸\n}}\n"),
                    Reports("KS5010", DiagnosticSeverity.Error, Outside));
                yield return Script($"neighbours-loop-not-offered-{spacing}", Keys("$value", $"for key in $keys {{\n  echo{pad}.‸\n}}\n"), CompletesNone("ahead", "behind"));
            }

            // ?. completes a value's fields as . does.
            yield return Script("nullsafe-record-fields", "type Post {\n  title: string\n  body?: string\n}\nfn find(): Post? => null\necho @find()?.‸\n",
                ShowsAfterTyping(".", "title", "body"));

            // Hover says what it is and what it is typed as.
            yield return Script("neighbours-hover", Keys("(.beh‸ind?.show() ?? '') + $value"), Hovers("The value before this one in the typed list"));
            yield return Script("neighbours-detail", Keys(".ah‸"), c =>
            {
                var item = c.Service.GetCompletions(c.Analysis, c.RequireCaret(), null).FirstOrDefault(i => i.Label == "ahead");
                return item?.Detail == "Key?" ? null : $"expected ahead's detail to be Key?, got {item?.Detail ?? "no item"}";
            });

            // Only types whose values keep their type have neighbours: a plain refinement with no methods has none.
            yield return Script("neighbours-plain-type", "type Code with [string] {\n  max: 4\n}\n$code = Code('ab')\necho $code.ah‸ead\n", DoesNotReport("KS5018"));
            yield return Script("neighbours-plain-type-not-offered", "type Code with [string] {\n  max: 4\n}\n$code = Code('ab')\necho $code.‸\n", CompletesNone("ahead", "behind"));

            // In another type's method, .ahead is that type's own: a type without methods reading Key's is an error.
            yield return Script("neighbours-other-type", Keys("$value", "type Panel with [string] {\n  fn first(keys: Key[]): Key? => $keys[0].ahead‸\n}\n"),
                Reports("KS5010", DiagnosticSeverity.Error, Outside));
        }
    }

    /// <summary>Runs <see cref="NeighbourScenarios"/> as <see cref="EditorScenarioTests"/> runs the others.</summary>
    public class NeighbourScenarioTests
    {
        public static IEnumerable<object[]> Ids() => NeighbourScenarios.All().Select(s => new object[] { s.Id });

        [Fact]
        public void IdsAreUnique() =>
            Assert.Empty(NeighbourScenarios.All().GroupBy(s => s.Id).Where(g => g.Count() > 1).Select(g => g.Key));

        [Theory]
        [MemberData(nameof(Ids))]
        public void Scenario(string id)
        {
            NeighbourScenario(id);
        }

        private static void NeighbourScenario(string id)
        {
            EditorScenario scenario = NeighbourScenarios.All().Single(s => s.Id == id);
            string failure = scenario.Check(new EditorContext(scenario));
            Assert.True(failure == null, $"{id} ({scenario.File}): {failure}");
        }
    }
}

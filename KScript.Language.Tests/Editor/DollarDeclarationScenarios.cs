using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// A variable has its $ where it is set as well as where it is read: <c>$apples = 12</c> declares it, <c>$apples += 1</c>
    /// changes it, and <c>$count: int = 4</c> and <c>const $tax = 0.2</c> declare with a type or for good. The bare
    /// spellings (<c>apples = 12</c>) are errors whose fix adds the $. Each case runs with every spacing around the
    /// operator, and is checked as VS Code shows it: errors and fixes, hovers, go to definition, rename and suggestions.
    /// </summary>
    public static class DollarDeclarationScenarios
    {
        private const string File = "lib/variables.kscript";

        /// <summary>The ways the space around an assignment's operator is written.</summary>
        public static readonly (string Name, string Before, string After)[] Spacings =
        {
            ("none", "", ""),
            ("one", " ", " "),
            ("many", "   ", "   "),
            ("tab", "\t", "\t"),
            ("mixed", " \t", "  "),
        };

        private static EditorScenario Script(string id, string body, EditorCheck check) => new EditorScenario(id, File, null, body, check);

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string spacing, string before, string after) in Spacings)
            {
                string set = before + "=" + after;
                string add = before + "+=" + after;
                string id = "dollar-declaration-" + spacing;

                // Declared and changed with the $: nothing to report, and the editor links every place to the first.
                string code = $"$apples{set}12\n$apples{add}1\necho $apples\n";
                yield return Script($"{id}-clean", code.Replace("$apples" + set, "$app‸les" + set), ReportsNoErrors());
                yield return Script($"{id}-hover", code.Replace("$apples" + set, "$app‸les" + set), Hovers("$apples"));
                yield return Script($"{id}-definition-from-read", code.Replace("echo $apples", "echo $app‸les"), Defines(File, 1));
                yield return Script($"{id}-definition-from-change", code.Replace("$apples" + add, "$app‸les" + add), Defines(File, 1));
                yield return Script($"{id}-references", code.Replace("$apples" + set, "$app‸les" + set), FindsReferences(3));
                yield return Script($"{id}-rename-from-declaration", code.Replace("$apples" + set, "$app‸les" + set), RenameRewrites("pears", $"$pears{set}12"));
                yield return Script($"{id}-rename-from-read", code.Replace("echo $apples", "echo $app‸les"), RenameRewrites("pears", $"$pears{add}1"));
                yield return Script($"{id}-suggested", $"$apples{set}12\necho $‸\n", ShowsAfterTyping("$", "apples"));
                yield return Script($"{id}-suggested-in-a-change", $"$apples{set}12\n$apples{add}$‸\n", ShowsAfterTyping("$", "apples"));
                // A statement that starts with $ is setting a variable: the ones already declared are offered.
                yield return Script($"{id}-suggested-at-a-statement", $"$apples{set}12\n$‸\n", ShowsAfterTyping("$", "apples"));

                // A function of the same name is something else: $size = @size(...) declares $size.
                string named = $"fn size(count: int): int => $count * 2\n$size{set}@size(2)\n$size{add}1\necho $size\n";
                yield return Script($"{id}-named-like-a-function", named.Replace("$size" + set, "$si‸ze" + set), ReportsNothing());
                yield return Script($"{id}-named-like-a-function-hover", named.Replace("echo $size", "echo $si‸ze"), Hovers("$size: int"));
                yield return Script($"{id}-named-like-a-function-definition", named.Replace("echo $size", "echo $si‸ze"), Defines(File, 2));

                // Typed and const declarations take the $ too.
                yield return Script($"{id}-typed-clean", $"$cou‸nt: int{set}4\necho $count\n", Expect.All(ReportsNoErrors(), Hovers("int")));
                yield return Script($"{id}-typed-definition", $"$count: int{set}4\necho $cou‸nt\n", Defines(File, 1));
                yield return Script($"{id}-const-clean", $"const $ta‸x{set}0.2\necho $tax\n", ReportsNoErrors());
                yield return Script($"{id}-const-definition", $"const $tax{set}0.2\necho $ta‸x\n", Defines(File, 1));

                // Without the $: one error at the name, whose fix adds it.
                yield return Script($"{id}-bare-declaration", $"app‸les{set}12\necho $apples\n",
                    Expect.All(ReportsError("Write $apples = ...: a variable has its $ where it is set"), ReportsCount(1), Offers("Change to $apples")));
                yield return Script($"{id}-bare-change", $"$apples{set}12\napp‸les{add}1\necho $apples\n",
                    Expect.All(ReportsError("Write $apples += ..."), ReportsCount(1), Offers("Change to $apples")));
                yield return Script($"{id}-bare-field", $"$basket{set}{{ count: 1 }}\nbas‸ket.count{set}2\necho $basket\n",
                    Expect.All(ReportsError("Write $basket = ..."), Offers("Change to $basket")));
                yield return Script($"{id}-bare-typed", $"cou‸nt: int{set}4\necho $count\n",
                    Expect.All(ReportsError("Write $count = ..."), ReportsCount(1), Offers("Change to $count")));
                yield return Script($"{id}-bare-const", $"const ta‸x{set}0.2\necho $tax\n",
                    Expect.All(ReportsError("Write $tax = ..."), ReportsCount(1), Offers("Change to $tax")));
                yield return Script($"{id}-bare-in-a-block", $"$total{set}0\nfor step in [1, 2] {{\n  tot‸al{add}$step\n}}\necho $total\n",
                    Expect.All(ReportsError("Write $total += ..."), Offers("Change to $total")));
            }

            // A space inside a two-character operator is a mistake of its own, not a missing $.
            yield return Script("dollar-declaration-split-operator", "$apples = 1\n$apples +‸ = 1\necho $apples\n",
                Expect.All(ReportsError(), NeverOffers("Change to $apples")));
            // Parameters and loop items are names being introduced: they stay bare.
            yield return Script("dollar-declaration-parameters-stay-bare", "fn double(n) => $n * 2\nfor ite‸m in [1, 2] {\n  echo @double($item)\n}\n", ReportsNoErrors());
            // A record's own field in its method is .count, not $count.
            yield return Script("dollar-declaration-own-field-uses-dot",
                "type Counter {\n  count: int = 0\n\n  fn add() {\n    cou‸nt += 1\n  }\n}\n\necho Counter()->add()\n",
                Expect.All(Offers("Change to .count"), NeverOffers("Change to $count")));
        }
    }
}

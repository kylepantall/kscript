using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// Arguments of the wrong kind (<c>least: { }</c> for a flag, <c>count: fn() =&gt; 1</c> for a number, an empty
    /// <c>by: fn(word) { }</c>) and trailing commas on one line (<c>fn(a,)</c>, <c>[1, 2,]</c>), at every caret
    /// position and in every spacing, as VS Code shows them: the error is on the value's line, its quick fix is offered
    /// at the caret, and the right kinds report nothing.
    /// </summary>
    public static class ArgumentKindScenarios
    {
        private const string File = "lib/scratch.kscript";
        private const string Rolls = "$rolls = [4, 6, 6, 2]\n";

        /// <summary>The ways the space around a named argument's colon is written.</summary>
        private static readonly (string Name, string Colon)[] Colons =
        {
            ("tight", ":"),
            ("spaced", ": "),
            ("wide", ":   "),
            ("tab", ":\t"),
            ("space-before", " : "),
        };

        private static EditorScenario Script(string id, string body, EditorCheck check) => new EditorScenario(id, File, null, Rolls + body + "\n", check);

        /// <summary>Each caret position in <paramref name="text"/> marked with |, as a separate case: before, inside and after the value.</summary>
        private static IEnumerable<(int Index, string Text)> Carets(string text)
        {
            string[] parts = text.Split('|');
            for (int i = 1; i < parts.Length; i++)
                yield return (i, string.Concat(parts.Take(i)) + "‸" + string.Concat(parts.Skip(i)));
        }

        public static IEnumerable<EditorScenario> All()
        {
            const string Flag = "It is a flag: write least on its own for true, or not least for false.";
            foreach ((string spacing, string colon) in Colons)
            {
                string id = "argument-kind-" + spacing;
                foreach ((int at, string text) in Carets($"echo $rolls->common(1, |least{colon}|{{|}}|)"))
                    yield return Script($"{id}-map-for-flag-{at}", text,
                        Expect.All(Reports("KS5005", DiagnosticSeverity.Error, "The 'least' argument needs true or false, but this is a map. " + Flag), ReportsCount(1)));
                foreach ((int at, string text) in Carets($"echo $rolls->common(1, least{colon}|{{\n}}|)"))
                    yield return Script($"{id}-map-over-two-lines-{at}", text, at == 1
                        ? Expect.All(Reports("KS5005", DiagnosticSeverity.Error, "but this is a map"), Offers("Write least on its own"))
                        : ReportsCount(1));
                yield return Script($"{id}-number-for-flag", $"echo $rolls->common(1, least{colon}‸5)",
                    Expect.All(Reports("KS5005", DiagnosticSeverity.Error, "needs true or false, but this is a number."), Offers("Write least on its own")));
                yield return Script($"{id}-lambda-for-flag", $"echo $rolls->common(1, least{colon}‸fn() => true)",
                    Reports("KS5005", DiagnosticSeverity.Error, "needs true or false, but this is a function."));
                yield return Script($"{id}-yes-for-flag", $"echo $rolls->common(1, least{colon}'yes'‸)", ReportsNothing());
                yield return Script($"{id}-lambda-for-number", $"echo $rolls->common(count{colon}‸fn() => 2)",
                    Expect.All(Reports("KS5005", DiagnosticSeverity.Error, "The 'count' argument needs a number, but this is a function."), ReportsCount(1)));
                yield return Script($"{id}-block-for-number", $"echo $rolls->common(count{colon}fn() {{‸\n  return 2\n}})",
                    Reports("KS5005", DiagnosticSeverity.Error, "The 'count' argument needs a number, but this is a function."));
                yield return Script($"{id}-list-for-number", $"echo $rolls->common(count{colon}[1, 2]‸)",
                    Reports("KS5005", DiagnosticSeverity.Error, "needs a number, but this is a list."));
                yield return Script($"{id}-map-for-number", $"echo $rolls->common(count{colon}{{ size: 2 }}‸)",
                    Reports("KS5005", DiagnosticSeverity.Error, "needs a number, but this is a map."));
                yield return Script($"{id}-number-text-for-number", $"echo $rolls->common(count{colon}'2'‸)", ReportsNothing());
                yield return Script($"{id}-map-for-function", $"echo $rolls->common(by{colon}{{}}‸)",
                    Reports("KS5005", DiagnosticSeverity.Error, "The 'by' argument needs a function, but this is a map. Pass a function such as fn(item) => ..."));
                yield return Script($"{id}-number-for-function", $"echo $rolls->common(by{colon}3‸)",
                    Reports("KS5005", DiagnosticSeverity.Error, "needs a function, but this is a number."));
                yield return Script($"{id}-lambda-for-function", $"echo $rolls->common(by{colon}fn(roll) => $roll % 2‸)", ReportsNothing());
                yield return Script($"{id}-block-for-function", $"echo $rolls->common(by{colon}fn(roll) {{\n  return $roll % 2‸\n}})", ReportsNothing());
                yield return Script($"{id}-empty-block-for-function", $"echo $rolls->common(by{colon}fn(roll) {{‸\n}})",
                    Reports("KS5005", DiagnosticSeverity.Error, "This fn block is empty, so it gives null each time it is called, and 'by' uses what it gives."));
                yield return Script($"{id}-text-for-list", $"echo $rolls->union(other{colon}'fig'‸)",
                    Reports("KS5005", DiagnosticSeverity.Error, "The 'other' argument needs a list, but 'fig' is text."));
            }

            // Kyle's two snippets, as written.
            yield return Script("argument-kind-kyles-least",
                "fn find_median() {\n  $most_common: number = $rolls->common(count: 3, least: {‸\n  })->product()\n  return $most_common\n}\necho @find_median()",
                Expect.All(Reports("KS5005", DiagnosticSeverity.Error, "The 'least' argument needs true or false, but this is a map."), Offers("Write least on its own")));
            yield return Script("argument-kind-kyles-by",
                "fn find_median() {\n  $most_common: number = $rolls->common(count: 3, by: fn(roll,‸) {\n  })->product()\n  return $most_common\n}\necho @find_median()",
                Expect.All(Reports("KS2001", DiagnosticSeverity.Error, "Nothing follows this comma."), Offers("Remove the comma")));
            yield return Script("argument-kind-kyles-by-fixed",
                "fn find_median() {\n  $most_common: number = $rolls->common(count: 3, by: fn(roll) {‸\n  })->product()\n  return $most_common\n}\necho @find_median()",
                Reports("KS5005", DiagnosticSeverity.Error, "This fn block is empty"));

            // A block that never returns, or only throws, and ->each(), which ignores what its block gives.
            yield return Script("argument-kind-block-never-returns", "echo $rolls->map(fn(roll) {‸\n  $doubled = $roll * 2\n})",
                Reports("KS5005", DiagnosticSeverity.Error, "This fn block never returns a value"));
            yield return Script("argument-kind-block-returns-in-if", "echo $rolls->map(fn(roll) {‸\n  if $roll > 4 {\n    return 'high'\n  }\n  return 'low'\n})", ReportsNothing());
            yield return Script("argument-kind-block-throws", "echo $rolls->map(fn(roll) {‸\n  throw Argument(\"{ $roll } isn't wanted\")\n})", ReportsNothing());
            yield return Script("argument-kind-each-without-return", "$rolls->each(fn(roll) {‸\n  echo $roll\n})", ReportsNothing());
            yield return Script("argument-kind-nested-return-is-not-the-outer", "echo $rolls->map(fn(roll) {‸\n  $inner = [1]->map(fn(one) {\n    return $one\n  })\n  echo $inner\n})",
                Reports("KS5005", DiagnosticSeverity.Error, "This fn block never returns a value"));

            // Trailing commas: before the closing bracket on the same line, in every spacing, the comma is the error.
            (string Name, string Code)[] trailing =
            {
                ("lambda", "echo $rolls->map(fn(roll|,|) => $roll)"),
                ("lambda-spaced", "echo $rolls->map(fn( roll |, | ) => $roll)"),
                ("lambda-tab", "echo $rolls->map(fn(roll|,\t|) => $roll)"),
                ("block", "echo $rolls->map(fn(roll|,|) {\n  return $roll\n})"),
                ("call", "echo $rolls->take(2|,|)"),
                ("call-spaced", "echo $rolls->take( 2 |, | )"),
                ("list", "echo [1, 2|,|]"),
                ("list-spaced", "echo [1, 2 |,  |]"),
                ("map", "echo { size: 1|,| }"),
                ("map-tight", "echo {size: 1|,|}"),
                ("declaration", "fn label(name: string|,|) => $name\necho @label('Ada')"),
                ("declaration-spaced", "fn label(name: string |, | ) => $name\necho @label('Ada')"),
            };
            foreach ((string name, string code) in trailing)
                foreach ((int at, string text) in Carets(code))
                    yield return Script($"trailing-comma-{name}-{at}", text,
                        Expect.All(Reports(name.StartsWith("declaration", StringComparison.Ordinal) ? "KS3006" : "KS2001", DiagnosticSeverity.Error,
                            "Nothing follows this comma. Remove it: a trailing comma only goes after the last item of a list written one per line."),
                            Offers("Remove the comma")));

            // Written one item per line, the last item may keep its comma.
            yield return Script("trailing-comma-wrapped-lambda", "echo $rolls->map(fn(\n  roll,‸\n) => $roll)", ReportsNothing());
            yield return Script("trailing-comma-wrapped-list-items", "$sizes = [\n  1,\n  2,‸\n]\necho $sizes", ReportsNoErrors());
            yield return Script("trailing-comma-wrapped-map", "$sizes = {\n  small: 1,\n  large: 3,‸\n}\necho $sizes", ReportsNoErrors());
            yield return Script("trailing-comma-wrapped-declaration", "fn label(\n  name: string,‸\n) => $name\necho @label('Ada')", ReportsNoErrors());
            // A comma with nothing before it keeps its own message.
            yield return Script("empty-comma-slot-lambda", "echo $rolls->map(fn(,‸ roll) => $roll)", Reports("KS2001", DiagnosticSeverity.Error, "Nothing comes before this comma."));
        }
    }
}

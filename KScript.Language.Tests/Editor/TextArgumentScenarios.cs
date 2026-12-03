using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// A number or true/false passed where a function declares text (<c>@get_tree_count(1)</c> for
    /// <c>input: string</c>), and returned where it says it returns text, as VS Code shows it: an error on the value,
    /// at every caret position and in every spacing, with a quick fix that quotes a value written right there
    /// (<c>'1'</c>) or adds <c>->to_string()</c> to anything else. Text, and a number converted to text, report nothing.
    /// </summary>
    public static class TextArgumentScenarios
    {
        private const string File = "lib/scratch.kscript";
        private const string Count = "fn get_tree_count(input: string) {\n  return $input->grid()->count()\n}\n$trees = 3\necho $trees\n";
        private const string NotText = "The 'input' argument needs string, but this value is a number, not text.";

        /// <summary>The ways the space inside a call's brackets is written: (before, after).</summary>
        private static readonly (string Name, string Before, string After)[] Brackets =
        {
            ("tight", "", ""),
            ("spaced", " ", " "),
            ("wide", "   ", "   "),
            ("tab", "\t", "\t"),
            ("before-only", " ", ""),
            ("after-only", "", " "),
        };

        /// <summary>The ways the space around a named argument's colon is written.</summary>
        private static readonly (string Name, string Colon)[] Colons =
        {
            ("tight", ":"),
            ("spaced", ": "),
            ("wide", ":   "),
            ("tab", ":\t"),
            ("space-before", " : "),
        };

        private static EditorScenario Script(string id, string body, EditorCheck check) => new EditorScenario(id, File, null, Count + body + "\n", check);

        /// <summary>Each caret position in <paramref name="text"/> marked with |, as a separate case: before, inside and after the value.</summary>
        private static IEnumerable<(int Index, string Text)> Carets(string text)
        {
            string[] parts = text.Split('|');
            for (int i = 1; i < parts.Length; i++)
                yield return (i, string.Concat(parts.Take(i)) + "‸" + string.Concat(parts.Skip(i)));
        }

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string spacing, string open, string close) in Brackets)
            {
                string id = "text-argument-" + spacing;
                string Call(string value) => $"echo @get_tree_count({open}{value}{close})";

                // Kyle's call: a number for text. The fix quotes it, keeping the spacing.
                foreach ((int at, string text) in Carets(Call("|1|")))
                    yield return Script($"{id}-number-{at}", text,
                        Expect.All(Reports("KS5005", DiagnosticSeverity.Error, NotText), ReportsCount(1), FixWrites("Write '1'", Call("'1'"))));
                foreach ((int at, string text) in Carets(Call("|1|2.5|")))
                    yield return Script($"{id}-decimal-{at}", text,
                        Expect.All(Reports("KS5005", DiagnosticSeverity.Error, NotText), FixWrites("Write '12.5'", Call("'12.5'"))));
                foreach ((int at, string text) in Carets(Call("|-|4|")))
                    yield return Script($"{id}-negative-{at}", text,
                        Expect.All(Reports("KS5005", DiagnosticSeverity.Error, NotText), FixWrites("Write '-4'", Call("'-4'"))));
                foreach ((int at, string text) in Carets(Call("|tr|ue|")))
                    yield return Script($"{id}-bool-{at}", text,
                        Expect.All(Reports("KS5005", DiagnosticSeverity.Error, "The 'input' argument needs string, but this value is true or false, not text."),
                            FixWrites("Write 'true'", Call("'true'"))));

                // A number held in a variable, or worked out, goes through ->to_string().
                foreach ((int at, string text) in Carets(Call("|$tre|es|")))
                    yield return Script($"{id}-variable-{at}", text,
                        Expect.All(Reports("KS5005", DiagnosticSeverity.Error, NotText), FixWrites("Add ->to_string()", Call("$trees->to_string()"))));
                foreach ((int at, string text) in Carets(Call("|$trees |+| 1|")))
                    yield return Script($"{id}-sum-{at}", text,
                        Expect.All(Reports("KS5005", DiagnosticSeverity.Error, NotText), FixWrites("Add ->to_string()", Call("($trees + 1)->to_string()"))));

                // Text, and a number made text, are what the function asks for.
                foreach ((int at, string text) in Carets(Call("|'|1|'|")))
                    yield return Script($"{id}-text-{at}", text, ReportsNothing());
                foreach ((int at, string text) in Carets(Call("|$trees->to_string()|")))
                    yield return Script($"{id}-converted-{at}", text, ReportsNothing());
                yield return Script($"{id}-text-in-double-quotes", Call("\"{ $trees }‸\""), ReportsNothing());
            }

            // Named, in every spacing around the colon.
            foreach ((string spacing, string colon) in Colons)
            {
                string id = "text-argument-named-" + spacing;
                foreach ((int at, string text) in Carets($"echo @get_tree_count(input{colon}|7|)"))
                    yield return Script($"{id}-{at}", text,
                        Expect.All(Reports("KS5005", DiagnosticSeverity.Error, NotText), FixWrites("Write '7'", $"echo @get_tree_count(input{colon}'7')")));
                yield return Script($"{id}-text", $"echo @get_tree_count(input{colon}'7'‸)", ReportsNothing());
            }

            // string? still takes text, never a number.
            yield return new EditorScenario("text-argument-optional", File, null,
                "fn label(name: string?) => $name\necho @label(‸3)\n", Expect.All(Reports("KS5005", DiagnosticSeverity.Error, "The 'name' argument needs string?, but this value is a number, not text."),
                    FixWrites("Write '3'", "echo @label('3')")));

            // A function that says it returns text, giving a number.
            foreach ((int at, string text) in Carets("fn label(): string => |4|2|"))
                yield return new EditorScenario($"text-return-number-{at}", File, null, text + "\necho @label()\n",
                    Expect.All(Reports("KS5005", DiagnosticSeverity.Error, "This function returns string, but this value is a number, not text."),
                        FixWrites("Write '42'", "fn label(): string => '42'")));
            yield return new EditorScenario("text-return-text", File, null, "fn label(): string => '42'‸\necho @label()\n", ReportsNothing());

            // Kyle's snippet, as written, in one file: the second call is the only problem.
            yield return new EditorScenario("text-argument-kyles-trees", File, null,
                "type Tree extends Mask {\n  layout: ```text\n  #.#\n  ...\n  #.#\n  ```\n\n  symbols: {\n    '.': any\n  }\n}\n\n"
                + "fn get_tree_count(input: string) {\n  return $input\n    ->grid()\n    ->shapes(Tree, rotated)\n    ->count()\n}\n\n"
                + "echo @get_tree_count('#.#')\necho @get_tree_count(1‸)\n",
                Expect.All(Reports("KS5005", DiagnosticSeverity.Error, NotText), ReportsCount(1), FixWrites("Write '1'", "echo @get_tree_count('1')")));
        }
    }
}

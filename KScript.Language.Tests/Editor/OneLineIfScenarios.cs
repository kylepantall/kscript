using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// One-line ifs, <c>if $ready =&gt; @greet('Ada')</c>: a condition, an arrow and one statement on the same line.
    /// In every spacing of the arrow (<c>=&gt;</c>, <c> =&gt; </c>, tabs, many spaces), the editor must report nothing
    /// for a correct line, hover and suggest in the condition and in the statement, and report mistakes where they
    /// are, as VS Code shows them.
    /// </summary>
    public static class OneLineIfScenarios
    {
        private const string File = "lib/scratch.kscript";

        private const string Setup = "fn greet(who: string) {\n  echo \"Hello, { $who }\"\n}\n\n$ready = true\n$count = 3\n$names = ['ada', 'grace']\n";

        /// <summary>The ways the arrow between the condition and the statement is spaced: a name, then the text.</summary>
        public static readonly (string Name, string Arrow)[] Arrows =
        {
            ("tight", "=>"),
            ("spaced", " => "),
            ("space-before", " =>"),
            ("space-after", "=> "),
            ("wide", "    =>    "),
            ("tab", "\t=>\t"),
        };

        private static EditorScenario Script(string id, string body, EditorCheck check) =>
            new EditorScenario(id, File, null, Setup + body + Uses, check);

        /// <summary>After the line being checked: uses of everything Setup declares, so nothing is reported unused.</summary>
        private const string Uses = "\n@greet('Bea')\necho $ready\necho $count\necho $names\n";

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string spacing, string arrow) in Arrows)
            {
                string id = "one-line-if-" + spacing;
                yield return Script($"{id}-clean", $"if $ready{arrow}@greet('Ada')‸", ReportsNothing());
                yield return Script($"{id}-clean-echo", $"if $count > 2{arrow}echo \"more than two\"‸", ReportsNothing());
                yield return Script($"{id}-hover-condition", $"if $rea‸dy{arrow}echo 'yes'", Hovers("$ready: bool"));
                yield return Script($"{id}-hover-statement", $"if $ready{arrow}echo $cou‸nt", Hovers("$count: number"));
                yield return Script($"{id}-hover-function", $"if $ready{arrow}@gre‸et('Ada')", Hovers("@greet(who: string)"));
                yield return Script($"{id}-variables-in-condition", $"if $‸{arrow}echo 'yes'", ShowsAfterTyping("$", "ready", "count"));
                yield return Script($"{id}-variables-in-statement", $"if $ready{arrow}echo $‸", ShowsAfterTyping("$", "ready", "count"));
                yield return Script($"{id}-functions-in-statement", $"if $ready{arrow}@‸", ShowsAfterTyping("@", "greet"));
                yield return Script($"{id}-statement-keywords", $"if $ready{arrow}ec‸", ShowsAfterTyping(null, "echo"));
                yield return Script($"{id}-methods-in-statement", $"if $ready{arrow}echo $names->‸", ShowsAfterTyping(">", "count", "map"));
                yield return Script($"{id}-signature-in-statement", $"if $ready{arrow}@greet(‸)", SignatureShows("greet("));
                yield return Script($"{id}-error-in-statement", $"if $ready{arrow}echo $nope‸", Reports("KS4001", DiagnosticSeverity.Error));
                yield return Script($"{id}-error-in-condition", $"if $nope‸{arrow}echo 'yes'", Reports("KS4001", DiagnosticSeverity.Error));
                yield return Script($"{id}-lambda-in-condition", $"if $names->any(fn(name) => $na‸me == 'ada'){arrow}echo 'found'", Hovers("param $name: string"));
                yield return Script($"{id}-lambda-clean", $"if $names->any(fn(name) => $name == 'ada'){arrow}echo 'found'‸", ReportsNothing());
                yield return Script($"{id}-no-statement", $"if $ready{arrow}‸", ReportsError("Write what to do after =>"));
                yield return Script($"{id}-block-after-arrow", $"if $ready{arrow}{{ echo 'yes' }}‸", ReportsError("Drop the =>"));
                yield return Script($"{id}-chain", $"if $count == 1{arrow}echo 'one'\nelif $count == 3{arrow}echo 'thr‸ee'\nelse{arrow}echo 'other'", ReportsNothing());
                yield return Script($"{id}-colours-dont-overlap", $"if $ready{arrow}@greet('Ada')‸", TokensDoNotOverlap());
            }

            // Where a one-line if sits, and what it can't hold.
            yield return Script("one-line-if-continue", "for name in $names {\n  if $name == 'ada' => continue‸\n  echo $name\n}", ReportsNothing());
            yield return Script("one-line-if-return", "fn first_long(words: string[]) {\n  for word in $words {\n    if $word->count() > 3 => return $word‸\n  }\n  return null\n}\necho @first_long($names)", ReportsNothing());
            yield return Script("one-line-if-assignment", "$label = 'few'\nif $count > 2 => $label = 'many'‸\necho $label", ReportsNothing());
            yield return Script("one-line-if-catch-in-condition", "fn load() {\n  return true\n}\nif @load() catch => false => echo 'loaded'‸", ReportsNothing());
            yield return Script("one-line-if-block-fix", "if $ready => ‸{ echo 'yes' }", Offers("Remove =>"));
            yield return Script("one-line-if-statement-on-next-line", "if $ready =>‸\n  echo 'yes'", ReportsError("Write what to do after =>"));
            yield return Script("one-line-if-no-loop-inside", "if $ready => for‸ name in $names { echo $name }", ReportsError("A one-line if does one simple statement"));
            yield return Script("one-line-if-no-nested-if", "if $ready => if‸ $count > 2 => echo 'both'", ReportsError("A one-line if does one simple statement"));
            yield return Script("one-line-if-else-after-block", "if $ready {\n  echo 'yes'\n} else => echo 'no'‸", ReportsNothing());
            yield return Script("one-line-if-else-on-same-line", "if $ready => echo 'yes' el‸se => echo 'no'", ReportsError("Put else on a new line"));
            yield return Script("one-line-if-half-written", "if‸ =>", ReportsError());
            yield return Script("one-line-if-inside-block", "if $ready {\n  if $count > 2 => echo $cou‸nt\n}", Hovers("$count: number"));
        }
    }
}

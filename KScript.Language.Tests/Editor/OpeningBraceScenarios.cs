using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// Typing the <c>{</c> that opens a block, and the spaces after it, must not open suggestions: Enter there starts the
    /// block's first line, so a list would make Enter write <c>echo</c> instead. Every block head is tried with the
    /// brace as typed (<c>{‸</c>) and as VS Code auto-closes it (<c>{‸}</c>), last in the file, above other code and between
    /// functions, then with no space, one, many and tabs mixed with spaces before the caret, each asked with the character
    /// VS Code would send (a tab sends none, so it is only tried with a space after it). Starting a word, or
    /// Ctrl+Space, still shows the statements.
    /// </summary>
    public static class OpeningBraceScenarios
    {
        private const string File = "lib/scratch.kscript";
        private const string Before = "$items = [3, 7, 12]\n$count = 2\n";

        /// <summary>Each block head, up to and including its opening brace.</summary>
        public static readonly (string Name, string Head)[] Heads =
        {
            ("fn", "fn function_name() {"),
            ("fn-my-function", "fn my_function() {"),
            ("match", "match $count {"),
            ("match-expression", "$label = match $count {"),
            ("match-arrow", "fn label(n: int) => match $n {"),
            ("fn-params", "fn total(price: number, tax: number): number {"),
            ("fn-tight", "fn function_name(){"),
            ("if", "if $count > 1 {"),
            ("else", "if $count > 1 {\n  echo 'many'\n} else {"),
            ("for", "for item in $items {"),
            ("while", "while $count > 0 {"),
            ("try", "try {"),
            ("catch", "try {\n  echo 'go'\n} catch err {"),
            ("block-fn", "$doubled = $items->map(fn(item) {"),
        };

        /// <summary>The text typed after the brace, and the character VS Code would send as it asks.</summary>
        public static readonly (string Name, string Typed, string Trigger)[] Spacings =
        {
            ("none", "", "{"),
            ("one", " ", " "),
            ("many", "    ", " "),
            ("tab-space", "\t ", " "),
            ("space-tab-space", " \t ", " "),
        };

        /// <summary>
        /// Where the block is being written: last in the file, above code already there, between two functions, inside
        /// another function, or in a method of a type, a component or an extension.
        /// </summary>
        public static readonly (string Name, string Before, string After)[] Places =
        {
            ("end", "", ""),
            ("above-code", "", "\necho $count\n"),
            ("between-functions", "", "\n\nfn later() {\n  echo 'later'\n}\n"),
            ("in-function", "fn outer() {\n  ", "\n}\n"),
            ("in-method", "type Box {\n  width: number\n\n  fn area() {\n    ", "\n  }\n}\n"),
            ("in-component-method", "import KScript.Web\n\ntype Card extends Component {\n  title: string = 'Hi'\n\n  fn shout() {\n    ", "\n  }\n}\n"),
            ("in-extension-method", "extend string {\n  fn shout() {\n    ", "\n  }\n}\n"),
        };

        private static EditorScenario Script(string id, string body, EditorCheck check) => new EditorScenario(id, File, null, Before + body + "\n", check);

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string block, string head) in Heads)
            {
                foreach ((string place, string before, string after) in Places)
                {
                    foreach ((string spacing, string typed, string trigger) in Spacings)
                    {
                        string id = $"opening-brace-{block}-{place}-{spacing}";
                        yield return Script($"{id}-open", before + head + typed + "‸" + after, ShowsNothingAfterTyping(trigger));
                        yield return Script($"{id}-closed", before + head + typed + "‸}" + after, ShowsNothingAfterTyping(trigger));
                    }
                }

                // Asked for, or once a word starts, the statements are there (a match holds arms instead).
                if (block.StartsWith("match", StringComparison.Ordinal)) continue;
                yield return Script($"opening-brace-{block}-ctrl-space", head + " ‸}", ShowsAfterTyping(null, "echo"));
                yield return Script($"opening-brace-{block}-word", head + " e‸}", ShowsAfterTyping(null, "echo"));
                yield return Script($"opening-brace-{block}-new-line", head + "\n  e‸\n}", ShowsAfterTyping(null, "echo"));
            }

            // A block that holds only certain children suggests just those: a collection holds items.
            foreach ((string spacing, string indent) in new[] { ("none", ""), ("one", " "), ("two", "  "), ("tab", "\t") })
            {
                string body = $"collection(name: fruit) {{\n{indent}item(key: 'onion', value: 1)\n{indent}";
                yield return Script($"collection-only-items-word-{spacing}", body + "i‸\n}", ShowsOnly(null, "item"));
                yield return Script($"collection-only-items-blank-{spacing}", body + "‸\n}", ShowsOnly(null, "item"));
                yield return Script($"collection-opening-brace-{spacing}", $"collection(name: fruit) {{{indent}‸}}", ShowsNothingAfterTyping(indent.Length == 0 ? "{" : " "));
            }

            // A brace that isn't a block's still suggests: the expression inside { } in double quotes.
            yield return Script("opening-brace-interpolation", "echo \"Total: {‸}\"", ShowsAfterTyping("{", "$count"));
        }
    }
}

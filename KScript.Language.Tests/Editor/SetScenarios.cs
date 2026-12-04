using KScript.Language.Features;
using KScript.Syntax;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// Sets as VS Code shows them: a list made a set with <c>as set</c>, <c>$seen: set = []</c> and
    /// <c>set(of: string)</c>; the set's methods after <c>-&gt;</c>, its hover, what <c>+</c> and <c>-</c> take, and a
    /// mistyped item type, at every caret position and in every spacing.
    /// </summary>
    public static class SetScenarios
    {
        private const string File = "lib/scratch.kscript";
        private const string Colours = "$colours = ['red', 'green', 'red'] as set\n";

        /// <summary>The ways the space around an operator or inside a call's brackets is written.</summary>
        private static readonly (string Name, string Before, string After)[] Spacings =
        {
            ("tight", "", ""),
            ("spaced", " ", " "),
            ("wide", "   ", "   "),
            ("tab", "\t", "\t"),
            ("space-before", " ", ""),
            ("space-after", "", " "),
        };

        private static EditorScenario Script(string id, string body, EditorCheck check) => new EditorScenario(id, File, null, Colours + body + "\n", check);

        /// <summary>Each caret position in <paramref name="text"/> marked with |, as a separate case.</summary>
        private static IEnumerable<(int Index, string Text)> Carets(string text)
        {
            string[] parts = text.Split('|');
            for (int i = 1; i < parts.Length; i++)
                yield return (i, string.Concat(parts.Take(i)) + "‸" + string.Concat(parts.Skip(i)));
        }

        public static IEnumerable<EditorScenario> All()
        {
            // The set's own methods, and none a list has that a set doesn't.
            yield return Script("set-methods-after-arrow", "echo $colours->‸",
                Expect.All(Expect.ShowsAfterTyping(">", "add", "contains", "count", "difference", "intersect", "is_subset", "overlaps", "remove", "union", "filter", "sort"),
                    Expect.CompletesNone("push", "slice", "insert", "pop", "unique")));
            yield return Script("set-methods-after-arrow-spaced", "echo $colours ->‸", Expect.ShowsAfterTyping(">", "difference", "union"));
            yield return Script("set-methods-in-brackets", "echo ($colours - ['red'])->‸", Expect.ShowsAfterTyping(">", "difference", "is_subset"));
            yield return Script("set-methods-filtered", "echo $colours->diff‸", Expect.ShowsFirst("f", "difference"));
            yield return Script("set-methods-filtered-subset", "echo $colours->is_s‸", Expect.ShowsFirst("s", "is_subset"));
            yield return Script("set-sort-is-a-list", "echo $colours->sort()->‸", Expect.All(Expect.ShowsAfterTyping(">", "push", "slice"), Expect.CompletesNone("is_subset")));
            yield return Script("set-filter-is-a-set", "echo $colours->filter(fn(colour) => $colour != 'red')->‸", Expect.ShowsAfterTyping(">", "is_subset", "overlaps"));
            yield return Script("set-declared-methods", "$seen: set = []\necho $seen->‸", Expect.ShowsAfterTyping(">", "add", "overlaps"));
            yield return Script("set-typed-methods", "$seen: set(of: string) = []\necho $seen->‸", Expect.ShowsAfterTyping(">", "add", "overlaps"));

            // Hovers name the set and its items' type.
            yield return Script("set-hover-cast", "echo $col‸ours", Expect.Hovers("set(of: string)"));
            yield return Script("set-hover-declared", "$seen: set(of: int) = []\necho $se‸en", Expect.Hovers("set(of: int)"));
            yield return Script("set-hover-plain", "$seen: set = []\necho $se‸en", Expect.Hovers("set"));
            yield return Script("set-hover-loop-item", "for colour in $colours {\n  echo $col‸our\n}", Expect.Hovers("string"));
            yield return Script("set-hover-difference", "$left = $colours - ['red']\necho $le‸ft", Expect.Hovers("set(of: string)"));
            yield return Script("set-hover-method", "echo $colours->is_sub‸set(of: ['red'])", Expect.Hovers("True when every item is also in of"));

            foreach ((string spacing, string before, string after) in Spacings)
            {
                // + and - take a set or a list on the right, at every caret position.
                foreach ((int at, string text) in Carets($"echo |$colours|{before}-{after}|['red']|"))
                    yield return Script($"set-minus-list-{spacing}-{at}", text, Expect.ReportsNothing());
                foreach ((int at, string text) in Carets($"echo |$colours|{before}+{after}|$colours|"))
                    yield return Script($"set-plus-set-{spacing}-{at}", text, Expect.ReportsNothing());
                foreach ((int at, string text) in Carets($"$seen: set = []\n$seen{before}+={after}|'blue'|\necho $seen->count()"))
                    yield return Script($"set-plus-equals-item-{spacing}-{at}", text, Expect.ReportsNoErrors());

                // ... but not one item: that is ->add() or +=.
                foreach ((int at, string text) in Carets($"echo $colours{before}-{after}|'re|d'|"))
                    yield return Script($"set-minus-item-{spacing}-{at}", text, Expect.All(
                        Expect.Reports("KS5005", DiagnosticSeverity.Warning, "A set takes away a set or a list with '-': $tags - ['old']. To take away one item, use ->remove(item) or -=."),
                        Expect.ReportsCount(1)));
                foreach ((int at, string text) in Carets($"echo $colours{before}+{after}|4|2|"))
                    yield return Script($"set-plus-number-{spacing}-{at}", text, Expect.All(
                        Expect.Reports("KS5005", DiagnosticSeverity.Warning, "A set adds a set or a list with '+': $tags + ['new']. To add one item, use ->add(item) or +=."),
                        Expect.ReportsCount(1)));

                // set(of: T) in every spacing: a known item type is fine, a typo is named.
                string of = $"set({before}of{before}:{after}";
                yield return new EditorScenario($"set-of-type-{spacing}", File, null, $"$seen: {of}string{after}) = ['a']‸\necho $seen\n", Expect.ReportsNothing());
                yield return new EditorScenario($"set-of-param-{spacing}", File, null, $"fn shared(left: {of}string{after}), right: {of}string{after})) => $left->intersect($right)‸\necho @shared(['a'] as set, ['a'] as set)\n", Expect.ReportsNothing());
                foreach ((int at, string text) in Carets($"$seen: {of}|Str|nig|{after}) = []\necho $seen"))
                    yield return new EditorScenario($"set-of-typo-{spacing}-{at}", File, null, text + "\n",
                        Expect.Reports("KS3006", DiagnosticSeverity.Error, "Unknown type 'Strnig'. Did you mean string?"));

                // Named arguments and flags are offered inside the brackets.
                yield return Script($"set-difference-flag-{spacing}", $"echo $colours->difference({before}['red'],{after}‸{before})", Expect.Completes("symmetric"));
                yield return Script($"set-is-subset-args-{spacing}", $"echo $colours->is_subset({before}‸{after})", Expect.Completes("of:"));
            }

            // A field typed as a set fills from a list.
            const string Post = "type Post {\n  title: string\n  tags: set(of: string) = []\n}\n\n$post = Post({ title: 'Hi', tags: ['news'] })\n";
            yield return new EditorScenario("set-of-field", File, null, Post + "echo $post.tags->is_subset(of: ['news', 'tech'])‸\n", Expect.ReportsNothing());
            yield return new EditorScenario("set-of-field-methods", File, null, Post + "echo $post.tags->‸\n", Expect.ShowsAfterTyping(">", "is_subset", "union"));
        }
    }
}

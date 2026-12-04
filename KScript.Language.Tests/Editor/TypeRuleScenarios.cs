using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// Type rules the editor checks before a script runs: type parameters (<c>fn first&lt;T&gt;(items: T[]): T</c>) are
    /// known types inside their function, fill in what a call returns, and take one type per call; a record of one type
    /// where another is declared; and an item of a typed list.
    /// </summary>
    public static class TypeRuleScenarios
    {
        private const string File = "lib/scratch.kscript";

        private const string Generic = "fn first<T>(items: T[]): T {\n  return $items[0]\n}\n\nfn same<T>(a: T, b: T): bool => $a == $b\n\n";

        private const string Records = "type Post {\n  title: string\n}\n\ntype Comment {\n  body: string\n}\n\nfn headline(post: Post): string => $post.title\n\n";

        private static EditorScenario Script(string id, string body, EditorCheck check) =>
            new EditorScenario(id, File, null, body.Contains('‸') ? body : body + "‸\n", check);

        public static IEnumerable<EditorScenario> All()
        {
            // Type parameters.
            yield return Script("generic-declaration-is-clean", Generic + "echo @first([1])\necho @same(1, 2)\n", ReportsNothing());
            yield return Script("generic-xml-attribute-is-clean", Generic.Replace("fn first<T>(items: T[]): T", "fn first<T, U>(items: T[], other: U?): T") + "echo @first([1])\n", DoesNotReport("KS3006"));
            yield return Script("generic-result-number", Generic + "$n = @first([1, 2])\necho $n->upper()‸\n",
                Reports("KS5005", DiagnosticSeverity.Warning, "->upper() works on strings, but this value is a number"));
            yield return Script("generic-result-text", Generic + "$s = @first(['a'])\necho $s->upper()\n", DoesNotReport("KS5005"));
            yield return Script("generic-result-completes", Generic + "$s = @first(['a'])\necho $s->‸\n", ShowsAfterTyping(">", "upper", "trim"));
            yield return Script("generic-one-type", Generic + "echo @same(1, 'x'‸)\n",
                Reports("KS5005", DiagnosticSeverity.Error, "@same() takes one type for T: 'a' is a number, so 'b' must be too, but this is text."));
            yield return Script("generic-one-type-by-name", Generic + "echo @same(b: 'x', a: 1‸)\n",
                Reports("KS5005", DiagnosticSeverity.Error, "@same() takes one type for T: 'b' is text, so 'a' must be too, but this is a number."));
            yield return Script("generic-null-fits", Generic + "echo @same(1, null)\n", DoesNotReport("KS5005"));
            yield return Script("generic-outside-is-unknown", Generic + "$x: T = 1‸\necho $x\n", Reports("KS3006", DiagnosticSeverity.Error, "Unknown type 'T'"));

            // A record of the wrong type.
            yield return Script("record-wrong-argument", Records + "echo @headline(Comment(body: 'hi')‸)\n",
                Reports("KS5005", DiagnosticSeverity.Error, "The 'post' argument needs Post, but this value is a Comment, which has no title field."));
            yield return Script("record-wrong-variable", Records + "$post: Post = Comment(body: 'hi')‸\necho $post\n",
                Reports("KS5012", DiagnosticSeverity.Error, "$post is declared Post, but this value is a Comment, which has no title field."));
            yield return Script("record-wrong-result", Records + "fn latest(): Post {\n  return Comment(body: 'hi')‸\n}\necho @latest()\n",
                Reports("KS5005", DiagnosticSeverity.Error, "This function returns Post, but this value is a Comment, which has no title field."));
            yield return Script("record-right-type", Records + "echo @headline(Post(title: 'hi'))\n", DoesNotReport("KS5005"));

            // An item of a typed list.
            yield return Script("typed-list-item-wrong", "$scores: int[] = [90, 72]\n$scores[1] = 'high'‸\necho $scores\n",
                Reports("KS5012", DiagnosticSeverity.Error, "This value must be an int, but got the string 'high'."));
            yield return Script("typed-list-item-right", "$scores: int[] = [90, 72]\n$scores[1] = 75\necho $scores\n", ReportsNothing());
            yield return Script("untyped-list-item", "$scores = [90, 72]\n$scores[1] = 'high'\necho $scores\n", ReportsNothing());
        }
    }
}

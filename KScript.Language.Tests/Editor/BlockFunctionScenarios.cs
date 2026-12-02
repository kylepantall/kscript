using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// Block functions, <c>$nums->map(fn(n) { ... })</c>: a callback whose body is statements. In every spacing of its
    /// head (<c>fn(n){</c>, <c>fn( n ) {</c>, a tab before the brace...), the editor must report nothing, type the
    /// parameter from the call (a number, as <c>fn(n) =&gt;</c> does), suggest its methods and variables inside the
    /// block, and report mistakes inside the block where they are, as VS Code shows them.
    /// </summary>
    public static class BlockFunctionScenarios
    {
        private const string File = "lib/scratch.kscript";
        private const string Prices = "$prices = [3, 7, 12]\n";

        /// <summary>The ways the head of a block function is written: a name, then the text from fn to the {.</summary>
        public static readonly (string Name, string Head)[] Heads =
        {
            ("tight", "fn(price){"),
            ("spaced", "fn(price) {"),
            ("inside-spaces", "fn( price ) {"),
            ("space-after-fn", "fn (price) {"),
            ("wide", "fn(price)    {"),
            ("tab", "fn(price)\t{"),
        };

        private static EditorScenario Script(string id, string body, EditorCheck check) => new EditorScenario(id, File, null, Prices + body + "\n", check);

        /// <summary>A block function in ->map(), with the caret marked inside its body.</summary>
        private static string InMap(string head, string body) => $"$with_tax = $prices->map({head}\n  {body}\n  return $taxed\n}})\necho $with_tax";

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string spacing, string head) in Heads)
            {
                string id = "block-fn-" + spacing;
                yield return Script($"{id}-clean", InMap(head, "$taxed = $price * 1.2‸"), ReportsNothing());
                yield return Script($"{id}-hover-parameter", InMap(head, "$taxed = $pri‸ce * 1.2"), Hovers("param $price: number"));
                yield return Script($"{id}-methods", InMap(head, "$taxed = $price->‸"), ShowsAfterTyping(">", "round", "abs"));
                yield return Script($"{id}-variables", InMap(head, "$taxed = $‸"), ShowsAfterTyping("$", "price", "prices"));
                yield return Script($"{id}-after-operator", InMap(head, "$taxed = $price * ‸"), ShowsAfterTyping(" ", "$price", "$prices"));
                yield return Script($"{id}-local-variable", InMap(head, "$taxed = $price * 1.2\n  echo $tax‸ed"), Hovers("$taxed: number"));
                yield return Script($"{id}-error-inside", InMap(head, "$taxed = $price * 1.2\n  echo $nope‸"), Reports("KS4001", DiagnosticSeverity.Error));
                yield return Script($"{id}-parameter-count",
                    $"$total = $prices->reduce({head}‸\n  return $price\n}}, 0)\necho $total",
                    Reports("KS5005", DiagnosticSeverity.Error, "so it needs at least 2, but this one takes 1 parameter."));
            }

            // Where the block sits: two parameters, a filter in an if, a nested block, and each() as a statement.
            yield return Script("block-fn-two-parameters", "$total = $prices->reduce(fn(sum, price) {\n  return $sum + $pri‸ce\n}, 0)\necho $total", Hovers("param $price: number"));
            yield return Script("block-fn-in-if-head", "if $prices->any(fn(price) {\n  return $price > 10‸\n}) {\n  echo 'dear'\n}", ReportsNothing());
            yield return Script("block-fn-each-statement", "$prices->each(fn(price) {\n  echo $pri‸ce\n})", Hovers("param $price: number"));
            yield return Script("block-fn-nested", "$rows = [[1, 2], [3]]\n$sums = $rows->map(fn(row) {\n  return $row->map(fn(cell) {\n    return $ce‸ll * 2\n  })\n})\necho $sums", Hovers("param $cell: number"));
            yield return Script("block-fn-statement-keywords", InMap("fn(price) {", "$taxed = $price\n  i‸"), ShowsAfterTyping(null, "if"));
            yield return Script("block-fn-local-not-outside", InMap("fn(price) {", "$taxed = $price") + "\necho $tax‸ed", Reports("KS4001", DiagnosticSeverity.Error));
            yield return Script("block-fn-unused-parameter", "$prices->each(fn(pri‸ce) {\n  echo 'hi'\n})", Reports("KS6004", DiagnosticSeverity.Warning));
            yield return Script("block-fn-map-result-typed", "wi‸th_tax = $prices->map(fn(price) {\n  return $price * 1.2\n})", Hints(": number[]"));
            yield return Script("block-fn-map-result-typed-text", "la‸bels = $prices->map(fn(price) {\n  $label = \"£{ $price }\"\n  return $label\n})", Hints(": string[]"));
            yield return Script("block-fn-signature-inside", InMap("fn(price) {", "$taxed = $price->round(‸)"), SignatureShows("->round("));
            yield return Script("block-fn-colours-dont-overlap", InMap("fn(price) {", "$taxed = $price * 1.2‸"), TokensDoNotOverlap());
            yield return Script("block-fn-unclosed", "$doubled = $prices->map(fn(price) {‸\n  return $price * 2\n", ReportsError());
            yield return new EditorScenario("block-fn-xml-is-an-error", "lib/scratch.ks.xml", null,
                "<kscript>\n  <let name=\"prices\" value=\"[3, 7]\" />\n  <echo>{ $prices->map(fn(price) { return $price }‸) }</echo>\n</kscript>\n",
                ReportsError("A fn block { } holds statements"));
        }
    }
}

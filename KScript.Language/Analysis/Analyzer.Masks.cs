using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        /// <summary>
        /// ->shapes() on a grid: a built-in shape (square, rectangle, line, circle) has no layout of its own, so of: must
        /// say which cells make it. A list of points needs no of:, as every point counts. The run reports the same.
        /// </summary>
        private void CheckShapesCall(MethodCallNode m, TypeShape receiver, ExpressionRegion region)
        {
            if (m.Name != "shapes" || receiver.Type != KType.List || receiver.Element?.Type != KType.List || m.ArgumentList == null) return;
            IReadOnlyList<ArgumentNode> args = m.Arguments;
            ArgumentNode shape = args.FirstOrDefault(a => a.Name == null && a.Value is IdentifierNode { Name: "square" or "rectangle" or "line" or "circle" });
            if (shape == null || args.Any(a => a.Name == "of")) return;
            string name = shape.Value is IdentifierNode word ? word.Name : "the shape";
            int after = region.Source.ToSource(args.Last(a => a.Name == null && a.Value is IdentifierNode { Name: "square" or "rectangle" or "line" or "circle" }).Value.Span.End);
            Report(region.Source.ToSource(shape.Value.Span), DiagnosticSeverity.Error, DiagnosticCodes.MissingAttribute,
                $"Say which cells of the grid make the {name}: ->shapes({name}, of: '#'). A grid's cells can hold anything, so there's no default.",
                new[] { new QuickFix("Add of:", new TextChange(new TextSpan(after, 0), ", of: '#'")) });
        }

        /// <summary>
        /// A mask is a type with a layout and symbols. Every character of the layout means only what symbols says, so a
        /// character symbols doesn't list is an error where the layout is written, as it is when the mask is used.
        /// </summary>
        private void CheckMaskLayout(MarkupElement type)
        {
            MarkupElement Field(string name) => type.ChildElements.FirstOrDefault(f => IsKScriptElementName(f, "field") && f.GetAttributeValue("name")?.Trim().TrimEnd('?') == name);
            if (Field("layout")?.GetAttribute("default") is not { Value: not null } layout || Field("symbols")?.GetAttribute("default") is not { Value: not null } symbols) return;
            if (ExpressionParser.ParseExpression(layout.ValueText) is not { Success: true, Root: LiteralNode { Kind: LiteralKind.String, Template: null } text }) return;
            if (ExpressionParser.ParseExpression(symbols.ValueText) is not { Success: true, Root: MapNode map }) return;
            var known = new HashSet<string>(map.Entries.Select(e => e.Key), StringComparer.Ordinal);
            var missing = text.Value.Replace("\r\n", "\n").Trim('\n').Split('\n')
                .SelectMany(line => System.Globalization.StringInfo.GetTextElementEnumerator(line) is var walk ? Elements(walk) : Enumerable.Empty<string>())
                .Distinct().Where(symbol => !known.Contains(symbol)).ToList();
            TextSpan whole = TrimmedSpan(layout.Value);
            string written = result.Source.Text.Substring(whole.Start, whole.Length);
            int body = written.IndexOf('\n') + 1;
            foreach (string symbol in missing)
            {
                // Where the character first appears in the layout, after the fence's own line (```text).
                int at = body > 0 ? written.IndexOf(symbol, body, StringComparison.Ordinal) : -1;
                TextSpan span = at < 0 ? whole : new TextSpan(whole.Start + at, symbol.Length);
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    $"The mask's layout has '{symbol}', but its symbols don't say what it matches. Add it to symbols, such as '{symbol}': null for anything.");
            }

            static IEnumerable<string> Elements(System.Globalization.TextElementEnumerator walk)
            {
                while (walk.MoveNext()) yield return walk.GetTextElement();
            }
        }
    }
}

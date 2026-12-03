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
            if (m.Name != "shapes" || receiver.Type != KType.List || m.ArgumentList == null) return;
            IReadOnlyList<ArgumentNode> args = m.Arguments;
            if (args.FirstOrDefault(a => a.Name == "like") is ArgumentNode like) CheckMasksNamed(like.Value, region, "like:");
            if (receiver.Element?.Type != KType.List) return;
            ArgumentNode shape = args.FirstOrDefault(a => a.Name == null && a.Value is IdentifierNode { Name: "square" or "rectangle" or "line" or "circle" });
            if (shape == null || args.Any(a => a.Name == "of")) return;
            string name = shape.Value is IdentifierNode word ? word.Name : "the shape";
            int after = region.Source.ToSource(args.Last(a => a.Name == null && a.Value is IdentifierNode { Name: "square" or "rectangle" or "line" or "circle" }).Value.Span.End);
            Report(region.Source.ToSource(shape.Value.Span), DiagnosticSeverity.Error, DiagnosticCodes.MissingAttribute,
                $"Say which cells of the grid make the {name}: ->shapes({name}, of: '#'). A grid's cells can hold anything, so there's no default.",
                new[] { new QuickFix("Add of:", new TextChange(new TextSpan(after, 0), ", of: '#'")) });
        }

        /// <summary>
        /// like: Tree, and an argument for a Mask parameter, name a type that must extend Mask; a type of this file that doesn't gets a fix that adds it.
        /// </summary>
        private void CheckMasksNamed(ExprNode value, ExpressionRegion region, string taker)
        {
            IEnumerable<ExprNode> named = value is ListNode list ? list.Items : new[] { value };
            foreach (IdentifierNode id in named.OfType<IdentifierNode>())
            {
                int at = region.Source.ToSource(id.Span.Start);
                if (result.RootScope.Innermost(at).Lookup(id.Name, at) is not { DeclaringElement: { Name: "type" } type } symbol) continue;
                if (MaskContract.IsMaskType(type)) continue;
                QuickFix[] fixes = symbol.SourcePath == null && type.GetAttribute("name") is { Value: not null } name && type.GetAttribute("extends") == null
                    ? new[] { new QuickFix($"Make {id.Name} extend Mask", new TextChange(new TextSpan(name.Value.SourceSpan.End, 0), " extends " + MaskContract.Contract)) }
                    : Array.Empty<QuickFix>();
                Report(region.Source.ToSource(id.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, MaskContract.NotAMask("the type " + id.Name, taker), fixes);
            }
        }

        /// <summary>
        /// A mask is a type that extends Mask, with a layout and symbols. Every character of the layout means only what symbols says, so a
        /// character symbols doesn't list is an error where the layout is written, as it is when the mask is used.
        /// </summary>
        private void CheckMaskLayout(MarkupElement type)
        {
            if (MaskDeclaration.Read(type, result.Source.Text) is not { Symbols: not null } mask) return;
            foreach (string symbol in mask.Unmapped)
            {
                // Where the character first appears in the layout.
                TextSpan span = mask.FirstCell(symbol)?.Span ?? mask.LayoutSpan;
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, MaskContract.Unmapped(symbol));
            }
        }
    }
}

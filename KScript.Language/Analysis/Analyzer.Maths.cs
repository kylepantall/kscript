using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>Style checks on maths that has a cleaner operator.</summary>
    public sealed partial class Analyzer
    {
        /// <summary>
        /// KS6021: <c>($hour + 24) % 24</c> and <c>(($hour % 24) + 24) % 24</c> are the old ways of wrapping a number
        /// round, which <c>$hour %% 24</c> does in one step (and for numbers below -24 too).
        /// </summary>
        private void CheckWrapAround(BinaryNode binary, ExpressionRegion region)
        {
            if (binary.Operator != "%" || binary.Left is not BinaryNode { Operator: "+" } sum) return;
            string text = region.Source.Value;
            string Written(ExprNode node) => text.Substring(node.Span.Start, node.Span.Length);
            static string Squeezed(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));
            string divisor = Written(binary.Right);
            if (Squeezed(Written(sum.Right)) != Squeezed(divisor)) return;
            ExprNode wrapped = sum.Left is BinaryNode { Operator: "%" } inner && Squeezed(Written(inner.Right)) == Squeezed(divisor) ? inner.Left : sum.Left;

            // The brackets round the sum belong to what is replaced.
            int start = binary.Span.Start;
            int open = start - 1;
            while (open >= 0 && char.IsWhiteSpace(text[open])) open--;
            if (open >= 0 && text[open] == '(' && InBrackets(sum, region)) start = open;
            TextSpan whole = region.Source.ToSource(TextSpan.FromBounds(start, binary.Span.End));
            string fix = Written(wrapped) + " %% " + divisor;
            Report(whole, DiagnosticSeverity.Warning, DiagnosticCodes.PreferWrapAround,
                $"Write {fix}: %% wraps round like a clock, so adding {divisor} first isn't needed.",
                new[] { new QuickFix("Use %%", new TextChange(whole, fix)) });
        }
    }
}

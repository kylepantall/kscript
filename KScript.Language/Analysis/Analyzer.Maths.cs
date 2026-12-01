using System.Text.RegularExpressions;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>Style checks on maths that has a cleaner operator.</summary>
    public sealed partial class Analyzer
    {
        /// <summary>A comment that is only a number or a variable: what <c>$minutes // 60</c> leaves.</summary>
        private static readonly Regex LoneOperand = new(@"^[ \t]?(\$?[A-Za-z_]\w*|\d+(?:\.\d+)?)[ \t]*$", RegexOptions.CultureInvariant);

        /// <summary>
        /// KS6022: <c>hours = $minutes // $per_hour</c> looks like whole-number division, but <c>//</c> starts a comment,
        /// so <c>$per_hour</c> is never used. The warning comes when a comment straight after a value holds only a
        /// variable, or only a number written tight against the slashes (<c>$minutes //60</c>, <c>$minutes//60</c>). A
        /// spaced number (<c>// 35</c>) is how a comment shows a value, so it is left alone. The fix writes <c>~/</c>.
        /// </summary>
        private void CheckCommentedDivision()
        {
            if (!IsCodeFile) return;
            string text = source.Text;
            foreach (MarkupComment comment in result.Markup.DescendantNodes().OfType<MarkupComment>())
            {
                int at = comment.Span.Start;
                if (comment.IsBlock || at + 2 > text.Length || string.CompareOrdinal(text, at, "//", 0, 2) != 0 || (at + 2 < text.Length && text[at + 2] == '/')) continue;
                int end = text.IndexOf('\n', at);
                string after = text.Substring(at + 2, (end < 0 ? text.Length : end) - at - 2).TrimEnd('\r');
                if (LoneOperand.Match(after) is not { Success: true } lone) continue;
                bool tight = at == 0 || !char.IsWhiteSpace(text[at - 1]) || !(after.Length > 0 && after[0] is ' ' or '\t');
                if (!lone.Groups[1].Value.StartsWith('$') && !tight) continue;
                // The value before: a name, a number or a closing bracket, at most one space away, on the same line.
                int before = at - 1;
                if (before >= 0 && text[before] is ' ' or '\t') before--;
                if (before < 0 || !(char.IsLetterOrDigit(text[before]) || text[before] is '_' or ')' or ']')) continue;
                int lineStart = text.LastIndexOf('\n', before) + 1;
                if (!text.AsSpan(lineStart, before + 1 - lineStart).Contains('=') && !text.AsSpan(lineStart, before + 1 - lineStart).TrimStart().StartsWith("echo ", StringComparison.Ordinal)
                    && !text.AsSpan(lineStart, before + 1 - lineStart).TrimStart().StartsWith("return ", StringComparison.Ordinal)) continue;
                TextSpan slashes = new TextSpan(at, 2);
                Report(slashes, DiagnosticSeverity.Warning, DiagnosticCodes.CommentedDivision,
                    $"// starts a comment, so {after.Trim()} is never used. Whole-number division is ~/.",
                    new[] { new QuickFix("Use ~/ for whole-number division", new TextChange(slashes, "~/")) });
            }
        }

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

using KScript.Language.Analysis;
using KScript.Syntax.Grammar;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    /// <summary>
    /// Completion straight after a maths operator, a comparison, == or ?? (<c>$minutes + ‸</c>): the variables, those of
    /// the left side's type first (numbers when that isn't known), as VS Code shows them after the space. Ctrl+Space
    /// there also lists commands and keywords.
    /// </summary>
    public sealed partial class LanguageService
    {
        private static readonly HashSet<string> NumberTypes = new(StringComparer.Ordinal) { "number", "int", "float" };

        private List<CompletionItem> AfterOperatorCompletions(DocumentAnalysis analysis, int offset, string trigger)
        {
            string text = analysis.Source.Text;
            int at = offset;
            while (at > 0 && text[at - 1] is ' ' or '\t') at--;
            // Straight after the operator only Ctrl+Space asks (typing + isn't a trigger); a space or tab asks too.
            if (at == offset ? trigger != null : trigger is not (null or " ")) return null;
            string op = OperatorTable.Symbols.FirstOrDefault(s => s.Length <= at && string.CompareOrdinal(text, at - s.Length, s, 0, s.Length) == 0);
            if (OperatorTable.Find(op) is not { } info || !(info.Kind is OperatorKind.Arithmetic or OperatorKind.Comparison or OperatorKind.Equality || op == "??")) return null;
            int opStart = at - op.Length;
            ExpressionRegion region = analysis.InnermostRegion(r => r.SourceSpan.Start <= opStart && opStart < r.SourceSpan.End, opStart);
            if (region == null || !IsOperatorToken(region, region.Source.FromSource(opStart), op)) return null;
            TextSpan replace = new TextSpan(offset, 0);
            List<CompletionItem> items = trigger == null
                ? ExpressionStartCompletions(analysis, offset, replace, template: false)
                : VariableCompletions(analysis, offset, replace, withSigil: true).Where(i => i.Kind is CompletionKind.Variable or CompletionKind.Parameter or CompletionKind.Constant).ToList();
            if (info.Kind == OperatorKind.Equality || op == "??") return items;
            string left = LeftOperandType(analysis, text, opStart);
            bool Fits(CompletionItem i) => i.Kind is CompletionKind.Variable or CompletionKind.Parameter or CompletionKind.Constant
                && (left != null ? i.Detail == left : NumberTypes.Contains(i.Detail ?? string.Empty));
            return items.Select(i => new CompletionItem
            {
                Label = i.Label, Kind = i.Kind, Detail = i.Detail, Documentation = i.Documentation, IsSnippet = i.IsSnippet,
                InsertText = i.InsertText, ReplaceSpan = i.ReplaceSpan, FilterText = i.FilterText, Deprecated = i.Deprecated,
                SuggestAgain = i.SuggestAgain, ShowsSignature = i.ShowsSignature, AdditionalEdits = i.AdditionalEdits,
                SortText = (Fits(i) ? "0" : "1") + (i.SortText ?? i.Label),
            }).ToList();
        }

        /// <summary>True when the lexer reads <paramref name="op"/> at <paramref name="index"/>: not text inside a string or a comment.</summary>
        private static bool IsOperatorToken(ExpressionRegion region, int index, string op) =>
            region.CodeSpans.Any(code => code.Start <= index && index < code.End
                && KScript.Syntax.Lexer.Tokenize(region.Source.Value, code.Start, Math.Min(code.End, region.Source.Value.Length))
                    .Any(t => t.Span.Start == index && t.Kind == KScript.Syntax.TokenKind.Punctuation && t.Text == op));

        /// <summary>The type of a <c>$name</c> written just before the operator, as completion shows it; null otherwise.</summary>
        private static string LeftOperandType(DocumentAnalysis analysis, string text, int opStart)
        {
            int end = opStart;
            while (end > 0 && text[end - 1] is ' ' or '\t') end--;
            int start = end;
            while (start > 0 && KScript.Syntax.Lexer.IsIdentChar(text[start - 1])) start--;
            if (start == end || start == 0 || text[start - 1] != '$') return null;
            Symbol symbol = analysis.ScopeAt(opStart).Lookup(text.Substring(start, end - start), opStart);
            return symbol?.Shape.Display();
        }
    }
}

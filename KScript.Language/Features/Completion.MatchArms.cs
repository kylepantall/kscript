using KScript.Language.Analysis;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    public sealed partial class LanguageService
    {
        /// <summary>
        /// A new arm in <c>match $post.status { ‸ }</c> when what is matched can only be some words (an enum, a word
        /// union): each word not matched yet, written <c>'draft' =&gt; </c>. Null anywhere else.
        /// </summary>
        private List<CompletionItem> MatchArmCompletions(DocumentAnalysis analysis, int offset)
        {
            if (analysis.RegionAt(offset) is not ExpressionRegion region) return null;
            int index = region.Source.FromSource(offset);
            if (index < 0) return null;
            string text = region.Source.Value;
            // At the start of an arm: only spaces, and the word or quote being typed, since the line began.
            int wordStart = WordStart(text, index);
            int quote = wordStart > 0 && text[wordStart - 1] is '\'' or '"' ? 1 : 0;
            int lineStart = text.LastIndexOf('\n', Math.Max(0, wordStart - quote - 1)) + 1;
            if (lineStart == 0 || lineStart > wordStart - quote || text.Substring(lineStart, wordStart - quote - lineStart).Trim().Length > 0) return null;
            MatchNode match = region.Nodes.SelectMany(n => n.DescendantsAndSelf()).OfType<MatchNode>()
                .Where(m => m.Subject != null && m.Subject.Span.End < lineStart && m.Span.Start < index && (index < m.Span.End || m.Span.End == text.Length))
                .OrderBy(m => m.Span.Length).FirstOrDefault();
            if (match == null || InferAt(analysis, region, match.Subject) is not { ValueChoices: { Count: > 0 } choices }) return null;
            var used = match.Arms.SelectMany(a => a.Patterns).OfType<LiteralNode>().Where(l => !(l.Span.Start <= index && index <= l.Span.End))
                .Select(l => l.Value).ToHashSet(StringComparer.Ordinal);
            int end = index;
            while (end < text.Length && Lexer.IsIdentChar(text[end])) end++;
            if (quote == 1 && end < text.Length && text[end] == text[wordStart - 1]) end++;
            TextSpan replace = region.Source.ToSource(TextSpan.FromBounds(wordStart - quote, end));
            return choices.Where(c => !used.Contains(c)).Select((c, i) => new CompletionItem
            {
                Label = c,
                Kind = CompletionKind.Value,
                Detail = "match arm",
                InsertText = "'" + c + "' => ",
                FilterText = (quote == 1 ? text[wordStart - 1].ToString() : string.Empty) + c,
                ReplaceSpan = replace,
                SortText = "000" + i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture),
            }).ToList();
        }
    }
}

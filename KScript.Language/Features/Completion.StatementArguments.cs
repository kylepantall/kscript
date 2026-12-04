using System.Text.RegularExpressions;
using KScript.Language.Analysis;
using KScript.Language.Catalog;
using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    public sealed partial class LanguageService
    {
        private static readonly Regex WrittenArgument = new Regex(@"[(,]\s*([A-Za-z_]\w*)\s*:", RegexOptions.CultureInvariant);

        /// <summary>
        /// <c>locale(‸</c> and <c>locale(set: 'fr', ‸</c> as a statement in an XML &lt;do&gt;: the arguments of the element
        /// it names (see <see cref="KScript.Syntax.Markup.StatementElements"/>), as the same line offers in a .kscript
        /// file. Null anywhere else.
        /// </summary>
        private List<CompletionItem> StatementArgumentCompletions(DocumentAnalysis analysis, int offset)
        {
            if (analysis.Markup.Syntax == SourceSyntax.Code || analysis.RegionAt(offset) is not { Kind: RegionKind.Statements } region) return null;
            int index = region.Source.FromSource(offset);
            if (index < 0) return null;
            string text = region.Source.Value;

            // The caret is where an argument's name goes: just after ( or a comma, perhaps partly typed.
            int start = index;
            while (start > 0 && Lexer.IsIdentChar(text[start - 1])) start--;
            int p = start;
            while (p > 0 && char.IsWhiteSpace(text[p - 1])) p--;
            if (p == 0 || text[p - 1] is not ('(' or ',')) return null;

            // The ( this argument list opened with.
            int depth = 0, open = -1;
            for (int i = p - 1; i >= 0; i--)
            {
                char ch = text[i];
                if (ch is ')' or ']' or '}') depth++;
                else if (ch is '(' or '[' or '{')
                {
                    if (depth == 0)
                    {
                        open = i;
                        break;
                    }
                    depth--;
                }
                else if (ch == ';' && depth == 0) return null;
            }
            if (open < 0 || text[open] != '(') return null;

            // The name before it starts a statement and names an element, not a function or value in scope.
            int nameStart = open;
            while (nameStart > 0 && Lexer.IsIdentChar(text[nameStart - 1])) nameStart--;
            if (nameStart == open || !char.IsLower(text[nameStart])) return null;
            int q = nameStart;
            while (q > 0 && text[q - 1] is ' ' or '\t') q--;
            if (q > 0 && text[q - 1] is not (';' or '\n' or '\r')) return null;
            string name = text.Substring(nameStart, open - nameStart);
            if (Catalog.GetElement(name) is not ElementInfo info
                || region.Scope?.Lookup(name, region.Source.ToSource(nameStart), includeMethods: true) != null) return null;

            // The arguments already written are left out.
            int close = open, level = 0;
            for (; close < text.Length; close++)
            {
                if (text[close] is '(' or '[' or '{') level++;
                else if (text[close] is ')' or ']' or '}' && --level == 0) break;
            }
            string written = text.Substring(open, Math.Min(close, text.Length - 1) - open + 1);
            HashSet<string> taken = WrittenArgument.Matches(written).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
            string typed = text.Substring(start, index - start);
            taken.Remove(typed);

            TextSpan replace = TextSpan.FromBounds(region.Source.ToSource(start), offset);
            return CodeStatementHelp.Options(info).Where(a => !taken.Contains(a.Name)).Select(a => new CompletionItem
            {
                Label = a.Name,
                Kind = CompletionKind.Attribute,
                Detail = (a.Required ? "required " : string.Empty) + KindLabel(a) + (a.Deprecated != null ? " (deprecated)" : string.Empty),
                Documentation = DeprecationLine(a.Deprecated, a.Name) + a.Description + OptionsLine(a),
                Deprecated = a.Deprecated != null,
                InsertText = ArgumentSnippets.Argument(a, 1),
                IsSnippet = true,
                SuggestAgain = ArgumentSnippets.SuggestsValues(a),
                ReplaceSpan = replace,
                SortText = (a.Deprecated != null ? "9" : a.Required ? "0" : "1") + a.Name,
            }).ToList();
        }
    }
}

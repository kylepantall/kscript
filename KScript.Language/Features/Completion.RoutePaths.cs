using KScript.Language.Analysis;
using KScript.Metadata;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    public sealed partial class LanguageService
    {
        /// <summary>
        /// A path parameter in a route (<c>Get(path: /posts/{‸}, to: @posts.show)</c>): the parameters of the function
        /// <c>to:</c> names that the path doesn't give yet. Null anywhere else.
        /// </summary>
        private List<CompletionItem> RoutePathParameterCompletions(DocumentAnalysis analysis, Cursor cursor)
        {
            if (!cursor.InAttributeValue || cursor.Attribute is not { Name: "path", Value: DecodedText value } || cursor.TagElement == null) return null;
            ElementInfo info = Catalog.GetElement(cursor.TagElement.Name) ?? Catalog.GetElement(ElementInfo.BareName(cursor.TagElement.Name));
            if (info?.Role != ElementRole.Route) return null;
            int local = value.FromSource(cursor.Offset);
            if (local < 0 || local > value.Value.Length) return null;
            string text = value.Value;
            int start = local;
            while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_')) start--;
            if (start == 0 || text[start - 1] != '{') return null;
            int end = local;
            while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_')) end++;
            if (Analyzer.RouteFunction(cursor.TagElement, cursor.TagElement.GetAttribute("to"), analysis.ScopeAt(cursor.Offset)) is not Symbol fn) return new List<CompletionItem>();
            var given = System.Text.RegularExpressions.Regex.Matches(text, @"\{(\w+)[?*]?\}").Where(m => m.Index != start - 1).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
            bool closed = end < text.Length && text[end] == '}';
            TextSpan replace = TextSpan.FromBounds(value.ToSource(start), value.ToSource(end));
            return fn.Parameters.Where(p => !given.Contains(p.Name) && !KScript.Http.HttpApp.RequestParameters.Contains(p.Name)).Select((p, i) => new CompletionItem
            {
                Label = p.Name,
                Kind = CompletionKind.Value,
                Detail = $"parameter of {fn.Name}" + (p.Type != null ? ": " + p.Type : string.Empty),
                InsertText = closed ? p.Name : p.Name + "}",
                FilterText = p.Name,
                ReplaceSpan = replace,
                SortText = i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture),
            }).ToList();
        }
    }
}

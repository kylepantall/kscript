using KScript.Language.Analysis;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    public sealed partial class LanguageService
    {
        /// <summary>
        /// After a leading dot (<c>@paint(color: .‸)</c>, <c>status: Status = .‸</c>, <c>.‸</c> in a method): what the
        /// checker reads the dot as decides what fits, so the suggestions and the errors agree. An enum's values in a
        /// typed slot, the record's fields and methods in its own method, each item's fields in a function slot, and
        /// nothing where the dot has no type. Null when the dot follows a value (<c>$post.‸</c>), which reads its field.
        /// </summary>
        private List<CompletionItem> LeadingDotCompletions(DocumentAnalysis analysis, int offset)
        {
            string text = analysis.Source.Text;
            if (offset > text.Length || analysis.Markup.Syntax != SourceSyntax.Code) return null;
            int wordStart = offset;
            while (wordStart > 0 && Lexer.IsIdentChar(text[wordStart - 1])) wordStart--;
            if (wordStart == 0 || text[wordStart - 1] != '.') return null;
            int dot = wordStart - 1;
            int before = dot;
            while (before > 0 && text[before - 1] is ' ' or '\t') before--;
            char previous = before > 0 ? text[before - 1] : '\n';
            // $post.title, @f().x, [1].y, 'a'.b, 1..5: a dot after a value reads from that value.
            if (Lexer.IsIdentChar(previous) || previous is ')' or ']' or '}' or '\'' or '"' or '`' or '.' or '?' or '$' or '@') return null;
            int wordEnd = offset;
            while (wordEnd < text.Length && Lexer.IsIdentChar(text[wordEnd])) wordEnd++;
            TextSpan replace = TextSpan.FromBounds(wordStart, wordEnd);

            DotSlot slot = SlotOfDot(analysis, dot, wordStart == wordEnd);
            if (slot == null) return null;
            if (slot.Words != null)
                return slot.Words.Select((w, n) => new CompletionItem
                {
                    Label = w,
                    Kind = CompletionKind.Value,
                    Detail = slot.Enum != null ? $"{slot.Enum.Name}.{w}" : null,
                    ReplaceSpan = replace,
                    SortText = n.ToString("D3", System.Globalization.CultureInfo.InvariantCulture),
                }).ToList();
            if (slot.Owner == null) return new List<CompletionItem>();
            var items = new List<CompletionItem>();
            foreach (FieldInfo field in slot.Owner.Fields.Values)
                items.Add(new CompletionItem { Label = field.Name, Kind = CompletionKind.Field, Detail = field.DeclaredType ?? field.Shape?.Display(), ReplaceSpan = replace, SortText = "0" + field.Name });
            if (!slot.Item)
            {
                IEnumerable<Symbol> methods = slot.Owner.Methods.Values.Concat(analysis.ExtensionMethodsFor(slot.Owner));
                foreach (Symbol method in methods.GroupBy(m => m.Name, StringComparer.Ordinal).Select(g => g.First()))
                {
                    if (items.Any(i => i.Label == method.Name)) continue;
                    items.Add(new CompletionItem { Label = method.Name, Kind = CompletionKind.Method, Detail = "method", InsertText = method.Name + "()", ReplaceSpan = replace, SortText = "1" + method.Name });
                }
            }
            return items;
        }

        /// <summary>What the checker read the dot at <paramref name="dot"/> as. With no name after it yet, the dot reads as a placeholder name would.</summary>
        private DotSlot SlotOfDot(DocumentAnalysis analysis, int dot, bool empty)
        {
            if (analysis.DotSlots.TryGetValue(dot, out DotSlot slot)) return slot;
            if (!empty) return null;
            const string placeholder = "dot_member_placeholder";
            string text = analysis.Source.Text.Insert(dot + 1, placeholder);
            DocumentAnalysis filled = Analyzer.Analyze(text, analysis.Path, Files, Catalog, null, projectWide: false);
            return filled.DotSlots.GetValueOrDefault(dot);
        }
    }
}

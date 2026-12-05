using KScript.Metadata;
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
            // @read_lines(.‸) or (..‸): the start of a file path, which the slot's own values complete.
            if (wordStart == offset && RawValueStart(text, offset) is int rawStart && text.Substring(rawStart, offset - rawStart) is "." or ".."
                && ExpectedSlotAt(analysis, rawStart) is { } fileSlot && SplitType(fileSlot.Type).Name == "file_path") return null;
            int before = dot;
            while (before > 0 && text[before - 1] is ' ' or '\t') before--;
            char previous = before > 0 ? text[before - 1] : '\n';
            // $post.title, @f().x, [1].y, 'a'.b, 1..5: a dot after a value reads from that value. After a word and a
            // space (echo .id, return .name, in .tags) it starts its own value.
            if (Lexer.IsIdentChar(previous) && (before == dot || !AfterKeyword(text, before))
                || previous is ')' or ']' or '}' or '\'' or '"' or '`' or '.' or '?' or '$' or '@') return null;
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
            // In a loop: the item's members first, then the outer loops' and the record's that it hasn't (what .name would read).
            IEnumerable<TypeShape> owners = new[] { slot.Owner }.Concat(slot.Item ? Enumerable.Empty<TypeShape>() : slot.Others ?? Array.Empty<TypeShape>());
            int after = wordEnd;
            while (after < text.Length && text[after] is ' ' or '\t') after++;
            bool existingArguments = after < text.Length && text[after] == '(';
            int rank = 0;
            TypeShape self = analysis.ScopeAt(dot)?.Lookup("this", dot)?.Shape;
            foreach (TypeShape owner in owners)
            {
                foreach (FieldInfo field in owner.Fields.Values)
                {
                    if (items.Any(i => i.Label == field.Name) || !Analyzer.OffersField(field, self)) continue;
                    items.Add(new CompletionItem { Label = field.Name, Kind = CompletionKind.Field, Detail = field.DeclaredType ?? field.Shape?.Display(), Documentation = Analyzer.IsNeighbour(field) ? field.Description : null, ReplaceSpan = replace, SortText = $"{rank}0{field.Name}" });
                }
                // Then its methods: .upper() calls the item's method as ->upper() does, so a loop over text, numbers or
                // dates offers theirs, and a record's own methods come with the built-in ones.
                IEnumerable<Symbol> own = slot.Item ? Enumerable.Empty<Symbol>() : owner.Methods.Values.Concat(analysis.ExtensionMethodsFor(owner));
                foreach (Symbol method in own.GroupBy(m => m.Name, StringComparer.Ordinal).Select(g => g.First()))
                {
                    if (items.Any(i => i.Label == method.Name)) continue;
                    items.Add(new CompletionItem { Label = method.Name, Kind = CompletionKind.Method, Detail = "method", InsertText = method.Name + "()", ReplaceSpan = replace, SortText = $"{rank}1{method.Name}" });
                }
                if (owner.Type != KType.Any || owner.Kind != null || owner.Declared)
                {
                    foreach (CompletionItem method in MethodItems(analysis, owner, replace, existingArguments))
                    {
                        if (method.Kind != CompletionKind.Method || items.Any(i => i.Label == method.Label)) continue;
                        items.Add(new CompletionItem
                        {
                            Label = method.Label,
                            Kind = method.Kind,
                            Detail = method.Detail,
                            Documentation = method.Documentation,
                            InsertText = method.InsertText,
                            IsSnippet = method.IsSnippet,
                            ReplaceSpan = method.ReplaceSpan,
                            Deprecated = method.Deprecated,
                            SortText = $"{rank}2{method.Label}",
                        });
                    }
                }
                rank++;
            }
            return items;
        }

        /// <summary>True when the word ending at <paramref name="end"/> is a keyword (echo, return, in, and), not a value's name.</summary>
        private static bool AfterKeyword(string text, int end)
        {
            int start = end;
            while (start > 0 && Lexer.IsIdentChar(text[start - 1])) start--;
            if (start > 0 && text[start - 1] is '$' or '@' or '.') return false;
            return text.Substring(start, end - start) is "echo" or "return" or "in" or "and" or "or" or "not" or "if" or "elif" or "while"
                or "log" or "throw" or "match" or "yield" or "print" or "else" or "guard";
        }

        /// <summary>What the checker read the dot at <paramref name="dot"/> as. With no name after it yet, the dot reads as a placeholder name would.</summary>
        private DotSlot SlotOfDot(DocumentAnalysis analysis, int dot, bool empty)
        {
            if (Slot(analysis, dot) is DotSlot slot) return slot;
            if (!empty) return null;
            const string placeholder = "dot_member_placeholder";
            string text = analysis.Source.Text.Insert(dot + 1, placeholder);
            DocumentAnalysis filled = Analyzer.Analyze(text, analysis.Path, Files, Catalog, null, projectWide: false);
            return Slot(filled, dot);
        }

        /// <summary>
        /// The slot the checker kept for the dot. A dot in brackets, ( .name ), is kept where its brackets open, as
        /// a bracketed expression's span takes in its brackets.
        /// </summary>
        private static DotSlot Slot(DocumentAnalysis analysis, int dot)
        {
            if (analysis.DotSlots.TryGetValue(dot, out DotSlot slot)) return slot;
            string text = analysis.Source.Text;
            for (int at = dot; at > 0 && text[at - 1] is ' ' or '\t' or '(';)
            {
                at--;
                if (text[at] == '(' && analysis.DotSlots.TryGetValue(at, out slot)) return slot;
            }
            return null;
        }
    }
}

using KScript.Language.Analysis;
using KScript.Language.Catalog;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    public sealed partial class LanguageService
    {
        /// <summary>
        /// An argument that names the receiver's fields (<c>key: Self.fields</c>): <c>$people-&gt;pluck(‸)</c>,
        /// <c>$map-&gt;pick([a, ‸])</c>, <c>$post-&gt;replicate(except: [‸])</c>. The fields of the records, the map or the
        /// list's items, without those already listed. Null anywhere else, or when the fields aren't known.
        /// </summary>
        private List<CompletionItem> FieldArgumentCompletions(DocumentAnalysis analysis, ExpressionRegion region, int index)
        {
            (ExprNode node, ArgumentList args) = InnermostCall(region, index);
            if (node is not MethodCallNode call || args == null || InQuotedText(region, index)) return null;
            string text = region.Source.Value;
            int wordStart = WordStart(text, index);
            int wordEnd = index;
            while (wordEnd < text.Length && Lexer.IsIdentChar(text[wordEnd])) wordEnd++;
            // Not while the argument's own name is typed (except‸).
            int after = wordEnd;
            while (after < text.Length && text[after] is ' ' or '\t') after++;
            if (after < text.Length && text[after] == ':') return null;

            ArgumentNode current = args.Arguments.FirstOrDefault(a => a.Span.Start <= wordStart && index <= a.Span.End);
            if (current?.Name != null && index <= current.NameSpan.End) return null;
            ListNode list = current?.Value is ListNode l && l.Span.Start < index && (index < l.Span.End || !text.Substring(l.Span.Start, l.Span.Length).TrimEnd().EndsWith(']')) ? l : null;
            if (current?.Value != null && list == null && current.Value is not IdentifierNode) return null;

            if (InferAt(analysis, region, call.Target) is not TypeShape receiver) return null;
            string type = new TypeInference(Catalog, analysis).ReceiverType(call.Name, receiver);
            CallableInfo method = Catalog.GetMethods(call.Name, type).FirstOrDefault(DataColumns.NamesFields);
            if (method == null) return null;
            ParameterInfo parameter = current?.Name != null
                ? method.Signatures.FirstOrDefault()?.Parameters.FirstOrDefault(p => p.Name == current.Name)
                : DataColumns.Positional(method, args.Arguments.Count(a => a.Name == null && a.Span.End < wordStart));
            if (DataColumns.Use(parameter) != ColumnUse.Field) return null;
            // A list of names goes in brackets: pick([‸]).
            if (list == null && parameter.Type.Replace(" ", string.Empty) == "Self.fields[]") return null;
            if (FieldsKnown(receiver) is not TypeShape record) return null;

            var listed = list?.Items.OfType<IdentifierNode>().Where(i => !(i.Span.Start <= index && index <= i.Span.End)).Select(i => i.Name).ToHashSet(StringComparer.Ordinal)
                ?? new HashSet<string>(StringComparer.Ordinal);
            TextSpan replace = region.Source.ToSource(TextSpan.FromBounds(wordStart, wordEnd));
            int order = 0;
            return record.Fields.Values.Where(f => !listed.Contains(f.Name) && !DataColumns.IsRelation(f))
                .OrderBy(f => DataColumns.IsGenerated(f) ? 1 : 0).Select(f => new CompletionItem
                {
                    Label = f.Name,
                    Kind = CompletionKind.Field,
                    Detail = f.Shape?.ToString(),
                    Documentation = f.Description,
                    InsertText = f.Name,
                    FilterText = f.Name,
                    ReplaceSpan = replace,
                    SortText = "000!" + (order++).ToString("D3", System.Globalization.CultureInfo.InvariantCulture),
                }).ToList();
        }

        /// <summary>
        /// The record whose fields an argument can name: a model's or type's (<see cref="DataColumns.FieldsOf"/>), or for
        /// completion also a map whose keys are known (<c>{ a: 1, b: 2 }</c>) or a list of them.
        /// </summary>
        private static TypeShape FieldsKnown(TypeShape receiver)
        {
            if (receiver == null) return null;
            if (DataColumns.FieldsOf(receiver) is TypeShape known) return known;
            TypeShape shape = receiver.Type == KType.List ? receiver.Element : receiver;
            return shape is { Type: KType.Map } && shape.Fields.Count > 0 ? shape : null;
        }
    }
}

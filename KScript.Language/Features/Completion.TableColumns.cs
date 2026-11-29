using KScript.Language.Analysis;
using KScript.Metadata;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    public sealed partial class LanguageService
    {
        /// <summary>
        /// In an attribute that names columns (a type such as <c>table.fields[]</c>, see <see cref="FieldNameType"/>): the columns of its table.
        /// <c>Index(columns: [‸])</c> offers the Fields of the CreateTable around it; <c>AddIndex(table: 'posts', columns: [‸])</c>
        /// and <c>DropField(table: 'posts', name: ‸)</c> offer the columns posts has by then: what the earlier migrations
        /// and the steps above it in this file make, or the model's fields for a table no migration makes yet. Null
        /// anywhere else.
        /// </summary>
        private List<CompletionItem> TableColumnCompletions(DocumentAnalysis analysis, Cursor cursor)
        {
            if (!cursor.InAttributeValue || cursor.Attribute?.Value is not DecodedText value || cursor.TagElement == null) return null;
            ElementInfo info = Catalog.GetElement(cursor.TagElement.Name) ?? Catalog.GetElement(ElementInfo.BareName(cursor.TagElement.Name));
            if (info?.GetAttribute(cursor.Attribute.Name) is not AttributeInfo attribute || FieldNameType.Of(attribute) is not { IsSelf: false } names) return null;
            // columns: rows.item.fields[]: the fields of the rows, when they are known; otherwise the usual completions.
            TypeShape rows = null;
            if (names.ItemsOf != null && !analysis.RowRecords.TryGetValue(cursor.TagElement, out rows)) return null;

            string text = value.Value;
            int local = value.FromSource(cursor.Offset);
            if (local < 0 || local > text.Length) return null;
            int start = local, end = local;
            while (start > 0 && IsColumnChar(text[start - 1])) start--;
            while (end < text.Length && IsColumnChar(text[end])) end++;
            // In quotes ('no‸') the name goes inside them; a bare value of a quoted attribute gets its quotes.
            int at = value.ToSource(start);
            bool quoted = (start > 0 && text[start - 1] is '\'' or '"') || (at > 0 && analysis.Source.Text[at - 1] is '\'' or '"');
            bool quote = !attribute.IsNameList && !quoted && (rows != null || analysis.Markup.Syntax == SourceSyntax.Code);
            TextSpan replace = TextSpan.FromBounds(value.ToSource(start), value.ToSource(end));

            List<TableColumn> columns = rows != null
                ? rows.Fields.Values.Select(f => new TableColumn(f.Name, f.DeclaredType ?? f.Shape?.Display(), null)).ToList()
                : ColumnNames.For(cursor.TagElement, attribute, analysis.Path, disk: true, out _, out _);
            if (columns == null) return new List<CompletionItem>();

            // A name already in the list isn't offered again.
            var listed = attribute.IsNameList
                ? NameList.Split(text).Where(n => n.Start != start).Select(n => n.Name).ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
            return columns.Where(c => !listed.Contains(c.Name)).DistinctBy(c => c.Name, StringComparer.Ordinal).Select((c, i) => new CompletionItem
            {
                Label = c.Name,
                Kind = CompletionKind.Value,
                Detail = c.Type ?? "column",
                InsertText = quote ? "'" + c.Name + "'" : c.Name,
                FilterText = c.Name,
                ReplaceSpan = replace,
                SortText = i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture),
            }).ToList();
        }

        private static bool IsColumnChar(char c) => char.IsLetterOrDigit(c) || c == '_';
    }
}

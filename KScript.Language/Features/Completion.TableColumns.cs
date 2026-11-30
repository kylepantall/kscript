using KScript.Syntax;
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

            int local = value.FromSource(cursor.Offset);
            if (local < 0 || local > value.Value.Length) return null;
            List<TableColumn> columns = rows != null
                ? rows.Fields.Values.Select(f => new TableColumn(f.Name, f.DeclaredType ?? f.Shape?.Display(), null)).ToList()
                : ColumnNames.For(cursor.TagElement, attribute, analysis.Path, disk: true, out _, out _);
            if (columns == null) return new List<CompletionItem>();
            return NameItems(analysis, value, local, attribute, columns.Select(c => (c.Name, c.Type)), "column", rows != null);
        }

        /// <summary>
        /// In an attribute that names a table (<see cref="TableNameType"/>: <c>references: '‸'</c>, <c>AddField(table: ‸)</c>,
        /// <c>DropTable(name: ‸)</c>): the tables the project's earlier migrations and the steps above it make, and for
        /// <c>references:</c> the table its CreateTable makes, since a row may point at its own table. Null anywhere else.
        /// </summary>
        private List<CompletionItem> TableNameCompletions(DocumentAnalysis analysis, Cursor cursor)
        {
            if (!cursor.InAttributeValue || cursor.Attribute?.Value is not DecodedText value || cursor.TagElement == null) return null;
            ElementInfo info = Catalog.GetElement(cursor.TagElement.Name) ?? Catalog.GetElement(ElementInfo.BareName(cursor.TagElement.Name));
            if (info?.GetAttribute(cursor.Attribute.Name) is not AttributeInfo attribute || !TableNameType.Is(attribute)) return null;
            string text = value.Value;
            int local = value.FromSource(cursor.Offset);
            if (local < 0 || local > text.Length) return null;
            var tables = ColumnNames.TableNamesAt(cursor.TagElement, analysis.Path);
            return NameItems(analysis, value, local, attribute, tables.Select(t => (t, (string)null)), "table", rows: false);
        }

        /// <summary>
        /// In a migration column's <c>values: [‸]</c>: the words of the enum the model field it stores has
        /// (<c>color: NoteColor</c>), without those already listed. Null anywhere else, or when no model field is known.
        /// </summary>
        private List<CompletionItem> EnumColumnValueCompletions(DocumentAnalysis analysis, Cursor cursor)
        {
            if (!cursor.InAttributeValue && EmptyDefaultAt(analysis, cursor) is MarkupElement column)
            {
                // default: ‸ at the end of a line, before anything is written: the words, quoted.
                return ColumnValues.Of(column, analysis.RootScope) is List<string> listed && ColumnNames.Unquote(column.GetAttributeValue("type")) == "enum"
                    ? listed.Select((w, i) => new CompletionItem
                    {
                        Label = w, Kind = CompletionKind.Value, Detail = "enum value", InsertText = "'" + w + "'", FilterText = w,
                        ReplaceSpan = new TextSpan(cursor.Offset, 0), SortText = i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture),
                    }).ToList()
                    : null;
            }
            if (!cursor.InAttributeValue || cursor.Attribute is not { Name: "values" or "default", Value: DecodedText value } || cursor.TagElement == null) return null;
            ElementInfo info = Catalog.GetElement(cursor.TagElement.Name) ?? Catalog.GetElement(ElementInfo.BareName(cursor.TagElement.Name));
            if (info?.Package != "KScript.Data" || info.GetAttribute("values") is not { IsNameList: true } attribute || info.GetAttribute("references") == null) return null;
            if (cursor.Attribute.Name == "values" && !value.Value.TrimStart().StartsWith('[')
                && ColumnNames.Unquote(cursor.TagElement.GetAttributeValue("type")) == "enum")
            {
                // values: Note‸: the enums this file sees, alias members (colours.NoteColor), then the project's (with their import).
                int at = value.FromSource(cursor.Offset);
                if (at < 0 || at > value.Value.Length) return null;
                int start = at, end = at;
                while (start > 0 && (IsColumnChar(value.Value[start - 1]) || value.Value[start - 1] == '.')) start--;
                while (end < value.Value.Length && IsColumnChar(value.Value[end])) end++;
                TextSpan replace = TextSpan.FromBounds(value.ToSource(start), value.ToSource(end));
                return EnumNameCompletions(analysis, replace);
            }
            if (cursor.Attribute.Name == "default")
            {
                // default: one of the column's words: its values: list, the enum values: names, or the model field's enum.
                if (ColumnNames.Unquote(cursor.TagElement.GetAttributeValue("type")) != "enum") return null;
                List<string> words = ColumnValues.Of(cursor.TagElement, analysis.RootScope)
                    ?? ColumnNames.ModelColumnAt(cursor.TagElement, analysis.Path, out _)?.Words?.ToList();
                int at = value.FromSource(cursor.Offset);
                if (words == null || at < 0 || at > value.Value.Length) return null;
                return NameItems(analysis, value, at, info.GetAttribute("default"), words.Select(w => (w, (string)"enum value")), "enum value", rows: false);
            }
            if (ColumnNames.ModelColumnAt(cursor.TagElement, analysis.Path, out _) is not { Words: not null } model) return null;
            int local = value.FromSource(cursor.Offset);
            if (local < 0 || local > value.Value.Length) return null;
            string type = ColumnNames.FieldType(model);
            return NameItems(analysis, value, local, attribute, model.Words.Select(w => (w, type)), type, rows: false);
        }

        /// <summary>
        /// Every enum a value could name here: the file's own and plain-imported ones, the enums of a file imported with
        /// an alias (<c>colours.NoteColor</c>), and the project's others, which add their import when picked.
        /// </summary>
        private List<CompletionItem> EnumNameCompletions(DocumentAnalysis analysis, TextSpan replace)
        {
            var items = new List<CompletionItem>();
            foreach (Symbol e in analysis.Symbols.Where(s => s.EnumValues != null && s.Alias == null && s.Kind != SymbolKind.Import).DistinctBy(s => s.Name))
                items.Add(EnumNameItem(e.Name, e.Name, e.EnumValues, replace, "1"));
            foreach (Symbol alias in analysis.Symbols.Where(s => s.Kind == SymbolKind.Import && s.Package == null))
                foreach (var member in alias.Members.Where(m => m.Value.EnumValues != null))
                    items.Add(EnumNameItem(alias.Name + "." + member.Key, member.Key, member.Value.EnumValues, replace, "2"));
            items.AddRange(ProjectTypeCompletions(analysis, replace, "enum"));
            return items;
        }

        private static CompletionItem EnumNameItem(string label, string filter, IReadOnlyList<string> words, TextSpan replace, string group) => new CompletionItem
        {
            Label = label,
            Kind = CompletionKind.Value,
            Detail = "enum: " + string.Join(", ", words),
            FilterText = filter,
            ReplaceSpan = replace,
            SortText = group + label,
        };

        /// <summary>The migration column whose <c>default:</c> is written with nothing after it yet, the caret after the colon; null otherwise.</summary>
        private MarkupElement EmptyDefaultAt(DocumentAnalysis analysis, Cursor cursor)
        {
            MarkupElement e = cursor.TagElement ?? analysis.Markup.FindElementAt(cursor.Offset);
            if (e?.GetAttribute("default") is not { } attribute || attribute.Value != null && attribute.ValueText.Trim().Length > 0) return null;
            ElementInfo info = Catalog.GetElement(e.Name) ?? Catalog.GetElement(ElementInfo.BareName(e.Name));
            if (info?.Package != "KScript.Data" || info.GetAttribute("references") == null || attribute.NameSpan.End > cursor.Offset) return null;
            string between = analysis.Source.Text.Substring(attribute.NameSpan.End, cursor.Offset - attribute.NameSpan.End);
            return between.TrimStart().StartsWith(':') && between.Trim() == ":" ? e : null;
        }

        /// <summary>
        /// Inside the quotes of <c>@db('‸')</c>'s table (its first plain argument, or <c>table:</c>): the tables the
        /// project's migrations and models make, as the checker knows them. Null anywhere else.
        /// </summary>
        private List<CompletionItem> DbTableCompletions(DocumentAnalysis analysis, ExpressionRegion region, int index)
        {
            (ExprNode node, ArgumentList args) = InnermostCall(region, index);
            if (!InQuotedText(region, index)) return null;
            LiteralNode literal;
            if (node is MethodCallNode method && method.Name is "has_table" or "describe_table" or "drop_table"
                && InferAt(analysis, region, method.Target) is { Type: KType.Database })
            {
                // $db->has_table('‸'): the tables the project makes.
                if (args.Arguments.FirstOrDefault()?.Value is not LiteralNode { Kind: LiteralKind.String } first || !first.Span.Contains(index)) return null;
                literal = first;
            }
            else
            {
                if (node is not CommandCallNode call) return null;
                string name = call.Name.Substring(call.Name.LastIndexOf('.') + 1);
                int source = region.Source.ToSource(call.NameSpan.Start);
                if (!DataTables.IsDb(Catalog.GetCommand(name))
                    || (!call.Name.Contains('.') && analysis.ScopeAt(source).Lookup(name, source, includeMethods: true)?.Kind == SymbolKind.Function))
                    return null;
                if (DataTables.TableArgument(args.Arguments) is not { Value: LiteralNode { Kind: LiteralKind.String } tableName } || !tableName.Span.Contains(index)) return null;
                literal = tableName;
            }
            string text = region.Source.Value;
            int start = literal.Span.Start + 1;
            int end = index;
            while (end < text.Length && IsColumnChar(text[end])) end++;
            TextSpan replace = region.Source.ToSource(TextSpan.FromBounds(start, end));
            return DataTables.Known(analysis, region.Source.ToSource(index), out _).Keys.OrderBy(t => t, StringComparer.Ordinal).Select((t, i) => new CompletionItem
            {
                Label = t,
                Kind = CompletionKind.Value,
                Detail = "table",
                InsertText = t,
                FilterText = t,
                ReplaceSpan = replace,
                SortText = i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture),
            }).ToList();
        }

        /// <summary>One item per name, replacing the word at the cursor, inside quotes or with quotes added where the file needs them.</summary>
        private static List<CompletionItem> NameItems(DocumentAnalysis analysis, DecodedText value, int local, AttributeInfo attribute,
            IEnumerable<(string Name, string Type)> names, string what, bool rows)
        {
            string text = value.Value;
            int start = local, end = local;
            while (start > 0 && IsColumnChar(text[start - 1])) start--;
            while (end < text.Length && IsColumnChar(text[end])) end++;
            // In quotes ('no‸') the name goes inside them; a bare value of a quoted attribute gets its quotes.
            int at = value.ToSource(start);
            bool quoted = (start > 0 && text[start - 1] is '\'' or '"') || (at > 0 && analysis.Source.Text[at - 1] is '\'' or '"');
            bool quote = !attribute.IsNameList && !quoted && (rows || analysis.Markup.Syntax == SourceSyntax.Code);
            TextSpan replace = TextSpan.FromBounds(value.ToSource(start), value.ToSource(end));

            // A name already in the list isn't offered again.
            var listed = attribute.IsNameList
                ? NameList.Split(text).Where(n => n.Start != start).Select(n => n.Name).ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
            return names.Where(c => !listed.Contains(c.Name)).DistinctBy(c => c.Name, StringComparer.Ordinal).Select((c, i) => new CompletionItem
            {
                Label = c.Name,
                Kind = CompletionKind.Value,
                Detail = c.Type ?? what,
                InsertText = quote ? "'" + c.Name + "'" : c.Name,
                FilterText = c.Name,
                ReplaceSpan = replace,
                SortText = i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture),
            }).ToList();
        }

        private static bool IsColumnChar(char c) => char.IsLetterOrDigit(c) || c == '_';
    }
}

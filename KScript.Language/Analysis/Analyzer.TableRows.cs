using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        /// <summary>
        /// The record each row is, for an attribute whose type names the fields of another's items
        /// (<c>columns: rows.item.fields[]</c> on a terminal <c>table</c> or a document's <c>Table</c>), by element.
        /// Null when the rows' fields aren't known here.
        /// </summary>
        internal TypeShape RowRecord(MarkupElement e, string rows)
        {
            ExpressionRegion region = result.Regions.FirstOrDefault(r => r.Element == e && r.Attribute?.Name == rows);
            if (region?.Parse?.Success != true || region.Parse.Root is not ExprNode root) return null;
            TypeShape list = Infer(root, region);
            TypeShape item = list?.Type == KType.List ? list.Element : null;
            return item != null && item.Fields.Count > 0 ? item : DataColumns.FieldsOf(list);
        }

        /// <summary>
        /// <c>table(rows: $people, columns: ['name', 'agee'])</c>: each column a table shows is a field of its rows.
        /// A map (<c>{ Age: 'age' }</c>) names the field with each value. Checked once the rows' types are known.
        /// </summary>
        private void CheckRowColumns()
        {
            foreach (ExpressionRegion region in result.Regions.ToList())
            {
                if (region.Element == null || region.Attribute == null || region.Parse?.Success != true || region.Parse.Root is not ExprNode root) continue;
                ElementInfo info = catalog.GetElement(region.Element.Name) ?? catalog.GetElement(ElementInfo.BareName(region.Element.Name));
                if (FieldNameType.Of(info?.GetAttribute(region.Attribute.Name))?.ItemsOf is not string rows) continue;
                if (RowRecord(region.Element, rows) is not TypeShape record) continue;
                result.RowRecords[region.Element] = record;
                string[] known = record.Fields.Keys.ToArray();
                // A declared type or model says every field a row has; a map's keys are what the rows written here have.
                DiagnosticSeverity severity = record.Name != null ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning;
                IEnumerable<ExprNode> names = root switch
                {
                    ListNode list => list.Items,
                    MapNode map => map.Entries.Select(entry => entry.Value),
                    _ => Enumerable.Empty<ExprNode>(),
                };
                foreach (ExprNode name in names)
                {
                    if (name is not LiteralNode { Kind: LiteralKind.String, Template: null } text || text.Value.Length == 0) continue;
                    TextSpan span = region.Source.ToSource(new TextSpan(name.Span.Start + 1, name.Span.Length - 2));
                    CheckColumnName(record.Name ?? "A row", text.Value, span, "field", known, severity);
                    if (record.Fields.TryGetValue(text.Value, out FieldInfo field))
                    {
                        result.NamedColumns.Add(new NamedColumn(span, field.Name, record.Name ?? "the rows", "field", field.DeclaredType ?? field.Shape?.Display(), field.Declaration));
                        ReferenceField(field, span);
                    }
                }
            }
        }
    }
}

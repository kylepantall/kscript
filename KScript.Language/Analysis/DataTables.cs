using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Markup;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// The one reader of <c>@db('posts')</c>'s table, for the editor: which table it names, and the rows it gives.
    /// A table with no model gives maps, so a row is a map with the table's columns when they are known: from a model
    /// this file can see whose table it is, from this file's migration steps above it, or from the project's
    /// migrations and models on disk (<see cref="ColumnNames.TablesAt"/>). Otherwise a row is a map whose keys aren't known.
    /// </summary>
    internal static class DataTables
    {
        /// <summary>True for <c>@db()</c>, a query on the table its first argument names.</summary>
        public static bool IsDb(CallableInfo command) => command is { Role: CallableRole.Table };

        /// <summary>The argument that names <c>@db()</c>'s table (the first plain one, or <c>table:</c>), or null for none.</summary>
        public static ArgumentNode TableArgument(IReadOnlyList<ArgumentNode> arguments) =>
            arguments.FirstOrDefault(a => a.Name == "table") ?? (arguments.Count > 0 && arguments[0].Name == null ? arguments[0] : null);

        /// <summary>The table name written in the argument (<c>'posts'</c> or the bare word <c>posts</c>); null when it is worked out at run time.</summary>
        public static string TableName(ArgumentNode argument) => ColumnWord(argument);

        /// <summary>A plain name written as an argument: a quoted <c>'title'</c> or the bare word <c>title</c>.</summary>
        public static string ColumnWord(ArgumentNode argument) => Word(argument?.Value);

        /// <summary>A plain name: a quoted <c>'title'</c> or the bare word <c>title</c>; null for anything worked out at run time.</summary>
        public static string Word(ExprNode value) => value switch
        {
            LiteralNode { Kind: LiteralKind.String, Template: null } text => text.Value,
            IdentifierNode word => word.Name,
            _ => null,
        };

        /// <summary>The tables known where <paramref name="offset"/> is, by name, with their columns; <paramref name="complete"/> is false when some may be missing.</summary>
        public static Dictionary<string, List<FieldInfo>> Known(DocumentAnalysis analysis, int offset, out bool complete)
        {
            var tables = new Dictionary<string, List<FieldInfo>>(StringComparer.Ordinal);
            MarkupElement at = analysis.Markup.FindElementAt(offset);
            foreach (var table in ColumnNames.TablesAt(at, analysis.Path, analysis.ReadsDisk, out complete, out HashSet<string> partial))
            {
                if (partial.Contains(table.Key)) continue;
                tables[table.Key] = table.Value.Select(c => new FieldInfo(c.Name, c.Type == null ? TypeShape.Unknown : TypeInference.ShapeOfTypeName(c.Type), c.Declaration, declaredType: c.Type)).ToList();
            }
            foreach (Symbol model in analysis.ScopeAt(offset).VisibleAt(offset))
            {
                if (model.Shape is not { Kind: KType.Model, Instance: TypeShape record } || record.Fields.Count == 0) continue;
                string table = ColumnNames.Unquote(model.DeclaringElement?.GetAttributeValue("table")) ?? KScript.Data.ModelInfo.TableName(model.Name);
                // The model as this file has it now is what the editor shows, over what the saved migrations made.
                tables[table] = record.Fields.Values.Where(f => !DataColumns.IsRelation(f)).ToList();
            }
            return tables;
        }

        /// <summary>
        /// What a row of <paramref name="table"/> is: a map with the table's columns as its fields when they are known,
        /// otherwise a map whose keys aren't known.
        /// </summary>
        public static TypeShape Row(DocumentAnalysis analysis, string table, int offset)
        {
            var row = new TypeShape(KType.Map);
            if (table != null && Known(analysis, offset, out _).TryGetValue(table, out List<FieldInfo> columns))
            {
                foreach (FieldInfo column in columns)
                    row.Fields[column.Name] = column;
            }
            return row;
        }
    }
}

using KScript.Data.Migrations;
using KScript.Metadata;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// A name in an attribute that names fields or columns: <c>hidden: [data]</c> on a model, <c>Index(columns: [note_id])</c>
    /// in a migration. Hover, go to definition and colouring read these; the analyzer finds them.
    /// </summary>
    internal sealed record NamedColumn(TextSpan Span, string Name, string Owner, string What, string Type, TextSpan? Declaration);

    /// <summary>A column a table has where a migration step is, with where this file declares it, if it does.</summary>
    internal sealed record TableColumn(string Name, string Type, TextSpan? Declaration);

    /// <summary>
    /// The one reader of the tables a column-name type (<see cref="FieldNameType"/>, such as <c>table.fields[]</c>) reads: the columns an attribute can name. <c>Index(columns: [...])</c>
    /// names the Fields of the CreateTable around it; <c>AddIndex(table: 'posts', columns: [...])</c> and
    /// <c>DropField(table: 'posts', name: ...)</c> name the columns posts has by then: what the project's earlier
    /// migrations make (or its models, for a table no migration makes yet), then each step above it in this file.
    /// When the other attribute names a model (<c>ModelUpdate(model: Profile, fields: [...])</c>), its table is used.
    /// </summary>
    internal static class ColumnNames
    {
        /// <summary>
        /// The columns the attribute <paramref name="attribute"/> of <paramref name="element"/> can name, or null when
        /// its table isn't known. <paramref name="complete"/> is false when an earlier migration couldn't run, so a
        /// column may be missing; <paramref name="table"/> is the table's name.
        /// </summary>
        public static List<TableColumn> For(MarkupElement element, AttributeInfo attribute, string path, bool disk, out string table, out bool complete)
        {
            complete = true;
            table = null;
            if (FieldNameType.Of(attribute) is not { IsSelf: false, Source: string source }) return null;
            if (char.IsUpper(source[0]))
            {
                MarkupElement around = Ancestor(element, source);
                table = Unquote(around?.GetAttributeValue("name"));
                return around == null ? null : FieldsOf(around);
            }
            table = Unquote(element.GetAttributeValue(source));
            if (table == null) return null;
            // A model's name (ModelUpdate(model: Profile, fields: [...]), fields: model.fields[]) stands for its table.
            if (char.IsUpper(table[0]))
            {
                if (!disk || path == null || !File.Exists(path) || !KnownColumns.Before(path).ModelTables.TryGetValue(table, out string modelTable)) return null;
                table = modelTable;
            }
            var tables = TablesAt(element, path, disk, out complete, out HashSet<string> partial);
            // A table only this file's AddField steps mention has more columns than they show.
            if (partial.Contains(table)) complete = false;
            return tables.TryGetValue(table, out List<TableColumn> columns) ? columns : null;
        }

        /// <summary>
        /// Every table known at <paramref name="element"/>, by name: what the project's earlier migrations (or models)
        /// make when <paramref name="disk"/> is true, then each step of this file's migration above the element.
        /// <paramref name="complete"/> is false when an earlier migration couldn't run; <paramref name="partial"/>
        /// holds tables only this file's AddField steps mention, whose other columns aren't known.
        /// </summary>
        public static Dictionary<string, List<TableColumn>> TablesAt(MarkupElement element, string path, bool disk, out bool complete, out HashSet<string> partial)
        {
            TableState state = StateAt(element, path, disk);
            complete = state.Complete;
            partial = state.Partial;
            return state.Tables;
        }

        /// <summary>
        /// What the migrations leave at <paramref name="element"/>: each table's columns (<see cref="TablesAt"/>), the
        /// tables a migration made (the others come from the models), and each table's indexes.
        /// </summary>
        internal static TableState StateAt(MarkupElement element, string path, bool disk)
        {
            var state = new TableState();
            if (disk && path != null && File.Exists(path))
            {
                KnownTables known = KnownColumns.Before(path);
                state.Complete = known.Complete;
                foreach (var t in known.Tables)
                    state.Tables[t.Key] = t.Value.Select(c => new TableColumn(c.Name, c.Type, null)).ToList();
                state.Migrated.UnionWith(known.Migrated);
                foreach (var t in known.Indexes)
                    state.Indexes[t.Key] = t.Value.Select(x => (x.Columns.ToList(), x.Unique)).ToList();
            }
            if (element != null && (ElementInfo.BareName(element.Name) == "Migration" ? element : Ancestor(element, "Migration")) is MarkupElement migration)
            {
                Replay(migration, element, state);
                // Sql and Run steps above may make or drop tables the editor can't see.
                if (state.Opaque) state.Complete = false;
            }
            return state;
        }

        /// <summary>The tables as a migration has them at a step, for <see cref="StateAt"/>.</summary>
        internal sealed class TableState
        {
            public Dictionary<string, List<TableColumn>> Tables { get; } = new(StringComparer.Ordinal);

            /// <summary>Tables only this file's AddField steps mention, whose other columns aren't known.</summary>
            public HashSet<string> Partial { get; } = new(StringComparer.Ordinal);

            /// <summary>Tables a migration makes (an earlier one, or a step above): the rest are the models'.</summary>
            public HashSet<string> Migrated { get; } = new(StringComparer.Ordinal);

            public Dictionary<string, List<(List<string> Columns, bool Unique)>> Indexes { get; } = new(StringComparer.Ordinal);

            public bool Complete { get; set; } = true;

            public bool Opaque { get; set; }

            public bool HasIndex(string table, IReadOnlyList<string> columns, bool unique) =>
                Indexes.TryGetValue(table, out var list) && list.Any(i => i.Unique == unique && i.Columns.SequenceEqual(columns, StringComparer.Ordinal));
        }

        /// <summary>
        /// The names of the tables known at <paramref name="element"/> (see <see cref="TablesAt"/>), in order: what a
        /// table-name attribute (<see cref="TableNameType"/>) may name. A Field's own CreateTable counts, since a row
        /// may point at its own table. <paramref name="complete"/> is false when a table may be missing.
        /// </summary>
        public static List<string> TableNamesAt(MarkupElement element, string path) => TableNamesAt(element, path, out _);

        public static List<string> TableNamesAt(MarkupElement element, string path, out bool complete)
        {
            var tables = TablesAt(element, path, disk: true, out complete, out _);
            return tables.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// The model field a migration column (<c>Field</c> in a CreateTable, <c>AddField</c>, <c>ChangeField</c>) stores,
        /// read from the models on disk, or null. <paramref name="decides"/> is false when a later migration on disk
        /// writes the column again, so that one is checked against the model, not this one.
        /// </summary>
        public static ModelColumn ModelColumnAt(MarkupElement e, string path, out bool decides)
        {
            decides = false;
            if (e == null || path == null) return null;
            string folder = Path.GetDirectoryName(Path.GetFullPath(path));
            string table = ElementInfo.BareName(e.Name) == "Field"
                ? (e.Parent is MarkupElement { } around && ElementInfo.BareName(around.Name) == "CreateTable" ? Unquote(around.GetAttributeValue("name")) : null)
                : Unquote(e.GetAttributeValue("table"));
            string column = Unquote(e.GetAttributeValue("name"));
            if (table == null || column == null || Drift.ModelColumnFor(folder, table, column) is not ModelColumn model) return null;
            decides = Drift.LastWriterOf(folder, table, column) is not string writer
                || string.CompareOrdinal(Path.GetFileName(writer), Path.GetFileName(path)) <= 0;
            return model;
        }

        /// <summary>The model field's type as messages show it: <c>number(min: 0)</c> is <c>number</c>, since the rules don't change the column.</summary>
        public static string FieldType(ModelColumn model) =>
            model.FieldType is string t && t.IndexOf('(') is int open and > 0 ? t.Substring(0, open) + t.Substring(t.LastIndexOf(')') + 1) : model.FieldType ?? model.Type;

        /// <summary>Each name in the attribute's value, with its span in the source.</summary>
        public static IEnumerable<(string Name, TextSpan Span)> Names(MarkupAttribute attribute, AttributeInfo info)
        {
            if (attribute.Value == null) yield break;
            if (info.IsNameList)
            {
                foreach ((string name, int start) in NameList.Split(attribute.ValueText))
                    yield return (name, attribute.Value.ToSource(new TextSpan(start, name.Length)));
                yield break;
            }
            string text = attribute.ValueText;
            string one = Unquote(text);
            if (one == null) yield break;
            int at = text.IndexOf(one, StringComparison.Ordinal);
            yield return (one, attribute.Value.ToSource(new TextSpan(at, one.Length)));
        }

        public static string Unquote(string text)
        {
            string t = KScript.Syntax.Text.Quotes.UnquoteWhole(text);
            return t.Length == 0 ? null : t;
        }

        private static MarkupElement Ancestor(MarkupElement e, string name)
        {
            for (MarkupElement p = e.Parent as MarkupElement; p != null; p = p.Parent as MarkupElement)
            {
                if (ElementInfo.BareName(p.Name) == name) return p;
            }
            return null;
        }

        private static List<TableColumn> FieldsOf(MarkupElement table) =>
            table.Children.OfType<MarkupElement>().Where(f => ElementInfo.BareName(f.Name) == "Field")
                .Select(f => (Name: Unquote(f.GetAttributeValue("name")), Field: f)).Where(f => f.Name != null)
                .Select(f => new TableColumn(f.Name, TypeWord(f.Field), NameSpan(f.Field)))
                .ToList();

        private static TextSpan? NameSpan(MarkupElement field, string attribute = "name")
        {
            if (field.GetAttribute(attribute) is not { Value: not null } name) return null;
            string text = name.ValueText;
            string one = Unquote(text);
            return one == null ? null : name.Value.ToSource(new TextSpan(text.IndexOf(one, StringComparison.Ordinal), one.Length));
        }

        /// <summary>
        /// The steps that change which columns a table has, or their types; the replay below handles each. Every other
        /// migration step leaves them as they are. (A test holds this to the steps KScript.Data registers.)
        /// </summary>
        internal static readonly IReadOnlySet<string> ColumnSteps = new HashSet<string>(StringComparer.Ordinal)
        {
            "CreateTable", "DropTable", "RenameTable", "AddField", "DropField", "RenameField", "ChangeField", "Sql", "Run",
        };

        /// <summary>A column's type as the migrator spells it (<c>integer</c> is <c>int</c>, <c>text</c> is <c>string</c>), so the open file and the saved migrations agree.</summary>
        private static string TypeWord(MarkupElement step)
        {
            string written = Unquote(step.GetAttributeValue("type"));
            return written == null ? null : ColumnSpec.KindOf(written) is KScript.Data.ColumnKind kind ? ColumnSpec.WordOf(kind) : written;
        }

        /// <summary>Applies the steps of a migration, in order, until the one at <paramref name="at"/> (or the block holding it).</summary>
        private static bool Replay(MarkupElement block, MarkupElement at, TableState state)
        {
            var tables = state.Tables;
            var partial = state.Partial;
            foreach (MarkupElement step in block.Children.OfType<MarkupElement>())
            {
                string kind = ElementInfo.BareName(step.Name);
                string Attr(string name) => Unquote(step.GetAttributeValue(name));
                bool holds = step != at && step.Span.Start <= at.Span.Start && at.Span.End <= step.Span.End;
                if (step == at || holds)
                {
                    // Inside a CreateTable, its own table is made (a Field may reference it); the steps below aren't.
                    if (holds && kind == "CreateTable" && Attr("name") is string own)
                    {
                        tables[own] = FieldsOf(step);
                        partial.Remove(own);
                        state.Migrated.Add(own);
                    }
                    // Inside a Down block, the steps above it there count after the migration's own.
                    return kind == "Down" && holds && Replay(step, at, state);
                }
                switch (kind)
                {
                    case "Sql" or "Run":
                        state.Opaque = true;
                        break;
                    case "CreateTable" when Attr("name") is string name:
                        tables[name] = FieldsOf(step);
                        partial.Remove(name);
                        state.Migrated.Add(name);
                        state.Indexes[name] = step.Children.OfType<MarkupElement>().Where(c => ElementInfo.BareName(c.Name) == "Index")
                            .Select(c => (NameList.Names(c.GetAttributeValue("columns") ?? string.Empty), Flag(c, "unique"))).ToList();
                        break;
                    case "DropTable" when Attr("name") is string name:
                        tables.Remove(name);
                        partial.Remove(name);
                        state.Migrated.Remove(name);
                        state.Indexes.Remove(name);
                        break;
                    case "RenameTable" when Attr("from") is string from && Attr("to") is string to && tables.Remove(from, out List<TableColumn> moved):
                        tables[to] = moved;
                        if (partial.Remove(from)) partial.Add(to);
                        if (state.Migrated.Remove(from)) state.Migrated.Add(to);
                        if (state.Indexes.Remove(from, out var carried)) state.Indexes[to] = carried;
                        break;
                    case "AddField" when Attr("table") is string name && Attr("name") is string column:
                        if (!tables.TryGetValue(name, out List<TableColumn> list))
                        {
                            tables[name] = list = new List<TableColumn>();
                            partial.Add(name);
                        }
                        list.RemoveAll(c => c.Name == column);
                        list.Add(new TableColumn(column, TypeWord(step), NameSpan(step)));
                        break;
                    case "ChangeField" when Attr("table") is string name && Attr("name") is string column && tables.TryGetValue(name, out List<TableColumn> changed):
                        int which = changed.FindIndex(c => c.Name == column);
                        if (which >= 0) changed[which] = changed[which] with { Type = TypeWord(step) };
                        break;
                    case "DropField" when Attr("table") is string name && Attr("name") is string column && tables.TryGetValue(name, out List<TableColumn> dropped):
                        dropped.RemoveAll(c => c.Name == column);
                        // Dropping a column drops its indexes.
                        if (state.Indexes.TryGetValue(name, out var gone)) gone.RemoveAll(i => i.Columns.Contains(column));
                        break;
                    case "RenameField" when Attr("table") is string name && Attr("from") is string from && Attr("to") is string to && tables.TryGetValue(name, out List<TableColumn> renamed):
                        int i = renamed.FindIndex(c => c.Name == from);
                        if (i >= 0) renamed[i] = renamed[i] with { Name = to, Declaration = NameSpan(step, "to") };
                        if (state.Indexes.TryGetValue(name, out var renaming))
                            for (int n = 0; n < renaming.Count; n++)
                                renaming[n] = (renaming[n].Columns.Select(c => c == from ? to : c).ToList(), renaming[n].Unique);
                        break;
                    case "AddIndex" when Attr("table") is string name:
                        if (!state.Indexes.TryGetValue(name, out var added)) state.Indexes[name] = added = new();
                        added.Add((NameList.Names(step.GetAttributeValue("columns") ?? string.Empty), Flag(step, "unique")));
                        break;
                    case "DropIndex" when Attr("table") is string name && state.Indexes.TryGetValue(name, out var indexes):
                        List<string> columns = NameList.Names(step.GetAttributeValue("columns") ?? string.Empty);
                        bool unique = Flag(step, "unique");
                        int found = indexes.FindIndex(x => x.Unique == unique && x.Columns.SequenceEqual(columns, StringComparer.Ordinal));
                        if (found >= 0) indexes.RemoveAt(found);
                        break;
                }
            }
            return false;
        }

        /// <summary>A flag argument: <c>unique</c> or <c>unique: true</c>.</summary>
        private static bool Flag(MarkupElement step, string name) =>
            step.GetAttribute(name) is { } a && (a.Value == null || a.ValueText.Trim() is not ("false" or "no"));
    }
}

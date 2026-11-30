using KScript.Metadata;
using KScript.Syntax;

namespace KScript.Language.Analysis
{
    /// <summary>What a parameter of a KScript.Data method takes, read from its type.</summary>
    internal enum ColumnUse
    {
        None,

        /// <summary><c>Self.fields</c>: a field's name, written bare: <c>->order_by(name)</c>.</summary>
        Field,

        /// <summary><c>Self.fields(relations: only)</c>: a relation's name or path: <c>->with(posts.tags)</c>.</summary>
        Relation,

        /// <summary><c>Self</c> on a variadic: names and values of the record's fields, <c>->where(name: 'Joan')</c>, each value of that field's type.</summary>
        Value,
    }

    /// <summary>
    /// The one reader of KScript.Data's method types, for the editor. A method's parameter types say which of its
    /// arguments name the receiver's fields (<c>column: Self.fields</c>), its relations
    /// (<c>relations...: Self.fields(relations: only)</c>), or set fields (<c>values...: Self</c>), and its return type
    /// says what it gives in terms of the receiver's records: <c>Self?</c>, <c>Self[]</c>, or <c>Self[column]</c>, the
    /// type of the field the column argument names. <c>Self</c> is the model's records, or a table's rows.
    /// </summary>
    internal static class DataColumns
    {
        /// <summary>
        /// The type of a variadic that sets a user's fields (<c>fields...: User</c>): the model http.auth.users names,
        /// whatever it is called.
        /// </summary>
        public const string UserFields = "User";

        public static ColumnUse Use(ParameterInfo parameter) => parameter?.Type?.Replace(" ", string.Empty) switch
        {
            "Self.fields" or "Self.fields[]" or "Self.fields|Self.fields[]" => ColumnUse.Field,
            "Self.fields(relations:only)" => ColumnUse.Relation,
            SelfType.Name => parameter.Variadic ? ColumnUse.Value : ColumnUse.None,
            _ => ColumnUse.None,
        };

        /// <summary>The parameter a positional argument fills: the one at its place, or the variadic that takes the rest.</summary>
        public static ParameterInfo Positional(CallableInfo method, int index)
        {
            var parameters = method?.Signatures.FirstOrDefault()?.Parameters;
            if (parameters == null || parameters.Count == 0) return null;
            return index < parameters.Count && !parameters[index].Variadic ? parameters[index]
                : parameters.FirstOrDefault(p => p.Variadic) is ParameterInfo rest && parameters.ToList().IndexOf(rest) <= index ? rest : null;
        }

        /// <summary>
        /// How a named argument that isn't one of the method's own parameters is read: as a field set to a value
        /// (<c>values...: Self</c>), or a field named with an option (<c>->order_by(created_at: desc)</c>, for
        /// <c>columns...: Self.fields</c>). <see cref="ColumnUse.None"/> when names are the method's own.
        /// </summary>
        public static ColumnUse Named(CallableInfo method, string name)
        {
            var parameters = method?.Signatures.FirstOrDefault()?.Parameters;
            if (parameters == null || parameters.Any(p => p.Name == name)) return ColumnUse.None;
            return parameters.Where(p => p.Variadic).Select(Use).FirstOrDefault(u => u is ColumnUse.Value or ColumnUse.Field);
        }

        /// <summary>
        /// What a method whose return type is written with <c>Self</c> gives on this receiver, or null for another
        /// return type. When the records aren't known, a list of unknown items or an unknown value.
        /// </summary>
        public static TypeShape Returns(CallableInfo method, TypeShape receiver, IReadOnlyList<ArgumentNode> args)
        {
            if (SelfType.Parse(method?.ReturnType) is not SelfType self) return null;
            TypeShape record = SelfOf(receiver);
            // A record of a model this file can't see: its relations and scopes aren't known here, so they aren't flagged.
            TypeShape item = record ?? new TypeShape(KType.Record);
            if (self.FieldOf != null)
            {
                // Self[column]: the field the column argument names.
                int at = method.Signatures.FirstOrDefault()?.Parameters.ToList().FindIndex(p => p.Name == self.FieldOf) ?? -1;
                ArgumentNode argument = args?.FirstOrDefault(a => a.Name == self.FieldOf) ?? (at >= 0 && args != null && at < args.Count && args[at].Name == null ? args[at] : null);
                item = record != null && DataTables.Word(argument?.Value) is string column && record.Fields.TryGetValue(column, out FieldInfo field)
                    ? field.Shape ?? TypeShape.Unknown : TypeShape.Unknown;
            }
            bool list = self.List;
            return list ? new TypeShape(KType.List) { Element = item } : item;
        }

        /// <summary>The records a model, a query or a record stands for: Self in its methods' types.</summary>
        public static TypeShape SelfOf(TypeShape receiver) =>
            receiver == null ? null
            : receiver.Kind == KType.Model || receiver.Type == KType.Query ? receiver.Instance
            : receiver.Kind == KType.Record ? receiver
            : null;

        /// <summary>
        /// The record whose fields a <c>Self.fields</c> parameter names, when they are known here: a model's or a
        /// query's records, a record of a declared model or type (<c>$post->is_dirty(title)</c>), or the items of a
        /// list of them (<c>$posts->pluck(title)</c>). Null for maps and lists whose fields aren't known.
        /// </summary>
        public static TypeShape FieldsOf(TypeShape receiver)
        {
            if (receiver == null) return null;
            if (RecordOf(receiver) is TypeShape records) return records;
            if (receiver.Type == KType.List) return FieldsOf(receiver.Element);
            return receiver.Name != null && receiver.Fields.Count > 0 && (receiver.Kind == KType.Record || receiver.Instance == null) ? receiver : null;
        }

        /// <summary>True when a method's parameters name the receiver's fields, so its arguments are checked against them.</summary>
        public static bool NamesFields(CallableInfo method) =>
            method?.Signatures.Any(s => s.Parameters.Any(p => Use(p) != ColumnUse.None)) == true;

        /// <summary>The records a model, or a query on one, gives; null when that isn't known here.</summary>
        public static TypeShape RecordOf(TypeShape receiver)
        {
            TypeShape record = receiver.Kind == KType.Model || receiver.Type == KType.Query ? receiver.Instance : null;
            return record != null && record.Name != null && record.Fields.Count > 0 ? record : null;
        }

        /// <summary>True for a field that is a relation: its value is a record of a model, or a list of them.</summary>
        public static bool IsRelation(FieldInfo field)
        {
            // A model's records; a type's (tags: Tag[]) are values kept in the row, set like any other field.
            TypeShape shape = field.Shape?.Type == KType.List ? field.Shape.Element : field.Shape;
            return shape != null && (shape.Kind == KType.Record || shape.Instance != null);
        }

        /// <summary>
        /// True for a field the database fills in, as the runtime treats it (the key, the timestamps, deleted_at, a
        /// relation's _count): ->create and ->update don't offer it.
        /// </summary>
        public static bool IsGenerated(FieldInfo field) =>
            field.Generated || field.Name is "id" or "created_at" or "updated_at" or "deleted_at";
    }
}

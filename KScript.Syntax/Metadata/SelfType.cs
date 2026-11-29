namespace KScript.Metadata
{
    /// <summary>
    /// The one reader of a method type written with <c>Self</c>: the records a model, a query on it, or one of its
    /// records stands for (or a table's rows, for <c>@db('posts')</c>). A return type may be <c>Self</c>, <c>Self?</c>,
    /// <c>Self[]</c>, or <c>Self[column]</c> (and <c>Self[column][]</c>): the type of the field that the method's
    /// <c>column</c> argument names. A parameter may be <c>Self.fields</c> (a field's name),
    /// <c>Self.fields(relations: only)</c> (a relation's) or, on a variadic, <c>Self</c> (fields and their values).
    /// </summary>
    public sealed record SelfType(bool List, bool Optional, string FieldOf)
    {
        public const string Name = "Self";

        /// <summary>Receivers whose methods may say Self.</summary>
        public static readonly IReadOnlySet<string> Receivers = new HashSet<string>(StringComparer.Ordinal) { KType.Model, KType.Query, KType.Record };

        /// <summary>The return type read, or null when it doesn't say Self.</summary>
        public static SelfType Parse(string type)
        {
            string t = type?.Trim();
            if (t == null || !t.StartsWith(Name, StringComparison.Ordinal)) return null;
            bool list = t.EndsWith("[]", StringComparison.Ordinal);
            if (list) t = t.Substring(0, t.Length - 2);
            bool optional = t.EndsWith('?');
            if (optional) t = t.Substring(0, t.Length - 1);
            if (t == Name) return new SelfType(list, optional, null);
            if (t.Length > Name.Length + 2 && t[Name.Length] == '[' && t.EndsWith(']'))
            {
                string field = t.Substring(Name.Length + 1, t.Length - Name.Length - 2);
                return field.All(c => char.IsLetterOrDigit(c) || c == '_') ? new SelfType(list, optional, field) : null;
            }
            return null;
        }

        /// <summary>
        /// Null when the method's return type is fine as Self goes; otherwise what is wrong: Self on a receiver
        /// that has no records, or Self[x] where x isn't one of its parameters.
        /// </summary>
        public static string Problem(CallableInfo method)
        {
            if (method?.ReturnType?.StartsWith(Name, StringComparison.Ordinal) != true) return null;
            if (Parse(method.ReturnType) is not SelfType self) return $"'{method.ReturnType}' isn't a type: write Self, Self?, Self[] or Self[column].";
            if (!Receivers.Contains(method.ReceiverType)) return $"Self is the records of a model or query, and {method.ReceiverType} has none.";
            if (self.FieldOf != null && !method.Signatures.Any(s => s.Parameters.Any(p => p.Name == self.FieldOf)))
                return $"Self[{self.FieldOf}] names the field its {self.FieldOf} argument gives, but there is no {self.FieldOf} parameter.";
            return null;
        }
    }
}

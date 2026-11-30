namespace KScript.Metadata
{
    /// <summary>How many names a field-name type takes: one (<c>Self.fields</c>), a list (<c>Self.fields[]</c>), or a list whose items may be lists (<c>(Self.fields|Self.fields[])[]</c>).</summary>
    public enum FieldNameShape { One, List, Groups }

    /// <summary>
    /// The one reader of an attribute whose <see cref="AttributeInfo.Type"/> names fields of something: where the fields
    /// come from, and how many it takes. <c>Self</c> is the model the option is on; a capitalised name such as
    /// <c>CreateTable</c> is the enclosing element of that name, whose Fields are the columns; a lowercase name such as
    /// <c>table</c> or <c>references</c> is the table another attribute of the same element names; and a name ending in
    /// <c>.item</c>, such as <c>rows.item</c>, is the items of the list another attribute gives, whose fields are the
    /// names (<c>columns: rows.item.fields[]</c> on a table).
    /// </summary>
    public sealed record FieldNameType(string Source, FieldNameShape Shape)
    {
        public static FieldNameType Of(AttributeInfo attribute) => Parse(attribute?.Type);

        public static FieldNameType Parse(string type)
        {
            string t = type?.Trim();
            if (string.IsNullOrEmpty(t)) return null;
            if (t.StartsWith('(') && t.EndsWith(")[]", StringComparison.Ordinal))
            {
                string[] members = t.Substring(1, t.Length - 4).Split('|');
                if (members.Length == 2 && members[0].EndsWith(".fields", StringComparison.Ordinal) && members[1] == members[0] + "[]")
                    return new FieldNameType(members[0].Substring(0, members[0].Length - 7), FieldNameShape.Groups);
                return null;
            }
            if (t.EndsWith(".fields[]", StringComparison.Ordinal)) return new FieldNameType(t.Substring(0, t.Length - 9), FieldNameShape.List);
            if (t.EndsWith(".fields", StringComparison.Ordinal)) return new FieldNameType(t.Substring(0, t.Length - 7), FieldNameShape.One);
            return null;
        }

        /// <summary>True for the fields of the model the option is on.</summary>
        public bool IsSelf => Source == "Self";

        public bool IsList => Shape != FieldNameShape.One;

        /// <summary>The attribute whose items have the fields (<c>rows</c> for <c>rows.item.fields[]</c>), or null.</summary>
        public string ItemsOf => Source.EndsWith(".item", StringComparison.Ordinal) ? Source.Substring(0, Source.Length - 5) : null;
    }
}

namespace KScript.Metadata
{
    /// <summary>
    /// The one reader of an attribute that names a table (<see cref="AttributeInfo.Type"/> <c>table</c>), such as a
    /// migration column's <c>references: 'posts'</c> or a step's <c>table: 'posts'</c>: the editor offers the tables the
    /// project's migrations make there, and the checker reports a name none of them makes.
    /// </summary>
    public static class TableNameType
    {
        public const string Name = "table";

        public static bool Is(AttributeInfo attribute) => attribute?.Kind == AttributeKind.Text && attribute.Type == Name;
    }
}

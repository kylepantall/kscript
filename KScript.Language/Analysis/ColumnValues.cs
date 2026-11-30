using KScript.Metadata;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// The one reader of an enum column's words (<c>Field(type: enum, values: ...)</c>): a list written in place
    /// (<c>values: [low, high]</c>) or an enum named there (<c>values: NoteColor</c>, <c>values: colours.NoteColor</c>),
    /// whose words the column takes when the migration runs. The checker and completion both read it.
    /// </summary>
    internal static class ColumnValues
    {
        /// <summary>The column's words, or null when it has no values: or names something that isn't a known enum.</summary>
        public static List<string> Of(MarkupElement column, Scope root) => Of(column, root, out _, out _);

        /// <summary>
        /// As <see cref="Of(MarkupElement, Scope)"/>. <paramref name="named"/> is the enum (or the import holding it, then
        /// <paramref name="member"/> is the member's name) when values: names one, null for a written list.
        /// </summary>
        public static List<string> Of(MarkupElement column, Scope root, out Symbol named, out string member)
        {
            named = null;
            member = null;
            if (column?.GetAttribute("values") is not { Value: not null } attribute) return null;
            string text = attribute.ValueText.Trim();
            if (!IsEnumName(text)) return NameList.Names(text);
            int dot = text.IndexOf('.');
            int at = attribute.Span.Start;
            if (dot < 0)
            {
                named = root?.Lookup(text, at);
                return named?.EnumValues;
            }
            named = root?.Lookup(text.Substring(0, dot), at);
            if (named is not { Kind: SymbolKind.Import }) { named = null; return null; }
            member = text.Substring(dot + 1);
            return named.Members.TryGetValue(member, out Symbol e) ? e.EnumValues : null;
        }

        /// <summary>True when the text names an enum (<c>NoteColor</c>, <c>colours.NoteColor</c>) rather than listing words.</summary>
        public static bool IsEnumName(string text) => KScript.Data.Migrations.MigrationElements.IsEnumName(text);
    }
}

using System.Text.RegularExpressions;

using KScript.Syntax;

namespace KScript.Runtime
{
    /// <summary>
    /// Type parameters: <c>fn first&lt;T&gt;(items: T[]): T</c>. When a value is checked, a type parameter is any type
    /// (<c>T[]</c> is a list of anything), and a call keeps it to one: every argument declared <c>T</c> has the same type,
    /// and so does what the function returns.
    /// </summary>
    internal static class Generics
    {
        /// <summary>The names written between &lt; &gt;, or an empty list. <paramref name="error"/> says what is wrong with them.</summary>
        public static IReadOnlyList<string> Names(string text, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
            List<string> names = text.Split(',').Select(n => n.Trim()).ToList();
            foreach (string name in names)
            {
                if (name.Length == 0 || !char.IsUpper(name[0]) || !name.All(Lexer.IsIdentChar))
                {
                    error = $"'{name}' isn't a type parameter. Write names such as T or Item between < and >: fn first<T>(items: T[]): T.";
                    return Array.Empty<string>();
                }
            }
            if (names.Distinct(StringComparer.Ordinal).Count() != names.Count) error = "Each type parameter is named once.";
            return names;
        }

        /// <summary>The type with each type parameter in it replaced by any: T[] is any[], T? is any?.</summary>
        public static string Erase(string type, IReadOnlyList<string> generics)
        {
            if (type == null || generics == null || generics.Count == 0) return type;
            return Regex.Replace(type, @"\b(" + string.Join("|", generics.Select(Regex.Escape)) + @")\b", "any");
        }

        /// <summary>The type parameter a type is on its own (T, or T? for one that may be null), or null.</summary>
        public static string Bare(string type, IReadOnlyList<string> generics)
        {
            if (type == null || generics == null || generics.Count == 0) return null;
            string t = type.Trim().TrimEnd('?').Trim();
            return generics.Contains(t, StringComparer.Ordinal) ? t : null;
        }
    }
}

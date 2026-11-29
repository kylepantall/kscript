using KScript.Syntax;

namespace KScript.Metadata
{
    /// <summary>
    /// The one reader of a word union written as a type: <c>serif|sans|mono</c>. A member that names a built-in type is
    /// that type (<c>int|uuid</c>), so a word that is also a type's name is quoted to mean the word: <c>text|'json'</c>.
    /// The catalog writes the words a built-in option or parameter allows this way, and the interpreter, the editor and
    /// the docs all read them back through here.
    /// </summary>
    public static class WordUnion
    {
        /// <summary>
        /// The words of a union made only of words (<c>serif|sans|mono</c>, <c>text|'json'</c>), or null for anything
        /// else: a single word, a union with a type in it (<c>model|string</c>), or no text.
        /// </summary>
        public static IReadOnlyList<string> Words(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return null;
            List<string> members = TopLevel(type.Trim(), '|');
            if (members.Count < 2) return null;
            var words = new List<string>(members.Count);
            foreach (string member in members)
            {
                string m = member.Trim();
                if (QuotedWord(m) is string quoted)
                {
                    words.Add(quoted);
                    continue;
                }
                if (!IsWord(m) || KType.IsBuiltInName(m)) return null;
                words.Add(m);
            }
            return words;
        }

        /// <summary>The words a list of them may hold, <c>(index|show|store)[]</c>, or null for any other type.</summary>
        public static IReadOnlyList<string> ListWords(string type)
        {
            string t = type?.Trim();
            if (t == null || !t.StartsWith('(') || !t.EndsWith(")[]", StringComparison.Ordinal)) return null;
            return Words(t.Substring(1, t.Length - 4));
        }

        /// <summary>The words written as a union, with any word that names a built-in type quoted: <c>text|'json'|'markdown'</c>.</summary>
        public static string Write(IEnumerable<string> words) =>
            string.Join("|", words.Select(w => KType.IsBuiltInName(w) || !IsWord(w) ? "'" + w + "'" : w));

        /// <summary>True for a bare word a union can hold: letters, digits, <c>_</c> and <c>-</c> (<c>author-year</c>, <c>set_null</c>).</summary>
        public static bool IsWord(string text) =>
            !string.IsNullOrEmpty(text) && (Lexer.IsIdentStart(text[0]) || char.IsDigit(text[0])) && text.All(c => Lexer.IsIdentChar(c) || c == '-');

        /// <summary>The text of a quoted word (<c>'email'</c>, <c>'+='</c>), or null.</summary>
        public static string QuotedWord(string text)
        {
            string t = text.Trim();
            if (t.Length < 3 || t[0] is not ('\'' or '"') || t[t.Length - 1] != t[0]) return null;
            string inner = t.Substring(1, t.Length - 2);
            // A word, or a symbol such as '+=': anything but quotes, spaces and |.
            return inner.Length > 0 && inner.All(c => c is not ('\'' or '"' or '|') && !char.IsWhiteSpace(c)) ? inner : null;
        }

        /// <summary>The top-level pieces of <paramref name="text"/> between <paramref name="separator"/>s, outside brackets and quotes.</summary>
        public static List<string> TopLevel(string text, char separator)
        {
            var parts = new List<string>();
            int depth = 0, from = 0;
            char quote = '\0';
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                    continue;
                }
                if (c is '\'' or '"') quote = c;
                else if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}') depth--;
                else if (c == separator && depth == 0)
                {
                    parts.Add(text.Substring(from, i - from));
                    from = i + 1;
                }
            }
            parts.Add(text.Substring(from));
            return parts;
        }
    }
}

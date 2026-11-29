namespace KScript.Syntax.Text
{
    /// <summary>
    /// Reading text at its top level: outside brackets (<c>( [ {</c>) and quoted strings, which follow
    /// <see cref="Quotes"/>' escapes. Splitting <c>a, f(b, c), 'd,e'</c> on commas, or a union on <c>|</c>, and finding
    /// the bracket that closes another all use it.
    /// </summary>
    public static class TopLevel
    {
        /// <summary>The pieces of <paramref name="text"/> between top-level <paramref name="separator"/>s, as written (not trimmed).</summary>
        public static List<string> Split(string text, char separator) => Parts(text, separator).Select(p => p.Text).ToList();

        /// <summary>The pieces of <paramref name="text"/> between top-level <paramref name="separator"/>s, each with where it starts.</summary>
        public static IEnumerable<(string Text, int Start)> Parts(string text, char separator)
        {
            text ??= string.Empty;
            int start = 0;
            foreach (int at in Separators(text, separator))
            {
                yield return (text.Substring(start, at - start), start);
                start = at + 1;
            }
            yield return (text.Substring(start), start);
        }

        /// <summary>Where the first top-level <paramref name="target"/> at or after <paramref name="from"/> is, or -1.</summary>
        public static int IndexOf(string text, char target, int from = 0) =>
            Separators(text ?? string.Empty, target, from).DefaultIfEmpty(-1).First();

        private static IEnumerable<int> Separators(string text, char separator, int from = 0)
        {
            int depth = 0;
            char quote = '\0';
            for (int i = from; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    if (Quotes.IsEscape(text, i, text.Length, quote)) i++;
                    else if (c == quote) quote = '\0';
                    continue;
                }
                if (c == separator && depth == 0) yield return i;
                else if (c is '\'' or '"') quote = c;
                else if (c is '(' or '[' or '{') depth++;
                // A stray closing bracket doesn't hide the separators after it.
                else if (c is ')' or ']' or '}' && depth > 0) depth--;
            }
        }

        /// <summary>
        /// The bracket that closes the one at <paramref name="open"/>, skipping strings and nested brackets, or -1. With
        /// <paramref name="withinLine"/> the search stops at the end of the line.
        /// </summary>
        public static int MatchingClose(string text, int open, bool withinLine = false)
        {
            int depth = 0;
            char quote = '\0';
            for (int i = open; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    if (Quotes.IsEscape(text, i, text.Length, quote)) i++;
                    else if (c == quote) quote = '\0';
                    continue;
                }
                switch (c)
                {
                    case '\'' or '"':
                        quote = c;
                        break;
                    case '(' or '[' or '{':
                        depth++;
                        break;
                    case ')' or ']' or '}':
                        if (--depth == 0) return i;
                        break;
                    case '\n' when withinLine:
                        return -1;
                }
            }
            return -1;
        }

        /// <summary>The bracket that the one at <paramref name="close"/> closes, reading backwards past strings and nested brackets, or -1.</summary>
        public static int MatchingOpen(string text, int close)
        {
            int depth = 0;
            char quote = '\0';
            for (int i = close; i >= 0; i--)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    // Reading backwards, a quote is escaped when an odd number of backslashes come before it.
                    if (c == quote && !(quote == '"' && EscapedFromBehind(text, i))) quote = '\0';
                    continue;
                }
                if (c is '\'' or '"') quote = c;
                else if (c is ')' or ']' or '}') depth++;
                else if (c is '(' or '[' or '{' && --depth == 0) return i;
            }
            return -1;
        }

        private static bool EscapedFromBehind(string text, int at)
        {
            int backslashes = 0;
            for (int b = at - 1; b >= 0 && text[b] == '\\'; b--) backslashes++;
            return backslashes % 2 == 1;
        }
    }
}

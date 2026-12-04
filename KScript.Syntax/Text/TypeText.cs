namespace KScript.Syntax.Text
{
    /// <summary>
    /// A type as written: a name (<c>string</c>, <c>Post.title</c>), a quoted word (<c>'draft'</c>) or a bracketed
    /// group (<c>(int|uuid)</c>), then any of <c>[]</c> and arguments in brackets (<c>uuid(v: 4)</c>,
    /// <c>string(min: 1)[]</c>, <c>string[](max: 5)</c>), then a final <c>?</c>. A union (<c>draft|live</c>) is
    /// members of that form between <c>|</c>s. The one reader of type text: the code parser finds where a type ends
    /// with it, and the runtime and the editor read a type's parts with it.
    /// </summary>
    public sealed class TypeText
    {
        private TypeText(string text, string head, IReadOnlyList<string> suffixes, bool optional)
        {
            Text = text;
            Head = head;
            Suffixes = suffixes;
            Optional = optional;
        }

        /// <summary>The whole type, trimmed.</summary>
        public string Text { get; }

        /// <summary>What the suffixes follow: a name, a quoted word or a bracketed group, as written.</summary>
        public string Head { get; }

        /// <summary>The <c>[]</c>s and argument lists (with their brackets) after the head, in order.</summary>
        public IReadOnlyList<string> Suffixes { get; }

        /// <summary>The type ends in <c>?</c>.</summary>
        public bool Optional { get; }

        /// <summary>How many <c>[]</c> the type has.</summary>
        public int ListDepth => Suffixes.Count(s => s == "[]");

        /// <summary>The head is a bracketed group: <c>(int|uuid)[]</c>.</summary>
        public bool IsGroup => Head.Length > 1 && Head[0] == '(';

        /// <summary>The text of the last argument list, inside its brackets (<c>min: 1</c> for <c>string(min: 1)[]</c>), or null.</summary>
        public string ArgsText => Suffixes.LastOrDefault(s => s != "[]") is string args ? args.Substring(1, args.Length - 2).Trim() : null;

        /// <summary>
        /// Reads one type member (no top-level <c>|</c>) that makes up the whole of <paramref name="text"/>, or null when
        /// it isn't written right. Spaces are allowed before <c>[]</c>, arguments and <c>?</c>.
        /// </summary>
        public static TypeText Read(string text)
        {
            string t = (text ?? string.Empty).Trim();
            int head = HeadEnd(t, 0, t.Length);
            if (head <= 0) return null;
            var suffixes = new List<string>();
            int p = head;
            bool optional = false;
            while (true)
            {
                int at = SkipSpaces(t, p);
                if (at + 1 < t.Length && t[at] == '[' && t[at + 1] == ']')
                {
                    suffixes.Add("[]");
                    p = at + 2;
                    continue;
                }
                if (at < t.Length && t[at] == '(')
                {
                    int close = TopLevel.MatchingClose(t, at);
                    if (close < 0) return null;
                    suffixes.Add(t.Substring(at, close + 1 - at));
                    p = close + 1;
                    continue;
                }
                if (at < t.Length && t[at] == '?')
                {
                    optional = true;
                    p = at + 1;
                }
                break;
            }
            return SkipSpaces(t, p) == t.Length ? new TypeText(t, t.Substring(0, head), suffixes, optional) : null;
        }

        /// <summary>
        /// Where the type starting at <paramref name="start"/> in source ends (before <paramref name="limit"/>), or -1
        /// if its arguments aren't closed on the line. A union (<c>draft|live</c>, <c>int | uuid</c>) is one type;
        /// <c>|&gt;</c> and <c>||</c> end it. Returns <paramref name="start"/> when no type starts there.
        /// </summary>
        public static int End(string text, int start, int limit)
        {
            int end = MemberEnd(text, start, limit);
            if (end <= start) return end;
            while (true)
            {
                int bar = SkipSpaces(text, end, limit);
                if (bar >= limit || text[bar] != '|' || bar + 1 < limit && text[bar + 1] is '|' or '>') return end;
                int next = SkipSpaces(text, bar + 1, limit);
                int member = MemberEnd(text, next, limit);
                if (member < 0) return -1;
                if (member == next) return end;
                end = member;
            }
        }

        /// <summary>Where one member of a type starting at <paramref name="start"/> ends: its head, then its [], arguments and ?.</summary>
        public static int MemberEnd(string text, int start, int limit)
        {
            int p = HeadEnd(text, start, limit);
            // A quoted word ('email') is a member as it is.
            if (p <= start || text[start] is '\'' or '"') return p;
            while (p < limit)
            {
                if (text[p] == '[' && p + 1 < limit && text[p + 1] == ']')
                {
                    p += 2;
                    continue;
                }
                int open = SkipSpaces(text, p, limit);
                if (open >= limit || text[open] != '(') break;
                int close = TopLevel.MatchingClose(text, open, withinLine: true);
                if (close < 0 || close >= limit) return -1;
                p = close + 1;
            }
            return p < limit && text[p] == '?' ? p + 1 : p;
        }

        /// <summary>Where the head at <paramref name="start"/> ends: a name with dots, a quoted word on one line or a bracketed group. -1 for an open group.</summary>
        private static int HeadEnd(string text, int start, int limit)
        {
            int p = start;
            if (p >= limit) return p;
            if (text[p] is '\'' or '"')
            {
                int close = text.IndexOf(text[p], p + 1);
                int line = text.IndexOf('\n', p);
                return close > p && close < limit && (line < 0 || close < line) ? close + 1 : p;
            }
            if (text[p] == '(')
            {
                int close = TopLevel.MatchingClose(text, p, withinLine: true);
                return close < 0 || close >= limit ? -1 : close + 1;
            }
            while (p < limit && (Lexer.IsIdentChar(text[p]) || text[p] == '.')) p++;
            return p;
        }

        private static int SkipSpaces(string text, int p, int limit = -1)
        {
            if (limit < 0) limit = text.Length;
            while (p < limit && text[p] is ' ' or '\t') p++;
            return p;
        }

        #region Helpers

        /// <summary>The members of a union (<c>draft|live</c>, <c>int | uuid</c>), trimmed; one member for any other type.</summary>
        public static List<string> Members(string text) =>
            TopLevel.Split((text ?? string.Empty).Trim(), '|').Select(m => m.Trim()).ToList();

        /// <summary>True when the type is a union of two or more members.</summary>
        public static bool IsUnion(string text) => Members(text).Count > 1;

        /// <summary>The type without a final <c>?</c>: <c>string[]?</c> is <c>string[]</c>.</summary>
        public static string WithoutOptional(string text)
        {
            string t = (text ?? string.Empty).Trim();
            return t.EndsWith('?') ? t.Substring(0, t.Length - 1).TrimEnd() : t;
        }

        /// <summary>
        /// The type without the arguments given where it is used, keeping its <c>[]</c> and <c>?</c>:
        /// <c>uuid(v: 4)</c> is <c>uuid</c>, <c>string[](max: 5)</c> is <c>string[]</c>. Other text is returned as it is.
        /// </summary>
        public static string WithoutArguments(string text)
        {
            if (Read(text) is not TypeText type || type.IsGroup || !type.Suffixes.Any(s => s != "[]")) return text;
            return type.Head + string.Concat(Enumerable.Repeat("[]", type.ListDepth)) + (type.Optional ? "?" : string.Empty);
        }

        /// <summary>
        /// The type's name without its arguments, <c>[]</c>s and <c>?</c>: <c>string(min: 1)[]?</c> is <c>string</c>.
        /// Text that isn't a single type (a union, a group) is returned trimmed of a final <c>?</c> and <c>[]</c>s.
        /// </summary>
        public static string Bare(string text)
        {
            if (Read(text) is TypeText type && !type.IsGroup) return type.Head;
            string t = WithoutOptional(text);
            while (t.EndsWith("[]", StringComparison.Ordinal)) t = t.Substring(0, t.Length - 2).TrimEnd();
            return t;
        }

        /// <summary>True when the type is a list: <c>string[]</c>, <c>string[]?</c>, <c>string(min: 1)[]</c>, <c>string[](max: 5)</c>.</summary>
        public static bool IsList(string text) =>
            Read(text) is TypeText type ? type.ListDepth > 0 : WithoutOptional(text).EndsWith("[]", StringComparison.Ordinal);

        /// <summary>The type of a list's items, or null when the type isn't a list: <c>string[]?</c> gives <c>string</c>, <c>int[][]</c> gives <c>int[]</c>.</summary>
        public static string ItemOf(string text)
        {
            string t = WithoutOptional(text);
            return t.EndsWith("[]", StringComparison.Ordinal) ? t.Substring(0, t.Length - 2).TrimEnd() : null;
        }

        /// <summary>
        /// The item type of a set of one type, <c>string</c> for <c>set(of: string)</c>, or null when the type isn't
        /// written so (a plain <c>set</c>, or a list of sets: <c>set(of: int)[]</c>). The runtime and the editor read
        /// set types with it.
        /// </summary>
        public static string SetItem(string text)
        {
            if (Read(WithoutOptional(text)) is not { IsGroup: false, Head: "set", Suffixes.Count: 1 } t || t.Suffixes[0] == "[]") return null;
            return SetItemInside(t.Suffixes[0].Substring(1, t.Suffixes[0].Length - 2));
        }

        /// <summary>The type after <c>of:</c> in the brackets of <c>set(of: string)</c>, or null when that isn't what they hold.</summary>
        public static string SetItemInside(string inside)
        {
            string s = (inside ?? string.Empty).Trim();
            if (!s.StartsWith("of", StringComparison.Ordinal)) return null;
            s = s.Substring(2).TrimStart();
            if (!s.StartsWith(":", StringComparison.Ordinal)) return null;
            s = s.Substring(1).Trim();
            return s.Length > 0 ? s : null;
        }

        #endregion
    }
}

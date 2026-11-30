using System;
using System.Collections.Generic;
using System.Linq;

using KScript.Syntax.Text;

namespace KScript.Metadata
{
    /// <summary>
    /// Reads a list of names written in an attribute: an array literal, <c>[log, cors, throttle:30]</c> (the usual
    /// form in .kscript files), or the older comma separated text, <c>"log, cors, throttle:30"</c>. Both mean the same.
    /// </summary>
    public static class NameList
    {
        /// <summary>
        /// Each name with its offset in <paramref name="text"/>, without brackets, commas or spaces around it. With
        /// <paramref name="bars"/>, <c>|</c> separates names too: <c>NotFound | Conflict</c>.
        /// </summary>
        public static IEnumerable<(string Name, int Start)> Split(string text, bool bars = false)
        {
            if (string.IsNullOrEmpty(text)) yield break;
            int i = 0;
            while (i < text.Length)
            {
                while (i < text.Length && (IsSeparator(text[i]) || bars && text[i] == '|'))
                {
                    i++;
                }
                int start = i;
                char quote = '\0';
                while (i < text.Length && (quote != '\0' || (text[i] != ',' && text[i] != '[' && text[i] != ']' && !(bars && text[i] == '|'))))
                {
                    if (quote != '\0') { if (Quotes.IsEscape(text, i, text.Length, quote)) i++; else if (text[i] == quote) quote = '\0'; }
                    else if (text[i] == '\'' || text[i] == '"') quote = text[i];
                    i++;
                }
                string name = text.Substring(start, Math.Min(i, text.Length) - start).TrimEnd();
                if (Quotes.TryUnquoteWhole(name, out string inside))
                {
                    // ['paper.pdf', 'paper.docx']: text in a list is quoted, and the name is what is inside.
                    name = inside;
                    start++;
                }
                if (name.Length > 0) yield return (name, start);
            }
        }

        /// <summary>
        /// The offset of each comma with no name before it (<c>[,,, id]</c>, <c>[a,, b]</c>): each is an error, as in any
        /// other comma-separated list (<see cref="Commas.Empty"/>).
        /// </summary>
        public static IEnumerable<int> EmptySlots(string text)
        {
            if (string.IsNullOrEmpty(text)) yield break;
            bool awaiting = true;
            char quote = '\0';
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    if (Quotes.IsEscape(text, i, text.Length, quote)) i++;
                    else if (c == quote) quote = '\0';
                    continue;
                }
                if (c == ',')
                {
                    if (awaiting) yield return i;
                    awaiting = true;
                }
                else if (c == '[') awaiting = true;
                else if (c == ']') awaiting = false;
                else if (!char.IsWhiteSpace(c))
                {
                    awaiting = false;
                    if (c is '\'' or '"') quote = c;
                }
            }
        }

        /// <summary>The names alone.</summary>
        public static List<string> Names(string text, bool bars = false) => Split(text, bars).Select(n => n.Name).ToList();

        /// <summary>
        /// The groups of a list of names, where an inner array is one group: <c>[email, [team, slug]]</c> is
        /// <c>email</c> on its own and <c>team</c> with <c>slug</c>. Each name keeps its offset in <paramref name="text"/>.
        /// </summary>
        public static List<List<(string Name, int Start)>> Groups(string text)
        {
            var groups = new List<List<(string Name, int Start)>>();
            if (string.IsNullOrEmpty(text)) return groups;
            int from = 0, to = text.Length;
            string trimmed = text.Trim();
            if (IsArray(trimmed))
            {
                from = text.IndexOf('[') + 1;
                to = text.LastIndexOf(']');
            }
            int depth = 0, start = from;
            char quote = '\0';
            for (int i = from; i <= to; i++)
            {
                char c = i < to ? text[i] : ',';
                if (quote != '\0')
                {
                    if (Quotes.IsEscape(text, i, to, quote)) i++;
                    else if (c == quote) quote = '\0';
                    continue;
                }
                if (c == '\'' || c == '"') quote = c;
                else if (c == '[') depth++;
                else if (c == ']') depth--;
                else if (c == ',' && depth <= 0)
                {
                    List<(string Name, int Start)> group = Split(text.Substring(start, i - start)).Select(n => (n.Name, n.Start + start)).ToList();
                    if (group.Count > 0) groups.Add(group);
                    start = i + 1;
                    depth = 0;
                }
            }
            return groups;
        }

        /// <summary>True when the text is written as an array literal: <c>[a, b]</c>.</summary>
        public static bool IsArray(string text)
        {
            string t = text?.Trim() ?? string.Empty;
            return t.StartsWith("[", StringComparison.Ordinal) && t.EndsWith("]", StringComparison.Ordinal);
        }

        private static bool IsSeparator(char c) => char.IsWhiteSpace(c) || c == ',' || c == '[' || c == ']';
    }
}

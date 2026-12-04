using System.Text;
using System.Text.RegularExpressions;

namespace KScript.Runtime
{
    /// <summary>
    /// A regex layout with blank: on ->shapes(): blank cells are read as <see cref="Placeholder"/>, and every part of the
    /// regex that matches one character (a letter, an escape such as \d, a class such as [a-z]) is rewritten to accept
    /// the placeholder too, so a blank cell fits anything the regex wants there. Groups, anchors, quantifiers and
    /// back-references are kept as written; a back-reference compares the cells as read, blanks included.
    /// </summary>
    internal static class BlankRegex
    {
        /// <summary>A private-use character no input holds, standing for a blank cell.</summary>
        public const char Placeholder = '';

        private static readonly string Accept = "|\\uE000)";

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Regex, Regex> Cache = new();

        public static Regex Rewrite(Regex regex) =>
            Cache.GetValue(regex, r => new Regex(RewritePattern(r.ToString(), (r.Options & RegexOptions.IgnorePatternWhitespace) != 0), r.Options, r.MatchTimeout));

        internal static string RewritePattern(string pattern, bool spaced)
        {
            var output = new StringBuilder();
            void Atom(string atom) => output.Append("(?:").Append(atom).Append(Accept);
            int i = 0;
            while (i < pattern.Length)
            {
                char c = pattern[i];
                switch (c)
                {
                    case '\\':
                    {
                        int start = i;
                        i += 2;
                        if (start + 1 >= pattern.Length) { output.Append(pattern, start, pattern.Length - start); break; }
                        char e = pattern[start + 1];
                        // Anchors and back-references keep their meaning.
                        if ("bBAzZG".IndexOf(e) >= 0 || char.IsDigit(e) && e != '0') { while (e != '0' && i < pattern.Length && char.IsDigit(pattern[i]) && char.IsDigit(e)) i++; output.Append(pattern, start, i - start); break; }
                        if (e == 'k' && i < pattern.Length && pattern[i] is '<' or '\'' or '{')
                        {
                            char close = pattern[i] == '<' ? '>' : pattern[i] == '{' ? '}' : '\'';
                            int end = pattern.IndexOf(close, i + 1);
                            i = end < 0 ? pattern.Length : end + 1;
                            output.Append(pattern, start, i - start);
                            break;
                        }
                        if (e is 'p' or 'P' && i < pattern.Length && pattern[i] == '{') { int end = pattern.IndexOf('}', i); i = end < 0 ? pattern.Length : end + 1; }
                        else if (e == 'u') i = Math.Min(pattern.Length, i + 4);
                        else if (e == 'x') i = Math.Min(pattern.Length, i + 2);
                        else if (e == 'c') i = Math.Min(pattern.Length, i + 1);
                        Atom(pattern.Substring(start, i - start));
                        break;
                    }
                    case '[':
                    {
                        int start = i++;
                        if (i < pattern.Length && pattern[i] == '^') i++;
                        if (i < pattern.Length && pattern[i] == ']') i++;
                        while (i < pattern.Length && pattern[i] != ']') i += pattern[i] == '\\' ? 2 : 1;
                        i = Math.Min(pattern.Length, i + 1);
                        Atom(pattern.Substring(start, i - start));
                        break;
                    }
                    case '(':
                    {
                        int start = i++;
                        if (i < pattern.Length && pattern[i] == '?')
                        {
                            i++;
                            if (i < pattern.Length && pattern[i] == '<' && i + 1 < pattern.Length && pattern[i + 1] is '=' or '!') i += 2;
                            else if (i < pattern.Length && pattern[i] is '<' or '\'')
                            {
                                int end = pattern.IndexOf(pattern[i] == '<' ? '>' : '\'', i + 1);
                                i = end < 0 ? pattern.Length : end + 1;
                            }
                            else if (i < pattern.Length && pattern[i] is ':' or '=' or '!' or '>') i++;
                            else
                            {
                                // Inline options: (?i) or (?i:...).
                                while (i < pattern.Length && (char.IsLetter(pattern[i]) || pattern[i] == '-')) i++;
                                if (i < pattern.Length && pattern[i] is ':' or ')') i++;
                            }
                        }
                        output.Append(pattern, start, i - start);
                        break;
                    }
                    case '{':
                    {
                        // A quantifier {2} or {2,5}; a { that isn't one is a plain character.
                        Match quantifier = Regex.Match(pattern.Substring(i), @"^\{\d+(,\d*)?\}");
                        if (quantifier.Success) { output.Append(quantifier.Value); i += quantifier.Length; }
                        else { Atom("\\{"); i++; }
                        break;
                    }
                    case '#' when spaced:
                    {
                        int end = pattern.IndexOf('\n', i);
                        i = end < 0 ? pattern.Length : end;
                        break;
                    }
                    case ')': case '|': case '*': case '+': case '?': case '^': case '$': case '.':
                        output.Append(c);
                        i++;
                        break;
                    default:
                        if (spaced && char.IsWhiteSpace(c)) { i++; break; }
                        Atom(c.ToString());
                        i++;
                        break;
                }
            }
            return output.ToString();
        }
    }
}

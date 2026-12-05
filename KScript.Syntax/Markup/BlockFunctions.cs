using System;
using System.Linq;

namespace KScript.Syntax.Markup
{
    /// <summary>
    /// Block functions, <c>$nums->map(fn(n) { doubled = $n * 2; return $doubled + 1 })</c>: a function whose body is
    /// statements. <see cref="CodeParser"/> reads the statements into <see cref="MarkupDocument.FunctionBlocks"/>; the
    /// expression parser keeps the block as a <see cref="KScript.Syntax.FunctionBlockNode"/> that points to them.
    /// </summary>
    public static class BlockFunctions
    {
        /// <summary>What to write where a block function can't go.</summary>
        public const string Instead = "write fn(n) => value, or declare a <fn> and pass it as @name.";

        /// <summary>A block function written where there are no statements to read: an XML attribute or a text template.</summary>
        public const string OnlyInCode = "A fn block { } holds statements, so it works in .kscript files. Here, " + Instead;

        /// <summary>
        /// True when a block function's body gives a value: a <c>return</c> with a value somewhere in it, not counting the
        /// returns of the block functions nested inside it, or a <c>throw</c>. <c>by: fn(item) { }</c> gives null for every item.
        /// </summary>
        public static bool GivesValue(MarkupElement body) =>
            body.Children.OfType<MarkupElement>().Any(e => e.Name switch
            {
                "return" => !string.IsNullOrWhiteSpace(e.GetAttributeValue("value")),
                // A block that stops with an error (fn(n) { throw ... }) never gets to give null.
                "throw" => true,
                "fn" => false,
                _ => GivesValue(e),
            });

        /// <summary>The one wording for a block function that never gives a value where its call uses what it gives.</summary>
        public static string NoValue(string parameter, MarkupElement body) =>
            (!body.Children.OfType<MarkupElement>().Any() ? "This fn block is empty" : "This fn block never returns a value")
            + $", so it gives null each time it is called, and '{parameter}' uses what it gives. Return a value: fn(item) {{ return ... }}, or write fn(item) => value.";

        /// <summary>
        /// True when the <c>{</c> at <paramref name="brace"/>, after a match arm's <c>=&gt;</c>, opens a block of statements
        /// (<c>_ =&gt; { throw Validation "..." }</c>) rather than a map (<c>_ =&gt; { name: 'Ada' }</c>). A map starts with a key and
        /// a colon; anything else, an empty <c>{ }</c> included, is statements, as in a match statement's arms. The caller
        /// knows the brace is in a match's arms.
        /// </summary>
        public static bool OpensArmBody(string text, int brace)
        {
            int p = brace - 1;
            while (p >= 0 && text[p] is ' ' or '\t') p--;
            if (p < 1 || text[p] != '>' || text[p - 1] != '=') return false;
            return !OpensMap(text, brace);
        }

        /// <summary>True when the <c>{</c> at <paramref name="brace"/> starts a map: a key (a name, quoted text or a number) and a colon come first.</summary>
        private static bool OpensMap(string text, int brace)
        {
            int p = brace + 1;
            while (true)
            {
                while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
                if (p + 1 < text.Length && text[p] == '/' && text[p + 1] == '/')
                {
                    while (p < text.Length && text[p] != '\n') p++;
                    continue;
                }
                break;
            }
            if (p >= text.Length) return false;
            char c = text[p];
            if (c is '\'' or '"')
            {
                int close = text.IndexOf(c, p + 1);
                if (close < 0) return false;
                p = close + 1;
            }
            else if (Lexer.IsIdentStart(c) || char.IsDigit(c))
            {
                while (p < text.Length && Lexer.IsIdentChar(text[p])) p++;
            }
            else
            {
                return false;
            }
            while (p < text.Length && text[p] is ' ' or '\t') p++;
            return p < text.Length && text[p] == ':' && (p + 1 >= text.Length || text[p + 1] != ':');
        }

        /// <summary>
        /// True when the <c>{</c> at <paramref name="brace"/> holds a match expression's arms: <c>match $button {</c>, with
        /// the match written between <paramref name="from"/> and the brace (<c>return match $x {</c>, <c>= match .kind {</c>).
        /// </summary>
        public static bool OpensMatchArms(string text, int from, int brace)
        {
            // The last match keyword at the brace's own depth, forgotten at anything that ends its value first.
            int depth = 0, found = -1;
            for (int p = Math.Max(0, from); p < brace; p++)
            {
                char c = text[p];
                if (c is '\'' or '"')
                {
                    int close = p + 1;
                    while (close < brace && text[close] != c) close += text[close] == '\\' ? 2 : 1;
                    p = close;
                    continue;
                }
                if (c is '(' or '[' or '{') { depth++; found = -1; continue; }
                if (c is ')' or ']' or '}') { depth--; found = -1; continue; }
                if (depth != 0) continue;
                if (c is ',' or ';' or '\n' || c == '=' && p + 1 < brace && text[p + 1] == '>') { found = -1; continue; }
                if (c == 'm' && string.CompareOrdinal(text, p, "match", 0, 5) == 0 && (p + 5 >= text.Length || !Lexer.IsIdentChar(text[p + 5]))
                    && (p == 0 || !(Lexer.IsIdentChar(text[p - 1]) || text[p - 1] is '$' or '.' or '@' or '>')))
                {
                    found = p;
                    p += 4;
                }
            }
            return found >= 0 && depth == 0;
        }

        /// <summary>
        /// True when the <c>{</c> at <paramref name="brace"/> opens a block function's body: <c>fn(params)</c>, on the same
        /// line, comes before it. Not for <c>$fn(...)</c>, <c>.fn(...)</c>, <c>@fn(...)</c> or <c>-&gt;fn(...)</c>.
        /// </summary>
        public static bool OpensBody(string text, int brace)
        {
            int p = brace - 1;
            while (p >= 0 && text[p] is ' ' or '\t') p--;
            if (p < 0 || text[p] != ')') return false;
            int depth = 0;
            for (; p >= 0; p--)
            {
                char c = text[p];
                if (c is '\n' or '\'' or '"') return false;
                if (c == ')') depth++;
                else if (c == '(' && --depth == 0) break;
            }
            if (p < 0) return false;
            p--;
            while (p >= 0 && text[p] is ' ' or '\t') p--;
            if (p < 1 || text[p] != 'n' || text[p - 1] != 'f') return false;
            int before = p - 2;
            return before < 0 || !(Lexer.IsIdentChar(text[before]) || text[before] is '$' or '.' or '@' || text[before] == '>' && before > 0 && text[before - 1] == '-');
        }
    }
}

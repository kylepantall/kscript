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

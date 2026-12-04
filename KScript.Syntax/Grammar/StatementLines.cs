namespace KScript.Syntax.Grammar
{
    /// <summary>
    /// Where a .kscript statement carries on onto the next line: the one rule the parser and the formatter share,
    /// built on the <see cref="Lexicon"/>'s continuation tables.
    /// </summary>
    public static class StatementLines
    {
        /// <summary>
        /// True when the code of a line (<paramref name="line"/>, with no trailing comment) ends with an operator or word
        /// that carries the statement on. A regex literal's closing <c>/</c> isn't division, so it ends the line.
        /// </summary>
        public static bool EndsWithContinuation(string line)
        {
            line = line.TrimEnd();
            if (line.Length == 0) return false;
            if (CastSyntax.ContinuesAfter(line) is bool cast) return cast;
            if (EndsWithRegex(line)) return false;
            if (Lexicon.TrailingContinuations.Any(op => line.EndsWith(op, StringComparison.Ordinal))) return true;
            return Lexicon.WordContinuations.Any(w => line.EndsWith(" " + w, StringComparison.Ordinal));
        }

        /// <summary>
        /// True when the line starting at <paramref name="p"/> (spaces before the code are skipped) continues the line before.
        /// Lines that hold only a // comment are looked past, so a note between the steps of a chain doesn't end it.
        /// </summary>
        public static bool StartsWithContinuation(string text, int p)
        {
            while (true)
            {
                while (p < text.Length && (text[p] == ' ' || text[p] == '\t')) p++;
                if (p + 1 >= text.Length || text[p] != '/' || text[p + 1] != '/') break;
                int newline = text.IndexOf('\n', p);
                if (newline < 0) return false;
                p = newline + 1;
            }
            if (CastSyntax.StartsLine(text, p) || ExpressionParser.StartsArrowCatch(text, p)) return true;
            // .count = 1 and .save() start statements of their own: the record's member (see LambdaNode.DotName).
            if (p + 1 < text.Length && text[p] == '.' && Lexer.IsIdentStart(text[p + 1])) return false;
            if (Lexicon.LeadingContinuations.Any(op => string.CompareOrdinal(text, p, op, 0, op.Length) == 0)) return true;
            foreach (string w in Lexicon.WordContinuations)
            {
                if (string.CompareOrdinal(text, p, w, 0, w.Length) == 0 && p + w.Length < text.Length && text[p + w.Length] == ' ') return true;
            }
            return false;
        }

        /// <summary>True when the line ends with a regex literal (<c>pattern: /^[a-z]+$/</c>), read the way the lexer reads one.</summary>
        public static bool EndsWithRegex(string line)
        {
            if (!line.EndsWith('/') || line.EndsWith("//", StringComparison.Ordinal)) return false;
            List<Token> tokens = Lexer.Tokenize(line);
            return tokens.Count > 0 && tokens[^1].Kind == TokenKind.Regex;
        }
    }
}

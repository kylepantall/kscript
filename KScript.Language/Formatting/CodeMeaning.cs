using System.Text;

using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Formatting
{
    /// <summary>
    /// Decides whether two parses of a <c>.kscript</c> file mean the same: the same elements, in the same order, with
    /// the same attributes, text and comments. Expressions may differ only in whitespace that can't matter: spaces
    /// next to punctuation, and how many spaces or line breaks separate two words. Text in quotes must match exactly.
    /// Blank lines are layout, not meaning.
    /// </summary>
    public static class CodeMeaning
    {
        public static bool Same(MarkupDocument a, MarkupDocument b, out string difference)
        {
            difference = null;
            if (b.Diagnostics.Any(d => d.Severity == Syntax.DiagnosticSeverity.Error) && !a.Diagnostics.Any(d => d.Severity == Syntax.DiagnosticSeverity.Error))
            {
                var d = b.Diagnostics.First(x => x.Severity == Syntax.DiagnosticSeverity.Error);
                difference = "the result has an error: " + d.Message;
                return false;
            }
            return SameNodes(a.Children, b.Children, a, ref difference);
        }

        /// <summary>
        /// The nodes that matter, each with the text of a run of // comments it starts: a // comment the formatter broke
        /// over two lines is still the same comment, so a run of // lines is compared as one text, word for word.
        /// </summary>
        private static List<(MarkupNode Node, string Comment)> Significant(List<MarkupNode> nodes)
        {
            var result = new List<(MarkupNode Node, string Comment)>();
            foreach (MarkupNode n in nodes)
            {
                if (n is MarkupText t && t.IsWhitespace && !t.IsCData) continue;
                bool line = n is MarkupComment c && !c.IsBlock && c.Plain;
                if (line && result.Count > 0 && result[result.Count - 1].Comment != null)
                {
                    var last = result[result.Count - 1];
                    result[result.Count - 1] = (last.Node, last.Comment + " " + ((MarkupComment)n).Text);
                    continue;
                }
                result.Add((n, line ? ((MarkupComment)n).Text : null));
            }
            return result;
        }

        /// <summary>
        /// A /// description is prose, not an expression: the formatter may reflow its lines, so it is compared word
        /// for word. A blank line or a line starting a @tag still starts a new part, and an apostrophe is just a letter.
        /// </summary>
        internal static string Prose(string s)
        {
            var parts = new List<string>();
            var current = new List<string>();
            foreach (string line in (s ?? string.Empty).Replace("\r\n", "\n").Split('\n'))
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed[0] == '@')
                {
                    if (current.Count > 0) parts.Add(Words(string.Join(" ", current)));
                    current.Clear();
                    if (trimmed.Length == 0) continue;
                }
                current.Add(trimmed);
            }
            if (current.Count > 0) parts.Add(Words(string.Join(" ", current)));
            return string.Join("\n", parts);
        }

        private static string Words(string s) => string.Join(" ", (s ?? string.Empty).Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));

        private static bool SameNodes(List<MarkupNode> left, List<MarkupNode> right, MarkupDocument source, ref string difference)
        {
            var a = Significant(left);
            var b = Significant(right);
            for (int i = 0; i < Math.Max(a.Count, b.Count); i++)
            {
                if (i >= a.Count || i >= b.Count)
                {
                    difference = "a statement was added or removed near " + Where(source, (i < a.Count ? a[i] : a.LastOrDefault()).Node?.Span.Start ?? 0);
                    return false;
                }
                if (a[i].Comment != null && b[i].Comment != null)
                {
                    if (Words(a[i].Comment) != Words(b[i].Comment))
                    {
                        difference = "a comment changed at " + Where(source, a[i].Node.Span.Start);
                        return false;
                    }
                    continue;
                }
                if (!SameNode(a[i].Node, b[i].Node, source, ref difference)) return false;
            }
            return true;
        }

        private static bool SameNode(MarkupNode a, MarkupNode b, MarkupDocument source, ref string difference)
        {
            string at = Where(source, a.Span.Start);
            switch (a)
            {
                case MarkupElement ea when b is MarkupElement eb:
                    if (ea.Name != eb.Name)
                    {
                        difference = $"<{ea.Name}> became <{eb.Name}> at {at}";
                        return false;
                    }
                    if (ea.Attributes.Count != eb.Attributes.Count)
                    {
                        difference = $"the attributes of {ea.Name} changed at {at}";
                        return false;
                    }
                    for (int i = 0; i < ea.Attributes.Count; i++)
                    {
                        MarkupAttribute x = ea.Attributes[i], y = eb.Attributes[i];
                        // An enum's values mean the same on one line or one per line: compare the values themselves.
                        bool same = x.Name == "description" ? Prose(x.ValueText) == Prose(y.ValueText)
                            : ea.Name == "enum" && x.Name == "values" ? string.Join(",", KScript.Metadata.EnumValues.Read(x.ValueText)) == string.Join(",", KScript.Metadata.EnumValues.Read(y.ValueText))
                            : Normalise(WithoutBlocks(x.Value, ea)) == Normalise(WithoutBlocks(y.Value, eb));
                        if (x.Name != y.Name || !same)
                        {
                            difference = $"{ea.Name} {x.Name} changed at {at}";
                            return false;
                        }
                    }
                    if (ea.FunctionBlocks.Count != eb.FunctionBlocks.Count)
                    {
                        difference = $"a fn block was added or removed at {at}";
                        return false;
                    }
                    // The statements of each fn(n) { ... } in its expressions, compared as statements.
                    for (int i = 0; i < ea.FunctionBlocks.Count; i++)
                    {
                        if (!SameNode(ea.FunctionBlocks[i], eb.FunctionBlocks[i], source, ref difference)) return false;
                    }
                    return SameNodes(ea.Children, eb.Children, source, ref difference);
                case MarkupText ta when b is MarkupText tb:
                    // Quoted "text" must match exactly; unquoted text is an expression (x = 1 becomes <do>x = 1</do>).
                    bool quoted = IsQuoted(source, ta);
                    if (quoted ? Lines(ta.Value) != Lines(tb.Value) : Normalise(WithoutBlocks(ta.Content, ta.Parent)) != Normalise(WithoutBlocks(tb.Content, tb.Parent)))
                    {
                        difference = "text changed at " + at;
                        return false;
                    }
                    return true;
                case MarkupComment ca when b is MarkupComment cb:
                    if (Lines(ca.Text) != Lines(cb.Text))
                    {
                        difference = "a comment changed at " + at;
                        return false;
                    }
                    return true;
                default:
                    difference = "a statement changed kind at " + at;
                    return false;
            }
        }

        /// <summary>
        /// An expression's text with the inside of each block function's { } left out: those statements are compared
        /// as statements (their layout is the formatter's to change), not as part of the expression.
        /// </summary>
        private static string WithoutBlocks(DecodedText value, MarkupElement owner)
        {
            if (value == null) return null;
            string text = value.Value;
            if (owner == null || owner.FunctionBlocks.Count == 0) return text;
            foreach (MarkupElement block in owner.FunctionBlocks.OrderByDescending(b => b.ContentSpan.Start))
            {
                int start = value.FromSource(block.ContentSpan.Start), end = value.FromSource(block.ContentSpan.End);
                if (start < 0 || end < start) continue;
                text = text.Substring(0, start) + " … " + text.Substring(end);
            }
            return text;
        }

        private static bool IsQuoted(MarkupDocument d, MarkupText t)
        {
            int start = t.Content?.SourceSpan.Start ?? t.Span.Start;
            string text = d.Source.Text;
            return (start > 0 && start <= text.Length && text[start - 1] == '"') || (t.Span.Start < text.Length && text[t.Span.Start] is '"' or '`');
        }

        private static string Where(MarkupDocument d, int offset) => "line " + (d.Source.GetPosition(Math.Min(offset, d.Source.Length)).Line + 1);

        private static string Lines(string s) => s?.Replace("\r\n", "\n");

        /// <summary>
        /// An expression with the whitespace that can't matter taken out: quoted strings are kept, whitespace next to
        /// anything but a word character is dropped, and whitespace between two words becomes one space.
        /// </summary>
        internal static string Normalise(string value)
        {
            if (value == null) return null;
            StringBuilder sb = new StringBuilder();
            int i = 0;
            bool pendingSpace = false;
            while (i < value.Length)
            {
                char c = value[i];
                if (c == '\'' || c == '"')
                {
                    if (pendingSpace && sb.Length > 0 && IsWord(sb[sb.Length - 1])) sb.Append(' ');
                    pendingSpace = false;
                    int start = i++;
                    while (i < value.Length && value[i] != c)
                    {
                        if (Quotes.IsEscape(value, i, value.Length, c)) i++;
                        i++;
                    }
                    i = Math.Min(value.Length, i + 1);
                    // A \ at the end of a line joins it to the next, so where a string is broken doesn't matter.
                    sb.Append(LineJoins.Join(value.Substring(start, i - start)));
                    continue;
                }
                if (c == '`' && StringBlock.Read(value, i) is StringBlock block)
                {
                    // A ``` block means its value: its lines can move as long as they keep their indentation inside it.
                    if (pendingSpace && sb.Length > 0 && IsWord(sb[sb.Length - 1])) sb.Append(' ');
                    pendingSpace = false;
                    sb.Append("```").Append(block.Tag).Append('\n').Append(block.Value).Append(block.Error != null ? "\n!" + block.Error : string.Empty).Append("```");
                    i = block.End;
                    continue;
                }
                if (c == '/' && Lexer.RegexCanStart(value, i)
                    && Lexer.SlashPathLiteralEnd(value, i, value.Length) < 0
                    && Lexer.RegexEnd(value, i, value.Length) is int regexEnd && regexEnd > 0)
                {
                    sb.Append(value, i, regexEnd - i);
                    pendingSpace = false;
                    i = regexEnd;
                    continue;
                }
                if (char.IsWhiteSpace(c))
                {
                    pendingSpace = true;
                    i++;
                    continue;
                }
                if (pendingSpace && sb.Length > 0 && IsWord(sb[sb.Length - 1]) && IsWord(c)) sb.Append(' ');
                pendingSpace = false;
                sb.Append(c);
                i++;
            }
            return sb.ToString();
        }

        private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '$' || c == '@';
    }
}

using System.Text;

using KScript.Language.Rules;
using KScript.Syntax;
using KScript.Syntax.Grammar;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Formatting
{
    /// <summary>
    /// Tidies <c>.kscript</c> files (the brace-and-newline format).
    /// <para>
    /// The formatter works on the source text, with a scanner that reads strings, comments and brackets exactly as
    /// <see cref="CodeParser"/> does, and it only ever changes whitespace and statement separators:
    /// indentation by nesting (one level per line that opens brackets, one more for a statement carried onto the next
    /// line), one statement per line (<c>a = 1; b = 2</c> and one-line blocks are split), <c>} else {</c> on one line,
    /// spaces after commas and after the colon of <c>name: value</c>, around assignments and before a block's
    /// <c>{</c>, long argument lists, arrays and maps wrapped one item per line, trailing commas in multiline model
    /// options, trailing spaces, blank lines and the
    /// final newline. A match statement's arms (<c>1, 2 =&gt; statement</c> or <c>=&gt; { block }</c>) are laid out as
    /// statements: one arm per line as written, and an arm's block opened up like any other.
    /// </para>
    /// <para>
    /// Text in <c>"double quotes"</c>, <c>'strings'</c> and comments is never changed (a multi-line <c>/* */</c>
    /// comment moves as a block). Every result is parsed again and compared with the original element tree; if the
    /// meaning would change, only the line layout is tidied, and if even that would change it the file is left
    /// alone with an error. <c>// kscript-fmt: off</c> … <c>// kscript-fmt: on</c> and <c>// kscript-fmt-ignore</c>
    /// keep parts of a file exactly.
    /// </para>
    /// </summary>
    public static partial class CodeFormatter
    {
        public static FormatResult Format(string text, FormatOptions options = null) =>
            Format(text, options, DocumentRules.Default);

        internal static FormatResult Format(string text, FormatOptions options, DocumentRules rules)
        {
            options ??= FormatOptions.Default;
            text ??= string.Empty;
            string bom = text.Length > 0 && text[0] == '﻿' ? "﻿" : string.Empty;
            string body = text.Substring(bom.Length);

            MarkupDocument original = CodeParser.Parse(body);
            Diagnostic error = original.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
            if (error != null)
            {
                LinePosition at = original.Source.GetPosition(error.Span.Start);
                return new FormatResult
                {
                    Error = $"not formatted: line {at.Line + 1}: {error.Message}",
                    ErrorSpan = new TextSpan(error.Span.Start + bom.Length, error.Span.Length),
                };
            }

            string eol = options.EndOfLine switch
            {
                EndOfLine.Lf => "\n",
                EndOfLine.CrLf => "\r\n",
                _ => DominantEndOfLine(body),
            };
            string lf = body.Replace("\r\n", "\n");

            // The full set of rules first; if the result means something else, only the line layout; else nothing.
            string where = null, fullWhere = null;
            foreach (bool full in new[] { true, false })
            {
                string formatted = Run(lf, options, full, rules);
                if (Tamper != null) formatted = Tamper(formatted);
                MarkupDocument candidate = CodeParser.Parse(formatted);
                if (CodeMeaning.Same(original, candidate, out where))
                {
                    formatted = FormatComponentHtml(candidate, options, rules);
                    return new FormatResult
                    {
                        Text = bom + (eol == "\n" ? formatted : formatted.Replace("\n", eol)),
                        // Only the layout was tidied, so braces, spacing and wrapping were left: say why, or it looks done.
                        Warning = full ? null : $"only partly formatted: the full rules would change what it does ({fullWhere}). Please report it.",
                    };
                }
                if (full) fullWhere = where;
            }
            return new FormatResult { Error = $"not formatted: tidying this file would change what it does ({where}). Please report it." };
        }

        /// <summary>Tests only: changes each result before the meaning check, to show what happens when a result means something else.</summary>
        [ThreadStatic]
        internal static Func<string, string> Tamper;

        private static string Run(string text, FormatOptions options, bool full, DocumentRules rules)
        {
            if (full && (options.StatementPerLine || options.BraceStyle))
            {
                text = Expand(text, options);
            }
            if (full && options.Spacing)
            {
                text = Space(text);
            }
            if (full)
            {
                text = LayOutEnums(text, options);
            }
            text = Layout(text, options);
            if (full && (options.WrapAttributes || options.WrapStrings || options.WrapChains || options.WrapBodies || options.WrapComments || rules.HasDeclarationRules))
            {
                for (int i = 0; i < 24; i++)
                {
                    string wrapped = Wrap(text, options);
                    if (wrapped != text) wrapped = Layout(wrapped, options);
                    if (options.WrapAttributes || rules.HasDeclarationRules)
                    {
                        string declarationLayout = WrapDeclarationArguments(wrapped, options, rules);
                        if (declarationLayout != wrapped) wrapped = Layout(declarationLayout, options);
                    }
                    if (wrapped == text) break;
                    text = wrapped;
                }
            }
            return text;
        }

        /// <summary>
        /// An enum's values on one line when they fit in the print width, <c>enum Size { small, medium, large }</c>, and
        /// otherwise one value per line with no commas, as a type holds one field per line. Values with a comment
        /// among them, or that don't read as values, are left as written.
        /// </summary>
        private static string LayOutEnums(string text, FormatOptions options)
        {
            MarkupDocument parsed = CodeParser.Parse(text);
            if (parsed.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)) return text;
            var edits = new List<(int Start, int End, string With)>();
            foreach (MarkupElement e in parsed.DescendantElements().Where(e => e.Name == "enum"))
            {
                MarkupAttribute values = e.Attributes.FirstOrDefault(a => a.Name == "values");
                if (values == null) continue;
                int open = e.StartTagSpan.End;
                if (open >= text.Length || text[open] != '{') continue;
                int close = text.IndexOf('}', open);
                if (close < 0) continue;
                string inside = text.Substring(open + 1, close - open - 1);
                if (inside.Contains("//", StringComparison.Ordinal) || inside.Contains("/*", StringComparison.Ordinal)) continue;
                if (KScript.Metadata.EnumValues.Problem("x", values.ValueText) != null) continue;
                List<string> words = KScript.Metadata.EnumValues.Read(values.ValueText);
                int lineStart = e.Span.Start == 0 ? 0 : text.LastIndexOf('\n', e.Span.Start - 1) + 1;
                string indent = text.Substring(lineStart, e.Span.Start - lineStart);
                if (indent.Any(c => !char.IsWhiteSpace(c))) continue;
                string oneLine = "{ " + string.Join(", ", words) + " }";
                int width = indent.Replace("\t", new string(' ', options.IndentSize)).Length + (open - e.Span.Start) + oneLine.Length;
                string unit = options.UseTabs ? "\t" : new string(' ', options.IndentSize);
                string laidOut = width <= options.PrintWidth ? oneLine
                    : "{\n" + string.Concat(words.Select(w => indent + unit + w + "\n")) + indent + "}";
                if (text.Substring(open, close + 1 - open) != laidOut) edits.Add((open, close + 1, laidOut));
            }
            for (int i = edits.Count - 1; i >= 0; i--)
                text = text.Substring(0, edits[i].Start) + edits[i].With + text.Substring(edits[i].End);
            return text;
        }

        /// <summary>Component return fences are page fragments. Format them after checking the surrounding script.</summary>
        private static string FormatComponentHtml(MarkupDocument document, FormatOptions options, DocumentRules rules)
        {
            string text = document.Source.Text;
            if (!text.Contains("```", StringComparison.Ordinal)) return text;

            Scan scan = null;
            var edits = new List<(TextSpan Span, string Replacement)>();
            foreach (var (value, block) in ComponentHtmlBlocks(document))
            {
                scan ??= Read(text);
                if (scan.Verbatim[value.ToSource(block.Start)]) continue;

                FormatResult fragment = Formatter.Format(block.Value, DocumentKind.Page, options, rules);
                if (!fragment.Succeeded) continue;
                string html = fragment.Text.Replace("\r\n", "\n").TrimEnd('\n');
                if (html == block.Value) continue;

                TextSpan content = value.ToSource(TextSpan.FromBounds(block.ContentStart, block.ContentEnd));
                int closing = content.End;
                while (text[closing] is ' ' or '\t') closing++;
                string margin = text[content.End..closing];
                // The closing fence removes this margin on every line, including lines inside raw HTML elements.
                string replacement = html.Length == 0 ? string.Empty : string.Concat(
                    html.Split('\n').Select(line => (line.Length == 0 ? string.Empty : margin + line) + "\n"));
                edits.Add((content, replacement));
            }
            if (edits.Count == 0) return text;

            var result = new StringBuilder(text);
            foreach (var (span, replacement) in edits.OrderByDescending(edit => edit.Span.Start))
                result.Remove(span.Start, span.Length).Insert(span.Start, replacement);
            return result.ToString();
        }

        /// <summary>Tagged strings that an editor can pass to their own language formatters.</summary>
        public static IEnumerable<StringBlock> EmbeddableFences(string text)
        {
            Scan scan = Read(text);
            var componentHtml = ComponentHtmlBlocks(CodeParser.Parse(text))
                .Select(entry => entry.Value.ToSource(entry.Block.Start)).ToHashSet();
            return scan.Blocks.Where(block => block.Error == null
                && !scan.Verbatim[block.Start] && !componentHtml.Contains(block.Start)
                && (block.TypeName != null || block.Language is not ("text" or "string")));
        }

        internal static IEnumerable<(DecodedText Value, StringBlock Block)> ComponentHtmlBlocks(MarkupDocument document)
        {
            foreach (MarkupElement element in document.DescendantElements().Where(e => e.Name is "fn" or "return"))
            {
                DecodedText value = element.GetAttribute("value")?.Value;
                MarkupElement function = element.Name == "fn" ? element : element.Ancestors().FirstOrDefault(e => e.Name == "fn");
                if (ComponentScript.HtmlBlock(function, value) is { Error: null } block) yield return (value, block);
            }
        }

        #region Edits

        private sealed class Edits
        {
            private readonly List<(int Start, int Length, string Text)> list = new List<(int, int, string)>();

            public void Replace(int start, int length, string text) => list.Add((start, length, text));

            public void Insert(int at, string text) => list.Add((at, 0, text));

            public string Apply(string text)
            {
                if (list.Count == 0) return text;
                StringBuilder sb = new StringBuilder();
                int pos = 0;
                foreach (var e in list.OrderBy(e => e.Start).ThenBy(e => e.Length))
                {
                    if (e.Start < pos) continue; // overlapping edits: the first one wins
                    sb.Append(text, pos, e.Start - pos);
                    sb.Append(e.Text);
                    pos = e.Start + e.Length;
                }
                sb.Append(text, pos, text.Length - pos);
                return sb.ToString();
            }
        }

        /// <summary>Code that can be changed: outside strings, comments and ignored regions.</summary>
        private static bool Editable(Scan s, int i) => i >= 0 && i < s.Text.Length && s.States[i] == State.Code && !s.Verbatim[i];

        #endregion

        #region Statements and blocks

        /// <summary>
        /// One statement per line and <c>} else {</c>: splits statements joined with ';', opens up one-line blocks, and
        /// moves else, elif, catch and finally up to the '}' before them.
        /// </summary>
        private static string Expand(string text, FormatOptions options)
        {
            Scan s = Read(text);
            Edits edits = new Edits();
            for (int i = 0; i < text.Length; i++)
            {
                if (!Editable(s, i)) continue;
                char c = text[i];

                if (options.StatementPerLine && c == '{' && s.IsBlock[i] && s.Match[i] > i)
                {
                    int close = s.Match[i];
                    int next = SkipSpaces(text, i + 1);
                    bool empty = next == close;
                    if (!empty && next < text.Length && text[next] != '\n' && s.States[next] == State.Code)
                    {
                        edits.Replace(i + 1, next - (i + 1), "\n");
                    }
                    if (!empty && Editable(s, close))
                    {
                        int before = close - 1;
                        while (before > i && (text[before] == ' ' || text[before] == '\t')) before--;
                        if (before > i && text[before] != '\n')
                        {
                            edits.Replace(before + 1, close - before - 1, "\n");
                        }
                    }
                }
                else if (options.StatementPerLine && c == ';' && !s.InExpression[i])
                {
                    int next = SkipSpaces(text, i + 1);
                    bool lineEnd = next >= text.Length || text[next] == '\n' || text[next] == '}' || s.States[next] == State.LineComment;
                    int prev = i - 1;
                    while (prev >= 0 && (text[prev] == ' ' || text[prev] == '\t')) prev--;
                    edits.Replace(prev + 1, next - (prev + 1), lineEnd ? (next < text.Length && s.States[next] == State.LineComment ? " " : string.Empty) : "\n");
                }
                else if (c == '}' && s.IsBlock[i])
                {
                    int next = SkipSpaces(text, i + 1);
                    // A word after a block's } on its line can only be else, catch and the like (the parser wants a
                    // new line before any other statement), so it stays where it is.
                    bool wordFollows = next < text.Length && text[next] != '\n' && s.States[next] == State.Code && Lexer.IsIdentStart(text[next]);
                    if (!wordFollows && options.BraceStyle)
                    {
                        // }\nelse { becomes } else {, when only whitespace is between them.
                        int p = i + 1;
                        while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
                        if (p > next && p < text.Length && Editable(s, p) && Lexicon.ContinuationWords.Contains(WordAt(text, p)) && !s.Verbatim[i + 1])
                        {
                            edits.Replace(i + 1, p - (i + 1), " ");
                        }
                    }
                }
            }
            return edits.Apply(text);
        }

        private static int SkipSpaces(string text, int i)
        {
            while (i < text.Length && (text[i] == ' ' || text[i] == '\t' || text[i] == '\r')) i++;
            return i;
        }

        private static string WordAt(string text, int i)
        {
            int start = i;
            while (i < text.Length && Lexer.IsIdentChar(text[i])) i++;
            return text.Substring(start, i - start);
        }

        #endregion

        private static string DominantEndOfLine(string text)
        {
            int crlf = 0, lf = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                {
                    if (i > 0 && text[i - 1] == '\r') crlf++;
                    else lf++;
                }
            }
            return crlf > lf ? "\r\n" : "\n";
        }
    }
}

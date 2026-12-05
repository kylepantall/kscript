using System.Text;

using KScript.Language.Rules;
using KScript.Syntax;
using KScript.Syntax.Grammar;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Formatting
{
    public static partial class CodeFormatter
    {
        #region Scanning

        private enum State : byte
        {
            Code,
            Single,
            Double,
            Regex,
            LineComment,
            BlockComment,
        }

        /// <summary>The source read the way <see cref="CodeParser"/> reads it: what each character is, and which brackets match.</summary>
        private sealed class Scan
        {
            public string Text;
            public State[] States;
            public int[] Match;          // for an opener or closer, the index of its partner (or -1)
            public bool[] IsBlock;       // for a '{' or '}': it opens or closes a block of statements
            public bool[] ThrowPayload;  // for the map after a throw if condition
            public bool[] IsMatch;       // for a block's '{': the block of a match statement, which holds arms
            public bool[] ArmArrow;      // for the '=' of '=>': it ends the pattern of a match statement's arm
            public bool[] InExpression;  // for a code char: some enclosing bracket is ( [ or a map's {
            public List<int> LineStarts = new List<int>();
            public bool[] Verbatim;      // characters inside kscript-fmt: off regions and ignored statements
            public bool[] Joined;        // a '\n' in a string after a \ that joins the line to the next
            public List<StringBlock> Blocks = new List<StringBlock>(); // ``` blocks, in order

            public bool IsCode(int i) => i >= 0 && i < Text.Length && States[i] == State.Code;

            public int LineEnd(int line) => line + 1 < LineStarts.Count ? LineStarts[line + 1] - 1 : Text.Length;
        }

        private static Scan Read(string text)
        {
            Scan s = new Scan
            {
                Text = text,
                States = new State[text.Length],
                Match = Enumerable.Repeat(-1, text.Length).ToArray(),
                IsBlock = new bool[text.Length],
                ThrowPayload = new bool[text.Length],
                IsMatch = new bool[text.Length],
                ArmArrow = new bool[text.Length],
                InExpression = new bool[text.Length],
                Verbatim = new bool[text.Length],
                Joined = new bool[text.Length],
            };
            s.LineStarts.Add(0);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n') s.LineStarts.Add(i + 1);
            }

            State state = State.Code;
            Stack<int> open = new Stack<int>();
            int expressionDepth = 0;
            // The expression depth outside each block function being read, put back at its }.
            Stack<int> outerDepths = new Stack<int>();
            bool markedThrowPayloads = false;
            bool armOpen = false; // inside a match block, before the => of the arm being read
            // The braces of match expressions' arms (return match $x {), and the arm blocks in them (_ => { }), which hold statements.
            HashSet<int> matchArms = new HashSet<int>(), armBodies = new HashSet<int>();
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                switch (state)
                {
                    case State.Code:
                        s.States[i] = State.Code;
                        s.InExpression[i] = expressionDepth > 0;
                        if (!markedThrowPayloads && c == 't' && expressionDepth == 0 && text.AsSpan(i).StartsWith("throw")
                            && (i == 0 || !Lexer.IsIdentChar(text[i - 1])) && Peek(text, i + 5) is ' ' or '\t')
                        {
                            int next = SkipSpaces(text, i + 5);
                            if (text.AsSpan(next).StartsWith("if") && !Lexer.IsIdentChar(Peek(text, next + 2)))
                            {
                                // Only the parser knows where a multiline guard ends. A guard with no
                                // payload must leave the opening brace of the next statement alone.
                                foreach (MarkupElement thrown in CodeParser.Parse(text).DescendantElements()
                                    .Where(e => e.Name == "throw" && e.NameSpan.IsEmpty && e.Parent?.Name == "if"))
                                {
                                    if (thrown.GetAttribute("value")?.Value is DecodedText map) s.ThrowPayload[map.SourceSpan.Start] = true;
                                }
                                markedThrowPayloads = true;
                            }
                        }
                        if (expressionDepth == 0 && open.Count > 0 && s.IsMatch[open.Peek()])
                        {
                            if (c == '\n' || c == ',' || c == ';')
                            {
                                armOpen = true;
                            }
                            else if (armOpen && c == '=' && Peek(text, i + 1) == '>')
                            {
                                // 1, 2 => ...: what follows is the arm's statement, or its block.
                                s.ArmArrow[i] = true;
                                armOpen = false;
                            }
                        }
                        if (c == '/' && Peek(text, i + 1) == '/' && !KScript.Syntax.Lexer.AfterUrlScheme(text, i))
                        {
                            state = State.LineComment;
                            s.States[i] = State.LineComment;
                        }
                        else if (c == '/' && Peek(text, i + 1) == '*')
                        {
                            state = State.BlockComment;
                            s.States[i] = State.BlockComment;
                            s.States[i + 1] = State.BlockComment;
                            i++;
                        }
                        else if (c is '.' or '~' && Lexer.RegexCanStart(text, i) && Lexer.FilePathEnd(text, i, text.Length) is int fileEnd && fileEnd > 0)
                        {
                            // A file path (./data/input.txt, ./days/{ $day }.txt) is one value: its / never divides
                            // and its braces aren't a block.
                            for (int j = i; j < fileEnd; j++) s.States[j] = State.Double;
                            i = fileEnd - 1;
                        }
                        else if (c == '/' && PathCanStart(text, i) && KScript.Syntax.Lexer.SlashPathLiteralEnd(text, i, text.Length) is int pathEnd && pathEnd > 0
                            && text.IndexOf('{', i, pathEnd - i) >= 0)
                        {
                            // A slash path with route parameters (/people/{id}) is one value: its braces aren't a block.
                            for (int j = i; j < pathEnd; j++) s.States[j] = State.Double;
                            i = pathEnd - 1;
                        }
                        else if (c == '/' && Lexer.RegexCanStart(text, i)
                            && Lexer.SlashPathLiteralEnd(text, i, text.Length) < 0
                            && Lexer.RegexEnd(text, i, text.Length) is int regexEnd && regexEnd > 0)
                        {
                            for (int j = i; j < regexEnd; j++) s.States[j] = State.Regex;
                            i = regexEnd - 1;
                        }
                        else if (c == '\'' || c == '"')
                        {
                            state = c == '\'' ? State.Single : State.Double;
                            s.States[i] = state;
                        }
                        else if (c == '`' && StringBlock.Read(text, i) is StringBlock fence)
                        {
                            // A ``` block reads as one string, fences included.
                            for (int j = i; j < fence.End; j++) s.States[j] = State.Double;
                            s.Blocks.Add(fence);
                            i = fence.End - 1;
                        }
                        else if (c == '(' || c == '[' || c == '{')
                        {
                            // fn(n) { ... } inside an expression opens statements again, as a block does.
                            // _ => { statements } in a match used as a value opens statements too.
                            bool armBody = c == '{' && open.Count > 0 && matchArms.Contains(open.Peek()) && BlockFunctions.OpensArmBody(text, i);
                            if (armBody) armBodies.Add(i);
                            bool body = c == '{' && (armBody || BlockFunctions.OpensBody(text, i));
                            bool block = c == '{' && (body || expressionDepth == 0 && !s.ThrowPayload[i] && OpensBlock(s, text, i));
                            s.IsBlock[i] = block;
                            s.IsMatch[i] = block && !body && OpensMatch(text, i);
                            if (c == '{' && !s.IsMatch[i] && BlockFunctions.OpensMatchArms(text, text.LastIndexOf('\n', Math.Max(0, i - 1)) + 1, i)) matchArms.Add(i);
                            if (body)
                            {
                                outerDepths.Push(expressionDepth);
                                expressionDepth = 0;
                            }
                            if (!block) expressionDepth++;
                            open.Push(i);
                            armOpen = s.IsMatch[i];
                        }
                        else if ((c == ')' || c == ']' || c == '}') && open.Count > 0)
                        {
                            int o = open.Pop();
                            s.Match[o] = i;
                            s.Match[i] = o;
                            s.IsBlock[i] = s.IsBlock[o];
                            if (!s.IsBlock[o]) expressionDepth--;
                            else if ((armBodies.Contains(o) || BlockFunctions.OpensBody(text, o)) && outerDepths.Count > 0) expressionDepth = outerDepths.Pop();
                            s.InExpression[i] = expressionDepth > 0;
                            if (s.IsBlock[o]) armOpen = open.Count > 0 && s.IsMatch[open.Peek()];
                        }
                        break;
                    case State.Single:
                    case State.Double:
                        s.States[i] = state;
                        if (c == '\\' && i + 1 < text.Length && (text[i + 1] == '\n' || text[i + 1] == '\r' || Quotes.IsEscape(text, i, text.Length, state == State.Single ? '\'' : '"')))
                        {
                            if (text[i + 1] == '\n') s.Joined[i + 1] = true;
                            s.States[++i] = state;
                        }
                        else if (c == (state == State.Single ? '\'' : '"'))
                        {
                            state = State.Code;
                        }
                        break;
                    case State.LineComment:
                        if (c == '\n')
                        {
                            state = State.Code;
                            s.States[i] = State.Code;
                            s.InExpression[i] = expressionDepth > 0;
                        }
                        else s.States[i] = State.LineComment;
                        break;
                    case State.BlockComment:
                        s.States[i] = State.BlockComment;
                        if (c == '*' && Peek(text, i + 1) == '/')
                        {
                            s.States[++i] = State.BlockComment;
                            state = State.Code;
                        }
                        break;
                }
            }

            MarkVerbatim(s);
            return s;
        }

        /// <summary>
        /// The '{' of each statement block the parser reads in <paramref name="text"/> (an if's, a fn's, a model's,
        /// a match statement's and each arm's, an element call's), or null when the text doesn't parse. A test holds
        /// the scan to it: the scan finds these blocks, and beyond them only a match used as a value.
        /// </summary>
        internal static HashSet<int> ParserBlocks(string text)
        {
            MarkupDocument parsed = CodeParser.Parse(text);
            if (parsed.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)) return null;
            var braces = new HashSet<int>();
            foreach (MarkupElement e in parsed.DescendantElements())
            {
                if (e.Name == "enum" || e.ContentSpan.IsEmpty && e.ContentSpan.Start == 0) continue;
                // throw if cond { type: ..., message: ... }: the braces hold the error's map, not a block.
                if (e.Name == "if" && e.ChildElements.Any(c => c.Name == "throw" && c.NameSpan.IsEmpty)) continue;
                // A statement's block starts after its '{'; an element call's (test(...) { }) at it.
                int brace = e.ContentSpan.Start < text.Length && text[e.ContentSpan.Start] == '{' ? e.ContentSpan.Start : e.ContentSpan.Start - 1;
                while (brace >= 0 && brace < text.Length && char.IsWhiteSpace(text[brace])) brace--;
                if (brace >= 0 && brace < text.Length && text[brace] == '{' && brace >= e.Span.Start) braces.Add(brace);
            }
            return braces;
        }

        /// <summary>The '{' the scan reads as blocks, which <see cref="ParserBlocks"/> checks.</summary>
        internal static HashSet<int> ScannedBlocks(string text)
        {
            Scan s = Read(text);
            return Enumerable.Range(0, text.Length).Where(i => s.IsBlock[i] && text[i] == '{').ToHashSet();
        }

        private static char Peek(string text, int i) => i >= 0 && i < text.Length ? text[i] : '\0';

        /// <summary>
        /// Whether a '{' (not inside brackets) opens a block of statements rather than a map literal: it follows a
        /// statement's head (a name, ')', ']', a "string" or a word such as else), not an operator or a value keyword.
        /// </summary>
        private static bool OpensBlock(Scan s, string text, int brace)
        {
            int p = brace - 1;
            while (p >= 0 && (text[p] == ' ' || text[p] == '\t')) p--;
            if (p < 0 || text[p] == '\n') return false;
            char c = text[p];
            // 1, 2 => { ... } in a match statement: the arm's block.
            if (c == '>' && p > 0 && s.ArmArrow[p - 1]) return true;
            int lineStart = brace == 0 ? 0 : text.LastIndexOf('\n', brace - 1) + 1;
            // A head can end with a call, an index or text in either kind of quotes: if $name == 'a' { ... }.
            // x = match $list->count() { ... } is still a value, as below.
            if (c == ')' || c == ']' || c == '"' || c == '\'') return !HasTopLevelAssignment(text, lineStart, brace);
            if (!Lexer.IsIdentChar(c)) return false;
            int end = p + 1;
            while (p >= 0 && (Lexer.IsIdentChar(text[p]) || text[p] == '.' || text[p] == '-')) p--;
            string word = text.Substring(p + 1, end - p - 1);
            if (Lexicon.MapWords.Contains(word)) return false;
            // enum Size { small, medium } holds a list of names, not statements: leave its layout alone.
            string head = text.Substring(lineStart, brace - lineStart).TrimStart();
            if (head.StartsWith("enum ", StringComparison.Ordinal)) return false;
            // x = match $choice { ... } is a value, not a block: an assignment before the brace makes it one.
            return !HasTopLevelAssignment(text, lineStart, brace);
        }

        /// <summary>The block's head is <c>match value</c>: a match statement, whose block holds arms (<c>1 =&gt; ...</c>).</summary>
        private static bool OpensMatch(string text, int brace)
        {
            int lineStart = brace == 0 ? 0 : text.LastIndexOf('\n', brace - 1) + 1;
            string head = text.Substring(lineStart, brace - lineStart);
            int at = head.LastIndexOf("match", StringComparison.Ordinal);
            while (at >= 0)
            {
                bool word = (at + 5 >= head.Length || !Lexer.IsIdentChar(head[at + 5])) && head.IndexOf('{', at) < 0;
                string before = head.Substring(0, at).TrimEnd();
                if (word && (before.Length == 0 || before.EndsWith("=>", StringComparison.Ordinal) || before[before.Length - 1] is '{' or ';' or ','))
                {
                    return true;
                }
                at = at == 0 ? -1 : head.LastIndexOf("match", at - 1, StringComparison.Ordinal);
            }
            return false;
        }

        /// <summary>Whether the statement that ends at <paramref name="end"/> assigns: an earlier statement on the line (x = 5; if ...) doesn't count.</summary>
        private static bool HasTopLevelAssignment(string text, int start, int end)
        {
            int depth = 0;
            bool assigns = false;
            for (int i = start; i < end; i++)
            {
                char c = text[i];
                if (c == '\'' || c == '"')
                {
                    i++;
                    while (i < end && text[i] != c)
                    {
                        if (Quotes.IsEscape(text, i, end, c)) i++;
                        i++;
                    }
                    continue;
                }
                if (c == '/' && Peek(text, i + 1) == '/' && !KScript.Syntax.Lexer.AfterUrlScheme(text, i)) return false;
                if (c == '(' || c == '[' || c == '{') depth++;
                else if (c == ')' || c == ']' || c == '}') depth--;
                else if (depth == 0 && c == ';') assigns = false;
                else if (depth == 0 && IsAssignment(text, i, out int length))
                {
                    assigns = true;
                }
            }
            return assigns;
        }

        /// <summary>The comments that switch formatting off for part of a file.</summary>
        public const string OffDirective = "kscript-fmt: off";
        public const string OnDirective = "kscript-fmt: on";
        public const string IgnoreDirective = "kscript-fmt-ignore";

        private static string Directive(Scan s, int line)
        {
            int start = s.LineStarts[line], end = s.LineEnd(line);
            int i = start;
            while (i < end && (s.Text[i] == ' ' || s.Text[i] == '\t')) i++;
            if (i + 2 > end || s.Text[i] != '/' || s.Text[i + 1] != '/' || s.States[i] != State.LineComment) return null;
            string body = string.Join(" ", s.Text.Substring(i + 2, end - i - 2).Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            if (string.Equals(body, OffDirective, StringComparison.OrdinalIgnoreCase) || string.Equals(body, "kscript-fmt:off", StringComparison.OrdinalIgnoreCase)) return OffDirective;
            if (string.Equals(body, OnDirective, StringComparison.OrdinalIgnoreCase) || string.Equals(body, "kscript-fmt:on", StringComparison.OrdinalIgnoreCase)) return OnDirective;
            if (body.StartsWith(IgnoreDirective, StringComparison.OrdinalIgnoreCase)) return IgnoreDirective;
            return null;
        }

        /// <summary>
        /// Marks what the ignore comments cover. From <c>// kscript-fmt: off</c> to <c>// kscript-fmt: on</c> (or the end
        /// of the block the comment is in), every line is kept exactly; <c>// kscript-fmt-ignore</c> keeps the next
        /// statement, including any block it opens.
        /// </summary>
        private static void MarkVerbatim(Scan s)
        {
            for (int line = 0; line < s.LineStarts.Count; line++)
            {
                string d = Directive(s, line);
                if (d == OffDirective)
                {
                    int startLine = line + 1;
                    int depth = Depth(s, s.LineStarts[line]);
                    int l = startLine;
                    for (; l < s.LineStarts.Count; l++)
                    {
                        if (Directive(s, l) == OnDirective) break;
                        // A line that closes the block the comment is in ends the region (that line is formatted).
                        if (Depth(s, s.LineEnd(l)) < depth) break;
                    }
                    Mark(s, startLine, l - 1);
                    line = l;
                }
                else if (d == IgnoreDirective)
                {
                    int l = line + 1;
                    while (l < s.LineStarts.Count && (IsBlankLine(s, l) || Directive(s, l) != null || IsCommentLine(s, l))) l++;
                    if (l >= s.LineStarts.Count) continue;
                    int depth = Depth(s, s.LineStarts[l]);
                    int last = l;
                    while (last + 1 < s.LineStarts.Count && Depth(s, s.LineEnd(last)) > depth) last++;
                    Mark(s, l, last);
                    line = last;
                }
            }
        }

        private static void Mark(Scan s, int fromLine, int toLine)
        {
            if (toLine < fromLine) return;
            int start = s.LineStarts[fromLine];
            int end = Math.Min(s.Text.Length, s.LineEnd(toLine) + 1);
            for (int i = start; i < end; i++) s.Verbatim[i] = true;
        }

        /// <summary>How many brackets are open just before an offset.</summary>
        private static int Depth(Scan s, int offset)
        {
            int depth = 0;
            for (int i = 0; i < offset && i < s.Text.Length; i++)
            {
                if (s.States[i] != State.Code) continue;
                char c = s.Text[i];
                if (c == '(' || c == '[' || c == '{') depth++;
                else if ((c == ')' || c == ']' || c == '}') && s.Match[i] != -1) depth--;
            }
            return depth;
        }

        private static bool IsBlankLine(Scan s, int line)
        {
            for (int i = s.LineStarts[line]; i < s.LineEnd(line); i++)
            {
                if (!char.IsWhiteSpace(s.Text[i])) return false;
            }
            return true;
        }

        private static bool IsCommentLine(Scan s, int line)
        {
            int i = s.LineStarts[line];
            int end = s.LineEnd(line);
            while (i < end && char.IsWhiteSpace(s.Text[i])) i++;
            return i < end && (s.States[i] == State.LineComment || s.States[i] == State.BlockComment);
        }

        #endregion
    }
}

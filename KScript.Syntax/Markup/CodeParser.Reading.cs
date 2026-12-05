using System.Text;

using KScript.Syntax.Grammar;
using KScript.Syntax.Text;

namespace KScript.Syntax.Markup
{
    public sealed partial class CodeParser
    {
        #region Reading

        /// <summary>
        /// Reads an expression as raw text, keeping brackets and strings balanced. A new line ends it unless a bracket
        /// is open, the line ends with an operator, or the next line starts with one (such as |>).
        /// </summary>
        /// <param name="arrowEnds">An if's condition: a <c>=&gt;</c> outside brackets ends it (<c>if $done =&gt; return</c>),
        /// unless it belongs to <c>fn(x) =&gt;</c> or <c>catch =&gt;</c>.</param>
        /// <summary>The bracket <see cref="ReadExpression"/> keeps for the <c>{</c> that holds a match expression's arms.</summary>
        private const char MatchArms = 'm';

        private (int Start, int End) ReadExpression(Stop stop, bool plainRuleList = false, bool recoverModelList = false, string beforeWord = null, bool arrowEnds = false)
        {
            SkipSpaces();
            int start = pos;
            Stack<char> brackets = new Stack<char>();
            while (pos < text.Length)
            {
                char c = text[pos];
                if (c == '\'' || c == '"')
                {
                    SkipQuoted(c);
                    continue;
                }
                if (c == 'f' && FunctionBlockAhead() is (int paramsStart, int paramsEnd, int open))
                {
                    // fn(n) { statements }: the block is read as statements, and the expression goes on after its }.
                    ParseFunctionBlock(paramsStart, paramsEnd, open);
                    continue;
                }
                if (c == '`' && StringBlock.Read(text, pos) is StringBlock block)
                {
                    // A ``` block: its lines are its own; the expression lexer reads it as a string.
                    pos = block.End;
                    continue;
                }
                if (c == '/' && Peek(1) == '/' && brackets.Count == 0 && !Lexer.AfterUrlScheme(text, pos))
                {
                    // A comment ends the statement, unless the next line of code carries it on (->, |>, ...):
                    // then it is a note between the steps of a chain, and the expression lexer skips it.
                    int eol = text.IndexOf('\n', pos);
                    if (pos > start && eol >= 0 && ContinuesBefore(eol + 1))
                    {
                        pos = eol;
                        continue;
                    }
                    break;
                }
                if (c is '.' or '~' && RegexCanStart(start) && Lexer.FilePathEnd(text, pos, text.Length) is int fileEnd && fileEnd > 0)
                {
                    // A file path literal (./data/{ $day }.txt): its braces are its own, and its // is never a comment.
                    pos = fileEnd;
                    continue;
                }
                if (c == '/' && RegexCanStart(start) && Lexer.SlashPathLiteralEnd(text, pos, text.Length) is int pathEnd && pathEnd > 0)
                {
                    // A slash path literal (/people/{id}): its braces are its own, and /team, ... isn't a regex.
                    pos = pathEnd;
                    continue;
                }
                if (c == '/' && Peek(1) != '/' && Peek(1) != '*' && RegexCanStart(start) && SkipRegex())
                {
                    // A regex literal: its brackets and quotes are its own.
                    continue;
                }
                if (c == '/' && Peek(1) == '*')
                {
                    // At the end of a statement it is a comment of its own (kept after the statement); inside an
                    // expression, or after an operator that continues on the next line (x = 1 + /* tax */), it stays
                    // there, and the expression lexer skips it. A new line inside doesn't end it.
                    if (brackets.Count == 0 && TrailingCommentAt(pos) && !ContinuesAfter(start, pos))
                    {
                        break;
                    }
                    int close = text.IndexOf("*/", pos + 2, StringComparison.Ordinal);
                    pos = close < 0 ? text.Length : close + 2;
                    continue;
                }
                if (c == '/' && Peek(1) == '/' && !Lexer.AfterUrlScheme(text, pos))
                {
                    // Inside brackets: a comment to the end of the line, skipped by the expression lexer too.
                    while (pos < text.Length && text[pos] != '\n')
                    {
                        pos++;
                    }
                    continue;
                }
                if (c == '(' || c == '[' || c == '{')
                {
                    if (c == '{' && brackets.Count == 0 && stop == Stop.Header)
                    {
                        break;
                    }
                    if (c == '{' && brackets.Count > 0 && brackets.Peek() == MatchArms && BlockFunctions.OpensArmBody(text, pos))
                    {
                        // _ => { statements }: a match arm's block is read as statements, as a fn block is.
                        ParseFunctionBlock(pos, pos, pos);
                        continue;
                    }
                    brackets.Push(c == '{' && BlockFunctions.OpensMatchArms(text, start, pos) ? MatchArms : c);
                    pos++;
                    continue;
                }
                if (c == ')' || c == ']' || c == '}')
                {
                    if (brackets.Count == 0 || (recoverModelList && c == ')' && brackets.Peek() == '['))
                    {
                        break;
                    }
                    brackets.Pop();
                    pos++;
                    if (stop == Stop.Map && brackets.Count == 0) break;
                    continue;
                }
                // In an unfinished model list, leave the next named option for the header parser.
                // Without this boundary, a missing ] can absorb a custom key and the whole model body.
                if (c == ',' && recoverModelList && brackets.TryPeek(out char opener) && opener == '[' && NamedOptionAfterComma())
                {
                    break;
                }
                if (brackets.Count == 0)
                {
                    if (beforeWord != null && pos > start && char.IsWhiteSpace(text[pos - 1]) && c == beforeWord[0] && PeekName() == beforeWord
                        && (beforeWord != "catch" || !ExpressionParser.StartsArrowCatch(text, pos))) break;
                    if (c == ';' && stop is Stop.Line or Stop.Rule or Stop.Header or Stop.Arm)
                    {
                        break;
                    }
                    if (c == '=' && Peek(1) == '>' && (stop == Stop.Arm || arrowEnds && !ArrowBelongsToExpression(start)))
                    {
                        break;
                    }
                    if (c == ',' && stop == Stop.Line && inArm)
                    {
                        // 1 => echo 'one', 2 => echo 'two': a comma ends an arm's statement.
                        break;
                    }
                    if (c == ',' && (stop == Stop.Argument || stop == Stop.Rule && (!plainRuleList || !RuleValueFollowsComma())))
                    {
                        break;
                    }
                    if (c == '\n' || c == '\r')
                    {
                        if (stop is Stop.Line or Stop.Rule && pos > start && ContinuesAfter(start, pos) && !ContinuesBefore(pos) && StatementStartsAfter(pos))
                        {
                            // k = 5 + and then a new statement: the value was left unfinished. Stop here, so the
                            // problem is reported on this line and not on the correct line after it.
                            break;
                        }
                        if (stop is Stop.Argument or Stop.Group || ContinuesAfter(start, pos) || ContinuesBefore(pos))
                        {
                            pos++;
                            continue;
                        }
                        break;
                    }
                }
                pos++;
            }

            int end = pos;
            if (recoverModelList && brackets.Contains('['))
            {
                Error(new TextSpan(start, 1), DiagnosticCodes.UnclosedElement, "This [ is missing its closing ].");
                return (start, end);
            }
            while (end > start && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }
            return (start, end);
        }

        /// <summary>
        /// True when the <c>=&gt;</c> at pos is part of the expression before it: <c>fn(x) =&gt;</c> or
        /// <c>catch =&gt;</c> / <c>catch as e =&gt;</c>, so it doesn't end an if's condition.
        /// </summary>
        private bool ArrowBelongsToExpression(int start)
        {
            int p = pos;
            while (p > start && text[p - 1] is ' ' or '\t') p--;
            if (p > start && text[p - 1] == ')')
            {
                int depth = 0, q = p - 1;
                for (; q >= start; q--)
                {
                    if (text[q] == ')') depth++;
                    else if (text[q] == '(' && --depth == 0) break;
                }
                while (q > start && text[q - 1] is ' ' or '\t') q--;
                return q - 2 >= start && text[q - 2] == 'f' && text[q - 1] == 'n' && (q - 2 == start || !Lexer.IsIdentChar(text[q - 3]));
            }
            // catch =>, catch NotFound as e =>: a catch whose fallback hasn't started yet.
            string before = text.Substring(start, p - start);
            int at = before.Length;
            while ((at = at == 0 ? -1 : before.LastIndexOf("catch", at - 1, StringComparison.Ordinal)) >= 0)
            {
                bool word = (at == 0 || !Lexer.IsIdentChar(before[at - 1])) && (at + 5 == before.Length || !Lexer.IsIdentChar(before[at + 5]));
                if (word) return before.IndexOf("=>", at, StringComparison.Ordinal) < 0;
            }
            return false;
        }

        /// <summary>
        /// At <c>fn(params) {</c> inside an expression: where the parameters start and end, and where the <c>{</c> is.
        /// Null anywhere else, <c>fn(n) =&gt;</c> included.
        /// </summary>
        private (int ParamsStart, int ParamsEnd, int Open)? FunctionBlockAhead()
        {
            if (pos + 2 >= text.Length || text[pos + 1] != 'n' || Lexer.IsIdentChar(text[pos + 2])) return null;
            // Not part of a longer name, $fn, .fn, @fn or ->fn.
            if (pos > 0 && (Lexer.IsIdentChar(text[pos - 1]) || text[pos - 1] is '$' or '.' or '@' || pos > 1 && text[pos - 2] == '-' && text[pos - 1] == '>')) return null;
            int p = pos + 2;
            while (p < text.Length && text[p] is ' ' or '\t') p++;
            if (p >= text.Length || text[p] != '(') return null;
            int paramsStart = ++p, depth = 1;
            while (p < text.Length && depth > 0)
            {
                char c = text[p];
                if (c is '\n' or '\'' or '"') return null;
                if (c == '(') depth++;
                else if (c == ')') depth--;
                p++;
            }
            if (depth > 0) return null;
            int paramsEnd = p - 1;
            while (p < text.Length && text[p] is ' ' or '\t') p++;
            if (p >= text.Length || text[p] != '{') return null;
            while (paramsStart < paramsEnd && char.IsWhiteSpace(text[paramsStart])) paramsStart++;
            while (paramsEnd > paramsStart && char.IsWhiteSpace(text[paramsEnd - 1])) paramsEnd--;
            return (paramsStart, paramsEnd, p);
        }

        /// <summary>
        /// Reads <c>fn(params) { statements }</c> into a <c>&lt;fn&gt;</c> element kept in the document's function blocks
        /// (<see cref="MarkupDocument.FunctionBlocks"/>), not in the tree, and leaves pos after its <c>}</c>.
        /// </summary>
        private void ParseFunctionBlock(int paramsStart, int paramsEnd, int open)
        {
            int start = pos;
            MarkupElement e = new MarkupElement
            {
                Name = "fn",
                // A match arm's block (_ => { }) has no fn before its brace: the brace stands for it.
                NameSpan = new TextSpan(start, start == open ? 1 : 2),
                StartTagClosed = true,
                Span = new TextSpan(start, 0),
                IsFunctionBlock = true,
                IsArmBlock = start == open,
            };
            if (paramsEnd > paramsStart)
            {
                AddRawAttribute(e, "params", TextSpan.FromBounds(paramsStart, paramsEnd));
            }
            pos = open;
            MarkupElement target = commentTarget;
            StringBuilder doc = pendingDoc;
            pendingDoc = null;
            ParseBlock(e);
            // _ => { }: nothing comes before the brace, so the brace is the block's head (an empty one would be read as all of it).
            if (e.IsArmBlock) e.StartTagSpan = new TextSpan(open, 1);
            commentTarget = target;
            pendingDoc = doc;
            Finish(e, start);
            document.AddFunctionBlock(open, e);
        }

        private bool NamedOptionAfterComma()
        {
            int comma = pos++;
            SkipTriviaLookingAhead();
            bool named = ReadName().Length != 0;
            SkipSpaces();
            bool follows = named && Peek(0) is ':' or '=';
            pos = comma;
            return follows;
        }

        /// <summary>True where a value can start, so a / begins a regex rather than dividing: after =, (, a comma, an operator or a keyword.</summary>
        private bool RegexCanStart(int start) => Lexer.RegexCanStart(text, pos, start);

        /// <summary>Moves past a regex literal at pos (<c>/^[a-z]+$/i</c>). False, without moving, if it doesn't close on this line.</summary>
        private bool SkipRegex()
        {
            // The caller has ruled out // and /*, so the literal isn't empty.
            int end = Lexer.RegexEnd(text, pos, text.Length);
            if (end < 0) return false;
            pos = end;
            return true;
        }

        /// <summary>True when the next line with code on it can only be a new statement: an assignment, or a keyword no value starts with.</summary>
        private bool StatementStartsAfter(int newline)
        {
            int save = pos;
            try
            {
                pos = newline;
                while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
                if (pos >= text.Length || !(Lexer.IsIdentStart(text[pos]) || text[pos] == '$'))
                {
                    return false;
                }
                if (LooksLikeAssignment())
                {
                    return true;
                }
                if (text[pos] == '$')
                {
                    return false;
                }
                string word = PeekName();
                int after = pos + word.Length;
                bool spaced = after >= text.Length || char.IsWhiteSpace(text[after]);
                if (StartsDeclarationLine(word))
                {
                    // @paper()-> left unfinished above fn paper() { }: the fn is its own statement, not the method's name.
                    return true;
                }
                return spaced && word is "echo" or "if" or "for" or "while" or "return" or "import" or "const" or "break" or "continue" or "try" or "throw";
            }
            finally
            {
                pos = save;
            }
        }

        private bool ContinuesAfter(int start, int newline)
        {
            int end = newline;
            while (end > start && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }
            if (end == start)
            {
                return true;
            }
            return StatementLines.EndsWithContinuation(WithoutTrailingComments(text.Substring(start, end - start)));
        }

        /// <summary>The text with any /* */ comments at its end removed, so a closing */ isn't read as an operator.</summary>
        private static string WithoutTrailingComments(string line)
        {
            line = line.TrimEnd();
            while (line.EndsWith("*/", StringComparison.Ordinal))
            {
                int open = line.LastIndexOf("/*", line.Length - 2, StringComparison.Ordinal);
                if (open < 0)
                {
                    break;
                }
                line = line.Substring(0, open).TrimEnd();
            }
            return line;
        }

        private bool ContinuesBefore(int newline)
        {
            int p = newline;
            while (p < text.Length && char.IsWhiteSpace(text[p]))
            {
                p++;
            }
            return StatementLines.StartsWithContinuation(text, p);
        }

        private void SkipQuoted(char quote)
        {
            int start = pos++;
            while (pos < text.Length && text[pos] != quote)
            {
                if (Quotes.IsEscape(text, pos, text.Length, quote))
                {
                    pos++;
                }
                pos++;
            }
            if (pos >= text.Length || ClosesAnotherString(start, pos))
            {
                Error(new TextSpan(start, 1), DiagnosticCodes.MarkupSyntax, $"This string is missing its closing {quote}.");
                pos = EndOfLine(start);
                return;
            }
            pos++;
        }

        /// <summary>
        /// Where the line holding an offset ends. A quote that is never closed is taken to end with its line, so one
        /// missing quote doesn't swallow the rest of the file.
        /// </summary>
        /// <summary>
        /// True when the quote found at <paramref name="close"/> is on a later line than the one that opened the string
        /// and is followed by a word or a variable, which never follow the end of a string: it is the opening quote of
        /// another string (<c>echo 'next'</c>), so the first string was never closed.
        /// </summary>
        private bool ClosesAnotherString(int open, int close) =>
            close + 1 < text.Length && (Lexer.IsIdentChar(text[close + 1]) || text[close + 1] is '$' or '{' or '\'' or '"')
                && text.IndexOf('\n', open, close - open) >= 0;

        private int EndOfLine(int offset)
        {
            int end = text.IndexOf('\n', offset);
            if (end < 0)
            {
                return text.Length;
            }
            return end > offset && text[end - 1] == '\r' ? end - 1 : end;
        }

        /// <summary>At "text" or a ``` block without a type (a typed block is a value, not text).</summary>
        private bool AtText() =>
            Peek(0) == '"' || (StringBlock.StartsAt(text, pos) && StringBlock.Read(text, pos) is { TypeName: null });

        /// <summary>Reads "text" or a ``` block as the text of an element.</summary>
        private (DecodedText Value, TextSpan Span) ReadText()
        {
            if (Peek(0) == '"')
            {
                return ReadString();
            }
            StringBlock block = StringBlock.Read(text, pos);
            if (block.Error != null)
            {
                Error(block.ErrorSpan, DiagnosticCodes.MarkupSyntax, block.Error);
            }
            pos = block.End;
            return (new DecodedText(block.Value, block.Map), TextSpan.FromBounds(block.Start, block.End));
        }

        /// <summary>
        /// Reads "text" as the text of an element or attribute. \" and \\ are escapes, and a \ at the end of a line
        /// joins it to the next (without the break or the next line's indentation); everything else, including { } and
        /// new lines, is kept as written.
        /// </summary>
        private (DecodedText Value, TextSpan Span) ReadString()
        {
            int open = pos++;
            StringBuilder value = new StringBuilder();
            List<int> map = new List<int>();
            while (pos < text.Length && text[pos] != '"')
            {
                if (text[pos] == '\\' && (Peek(1) == '"' || Peek(1) == '\\'))
                {
                    map.Add(pos);
                    value.Append(text[pos + 1]);
                    pos += 2;
                    continue;
                }
                if (LineJoins.At(text, pos, text.Length, out int after))
                {
                    // A backslash at the end of a line: the text carries on after the next line's indentation.
                    pos = after;
                    continue;
                }
                map.Add(pos);
                value.Append(text[pos]);
                pos++;
            }
            if (pos >= text.Length || ClosesAnotherString(open, pos))
            {
                Error(new TextSpan(open, 1), DiagnosticCodes.MarkupSyntax, "This text is missing its closing \".");
                // Only this line is the text: the lines after it are still code.
                pos = EndOfLine(open);
                int kept = map.TakeWhile(m => m < pos).Count();
                value.Length = kept;
                map.RemoveRange(kept, map.Count - kept);
                map.Add(pos);
            }
            else
            {
                map.Add(pos);
                pos++;
            }
            return (new DecodedText(value.ToString(), map.ToArray()), TextSpan.FromBounds(open, pos));
        }

        private List<TextSpan> ReadNameList(bool allowDash = true)
        {
            List<TextSpan> names = new List<TextSpan>();
            while (true)
            {
                TextSpan name = ReadNameSpan(allowDash);
                if (name.Length == 0)
                {
                    return names;
                }
                names.Add(name);
                int save = pos;
                SkipSpaces();
                if (Peek(0) != ',')
                {
                    pos = save;
                    return names;
                }
                pos++;
                SkipSpaces();
            }
        }

        /// <summary>
        /// A type: a name, then any of <c>[]</c>, arguments in brackets (<c>uuid(v: 4)</c>, <c>string(min: 1)[]</c>)
        /// and a final <c>?</c>.
        /// </summary>
        private TextSpan ReadTypeSpan()
        {
            int start = pos;
            int end = TypeEnd(pos);
            if (end < 0)
            {
                int open = text.IndexOf('(', start);
                Error(new TextSpan(open, 1), DiagnosticCodes.UnclosedElement, "This ( is missing its closing ).");
                end = text.IndexOf('\n', open) is int nl && nl >= 0 ? nl : text.Length;
            }
            pos = end;
            return TextSpan.FromBounds(start, end);
        }

        /// <summary>Where the type starting at <paramref name="p"/> ends, or -1 if its arguments aren't closed on the line (see <see cref="TypeText.End"/>).</summary>
        private int TypeEnd(int p) => TypeText.End(text, p, text.Length);

        /// <summary>The bracket closing the one at <paramref name="open"/>, skipping strings and nested brackets; -1 if none on this line.</summary>
        private int ClosingBracket(int open) => TopLevel.MatchingClose(text, open, withinLine: true);

        private TextSpan ReadNameSpan(bool allowDash = true)
        {
            int start = pos;
            string name = ReadName(allowDash);
            return new TextSpan(start, name.Length);
        }

        /// <summary>A name: letters, digits, '_', and inside it '.' and '-' (KScript.Window, on-click).</summary>
        private string ReadName(bool allowDash = true)
        {
            int start = pos;
            if (pos >= text.Length || !Lexer.IsIdentStart(text[pos]))
            {
                return string.Empty;
            }
            pos++;
            while (pos < text.Length && (Lexer.IsIdentChar(text[pos])
                || (allowDash && (text[pos] == '.' || text[pos] == '-') && pos + 1 < text.Length && Lexer.IsIdentChar(text[pos + 1]))))
            {
                pos++;
            }
            return text.Substring(start, pos - start);
        }

        private string PeekName()
        {
            int save = pos;
            string name = ReadName();
            pos = save;
            return name;
        }

        /// <summary>Where the member after <c>private</c> starts, or null when the line isn't one: a field called private stays a field.</summary>
        private int? PrivateAhead()
        {
            if (!Lookahead(TypeBody.PrivateWord)) return null;
            int p = pos + TypeBody.PrivateWord.Length;
            if (p >= text.Length || (text[p] != ' ' && text[p] != '\t')) return null;
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t')) p++;
            return p < text.Length && Lexer.IsIdentStart(text[p]) ? p : null;
        }

        private bool TryWord(string word)
        {
            if (Lookahead(word) && (pos + word.Length == text.Length || !Lexer.IsIdentChar(text[pos + word.Length])))
            {
                pos += word.Length;
                return true;
            }
            return false;
        }

        private bool AtStatementEnd()
        {
            int p = pos;
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t'))
            {
                p++;
            }
            return p >= text.Length || text[p] == '\n' || text[p] == '\r' || text[p] == ';' || text[p] == '}'
                || (inArm && text[p] == ',')
                || (text[p] == '/' && p + 1 < text.Length && text[p + 1] == '/' && !Lexer.AfterUrlScheme(text, p))
                || TrailingCommentAt(p);
        }

        /// <summary>True when a /* */ comment starts at <paramref name="p"/> and only comments or the line's end follow it.</summary>
        private bool TrailingCommentAt(int p)
        {
            while (p + 1 < text.Length && text[p] == '/' && text[p + 1] == '*')
            {
                int close = text.IndexOf("*/", p + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    return true;
                }
                p = close + 2;
                while (p < text.Length && (text[p] == ' ' || text[p] == '\t'))
                {
                    p++;
                }
            }
            return p >= text.Length || text[p] == '\n' || text[p] == '\r' || text[p] == '}' || text[p] == ';'
                || (text[p] == '/' && p + 1 < text.Length && text[p + 1] == '/' && !Lexer.AfterUrlScheme(text, p));
        }

        private void SkipSpaces()
        {
            while (pos < text.Length && (text[pos] == ' ' || text[pos] == '\t'))
            {
                pos++;
            }
        }

        /// <summary>Skips spaces, comments and (optionally) new lines. /// comments are kept as the next declaration's description.</summary>
        private void SkipTrivia(bool newlines)
        {
            while (pos < text.Length)
            {
                char c = text[pos];
                if (newlines && c == '\n' && commentTarget != null && IsBlankLineAhead())
                {
                    // A blank line between statements is kept (as whitespace text), so conversion keeps the layout.
                    int start = pos;
                    while (pos < text.Length && char.IsWhiteSpace(text[pos]))
                    {
                        pos++;
                    }
                    commentTarget.Children.Add(new MarkupText { Content = DecodedText.Plain(text.Substring(start, pos - start), start), Span = TextSpan.FromBounds(start, pos), Parent = commentTarget });
                    pendingDoc = null;
                    continue;
                }
                if (c == ' ' || c == '\t' || (newlines && (c == '\n' || c == '\r')))
                {
                    pos++;
                    continue;
                }
                if (c == '/' && Peek(1) == '/')
                {
                    int start = pos;
                    while (pos < text.Length && text[pos] != '\n')
                    {
                        pos++;
                    }
                    if (newlines && string.CompareOrdinal(text, start, "///", 0, 3) == 0)
                    {
                        // One space after /// is the separator; more is indentation (kept for @example code).
                        string line = text.Substring(start + 3, pos - start - 3).TrimEnd();
                        if (line.StartsWith(" ", StringComparison.Ordinal))
                        {
                            line = line.Substring(1);
                        }
                        if (pendingDoc == null)
                        {
                            pendingDoc = new StringBuilder();
                            pendingDocStart = start + 3;
                        }
                        else
                        {
                            pendingDoc.Append('\n');
                        }
                        pendingDoc.Append(line);
                    }
                    else
                    {
                        if (newlines)
                        {
                            pendingDoc = null;
                        }
                        string body = text.Substring(start + 2, pos - start - 2).TrimEnd('\r');
                        AddComment(start, body.StartsWith(" ", StringComparison.Ordinal) ? body.Substring(1) : body);
                    }
                    continue;
                }
                if (c == '/' && Peek(1) == '*')
                {
                    int start = pos;
                    int close = text.IndexOf("*/", pos + 2, StringComparison.Ordinal);
                    pos = close < 0 ? text.Length : close + 2;
                    if (close < 0)
                    {
                        Error(new TextSpan(start, 2), DiagnosticCodes.MarkupSyntax, "This comment is missing its closing */.");
                    }
                    AddComment(start, BlockCommentText(text.Substring(start + 2, (close < 0 ? text.Length : close) - start - 2)), block: true);
                    continue;
                }
                return;
            }
        }

        private bool IsBlankLineAhead()
        {
            int p = pos + 1;
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t' || text[p] == '\r'))
            {
                p++;
            }
            return p < text.Length && text[p] == '\n';
        }

        private void AddComment(int start, string body, bool block = false)
        {
            commentTarget?.Children.Add(new MarkupComment { Text = body, Plain = true, IsBlock = block, Span = TextSpan.FromBounds(start, pos), Parent = commentTarget });
        }

        /// <summary>A /* */ comment's lines, trimmed at the ends and without the indentation (or " * ") they share.</summary>
        private static string BlockCommentText(string body)
        {
            if (body.StartsWith("*", StringComparison.Ordinal))
            {
                body = body.Substring(1); // /** ... */
            }
            List<string> lines = body.Replace("\r", string.Empty).Split('\n').Select(l => l.TrimEnd()).ToList();
            // Text on the opening line has lost its indentation; lines below keep theirs.
            string first = lines[0].Trim();
            bool sameLine = first.Length > 0;
            List<string> rest = lines.Skip(1).ToList();
            while (rest.Count > 0 && rest[^1].Trim().Length == 0) rest.RemoveAt(rest.Count - 1);
            if (!sameLine)
            {
                while (rest.Count > 0 && rest[0].Trim().Length == 0) rest.RemoveAt(0);
            }
            // A leading "*" on every line below (javadoc style) is decoration, not text.
            if (rest.Count > 0 && rest.All(l => l.TrimStart().StartsWith("*", StringComparison.Ordinal)))
            {
                rest = rest.Select(l => l.TrimStart().Substring(1)).ToList();
            }
            int indent = rest.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
            rest = rest.Select(l => l.Trim().Length == 0 ? string.Empty : l.Substring(indent)).ToList();
            return string.Join("\n", sameLine ? rest.Prepend(first) : rest);
        }

        /// <summary>Skips trivia to look at the next word (else, catch, ...) without keeping comments or doc lines.</summary>
        private void SkipTriviaLookingAhead()
        {
            MarkupElement savedTarget = commentTarget;
            StringBuilder savedDoc = pendingDoc == null ? null : new StringBuilder(pendingDoc.ToString());
            int savedDocStart = pendingDocStart;
            commentTarget = null;
            SkipTrivia(newlines: true);
            commentTarget = savedTarget;
            pendingDoc = savedDoc;
            pendingDocStart = savedDocStart;
        }

        private string TakeDoc()
        {
            string doc = pendingDoc?.ToString();
            pendingDoc = null;
            return string.IsNullOrWhiteSpace(doc) ? null : doc;
        }

        private char Peek(int offset) => pos + offset >= 0 && pos + offset < text.Length ? text[pos + offset] : '\0';

        private bool Lookahead(string s) => pos + s.Length <= text.Length && string.CompareOrdinal(text, pos, s, 0, s.Length) == 0;

        private void Error(TextSpan span, string code, string message, params QuickFix[] fixes) =>
            document.Diagnostics.Add(new Diagnostic(span, DiagnosticSeverity.Error, code, message, fixes));

        /// <summary>
        /// An old spelling (KS6012). It is an error, so the script doesn't run, but the parser reads on as if the
        /// current one had been written: the rest of the file is still checked and kscript check --fix can rewrite it.
        /// </summary>
        private void Spelling(TextSpan span, string message, string fixTitle, string replacement) =>
            document.Diagnostics.Add(new Diagnostic(span, DiagnosticSeverity.Error, DiagnosticCodes.OneSpelling, message,
                new[] { new QuickFix(fixTitle, new TextChange(span, replacement)) }));

        #endregion
    }
}

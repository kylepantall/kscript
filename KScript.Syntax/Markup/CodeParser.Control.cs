using System.Text;

using KScript.Syntax.Grammar;
using KScript.Syntax.Text;

namespace KScript.Syntax.Markup
{
    public sealed partial class CodeParser
    {
        /// <summary><c>if test { } elif test { } else { }</c>: the branches are sibling elements, as in XML.</summary>
        private void ParseIf(MarkupElement parent, int start)
        {
            MarkupElement e = Begin(parent, "if", start);
            if (LineEndsHere())
            {
                // A half-written if: the next line is a statement of its own, not this one's condition.
                Error(e.NameSpan, DiagnosticCodes.MarkupSyntax, "Write a condition after if, then its block: if $ready { } or if $ready => @start().");
                Finish(e, start);
                return;
            }
            AddExpressionAttribute(e, "test", Stop.Header, arrowEnds: true);
            ParseIfBody(e);
            Finish(e, start);
            ParseElseChain(parent, allowElif: true);
        }

        private void ParseGuard(MarkupElement parent, int start)
        {
            MarkupElement guard = Begin(parent, "guard", start);
            AddExpressionAttribute(guard, "test", Stop.Header, beforeWord: "else");
            SkipSpaces();
            if (!TryWord("else"))
                Error(new TextSpan(pos, 0), DiagnosticCodes.MarkupSyntax, "Write else before the guard's failure block.");
            ParseBlock(guard);
            Finish(guard, start);
        }

        private void ParseElseChain(MarkupElement parent, bool allowElif)
        {
            while (true)
            {
                int save = pos;
                SkipTriviaLookingAhead();
                int start = pos;
                string word = Lexer.IsIdentStart(Peek(0)) ? PeekName() : null;
                if (allowElif && (word == "elif" || (word == "else" && FollowedByIf())))
                {
                    MarkupElement elif = Begin(parent, "elif", start);
                    if (word == "else")
                    {
                        SkipSpaces();
                        pos += 2;
                        Spelling(TextSpan.FromBounds(start, pos), "Write elif: 'else if' is spelled elif in a .kscript file.", "Change to elif", "elif");
                    }
                    AddExpressionAttribute(elif, "test", Stop.Header, arrowEnds: true);
                    ParseIfBody(elif);
                    Finish(elif, start);
                    continue;
                }
                if (word == "else")
                {
                    MarkupElement other = Begin(parent, "else", start);
                    ParseIfBody(other);
                    Finish(other, start);
                    return;
                }
                pos = save;
                return;
            }
        }

        /// <summary>
        /// The body of an if, elif or else: a <c>{ block }</c>, or one statement after <c>=&gt;</c> on the same line
        /// (<c>if $done =&gt; return</c>). The one-line body is the element's only child, and
        /// <see cref="MarkupElement.IsArrowBody"/> is set so the formatter and converter keep it on one line.
        /// </summary>
        private void ParseIfBody(MarkupElement e)
        {
            SkipSpaces();
            if (!Lookahead("=>"))
            {
                ParseBlock(e);
                return;
            }
            int arrow = pos;
            pos += 2;
            SkipSpaces();
            e.StartTagSpan = TextSpan.FromBounds(e.Span.Start, pos);
            e.IsArrowBody = Peek(0) != '{';
            if (Peek(0) == '{')
            {
                // if $x => { }: one way to write each form, so the arrow goes.
                Error(TextSpan.FromBounds(arrow, pos), DiagnosticCodes.MarkupSyntax,
                    $"Drop the =>: a block follows the {e.Name} straight away ({OneLineIfForms}).",
                    new QuickFix("Remove =>", new TextChange(TextSpan.FromBounds(arrow, pos), string.Empty)));
                ParseBlock(e);
                return;
            }
            if (AtStatementEnd())
            {
                Error(new TextSpan(arrow, 2), DiagnosticCodes.MarkupSyntax, $"Write what to do after =>, on the same line ({OneLineIfForms}).");
                return;
            }
            int bodyStart = pos;
            string word = Lexer.IsIdentStart(Peek(0)) ? PeekName() : null;
            if (word != null && OneLineIfRefuses.Contains(word) && !LooksLikeAssignment())
            {
                Error(new TextSpan(bodyStart, word.Length), DiagnosticCodes.MarkupSyntax,
                    word is "elif" or "else"
                        ? $"'{word}' goes on a line of its own, after the one-line {e.Name} ({OneLineIfForms})."
                        : $"A one-line {e.Name} does one simple statement. Use a block for {word}: {e.Name} ... {{ {word} ... }}.");
            }
            if (BranchWordOnLine(bodyStart) is int branch)
            {
                string branchWord = PeekNameAt(branch);
                Error(new TextSpan(branch, branchWord.Length), DiagnosticCodes.MarkupSyntax,
                    $"Put {branchWord} on a new line: a one-line {e.Name} ends with its line ({OneLineIfForms}).");
            }
            ParseStatement(e);
            e.ContentSpan = TextSpan.FromBounds(bodyStart, Math.Max(bodyStart, pos));
        }

        /// <summary>Where <c>else</c> or <c>elif</c> follows a space on this line, outside brackets and quotes, or null.</summary>
        private int? BranchWordOnLine(int from)
        {
            int depth = 0;
            for (int p = from; p < text.Length && text[p] is not ('\n' or '\r'); p++)
            {
                char c = text[p];
                if (c is '\'' or '"')
                {
                    int close = text.IndexOf(c, p + 1);
                    if (close < 0) return null;
                    p = close;
                }
                else if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}') depth--;
                else if (c == '/' && p + 1 < text.Length && text[p + 1] == '/') return null;
                else if (depth == 0 && p > from && text[p - 1] is ' ' or '\t' && PeekNameAt(p) is "else" or "elif") return p;
            }
            return null;
        }

        private string PeekNameAt(int at)
        {
            int end = at;
            while (end < text.Length && Lexer.IsIdentChar(text[end])) end++;
            return text.Substring(at, end - at);
        }

        private const string OneLineIfForms = "if $done => return for one statement, if $done { } for a block";

        /// <summary>Statements that open blocks or declare things, which a one-line if can't hold.</summary>
        private static readonly HashSet<string> OneLineIfRefuses = new HashSet<string>(StringComparer.Ordinal)
        {
            "if", "elif", "else", "guard", "while", "for", "match", "fn", "try", "import", "const", "type", "model", "enum",
            "error", "job", "policy", "event", "listener", "extend", "override",
        };

        /// <summary>
        /// True when nothing but spaces (or a comment) is left on the line and the next line starts a statement of its
        /// own (if, echo, return...), so it can't be this line's condition. A condition may go on the next line.
        /// </summary>
        private bool LineEndsHere()
        {
            int p = pos;
            while (p < text.Length && text[p] is ' ' or '\t') p++;
            if (p < text.Length && text[p] == '/' && p + 1 < text.Length && text[p + 1] == '/')
                while (p < text.Length && text[p] != '\n') p++;
            if (p >= text.Length) return true;
            if (text[p] is not ('\n' or '\r')) return false;
            while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
            int end = p;
            while (end < text.Length && Lexer.IsIdentChar(text[end])) end++;
            return p == text.Length || end > p && DispatchedWords.Contains(text[p..end]);
        }

        private bool FollowedByIf()
        {
            int p = pos + 4;
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t'))
            {
                p++;
            }
            return p + 2 <= text.Length && string.CompareOrdinal(text, p, "if", 0, 2) == 0 && (p + 2 == text.Length || !Lexer.IsIdentChar(text[p + 2]));
        }

        private void ParseWhile(MarkupElement parent, int start)
        {
            MarkupElement e = Begin(parent, "while", start);
            AddExpressionAttribute(e, "test", Stop.Header);
            ParseBlock(e);
            Finish(e, start);
        }

        /// <summary><c>for item in $list { }</c>, <c>for key, value in $map { }</c>, <c>for item at i in $list { }</c>.</summary>
        private void ParseFor(MarkupElement parent, int start)
        {
            MarkupElement e = Begin(parent, "for", start);
            SkipSpaces();
            List<TextSpan> each = ReadNameList(allowDash: false);
            if (each.Count == 0)
            {
                Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, "Write the loop variable: for item in $list { }.");
            }
            else
            {
                AddRawAttribute(e, "each", TextSpan.FromBounds(each[0].Start, each[each.Count - 1].End));
            }
            SkipSpaces();
            if (TryWord("at"))
            {
                SkipSpaces();
                TextSpan index = ReadNameSpan(allowDash: false);
                if (index.Length > 0)
                {
                    AddRawAttribute(e, "at", index);
                }
                SkipSpaces();
            }
            if (TryWord("in"))
            {
                AddExpressionAttribute(e, "in", Stop.Header);
            }
            else
            {
                Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, "Write 'in' and what to loop over: for item in $list { }.");
                ReadExpression(Stop.Header);
            }
            ParseBlock(e);
            Finish(e, start);
            ParseElseChain(parent, allowElif: false);
        }

        /// <summary>
        /// <c>match $x { 1, 2 => echo "low"; _ when $x > 9 => { } _ => { } }</c>: each arm is
        /// <c>pattern => statement</c> or <c>pattern => { block }</c>, the way a match expression writes
        /// <c>pattern => value</c>. Arms are separated by a new line or a comma. They become the &lt;case&gt; and
        /// &lt;default&gt; elements of the XML form.
        /// </summary>
        private void ParseMatch(MarkupElement parent, int start)
        {
            MarkupElement e = Begin(parent, "match", start);
            AddExpressionAttribute(e, "value", Stop.Header);
            SkipSpaces();
            if (Peek(0) != '{')
            {
                Error(new TextSpan(pos, 0), DiagnosticCodes.MarkupSyntax, "Write { after the value, then the arms: match $x { 1 => ... _ => ... }.");
                Finish(e, start);
                return;
            }
            int open = pos++;
            bool wasArm = inArm;
            inArm = false;
            while (true)
            {
                commentTarget = e;
                SkipTrivia(newlines: true);
                if (pos >= text.Length)
                {
                    Error(new TextSpan(text.Length, 0), DiagnosticCodes.UnclosedElement, "This match block is missing its closing }.");
                    break;
                }
                if (text[pos] == '}')
                {
                    pos++;
                    if (!e.ChildElements.Any())
                    {
                        Error(TextSpan.FromBounds(start, pos), DiagnosticCodes.ExpressionSyntax, KScript.Syntax.ExpressionParser.EmptyMatch);
                    }
                    break;
                }
                if (text[pos] is ',' or ';')
                {
                    pos++;
                    continue;
                }
                ParseArm(e);
            }
            inArm = wasArm;
            e.ContentSpan = TextSpan.FromBounds(open + 1, Math.Max(open + 1, pos - 1));
            Finish(e, start);
        }

        /// <summary>True while reading the single statement of a match arm, which a comma ends.</summary>
        private bool inArm;

        private const string ArmForms = "1, 2 => ... for values, _ when $n > 9 => ... for a test, and _ => ... for anything else";

        private const string ArmFix = "Write it as an arm";

        /// <summary>
        /// True for the error on a match arm written the old way (<c>case 1 { }</c>, <c>default { }</c>): its fix writes
        /// the arm, and is always safe, so <c>kscript check --fix</c> applies it.
        /// </summary>
        public static bool IsArmFix(Diagnostic d) => d.Fixes != null && d.Fixes.Count > 0 && d.Fixes[0].Title == ArmFix;

        /// <summary>One arm of a match statement: <c>1, 2 => { }</c>, <c>'a' when $ready => echo "a"</c>, <c>_ => { }</c>.</summary>
        private void ParseArm(MarkupElement match)
        {
            int armStart = pos;
            string word = Lexer.IsIdentStart(text[pos]) ? PeekName() : null;
            (int headStart, int headEnd) = ReadExpression(Stop.Arm);
            if (!Lookahead("=>"))
            {
                if (word is "case" or "when" or "default" && armStart + word.Length < text.Length && !Lexer.IsIdentChar(text[armStart + word.Length]))
                {
                    pos = armStart;
                    ParseRetiredArm(match, word, armStart);
                    return;
                }
                if (pos == armStart)
                {
                    pos++;
                }
                Error(TextSpan.FromBounds(armStart, Math.Max(pos, armStart + 1)), DiagnosticCodes.MisplacedElement, $"Inside match, write arms: {ArmForms}.");
                return;
            }
            int arrow = pos;
            pos += 2;

            // pattern [when test]
            int when = FindWord(headStart, headEnd, "when");
            TextSpan pattern = Trimmed(headStart, when < 0 ? headEnd : when);
            TextSpan guard = when < 0 ? new TextSpan(headEnd, 0) : Trimmed(when + 4, headEnd);
            string patternText = text.Substring(pattern.Start, pattern.Length);
            bool any = patternText == "_";
            if (patternText == "default" && when < 0)
            {
                Error(pattern, DiagnosticCodes.RetiredElement, "Write _ for the arm that matches anything: _ => ...",
                    new QuickFix(ArmFix, new TextChange(pattern, "_")));
                any = true;
            }
            else if (patternText.StartsWith("case ", StringComparison.Ordinal))
            {
                TextSpan keyword = TextSpan.FromBounds(pattern.Start, Trimmed(pattern.Start + 4, pattern.End).Start);
                Error(new TextSpan(pattern.Start, 4), DiagnosticCodes.RetiredElement, "Drop 'case': an arm starts with its values, as in 1, 2 => ...",
                    new QuickFix(ArmFix, new TextChange(keyword, string.Empty)));
                pattern = TextSpan.FromBounds(keyword.End, pattern.End);
            }
            else if (pattern.Length == 0 && when >= 0)
            {
                Error(new TextSpan(when, 4), DiagnosticCodes.MarkupSyntax, "Write the test after a pattern: _ when $n > 9 => ...",
                    new QuickFix(ArmFix, new TextChange(new TextSpan(when, 0), "_ ")));
                any = true;
            }
            else if (pattern.Length == 0)
            {
                Error(new TextSpan(arrow, 2), DiagnosticCodes.MissingAttribute, $"Write what this arm matches before =>: {ArmForms}.");
                any = true;
            }
            if (when >= 0 && guard.Length == 0)
            {
                Error(new TextSpan(when, 4), DiagnosticCodes.MissingAttribute, "Write the test after 'when', such as _ when $n > 9 => ...");
            }

            bool fallback = any && guard.Length == 0;
            MarkupElement arm = Begin(match, fallback ? "default" : "case", armStart, new TextSpan(pattern.Start, any ? pattern.Length : 0), consumeName: false);
            if (!any)
            {
                AddRawAttribute(arm, "is", pattern);
            }
            if (guard.Length > 0)
            {
                AddRawAttribute(arm, "when", guard);
            }

            SkipSpaces();
            if (Peek(0) == '{')
            {
                ParseBlock(arm);
            }
            else if (AtStatementEnd())
            {
                arm.StartTagSpan = TextSpan.FromBounds(armStart, pos);
                Error(new TextSpan(arrow, 2), DiagnosticCodes.MarkupSyntax, "Write what this arm does after =>, on the same line: 1 => echo \"one\", or 1 => { } for several statements.");
            }
            else
            {
                arm.StartTagSpan = TextSpan.FromBounds(armStart, pos);
                int bodyStart = pos;
                inArm = true;
                ParseStatement(arm);
                inArm = false;
                arm.ContentSpan = TextSpan.FromBounds(bodyStart, pos);
            }
            Finish(arm, armStart);

            SkipSpaces();
            if (Peek(0) == ',')
            {
                pos++;
                return;
            }
            commentTarget = match;
            EndStatement();
        }

        /// <summary>
        /// <c>case 1, 2 { }</c>, <c>when test { }</c> and <c>default { }</c>: how the arms of a match statement were
        /// written before they shared the match expression's <c>pattern => result</c>. Read as the arm it was meant to
        /// be, and reported with the new spelling.
        /// </summary>
        private void ParseRetiredArm(MarkupElement match, string word, int armStart)
        {
            MarkupElement arm = Begin(match, word == "default" ? "default" : "case", armStart, new TextSpan(armStart, word.Length));
            TextSpan head = new TextSpan(pos, 0);
            if (word != "default")
            {
                (int s, int end) = ReadExpression(Stop.Header);
                head = TextSpan.FromBounds(s, end);
                if (end > s)
                {
                    AddRawAttribute(arm, word == "case" ? "is" : "when", head);
                }
            }
            SkipSpaces();
            var changes = new List<TextChange>
            {
                word switch
                {
                    "case" => new TextChange(TextSpan.FromBounds(armStart, head.Start), string.Empty),
                    "when" => new TextChange(new TextSpan(armStart, 0), "_ "),
                    _ => new TextChange(new TextSpan(armStart, word.Length), "_ =>"),
                },
            };
            if (word != "default" && Peek(0) == '{')
            {
                changes.Add(new TextChange(new TextSpan(pos, 0), "=> "));
            }
            string now = word switch
            {
                "case" => "an arm starts with its values: 1, 2 => { }",
                "when" => "a test follows a pattern: _ when $n > 9 => { }",
                _ => "the arm that matches anything is _ => { }",
            };
            Error(new TextSpan(armStart, word.Length), DiagnosticCodes.RetiredElement,
                $"'{word}' is the XML form. In a .kscript file {now}.",
                new QuickFix(ArmFix, changes.ToArray()));
            ParseBlock(arm);
            Finish(arm, armStart);
            commentTarget = match;
            EndStatement();
        }

        /// <summary>Where a word stands on its own between two offsets, outside strings and brackets; -1 if nowhere.</summary>
        private int FindWord(int start, int end, string word)
        {
            int depth = 0;
            for (int i = start; i < end; i++)
            {
                char c = text[i];
                if (c == '\'' || c == '"')
                {
                    for (i++; i < end && text[i] != c; i++)
                    {
                        if (Quotes.IsEscape(text, i, end, c)) i++;
                    }
                    continue;
                }
                if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}') depth--;
                else if (depth == 0 && c == word[0] && string.CompareOrdinal(text, i, word, 0, word.Length) == 0
                    && (i == start || !(Lexer.IsIdentChar(text[i - 1]) || text[i - 1] is '$' or '@' or '.' or '>'))
                    && (i + word.Length >= end || !Lexer.IsIdentChar(text[i + word.Length]))
                    && !(i + word.Length < end && text[i + word.Length] is ':' or '('))
                {
                    return i;
                }
                else if (Lexer.IsIdentStart(c))
                {
                    while (i + 1 < end && Lexer.IsIdentChar(text[i + 1])) i++;
                }
            }
            return -1;
        }

        private TextSpan Trimmed(int start, int end)
        {
            while (start < end && char.IsWhiteSpace(text[start])) start++;
            while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
            return TextSpan.FromBounds(start, end);
        }
    }
}

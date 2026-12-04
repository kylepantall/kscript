using System.Text;

using KScript.Syntax.Grammar;
using KScript.Syntax.Text;

namespace KScript.Syntax.Markup
{
    public sealed partial class CodeParser
    {
        /// <summary><c>try { } catch err when test { } catch { } finally { }</c>: catch and finally go inside the try, as in XML.</summary>
        private void ParseTry(MarkupElement parent, int start)
        {
            MarkupElement e = Begin(parent, "try", start);
            ParseBlock(e);
            ParseHandlers(e, allowFinally: true);
            if (e.StartTagClosed && !e.ChildElements.Any(c => c.Name is "catch" or "finally"))
            {
                // try { } on its own catches nothing: an error in it stops the script just as it would without try.
                Error(new TextSpan(start, 3), DiagnosticCodes.MissingAttribute,
                    "This try has no catch or finally, so an error in it still stops the script. Add one after its }: try { ... } catch NotFound as e { ... }.");
            }
            Finish(e, start);
        }

        private void ParseHandlers(MarkupElement e, bool allowFinally = false)
        {
            while (true)
            {
                int save = pos;
                SkipTriviaLookingAhead();
                int clauseStart = pos;
                string word = Lexer.IsIdentStart(Peek(0)) ? PeekName() : null;
                if (word == "catch")
                {
                    MarkupElement c = Begin(e, "catch", clauseStart);
                    if (Peek(0) == '(')
                    {
                        // catch(type: "FileNotFound, Io") err { }
                        ParseAttributeList(c);
                    }
                    SkipSpaces();
                    ParseCatchHead(c);
                    if (TryWord("when"))
                    {
                        AddExpressionAttribute(c, "when", Stop.Header);
                    }
                    ParseBlock(c);
                    Finish(c, clauseStart);
                    continue;
                }
                if (allowFinally && word == "finally")
                {
                    MarkupElement f = Begin(e, "finally", clauseStart);
                    ParseBlock(f);
                    Finish(f, clauseStart);
                    continue;
                }
                pos = save;
                break;
            }
        }

        /// <summary>
        /// What follows <c>catch</c>: error types (capitalised, joined by <c>|</c>) and then <c>as name</c>, or just a
        /// lower-case name for the error. <c>catch NotFound | Conflict as e</c>, <c>catch IO</c>, <c>catch err</c>.
        /// </summary>
        private void ParseCatchHead(MarkupElement c)
        {
            if (!Lexer.IsIdentStart(Peek(0)) || PeekName() == "when")
            {
                return;
            }
            int first = pos;
            string word = PeekName();
            if (!char.IsUpper(word[0]))
            {
                AddRawAttribute(c, "as", ReadNameSpan(allowDash: false));
                SkipSpaces();
                return;
            }
            int last = pos;
            while (true)
            {
                ReadName(allowDash: false);
                last = pos;
                int save = pos;
                SkipSpaces();
                if (Peek(0) is '|' or ',')
                {
                    bool comma = Peek(0) == ',';
                    pos++;
                    SkipSpaces();
                    if (comma)
                    {
                        Spelling(TextSpan.FromBounds(last, pos), "Join error types with |: catch NotFound | Conflict as e.", "Change to |", " | ");
                    }
                    if (Lexer.IsIdentStart(Peek(0)))
                    {
                        continue;
                    }
                    Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, "Write another error type after |, such as catch NotFound | Conflict as e.");
                    break;
                }
                pos = save;
                break;
            }
            AddRawAttribute(c, "type", TextSpan.FromBounds(first, last));
            SkipSpaces();
            if (TryWord("as"))
            {
                SkipSpaces();
                TextSpan name = ReadNameSpan(allowDash: false);
                if (name.Length == 0)
                {
                    Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, "Write a name for the error after 'as', such as catch NotFound as e.");
                }
                else
                {
                    AddRawAttribute(c, "as", name);
                }
                SkipSpaces();
            }
        }

        /// <summary>
        /// <c>throw "message"</c>, <c>throw Validation "Age must be positive, got {$age}"</c>, <c>throw NotFound(id: 42)</c>,
        /// <c>throw $err</c> (a caught error, again) or a bare <c>throw</c>, which rethrows the error a catch is handling.
        /// <c>throw if condition</c> guards a bare throw, or a new error if a map follows the condition.
        /// </summary>
        private void ParseThrow(MarkupElement parent, int start)
        {
            pos += "throw".Length;
            SkipSpaces();
            int guardStart = pos;
            if (TryWord("if"))
            {
                MarkupElement guard = Begin(parent, "if", start, new TextSpan(guardStart, 2), consumeName: false);
                AddExpressionAttribute(guard, "test", Stop.Header);
                int payload = pos;
                guard.StartTagSpan = TextSpan.FromBounds(start, payload);
                if (Peek(0) == '{')
                {
                    MarkupElement error = Begin(guard, "throw", payload, new TextSpan(payload, 0), consumeName: false);
                    AddExpressionAttribute(error, "value", Stop.Map);
                    Finish(error, payload);
                    guard.ContentSpan = error.Span;
                }
                else
                {
                    MarkupElement error = Begin(guard, "throw", start, consumeName: false);
                    Finish(error, start, error.NameSpan.End);
                    guard.ContentSpan = error.Span;
                }
                Finish(guard, start);
                return;
            }
            MarkupElement e = Begin(parent, "throw", start, consumeName: false);
            if (Peek(0) is '$' or '@' or '{' || (Lexer.IsIdentStart(Peek(0)) && LooksLikeCall()))
            {
                AddExpressionAttribute(e, "value", Stop.Line);
                Finish(e, start);
                return;
            }
            if (Lexer.IsIdentStart(Peek(0)))
            {
                AddRawAttribute(e, "type", ReadNameSpan());
                SkipSpaces();
            }
            if (AtText())
            {
                (DecodedText message, TextSpan span) = ReadText();
                e.StartTagSpan = TextSpan.FromBounds(start, span.Start);
                AddText(e, message, span);
                e.ContentSpan = span;
            }
            else if (!AtStatementEnd())
            {
                Error(new TextSpan(pos, 0), DiagnosticCodes.MarkupSyntax, "Write the message in double quotes: throw Validation \"Age must be positive\".");
                ReadExpression(Stop.Line);
            }
            Finish(e, start);
        }

        /// <summary>True when <paramref name="at"/> is the ( of a call that is followed by -&gt; on the same line.</summary>
        private bool CallThenArrow(int at)
        {
            if (at >= text.Length || text[at] != '(')
            {
                return false;
            }
            int close = ClosingBracket(at);
            if (close < 0)
            {
                return false;
            }
            int p = close + 1;
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t'))
            {
                p++;
            }
            return p + 1 < text.Length && text[p] == '-' && text[p + 1] == '>';
        }

        /// <summary>
        /// True when a name (with any <c>.field</c>s after it) ending at <paramref name="at"/> is followed, past spaces,
        /// by <c>-&gt;</c> or <c>|&gt;</c>: <c>x-&gt;round()</c>, <c>x.items |&gt; @f</c>.
        /// </summary>
        private bool ArrowAfterName(int at)
        {
            int p = at;
            while (p + 1 < text.Length && text[p] == '.' && Lexer.IsIdentStart(text[p + 1]))
            {
                p++;
                while (p < text.Length && Lexer.IsIdentChar(text[p])) p++;
            }
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t')) p++;
            return p + 1 < text.Length && text[p] is ('-' or '|') && text[p + 1] == '>';
        }

        /// <summary>True at <c>Name(</c>: a call such as <c>NotFound(id: 42)</c> rather than a bare type name.</summary>
        private bool LooksLikeCall()
        {
            int p = pos;
            while (p < text.Length && Lexer.IsIdentChar(text[p]))
            {
                p++;
            }
            return p < text.Length && text[p] == '(';
        }
    }
}

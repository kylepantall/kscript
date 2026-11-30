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
        #region Spacing

        /// <summary>
        /// Spaces: after a comma, after the colon of <c>name: value</c> (attributes, named arguments, map keys,
        /// parameter types and type fields), around a statement's assignment and a named attribute's <c>=</c>, before a
        /// block's <c>{</c> and a trailing <c>//</c> comment, and after a block's <c>}</c>.
        /// </summary>
        private static string Space(string text)
        {
            Scan s = Read(text);
            Edits edits = new Edits();
            foreach (MarkupElement declaration in CodeParser.Parse(text).DescendantElements())
            {
                if (declaration.Name is "model" or "type" or "error" or "job" or "event" or "fn"
                    && declaration.GetAttribute("name") is MarkupAttribute name)
                {
                    int nameEnd = declaration.GetAttribute("optional")?.Span.End ?? name.Span.End;
                    JoinOptions(nameEnd, declaration.StartTagSpan.End);
                }

                MarkupAttribute annotation = declaration.Name switch
                {
                    "field" or "let" or "set" => declaration.GetAttribute("type"),
                    "fn" => declaration.GetAttribute("returns"),
                    _ => null,
                };
                if (declaration.GetAttribute("params")?.Value is DecodedText parameters) SpaceUnions(parameters.SourceSpan, groups: true);
                if (annotation?.Value is not DecodedText value) continue;
                TextSpan span = value.SourceSpan;
                SpaceUnions(span, groups: false);
                for (int end = span.Start; end < span.End; end++)
                {
                    if (!Lexer.IsIdentChar(text[end]) && text[end] != ']') continue;
                    int open = JoinOptions(end + 1, span.End);
                    if (open >= 0 && s.Match[open] > open) end = s.Match[open];
                }
            }

            int JoinOptions(int nameEnd, int limit)
            {
                int open = nameEnd;
                while (Peek(text, open) is ' ' or '\t') open++;
                if (open >= limit || text[open] != '(' || !Editable(s, open)) return -1;
                if (open > nameEnd) edits.Replace(nameEnd, open - nameEnd, string.Empty);
                return open;
            }

            // A union's | is written tight (int|uuid), and so is the | between a group's names (id|slug: int).
            // In a parameter list, a | after a member's type and before the next member's name: separates the
            // members of a one-of group, with a space either side: (as: draft|live | template: Template).
            void SpaceUnions(TextSpan span, bool groups)
            {
                bool typed = false, inDefault = false;
                for (int i = span.Start; i < span.End && i < text.Length; i++)
                {
                    if (!Editable(s, i)) continue;
                    char c = text[i];
                    if (c is ',' or '(') { typed = false; inDefault = false; continue; }
                    if (c == ')') { inDefault = false; continue; }
                    if (c == ':' && Peek(text, i + 1) != ':' && Peek(text, i - 1) != ':') { typed = true; continue; }
                    if (c == '=' && Peek(text, i + 1) is not ('>' or '=') && Peek(text, i - 1) is not ('!' or '<' or '>' or '=')) { inDefault = true; continue; }
                    if (c != '|' || inDefault || Peek(text, i + 1) is '>' or '|' || Peek(text, i - 1) == '|') continue;
                    bool member = groups && typed && StartsMember(i + 1);
                    if (member) typed = false;
                    string side = member ? " " : string.Empty;
                    int before = i;
                    while (before > span.Start && text[before - 1] is ' ' or '\t') before--;
                    if (before > 0 && text[before - 1] != '\n' && text.AsSpan(before, i - before).ToString() != side) edits.Replace(before, i - before, side);
                    int after = i + 1;
                    while (after < span.End && text[after] is ' ' or '\t') after++;
                    if (after < text.Length && text[after] is not ('\n' or '\r') && text.AsSpan(i + 1, after - i - 1).ToString() != side) edits.Replace(i + 1, after - i - 1, side);
                }
            }

            // The text after a | is a member's name and its colon, template: or to?:, as ParameterList reads it.
            bool StartsMember(int at)
            {
                int k = SkipSpaces(text, at);
                if (!Lexer.IsIdentStart(Peek(text, k))) return false;
                while (Lexer.IsIdentChar(Peek(text, k))) k++;
                k = SkipSpaces(text, k);
                if (Peek(text, k) == '?') k++;
                k = SkipSpaces(text, k);
                return Peek(text, k) == ':' && Peek(text, k + 1) != ':';
            }

            int statementStart = 0;
            bool assignedInStatement = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (s.States[i] == State.LineComment && (i == 0 || s.States[i - 1] != State.LineComment) && !s.Verbatim[i])
                {
                    char before = Peek(text, i - 1);
                    if (before != '\0' && before != ' ' && before != '\t' && before != '\n') edits.Insert(i, " ");
                }
                if (!Editable(s, i))
                {
                    continue;
                }
                if (c == '\n' && !s.InExpression[i] && !EndsWithContinuation(s, i) && !StartsWithContinuation(text, i + 1))
                {
                    statementStart = i + 1;
                    assignedInStatement = false;
                    continue;
                }
                if (c == '{' && s.IsBlock[i])
                {
                    statementStart = i + 1;
                    assignedInStatement = false;
                    char before = Peek(text, i - 1);
                    if (before != ' ' && before != '\t' && before != '\n') edits.Insert(i, " ");
                    continue;
                }
                if (c == '}' && s.IsBlock[i])
                {
                    statementStart = i + 1;
                    assignedInStatement = false;
                    if (Lexer.IsIdentStart(Peek(text, i + 1))) edits.Insert(i + 1, " ");
                    continue;
                }
                if (c == '=' && Peek(text, i + 1) == '>' && Peek(text, i - 1) != '=' && Peek(text, i - 1) != '>' && Peek(text, i - 1) != '<' && Peek(text, i - 1) != '!')
                {
                    // fn f(x) => expr, lambdas and match arms: one space either side of =>.
                    char before = Peek(text, i - 1);
                    if (before != ' ' && before != '\t' && before != '\n' && before != '\0') edits.Insert(i, " ");
                    char after = Peek(text, i + 2);
                    // (A block's { straight after => gets its space from the block rule above.)
                    if (after != ' ' && after != '\t' && after != '\n' && after != '\0' && !(after == '{' && s.IsBlock[i + 2])) edits.Insert(i + 2, " ");
                    if (s.ArmArrow[i])
                    {
                        // The arm's statement starts here: 1 => total += 1.
                        statementStart = i + 2;
                        assignedInStatement = false;
                    }
                    i++;
                    continue;
                }
                if (c == '{' && !s.IsBlock[i] && s.Match[i] > i)
                {
                    if (s.ThrowPayload[i] && i > 0 && !char.IsWhiteSpace(text[i - 1])) edits.Insert(i, " ");
                    // Map literals: { a: 1 } with a space inside the braces, when they open and close on one line.
                    int close = s.Match[i];
                    char next = Peek(text, i + 1);
                    if (close != i + 1 && text.IndexOf('\n', i, close - i) < 0 && Editable(s, close))
                    {
                        if (next != ' ' && next != '\t') edits.Insert(i + 1, " ");
                        char last = Peek(text, close - 1);
                        if (last != ' ' && last != '\t') edits.Insert(close, " ");
                    }
                    continue;
                }
                if (c == ',')
                {
                    int prev = i - 1;
                    while (prev >= 0 && (text[prev] == ' ' || text[prev] == '\t')) prev--;
                    if (prev < i - 1 && prev >= 0 && text[prev] != '\n' && text[prev] != ',' && text[prev] != '(' && text[prev] != '[') edits.Replace(prev + 1, i - prev - 1, string.Empty);
                    char next = Peek(text, i + 1);
                    if (next != ' ' && next != '\t' && next != '\n' && next != '\r' && next != ')' && next != ']' && next != '}' && next != ',' && next != '\0') edits.Insert(i + 1, " ");
                    continue;
                }
                if (c == ':' && Peek(text, i + 1) != ':' && Peek(text, i - 1) != ':' && AfterKey(s, i))
                {
                    char next = Peek(text, i + 1);
                    if (next != ' ' && next != '\t' && next != '\n' && next != '\r' && next != '\0' && next != '/') edits.Insert(i + 1, " ");
                    continue;
                }
                if (IsAssignment(text, i, out int length))
                {
                    bool statementLevel = !s.InExpression[i] && !assignedInStatement && LooksLikeTarget(s, statementStart, i);
                    bool named = s.InExpression[i] && length == 1 && AfterKey(s, i);
                    if (statementLevel || named)
                    {
                        char before = Peek(text, i - 1);
                        if (before != ' ' && before != '\t') edits.Insert(i, " ");
                        char after = Peek(text, i + length);
                        if (after != ' ' && after != '\t' && after != '\n' && after != '\0') edits.Insert(i + length, " ");
                    }
                    if (!s.InExpression[i]) assignedInStatement = true;
                    i += length - 1;
                }
            }
            return edits.Apply(text);
        }

        /// <summary>True at '=', '+=', '-=', '*=', '/=' or '??=' (not ==, =>, !=, &lt;= or &gt;=).</summary>
        private static bool IsAssignment(string text, int i, out int length)
        {
            length = 0;
            char c = text[i];
            if (c == '?' && Peek(text, i + 1) == '?' && Peek(text, i + 2) == '=' && Peek(text, i + 3) != '=')
            {
                length = 3;
                return true;
            }
            if ((c == '+' || c == '-' || c == '*' || c == '/') && Peek(text, i + 1) == '=' && Peek(text, i + 2) != '=' && Peek(text, i + 2) != '>')
            {
                char before = Peek(text, i - 1);
                if (before == c || before == '=' || before == '<' || before == '>' || before == '!') return false;
                length = 2;
                return true;
            }
            if (c == '=')
            {
                char before = Peek(text, i - 1), after = Peek(text, i + 1);
                if (after == '=' || after == '>' || before == '=' || before == '!' || before == '<' || before == '>' || before == '+'
                    || before == '-' || before == '*' || before == '/' || before == '?' || before == '%')
                {
                    return false;
                }
                length = 1;
                return true;
            }
            return false;
        }

        /// <summary>The statement so far is an assignment target: a name with optional .field, [index] or : type, maybe after const.</summary>
        private static bool LooksLikeTarget(Scan s, int start, int op)
        {
            string head = s.Text.Substring(start, op - start).Trim();
            if (head.StartsWith("const ", StringComparison.Ordinal)) head = head.Substring(6).TrimStart();
            if (head.Length == 0 || !(Lexer.IsIdentStart(head[0]) || head[0] == '$')) return false;
            string first = WordAt(head, head[0] == '$' ? 1 : 0);
            if (first is "if" or "elif" or "while" or "for" or "match" or "case" or "when" or "return" or "echo" or "throw" or "fn" or "import" or "type" or "enum" or "exit" or "extend" or "policy" or "listener" or "event" or "override")
            {
                return false;
            }
            return true;
        }

        /// <summary>The character follows a name that follows '(', ',' or '{': an attribute, named argument, map key or field name.</summary>
        private static bool AfterKey(Scan s, int at)
        {
            string text = s.Text;
            int p = at - 1;
            while (p >= 0 && (text[p] == ' ' || text[p] == '\t')) p--;
            if (s.InExpression[at] && text[at] == ':' && p >= 0 && text[p] is '\'' or '"' && ClosesString(s, p)) return true;
            if (p < 0 || !(Lexer.IsIdentChar(text[p]) || text[p] == '?')) return false;
            if (text[p] == '?') p--;
            int end = p;
            while (p >= 0 && (Lexer.IsIdentChar(text[p]) || text[p] == '-')) p--;
            if (p == end) return false;
            if (p >= 0 && (text[p] == '$' || text[p] == '@' || text[p] == '.')) return false;
            while (p >= 0 && text[p] is ' ' or '\t') p--;
            // A new line separates braced map entries, so there needn't be a comma before this key.
            if (s.InExpression[at] && text[at] == ':' && p >= 0 && text[p] == '\n') return true;
            while (p >= 0 && char.IsWhiteSpace(text[p])) p--;
            if (p < 0) return false;
            char c = text[p];
            if (!s.IsCode(p)) return false;
            if (c == '(' || c == ',') return s.InExpression[at];
            if (c == '{') return true;
            return false;
        }

        #endregion
    }
}

using System.Text;

using KScript.Syntax.Grammar;
using KScript.Syntax.Text;

namespace KScript.Syntax.Markup
{
    /// <summary>
    /// Parses the brace-and-newline KScript format (<c>.kscript</c> files) into the same <see cref="MarkupDocument"/>
    /// that <see cref="MarkupParser"/> builds from XML, so the analyzer, the interpreter and every package run it
    /// unchanged. Keywords such as <c>let</c>, <c>if</c>, <c>for</c> and <c>fn</c> become the elements of the same name;
    /// any other name, such as <c>input(into: name) "Prompt: "</c>, is an element written as
    /// <c>name(attribute: value, ...) "text" { children }</c>. Expressions are kept as the exact source text, so
    /// positions in errors and in the editor point into the file.
    /// </summary>
    public sealed partial class CodeParser
    {
        /// <summary>
        /// The words <see cref="ParseStatement"/>'s switch dispatches on. Every <see cref="Lexicon.Statements"/> word must
        /// be one of them (checked when the parser is first used); the others are spellings it reports: retired
        /// (let, set, var), from other languages (function, def, func) or out of place (case, when, default).
        /// </summary>
        internal static readonly IReadOnlySet<string> DispatchedWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "import", "const", "let", "set", "var", "echo", "if", "guard", "while", "for", "match", "fn", "function", "def", "func",
            "override", "extend", "type", "model", "enum", "error", "job", "event", "listener", "policy", "try", "return", "exit", "wait", "throw",
            "break", "continue", "elif", "else", "catch", "finally", "case", "when", "default", "strict",
        };

        static CodeParser()
        {
            string[] missing = Lexicon.Statements.Select(s => s.Word).Where(w => !DispatchedWords.Contains(w)).ToArray();
            if (missing.Length > 0)
                throw new InvalidOperationException("CodeParser.ParseStatement doesn't read these statements of the Lexicon: " + string.Join(", ", missing));
        }

        private readonly SourceText source;
        private readonly string text;
        private readonly MarkupDocument document;
        private int pos;
        private StringBuilder pendingDoc;
        private int pendingDocStart;

        // Where // and /* */ comments go as MarkupComment nodes (null while looking ahead or inside a header).
        private MarkupElement commentTarget;

        private CodeParser(SourceText source)
        {
            this.source = source;
            text = source.Text;
            document = new MarkupDocument { Source = source, Kind = DocumentKind.Script, Syntax = SourceSyntax.Code };
        }

        public static MarkupDocument Parse(string text) => Parse(new SourceText(text));

        public static MarkupDocument Parse(SourceText source)
        {
            CodeParser parser = new CodeParser(source);
            parser.Run();
            return parser.document;
        }

        private enum Stop
        {
            /// <summary>A statement's expression: ends at a new line, ';' or the '}' that closes the block.</summary>
            Line,

            /// <summary>A type rule ends like a statement, or at an outer comma.</summary>
            Rule,

            /// <summary>The head of a block (if, for, while, match, case): also ends at '{'.</summary>
            Header,

            /// <summary>A map payload: ends as soon as its closing '}' is read.</summary>
            Map,

            /// <summary>An attribute value inside name(...): ends at ',' or ')'.</summary>
            Argument,

            /// <summary>Inside parentheses, such as a function's parameters: ends at the closing ')'.</summary>
            Group,

            /// <summary>The pattern of a match arm: ends at its '=&gt;' (or the end of the line).</summary>
            Arm,
        }

        #region Driver

        private void Run()
        {
            MarkupElement root = new MarkupElement
            {
                Name = "kscript",
                NameSpan = new TextSpan(0, 0),
                StartTagSpan = new TextSpan(0, 0),
                StartTagClosed = true,
                Span = new TextSpan(0, text.Length),
                ContentSpan = new TextSpan(0, text.Length),
            };

            ParseBody(root, braced: false);
            AttachFunctionBlocks(root);
            PlaceRoot(root);
        }

        /// <summary>
        /// Gives each block function's body (<c>fn(n) { ... }</c>) its statement as parent: the innermost element whose
        /// span holds its <c>{</c>, which may be a statement inside another block function. Outer blocks come first.
        /// </summary>
        private void AttachFunctionBlocks(MarkupElement root)
        {
            foreach (KeyValuePair<int, MarkupElement> block in document.FunctionBlocks.OrderBy(b => b.Key))
            {
                MarkupElement owner = root;
                while (true)
                {
                    MarkupElement next = owner.FunctionBlocks.Concat(owner.ChildElements)
                        .FirstOrDefault(e => !ReferenceEquals(e, block.Value) && e.Span.Start < block.Key && block.Key < e.Span.End);
                    if (next == null) break;
                    owner = next;
                }
                block.Value.Parent = owner;
                owner.FunctionBlocks.Add(block.Value);
            }
        }

        private void PlaceRoot(MarkupElement root)
        {
            // A file that is an explicit kscript { ... } uses it as the root, as an XML script would. A package's element
            // is a statement like any other (import KScript.UI, then Window { ... }): there is no KScript.Window { } root.
            List<MarkupElement> top = root.ChildElements.ToList();
            if (top.Count == 1 && root.Children.All(c => c is MarkupElement || c is MarkupComment || (c is MarkupText t && t.IsWhitespace)) && top[0].Name == "kscript")
            {
                foreach (MarkupNode node in root.Children.Where(n => !(n is MarkupText)))
                {
                    node.Parent = null;
                    document.Children.Add(node);
                }
                return;
            }
            document.Children.Add(root);
        }

        /// <summary>Parses statements into a parent, up to its closing '}' (or the end of the file).</summary>
        private void ParseBody(MarkupElement parent, bool braced, bool fields = false)
        {
            while (true)
            {
                commentTarget = parent;
                SkipTrivia(newlines: true);
                if (pos >= text.Length)
                {
                    if (braced)
                    {
                        Error(new TextSpan(text.Length, 0), DiagnosticCodes.UnclosedElement, $"This {parent.Name} block is missing its closing }}.");
                    }
                    return;
                }

                char c = text[pos];
                if (c == '}')
                {
                    if (braced)
                    {
                        pos++;
                        return;
                    }
                    Error(new TextSpan(pos, 1), DiagnosticCodes.MarkupSyntax, "This } doesn't close anything.");
                    pos++;
                    continue;
                }
                if (c == ';')
                {
                    pos++;
                    continue;
                }

                if (fields && parent.Name == "type" && ConstructAhead())
                {
                    ParseConstruct(parent);
                }
                else if (fields && (parent.Name is "type" or "model") && NestedDeclarationAhead() is string nested)
                {
                    // A component keeps the types only it uses inside its own block: type Draft { }, enum Order { }.
                    int nestedStart = pos;
                    string nestedDoc = TakeDoc();
                    switch (nested)
                    {
                        case "enum": ParseEnum(parent, nestedStart, nestedDoc); break;
                        case "error": ParseError(parent, nestedStart, nestedDoc); break;
                        default: ParseType(parent, nestedStart, nestedDoc, nested); break;
                    }
                }
                else if (fields && (parent.Name is "type" or "model") && PrivateAhead() is int afterPrivate)
                {
                    // private count: int, private fn tally() { }: only the type's own code can use it.
                    int privateStart = pos;
                    string privateDoc = TakeDoc();
                    int before = parent.Children.Count;
                    pos = afterPrivate;
                    if (Lookahead("fn ") || Lookahead("fn\t"))
                    {
                        pos += 2;
                        ParseFn(parent, afterPrivate, privateDoc);
                    }
                    else
                    {
                        pendingDoc = privateDoc == null ? null : new StringBuilder(privateDoc);
                        ParseField(parent);
                    }
                    if (parent.Children.Count > before && parent.Children[before] is MarkupElement member)
                    {
                        member.Span = TextSpan.FromBounds(privateStart, member.Span.End);
                        AddAttribute(member, TypeBody.PrivateWord, DecodedText.Plain("yes", privateStart), new TextSpan(privateStart, TypeBody.PrivateWord.Length));
                    }
                }
                else if (fields && (Lookahead("fn ") || Lookahead("fn\t")))
                {
                    // A method of the type: fn width(unit: Unit) => ...
                    int fnStart = pos;
                    string fnDoc = TakeDoc();
                    pos += 2;
                    ParseFn(parent, fnStart, fnDoc);
                }
                else if (fields && ComponentScript.IsComponentType(parent) && Lookahead("override") && StartsOverride())
                {
                    ParseFn(parent, pos, TakeDoc(), isOverride: true);
                }
                else if (fields && FactoryFunctionAhead())
                {
                    ParseFactoryFunction(parent);
                }
                else if (fields && RetiredVariantsAhead())
                {
                    ParseRetiredVariants();
                }
                else if (fields && RuleLineAhead() is string rule)
                {
                    ParseRule(parent, rule);
                    commentTarget = parent;
                    SkipTrivia(newlines: false);
                    if (Peek(0) == ',')
                    {
                        var comma = new TextSpan(pos++, 1);
                        bool trailing = AtStatementEnd();
                        Error(comma, DiagnosticCodes.MarkupSyntax, "Separate type rules with a newline or a semicolon.",
                            new QuickFix(trailing ? "Remove trailing comma" : "Replace comma with semicolon",
                                new TextChange(comma, trailing ? string.Empty : ";")));
                        continue; // Recover at the next member even when two rules were on the same line.
                    }
                }
                else if (fields && StatementInBlockAhead() is string statement)
                {
                    // echo 'hi' in a type's block: say what the block holds, and read the statement so the block still ends at its }.
                    Error(new TextSpan(pos, statement.Length), DiagnosticCodes.MisplacedElement, DeclarationBlocks.StatementInside(BlockOf(parent), statement));
                    ParseStatement(new MarkupElement { Name = parent.Name, Span = new TextSpan(pos, 0) });
                }
                else if (fields)
                {
                    ParseField(parent);
                }
                else
                {
                    ParseStatement(parent);
                }
                commentTarget = parent;
                EndStatement();
            }
        }

        /// <summary>
        /// The statement word a line of a declaration's block starts with (<c>echo 'hi'</c>, <c>if $x {</c>), or null.
        /// A field may share a statement's name (<c>value: int</c>, <c>log?: string</c>), so the word counts only when
        /// something other than a field's <c>:</c>, <c>?</c> or <c>=</c> follows it.
        /// </summary>
        private string StatementInBlockAhead()
        {
            if (pos >= text.Length || !Lexer.IsIdentStart(text[pos])) return null;
            int p = pos;
            while (p < text.Length && Lexer.IsIdentChar(text[p])) p++;
            string word = text.Substring(pos, p - pos);
            if (!Lexicon.IsStatement(word)) return null;
            while (p < text.Length && text[p] is ' ' or '\t') p++;
            return p >= text.Length || text[p] is ':' or '?' or '=' or ';' or '}' or '\n' or '\r' ? null : word;
        }

        /// <summary>The block a declaration being parsed has, for its errors. A type made from one built-in type (with [int]) is a refinement.</summary>
        private static DeclarationBlocks.Block BlockOf(MarkupElement declaration) =>
            DeclarationBlocks.Of(declaration.Name, declaration.GetAttributeValue("with")?.Trim() is { Length: > 0 } with && char.IsLower(with[0]) && !with.Contains(','))
            ?? DeclarationBlocks.Record;

        /// <summary>After a statement only a comment, a new line, ';' or '}' may follow on the same line.</summary>
        private void EndStatement()
        {
            SkipTrivia(newlines: false);
            if (pos >= text.Length || text[pos] == '\n' || text[pos] == '\r' || text[pos] == ';' || text[pos] == '}')
            {
                return;
            }
            int start = pos;
            while (pos < text.Length && text[pos] != '\n')
            {
                pos++;
            }
            Error(TextSpan.FromBounds(start, pos), DiagnosticCodes.MarkupSyntax, "Put the next statement on a new line (or after ';').");
        }

        #endregion

        #region Statements

        private void ParseStatement(MarkupElement parent)
        {
            int start = pos;
            string doc = TakeDoc();
            if (text[pos] == '$' && LooksLikeAssignment())
            {
                ParseAssignment(parent, start, doc);
                return;
            }
            if (!Lexer.IsIdentStart(text[pos]))
            {
                ParseDo(parent, start);
                return;
            }

            string word = PeekName();

            if (LooksLikeAssignment())
            {
                ParseAssignment(parent, start, doc);
                return;
            }

            // true, false, null and fn(...) start expressions, not elements.
            if (word is "true" or "false" or "null" or "not" || (word == "fn" && Peek(2) == '('))
            {
                ParseDo(parent, start);
                return;
            }

            // SendWelcome(user_id: 7)->dispatch(): a call on a value made by a job or error type, not an element.
            // User->create(name: 'Joan'): a call on a type, which is named bare.
            if (char.IsUpper(word[0]) && (CallThenArrow(pos + word.Length) || string.CompareOrdinal(text, pos + word.Length, "->", 0, 2) == 0))
            {
                ParseDo(parent, start);
                return;
            }

            // x->round(), x |> @f: a value's methods, written without its $. The expression is read whole, so the
            // editor can say to write $x and still suggest the methods of x's type after the arrow.
            if (!char.IsUpper(word[0]) && ArrowAfterName(pos + word.Length))
            {
                ParseDo(parent, start);
                return;
            }

            switch (word)
            {
                case "import": ParseImport(parent, start); return;
                case "const": ParseLet(parent, start, isConst: true, doc, keywordLength: 5); return;
                case "let":
                case "set":
                case "var":
                    {
                        // One way to assign: $x = 3 declares $x the first time and changes it after that.
                        int keywordEnd = pos + word.Length;
                        pos = keywordEnd;
                        SkipSpaces();
                        if (LooksLikeAssignment())
                        {
                            Error(TextSpan.FromBounds(start, keywordEnd), DiagnosticCodes.RetiredElement,
                                $"Drop '{word}': in a .kscript file, $x = 3 declares $x the first time and changes it after that.",
                                new QuickFix($"Remove '{word}'", new TextChange(TextSpan.FromBounds(start, pos), string.Empty)));
                            ParseAssignment(parent, pos, doc);
                            return;
                        }
                        pos = start;
                        break;
                    }
                case "echo": ParseEcho(parent, start); return;
                case "if": ParseIf(parent, start); return;
                case "guard": ParseGuard(parent, start); return;
                case "while": ParseWhile(parent, start); return;
                case "for": ParseFor(parent, start); return;
                case "match": ParseMatch(parent, start); return;
                case "fn": ParseFn(parent, start, doc); return;
                case string foreign when ForeignHabits.IsFunctionWord(foreign) && StartsForeignFunction(word.Length):
                    // A habit from another language: say what KScript calls it, and read it as the fn it was meant to be.
                    Error(new TextSpan(start, word.Length), DiagnosticCodes.UnknownElement,
                        $"Functions start with fn, not {word}: fn greet(who) {{ }}.",
                        new QuickFix("Change to fn", new TextChange(new TextSpan(start, word.Length), "fn")));
                    ParseFn(parent, start, doc, keywordLength: word.Length);
                    return;
                case "override" when StartsOverride(): ParseFn(parent, start, doc, isOverride: true); return;
                case "extend" when StartsDeclaration(6): ParseExtend(parent, start, doc); return;
                case "type" when StartsDeclaration(4): ParseType(parent, start, doc); return;
                case "model" when StartsDeclaration(5): ParseType(parent, start, doc, "model"); return;
                case "enum" when StartsDeclaration(4): ParseEnum(parent, start, doc); return;
                case "error" when StartsDeclaration(5): ParseError(parent, start, doc); return;
                case "job" when StartsDeclaration(3): ParseJob(parent, start, doc); return;
                case "policy" when StartsPolicy(): ParsePolicy(parent, start, doc); return;
                case "event" when StartsDeclaration(5): ParseType(parent, start, doc, "event"); return;
                case "listener" when StartsPolicy("listener"): ParsePolicy(parent, start, doc, "listener"); return;
                case "try": ParseTry(parent, start); return;
                case "return": ParseOptionalValue(parent, start, "return", "value"); return;
                case "exit": ParseOptionalValue(parent, start, "exit", "code"); return;
                case "wait" when StartsPositionalValue(4): ParsePositionalValue(parent, start, "wait", "duration"); return;
                case "throw": ParseThrow(parent, start); return;
                case "strict":
                case "break":
                case "continue":
                {
                    MarkupElement e = Begin(parent, word, start);
                    SkipSpaces();
                    // break { ... }: read the block, so the check says break takes none, as it does for DropTable { }.
                    if (Peek(0) == '{') ParseBlock(e);
                    Finish(e, start);
                    return;
                }
                case "elif":
                case "else":
                case "catch":
                case "finally":
                case "case":
                case "when":
                case "default":
                    {
                        MarkupElement stray = ParseKeywordBlock(parent, word, start);
                        Error(stray.NameSpan, DiagnosticCodes.MisplacedElement, word switch
                        {
                            "elif" or "else" => $"'{word}' goes straight after the }} of an if (or for).",
                            "catch" or "finally" => $"'{word}' goes straight after the }} of a try.",
                            _ => $"'{word}' isn't a statement. The branches of a match are arms inside its {{ }}: 1, 2 => ... and _ => ... for anything else.",
                        });
                        return;
                    }
            }

            ParseGenericElement(parent, start);
        }

        /// <summary><c>x += 1</c>, <c>@greet('Hi')</c>: assignments and calls become &lt;do&gt;.</summary>
        private void ParseDo(MarkupElement parent, int start)
        {
            MarkupElement e = Begin(parent, "do", start, new TextSpan(start, 0));
            (int s, int end) = ReadExpression(Stop.Line);
            if (end == s)
            {
                Error(new TextSpan(start, Math.Min(1, text.Length - start)), DiagnosticCodes.MarkupSyntax, $"Unexpected '{text[start]}'.");
                pos = Math.Max(pos, start + 1);
            }
            else
            {
                AddText(e, DecodedText.Plain(text.Substring(s, end - s), s));
            }
            e.ContentSpan = TextSpan.FromBounds(s, end);
            Finish(e, start);
        }

        /// <summary><c>import KScript.IO</c>, <c>import KScript.Math as math</c>, <c>import "lib/x.kscript" as x</c>, <c>import a, b from "lib/x.kscript"</c>.</summary>
        private void ParseImport(MarkupElement parent, int start)
        {
            MarkupElement e = Begin(parent, "import", start);
            SkipSpaces();
            if (Peek(0) == '"')
            {
                (DecodedText path, TextSpan span) = ReadString();
                AddAttribute(e, "path", path, span);
            }
            else
            {
                int listStart = pos;
                List<TextSpan> names = ReadNameList();
                if (names.Count == 0)
                {
                    Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, "Write a package (import KScript.IO) or a file in quotes (import \"lib/x.kscript\").");
                    Finish(e, start);
                    return;
                }
                SkipSpaces();
                if (TryWord("from"))
                {
                    AddRawAttribute(e, "names", TextSpan.FromBounds(listStart, names[names.Count - 1].End));
                    SkipSpaces();
                    if (Peek(0) == '"')
                    {
                        (DecodedText path, TextSpan span) = ReadString();
                        AddAttribute(e, "path", path, span);
                    }
                    else
                    {
                        Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, "Write the file to import from in quotes: import a, b from \"lib/x.kscript\".");
                    }
                }
                else
                {
                    if (names.Count > 1)
                    {
                        Error(names[1], DiagnosticCodes.MarkupSyntax, "Import one package per line, or write `import a, b from \"file\"` for functions from a script.");
                    }
                    AddRawAttribute(e, "package", names[0]);
                }
            }

            SkipSpaces();
            if (TryWord("as"))
            {
                SkipSpaces();
                TextSpan alias = ReadNameSpan();
                if (alias.Length == 0)
                {
                    Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, "Write a name after 'as'.");
                }
                else
                {
                    AddRawAttribute(e, "as", alias);
                }
            }
            Finish(e, start);
        }

        /// <summary><c>let name = expr</c>, <c>let name: int = expr</c>, <c>const name = expr</c>.</summary>
        private void ParseLet(MarkupElement parent, int start, bool isConst, string doc, int keywordLength)
        {
            // const is its own element, which takes a /// description; let doesn't.
            MarkupElement e = Begin(parent, isConst ? "const" : "let", start, new TextSpan(start, keywordLength));
            SkipSpaces();
            // $total: int = 0, const $tax = 0.2: a variable keeps its $ where it is set, as where it is read.
            bool sigil = Peek(0) == '$';
            if (sigil)
            {
                pos++;
            }
            TextSpan name = ReadNameSpan(allowDash: false);
            if (name.Length > 0 && !sigil)
            {
                string bare = text.Substring(name.Start, name.Length);
                Error(name, DiagnosticCodes.BareDeclaration, OldSpellings.AssignBare(bare),
                    new QuickFix($"Change to ${bare}", new TextChange(new TextSpan(name.Start, 0), "$")));
            }
            if (name.Length == 0)
            {
                Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, "Write the constant's name after 'const'.");
                Finish(e, start);
                return;
            }
            AddRawAttribute(e, "name", name);
            SkipSpaces();
            if (Peek(0) == ':')
            {
                pos++;
                SkipSpaces();
                TextSpan type = ReadTypeSpan();
                if (type.Length > 0)
                {
                    AddRawAttribute(e, "type", type);
                }
                SkipSpaces();
            }
            if (Peek(0) == '=' && Peek(1) != '=')
            {
                pos++;
                AddExpressionAttribute(e, "value", Stop.Line);
            }
            if (doc != null)
            {
                AddAttribute(e, "description", DecodedText.Plain(doc, pendingDocStart), new TextSpan(e.NameSpan.Start, 0));
            }
            Finish(e, start);
        }

        /// <summary>
        /// <c>total = $price * 2</c>, <c>total += 1</c>, <c>point.x = 3</c>: assignments, which declare a new name or
        /// change one already in scope. <c>count: int = $raw</c> declares with a type.
        /// </summary>
        private void ParseAssignment(MarkupElement parent, int start, string doc)
        {
            int save = pos;
            if (Peek(0) == '$')
            {
                pos++;
            }
            TextSpan name = ReadNameSpan(allowDash: false);
            SkipSpaces();
            if (name.Length > 0 && Peek(0) == ':' && Peek(1) != ':')
            {
                pos = save;
                ParseLet(parent, start, isConst: false, doc, keywordLength: 0);
                return;
            }
            pos = save;
            ParseDo(parent, start);
        }

        /// <summary>
        /// True at <c>name =</c>, <c>name += </c>, <c>name.field =</c>, <c>name[i] =</c> or <c>name: type =</c>.
        /// </summary>
        private bool LooksLikeAssignment()
        {
            int p = pos;
            if (p < text.Length && text[p] == '$')
            {
                p++;
            }
            if (p >= text.Length || !Lexer.IsIdentStart(text[p]))
            {
                return false;
            }
            while (p < text.Length && (Lexer.IsIdentChar(text[p]) || (text[p] == '.' && p + 1 < text.Length && Lexer.IsIdentStart(text[p + 1]))))
            {
                p++;
            }
            while (p < text.Length && text[p] == '[')
            {
                int depth = 0;
                do
                {
                    if (text[p] == '[') depth++;
                    else if (text[p] == ']') depth--;
                    p++;
                }
                while (p < text.Length && depth > 0 && text[p] != '\n');
            }
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t'))
            {
                p++;
            }
            if (p >= text.Length)
            {
                return false;
            }
            if (text[p] == ':' && p + 1 < text.Length && text[p + 1] != ':')
            {
                // name: type = value
                int q = p + 1;
                while (q < text.Length && (text[q] == ' ' || text[q] == '\t')) q++;
                int typeStart = q;
                q = TypeEnd(q);
                if (q < 0)
                {
                    // name: type(... with no closing ): parsed as an assignment, which reports the missing ).
                    return true;
                }
                while (q < text.Length && (text[q] == ' ' || text[q] == '\t')) q++;
                return q > typeStart && q < text.Length && text[q] == '=' && (q + 1 >= text.Length || (text[q + 1] != '=' && text[q + 1] != '>'));
            }
            foreach (string op in KScript.Syntax.Grammar.OperatorTable.CompoundAssignments)
            {
                if (string.CompareOrdinal(text, p, op, 0, op.Length) == 0)
                {
                    return true;
                }
                // total + = 1, total * *= 2: an assignment with a space inside its operator, which the expression parser reports.
                for (int split = 1; split < op.Length; split++)
                {
                    if (string.CompareOrdinal(text, p, op, 0, split) != 0) continue;
                    int q = p + split;
                    while (q < text.Length && (text[q] == ' ' || text[q] == '\t')) q++;
                    int rest = op.Length - split;
                    if (q > p + split && q + rest <= text.Length && string.CompareOrdinal(text, q, op, split, rest) == 0
                        && (q + rest >= text.Length || text[q + rest] is not ('=' or '>')))
                    {
                        return true;
                    }
                }
            }
            return text[p] == '=' && (p + 1 >= text.Length || (text[p + 1] != '=' && text[p + 1] != '>'));
        }

        /// <summary><c>echo "Hello, $name"</c> prints a template; <c>echo $x</c> prints a value; <c>echo(format: json) $data</c>.</summary>
        private void ParseEcho(MarkupElement parent, int start)
        {
            MarkupElement e = Begin(parent, "echo", start);
            if (Peek(0) == '(')
            {
                ParseAttributeList(e);
            }
            SkipSpaces();
            if (AtStatementEnd())
            {
                Finish(e, start);
                return;
            }
            if (AtText())
            {
                int save = pos;
                (DecodedText content, TextSpan span) = ReadText();
                int after = pos;
                bool alone = AtStatementEnd();
                pos = after;
                if (alone)
                {
                    // The text isn't part of the "start tag", so the editor treats it as text (completing {$x.}).
                    e.StartTagSpan = TextSpan.FromBounds(start, span.Start);
                    AddText(e, content, span);
                    e.ContentSpan = span;
                    Finish(e, start);
                    return;
                }
                pos = save;
            }
            AddExpressionAttribute(e, "value", Stop.Line);
            Finish(e, start);
        }

        /// <summary><c>return</c>, <c>return expr</c>, <c>exit</c>, <c>exit 1</c>.</summary>
        private void ParseOptionalValue(MarkupElement parent, int start, string name, string attribute)
        {
            MarkupElement e = Begin(parent, name, start);
            SkipSpaces();
            if (!AtStatementEnd())
            {
                AddExpressionAttribute(e, attribute, Stop.Line);
            }
            Finish(e, start);
        }

        /// <summary><c>wait(500ms)</c>: the one argument of a statement, in its brackets without its name.</summary>
        private void ParsePositionalValue(MarkupElement parent, int start, string name, string attribute)
        {
            MarkupElement e = Begin(parent, name, start);
            int open = pos++;
            SkipTrivia(newlines: true);
            AddExpressionAttribute(e, attribute, Stop.Argument);
            SkipTrivia(newlines: true);
            if (Peek(0) == ')')
            {
                pos++;
            }
            else
            {
                Error(new TextSpan(open, 1), DiagnosticCodes.MarkupSyntax, $"{name} takes one value: {name}({attribute}), then ).");
                while (pos < text.Length && text[pos] != ')' && text[pos] != '\n')
                {
                    pos++;
                }
                if (Peek(0) == ')')
                {
                    pos++;
                }
            }
            e.SelfClosing = true;
            Finish(e, start);
        }

        /// <summary>A keyword followed by a block, used to recover from a misplaced else/catch/case.</summary>
        private MarkupElement ParseKeywordBlock(MarkupElement parent, string word, int start)
        {
            MarkupElement e = Begin(parent, word, start);
            ReadExpression(Stop.Header);
            ParseBlock(e);
            Finish(e, start);
            return e;
        }

        /// <summary>
        /// Any other element: <c>name</c>, <c>name(attr: value, other: "text, with commas")</c>, then optional
        /// <c>"text"</c> and an optional <c>{ children }</c> block.
        /// </summary>
        private const string PackagePrefix = "KScript.";

        private void ParseGenericElement(MarkupElement parent, int start)
        {
            int nameStart = pos;
            string name = ReadName();
            if (name.Length > PackagePrefix.Length && name.StartsWith(PackagePrefix, StringComparison.Ordinal))
            {
                // KScript.Window { }: a package is named only in an import, never on a statement.
                string bare = name.Substring(PackagePrefix.Length);
                Error(new TextSpan(nameStart, name.Length), DiagnosticCodes.MarkupSyntax,
                    $"Write {bare}, not {name}: a package is named only in an import at the top of the file (import KScript...), never on a statement.",
                    new QuickFix($"Write {bare}", new TextChange(new TextSpan(nameStart, PackagePrefix.Length), string.Empty)));
                nameStart += PackagePrefix.Length;
                name = bare;
            }
            MarkupElement e = Begin(parent, name, start, new TextSpan(nameStart, name.Length), consumeName: false);
            if (Peek(0) == '(')
            {
                ParseAttributeList(e);
            }
            e.StartTagSpan = TextSpan.FromBounds(start, pos);
            SkipSpaces();
            int contentStart = pos;
            if (AtText())
            {
                (DecodedText content, TextSpan span) = ReadText();
                AddText(e, content, span);
                contentStart = span.Start;
                e.ContentSpan = span;
                SkipSpaces();
            }
            if (Peek(0) == '{')
            {
                ParseBlock(e);
                e.ContentSpan = TextSpan.FromBounds(contentStart, pos);
            }
            else if (e.Children.Count == 0)
            {
                e.SelfClosing = true;
            }
            Finish(e, start);
        }

        /// <summary><c>(name: value, name: "text", flag)</c>, which may span lines.</summary>
        private void ParseAttributeList(MarkupElement e)
        {
            MarkupElement savedTarget = commentTarget;
            commentTarget = null;
            try
            {
                ParseAttributes(e);
            }
            finally
            {
                commentTarget = savedTarget;
            }
        }

        private void ParseAttributes(MarkupElement e)
        {
            int open = pos++;
            bool first = true;
            // True at the start and after a comma: an argument goes here, so another comma has nothing before it.
            bool awaiting = true;
            while (true)
            {
                SkipTrivia(newlines: true);
                if (pos >= text.Length)
                {
                    Error(new TextSpan(open, 1), DiagnosticCodes.MarkupSyntax, "This ( is missing its closing ).");
                    return;
                }
                if (text[pos] == ')')
                {
                    pos++;
                    return;
                }
                if (text[pos] == ',')
                {
                    if (awaiting)
                        Error(new TextSpan(pos, 1), DiagnosticCodes.MarkupSyntax, Commas.Empty,
                            new QuickFix(Commas.RemoveFix, new TextChange(new TextSpan(pos, 1), string.Empty)));
                    awaiting = true;
                    int after = pos + 1;
                    while (after < text.Length && text[after] is ' ' or '\t') after++;
                    if (after < text.Length && text[after] == ')')
                        Error(new TextSpan(pos, 1), DiagnosticCodes.MarkupSyntax, Commas.Trailing,
                            new QuickFix(Commas.RemoveFix, new TextChange(TextSpan.FromBounds(pos, after), string.Empty)));
                    pos++;
                    continue;
                }

                int nameStart = pos;
                awaiting = false;
                bool wasFirst = first;
                first = false;
                if (wasFirst && CodeArguments.Positional(e.Name) is string positional && !StartsNamedArgument())
                {
                    // expect($total, equals: 3): the one argument an element takes first, without its name.
                    (int vs, int ve) = ReadExpression(Stop.Argument);
                    AddAttribute(e, positional, DecodedText.Plain(text.Substring(vs, ve - vs), vs), TextSpan.FromBounds(vs, ve), new TextSpan(vs, 0), '\0');
                    e.Attributes[e.Attributes.Count - 1].IsArgument = true;
                    continue;
                }
                string name = ReadName();
                if (wasFirst && name.Length > 0 && name == CodeArguments.Positional(e.Name))
                {
                    int after = pos;
                    while (after < text.Length && text[after] is ' ' or '\t' or ':') after++;
                    Spelling(TextSpan.FromBounds(nameStart, after), $"{e.Name} takes the {name} first, without its name: {e.Name}($total, equals: 3).", $"Remove {name}:", string.Empty);
                }
                if (name.Length == 0)
                {
                    Error(new TextSpan(pos, 1), DiagnosticCodes.InvalidAttribute, $"Expected an argument's name, such as into: name, not '{text[pos]}'.");
                    while (pos < text.Length && text[pos] != ',' && text[pos] != ')' && text[pos] != '\n')
                    {
                        pos++;
                    }
                    continue;
                }
                TextSpan nameSpan = new TextSpan(nameStart, name.Length);
                if (e.GetAttribute(name) != null)
                {
                    Error(nameSpan, DiagnosticCodes.DuplicateAttribute, $"{name} is given twice.");
                }
                SkipSpaces();
                if (Peek(0) == ':' || Peek(0) == '=')
                {
                    if (Peek(0) == '=')
                    {
                        int after = pos + 1;
                        while (after < text.Length && (text[after] == ' ' || text[after] == '\t')) after++;
                        Spelling(TextSpan.FromBounds(nameSpan.End, after), $"Write {name}: value. An argument's name and value are joined by a colon.", "Change to :", ": ");
                    }
                    pos++;
                    SkipTrivia(newlines: true);
                    if (Peek(0) == '"')
                    {
                        (DecodedText value, TextSpan span) = ReadString();
                        AddAttribute(e, name, value, TextSpan.FromBounds(nameStart, span.End), nameSpan, '"');
                        e.Attributes[e.Attributes.Count - 1].IsArgument = true;
                    }
                    else
                    {
                        bool modelList = e.Name == "model" && Peek(0) == '[' && Lexicon.ModelSettingNames.Contains(name);
                        (int s, int end) = ReadExpression(Stop.Argument, recoverModelList: modelList);
                        if (end == s)
                        {
                            // On the name, so the squiggle is seen: auto: ) has nothing after the colon to underline.
                            Error(nameSpan, DiagnosticCodes.InvalidAttribute, $"Write a value for {name}, or remove the colon if {name} is a flag.");
                        }
                        AddAttribute(e, name, DecodedText.Plain(text.Substring(s, end - s), s), TextSpan.FromBounds(nameStart, end), nameSpan, '\0');
                        e.Attributes[e.Attributes.Count - 1].IsArgument = true;
                    }
                }
                else
                {
                    // A bare name is a yes/no flag that is on.
                    AddAttribute(e, name, DecodedText.Plain("yes", nameStart), nameSpan, nameSpan, '\0');
                }
            }
        }

        /// <summary>True when the text here is <c>name:</c> (or <c>name=</c>), the start of a named argument.</summary>
        private bool StartsNamedArgument()
        {
            int at = pos;
            if (at >= text.Length || !Lexer.IsIdentStart(text[at])) return false;
            while (at < text.Length && (Lexer.IsIdentChar(text[at]) || text[at] == '-')) at++;
            while (at < text.Length && text[at] is ' ' or '\t') at++;
            return at < text.Length && text[at] is ':' or '=' && !(text[at] == '=' && at + 1 < text.Length && text[at + 1] is '=' or '>');
        }

        /// <summary>Parses '{' statements '}' into an element.</summary>
        private void ParseBlock(MarkupElement e, bool fields = false)
        {
            SkipSpaces();
            e.StartTagSpan = TextSpan.FromBounds(e.Span.Start, pos);
            if (Peek(0) != '{')
            {
                Error(new TextSpan(pos, 0), DiagnosticCodes.MarkupSyntax, $"Write {{ to start the body of this {e.Name}.");
                return;
            }
            int open = pos++;
            bool wasArm = inArm;
            inArm = false;
            ParseBody(e, braced: true, fields);
            inArm = wasArm;
            e.ContentSpan = TextSpan.FromBounds(open + 1, Math.Max(open + 1, text[Math.Max(0, pos - 1)] == '}' ? pos - 1 : pos));
        }

        #endregion

        #region Building the tree

        private MarkupElement Begin(MarkupElement parent, string name, int start, TextSpan? nameSpan = null, bool consumeName = true)
        {
            TextSpan span = nameSpan ?? new TextSpan(start, name.Length);
            MarkupElement e = new MarkupElement
            {
                Name = name,
                NameSpan = span,
                Parent = parent,
                StartTagClosed = true,
                Span = new TextSpan(start, 0),
            };
            parent.Children.Add(e);
            if (consumeName)
            {
                pos = span.End;
            }
            return e;
        }

        private void Finish(MarkupElement e, int start, int? end = null)
        {
            e.Span = TextSpan.FromBounds(start, Math.Max(start, end ?? pos));
            if (e.StartTagSpan.Length == 0)
            {
                e.StartTagSpan = e.Span;
            }
            if (e.Children.Count == 0 && e.ContentSpan.Length == 0)
            {
                e.SelfClosing = true;
                e.ContentSpan = new TextSpan(e.Span.End, 0);
            }
        }

        private void AddText(MarkupElement e, DecodedText content, TextSpan? span = null) =>
            e.Children.Add(new MarkupText { Content = content, Parent = e, Span = span ?? content.SourceSpan });

        // Attributes implied by a keyword (let's name, if's test) have no name in the source: an empty name span.
        private void AddRawAttribute(MarkupElement e, string name, TextSpan span, TextSpan? nameSpan = null) =>
            AddAttribute(e, name, DecodedText.Plain(text.Substring(span.Start, span.Length), span.Start), span, nameSpan, '\0');

        private void AddAttribute(MarkupElement e, string name, DecodedText value, TextSpan span, TextSpan? nameSpan = null, char quote = '\0') =>
            e.Attributes.Add(new MarkupAttribute { Name = name, NameSpan = nameSpan ?? new TextSpan(span.Start, 0), Value = value, Span = span, Quote = quote, Owner = e });

        private void AddExpressionAttribute(MarkupElement e, string name, Stop stop, string beforeWord = null, bool arrowEnds = false)
        {
            (int s, int end) = ReadExpression(stop, beforeWord: beforeWord, arrowEnds: arrowEnds);
            if (end == s)
            {
                Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, (e.Name, name) switch
                {
                    ("if" or "elif" or "while", "test") => $"Write the condition after {e.Name}: {e.Name} $count > 0 {{ }}.",
                    ("for", "in") => "Write what to loop over after in: for item in $list { }.",
                    _ => $"Write the {name} for this {e.Name}.",
                });
                return;
            }
            AddRawAttribute(e, name, TextSpan.FromBounds(s, end));
        }

        #endregion
    }
}

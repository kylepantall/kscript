using System.Text;

using KScript.Syntax.Grammar;
using KScript.Syntax.Text;

namespace KScript.Syntax.Markup
{
    public sealed partial class CodeParser
    {
        /// <summary><c>fn greet(who, greeting = 'Hello') { }</c> or <c>fn double(x: int) => $x * 2</c>.</summary>
        /// <summary><c>function greet(</c>: a name and an opening bracket after the keyword another language uses for fn.</summary>
        private bool StartsForeignFunction(int keywordLength)
        {
            int p = pos + keywordLength;
            if (p >= text.Length || (text[p] != ' ' && text[p] != '\t'))
            {
                return false;
            }
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t')) p++;
            if (p >= text.Length || !Lexer.IsIdentStart(text[p]))
            {
                return false;
            }
            while (p < text.Length && Lexer.IsIdentChar(text[p])) p++;
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t')) p++;
            return p < text.Length && text[p] == '(';
        }

        private void ParseFn(MarkupElement parent, int start, string doc, bool isOverride = false, int keywordLength = 2)
        {
            int fnStart = start;
            if (isOverride)
            {
                // override fn to_json() => ...: an extension method that replaces a built-in one.
                pos = start + "override".Length;
                SkipSpaces();
                fnStart = pos;
            }
            MarkupElement e = Begin(parent, "fn", start, new TextSpan(fnStart, keywordLength));
            SkipSpaces();
            TextSpan name = ReadNameSpan(allowDash: false);
            if (name.Length == 0)
            {
                Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, "Write the function's name: fn greet(who) { }.");
            }
            else
            {
                AddRawAttribute(e, "name", name);
            }
            if (parent.Name == "type" && Peek(0) == '?')
            {
                AddRawAttribute(e, "optional", new TextSpan(pos++, 1));
            }
            if (isOverride)
            {
                AddAttribute(e, "override", DecodedText.Plain("yes", start), new TextSpan(start, 0));
            }
            if (Peek(0) == '<')
            {
                // fn first<T>(items: T[]): T: the names of the types a call fills in.
                int open = pos++;
                int from = pos;
                while (pos < text.Length && Peek(0) is not ('>' or '(' or '{' or '\n')) pos++;
                if (Peek(0) == '>')
                {
                    if (pos > from) AddRawAttribute(e, "generics", TextSpan.FromBounds(from, pos));
                    pos++;
                }
                else
                {
                    Error(new TextSpan(open, 1), DiagnosticCodes.MarkupSyntax, "This < starts the type parameters, and needs a > after the last of them.");
                }
            }
            SkipSpaces();
            if (Peek(0) == '(')
            {
                int open = pos++;
                (int s, int end) = ReadExpression(Stop.Group);
                if (Peek(0) == ')')
                {
                    pos++;
                }
                else
                {
                    Error(new TextSpan(open, 1), DiagnosticCodes.MarkupSyntax, "This ( is missing its closing ).");
                }
                if (end > s)
                {
                    // fn render(window): a component's render names where it draws, in place of parameters.
                    bool surface = ComponentScript.IsRender(e) && ComponentScript.Surfaces.Contains(text.Substring(s, end - s));
                    AddRawAttribute(e, surface ? "surface" : "params", TextSpan.FromBounds(s, end));
                }
            }
            if (doc != null)
            {
                AddAttribute(e, "description", DecodedText.Plain(doc, pendingDocStart), new TextSpan(e.NameSpan.Start, 0));
            }
            SkipSpaces();
            if (Peek(0) == ':')
            {
                pos++;
                SkipSpaces();
                TextSpan returns = ReadTypeSpan();
                if (returns.Length == 0)
                    Error(returns, DiagnosticCodes.MissingAttribute, "Write the return type after ':'.");
                else
                    AddRawAttribute(e, "returns", returns);
                SkipSpaces();
            }
            if (parent.Name == "type" && Peek(0) == ';')
            {
                AddRawAttribute(e, "signature", new TextSpan(pos, 1));
                Finish(e, start, pos + 1);
                return;
            }
            if (Lookahead("=>"))
            {
                pos += 2;
                AddExpressionAttribute(e, "value", Stop.Line, beforeWord: "catch");
            }
            else
            {
                ParseBlock(e);
            }
            ParseHandlers(e);
            Finish(e, start);
        }

        /// <summary>True at <c>override fn</c>.</summary>
        private bool StartsOverride()
        {
            int p = pos + "override".Length;
            if (p >= text.Length || (text[p] != ' ' && text[p] != '\t'))
            {
                return false;
            }
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t'))
            {
                p++;
            }
            return p + 2 < text.Length && text[p] == 'f' && text[p + 1] == 'n' && !Lexer.IsIdentChar(text[p + 2]);
        }

        /// <summary>
        /// <c>extend date { fn api_date() => $this->format('o') }</c>: an &lt;extend&gt; whose block holds the
        /// methods it adds to a type (built-in or declared). <c>$this</c> is the value the method is called on.
        /// </summary>
        private void ParseExtend(MarkupElement parent, int start, string doc)
        {
            MarkupElement e = Begin(parent, "extend", start);
            SkipSpaces();
            AddRawAttribute(e, "type", ReadNameSpan(allowDash: false));
            if (doc != null)
            {
                AddAttribute(e, "description", DecodedText.Plain(doc, pendingDocStart), new TextSpan(e.NameSpan.Start, 0));
            }
            ParseBlock(e);
            Finish(e, start);
        }

        /// <summary>True at <c>policy for Name</c> (or <c>listener for Name</c>), so a variable called policy stays a variable.</summary>
        private bool StartsPolicy(string keyword = "policy")
        {
            int p = pos + keyword.Length;
            int Spaces()
            {
                int from = p;
                while (p < text.Length && (text[p] == ' ' || text[p] == '\t')) p++;
                return p - from;
            }
            if (Spaces() == 0 || string.CompareOrdinal(text, p, "for", 0, 3) != 0) return false;
            p += 3;
            return Spaces() > 0 && p < text.Length && Lexer.IsIdentStart(text[p]);
        }

        /// <summary>
        /// <c>policy for Post { fn update(user, post) => ... }</c>: a &lt;policy&gt; whose block holds the abilities
        /// of one model, each a function of the user and the record. <c>listener for OrderPlaced { fn ... }</c> is
        /// read the same way: a &lt;listener&gt; whose functions each take the event.
        /// </summary>
        private void ParsePolicy(MarkupElement parent, int start, string doc, string keyword = "policy")
        {
            MarkupElement e = Begin(parent, keyword, start);
            SkipSpaces();
            pos += 3;
            SkipSpaces();
            AddRawAttribute(e, "for", ReadNameSpan(allowDash: false));
            if (doc != null)
            {
                AddAttribute(e, "description", DecodedText.Plain(doc, pendingDocStart), new TextSpan(e.NameSpan.Start, 0));
            }
            ParseBlock(e);
            Finish(e, start);
        }

        /// <summary>True at <c>type Name</c> or <c>enum Name</c>: the keyword, then a name (<c>type(...)</c> stays an element).</summary>
        /// <summary>
        /// <c>wait(500ms)</c>: a statement with one obvious argument takes it without its name, as <c>exit 1</c> does.
        /// <c>wait(duration: 500ms)</c> names it, and is read as any statement's arguments are.
        /// </summary>
        private bool StartsPositionalValue(int keywordLength)
        {
            int p = pos + keywordLength;
            if (p >= text.Length || text[p] != '(')
            {
                return false;
            }
            p++;
            while (p < text.Length && char.IsWhiteSpace(text[p]))
            {
                p++;
            }
            if (p >= text.Length || text[p] == ')')
            {
                return false;
            }
            int nameEnd = p;
            while (nameEnd < text.Length && Lexer.IsIdentChar(text[nameEnd]))
            {
                nameEnd++;
            }
            if (nameEnd == p || !Lexer.IsIdentStart(text[p]))
            {
                return true;
            }
            while (nameEnd < text.Length && (text[nameEnd] == ' ' || text[nameEnd] == '\t'))
            {
                nameEnd++;
            }
            // name: or name = starts a named argument (== is a comparison).
            bool named = nameEnd < text.Length && (text[nameEnd] == ':' || (text[nameEnd] == '=' && (nameEnd + 1 >= text.Length || text[nameEnd + 1] != '=')));
            return !named;
        }

        /// <summary>
        /// True when <paramref name="word"/> at <c>pos</c> starts a declaration (<c>fn name</c>, <c>type Name</c>,
        /// <c>private fn</c>, <c>policy for Post</c>), which no value can start. A lambda (<c>fn($x) =&gt;</c>) isn't one.
        /// </summary>
        private bool StartsDeclarationLine(string word) => word switch
        {
            "fn" or "override" or "extend" or "type" or "model" or "enum" or "error" or "job" or "private" => StartsDeclaration(word.Length),
            "policy" => StartsPolicy(),
            "event" => StartsDeclaration(5),
            "listener" => StartsPolicy("listener"),
            _ => false,
        };

        private bool StartsDeclaration(int keywordLength)
        {
            int p = pos + keywordLength;
            if (p >= text.Length || (text[p] != ' ' && text[p] != '\t'))
            {
                return false;
            }
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t'))
            {
                p++;
            }
            return p < text.Length && Lexer.IsIdentStart(text[p]);
        }

        /// <summary>
        /// <c>type Repo(path: "repo.json") { name: string; stars: int from stargazers_count }</c>: a &lt;type&gt;
        /// whose block holds one field per line.
        /// </summary>
        private void ParseType(MarkupElement parent, int start, string doc, string keyword = "type")
        {
            MarkupElement e = Begin(parent, keyword, start);
            SkipSpaces();
            AddRawAttribute(e, "name", ReadNameSpan(allowDash: false));
            ParseDeclarationOptions(e);
            SkipSpaces();
            int clauseStart = pos;
            if (keyword == "model" && (TryWord("extends") || TryWord("with")))
            {
                TextSpan clause = TextSpan.FromBounds(clauseStart, pos);
                (int from, int end) = ReadExpression(Stop.Header);
                if (from == end)
                    Error(new TextSpan(from, 0), DiagnosticCodes.MissingAttribute, "Name the models or mixins to extend.");
                AddRawAttribute(e, "with", TextSpan.FromBounds(from, end), clause);
            }
            else if (TryWord("with"))
            {
                // type Admin with [User, Auditable] { }: with="User, Auditable".
                SkipSpaces();
                if (Peek(0) == '[')
                {
                    int open = pos;
                    int close = ClosingBracket(open);
                    if (close < 0)
                    {
                        Error(new TextSpan(open, 1), DiagnosticCodes.UnclosedElement, "This [ is missing its closing ].");
                        close = text.IndexOf('\n', open) is int nl && nl >= 0 ? nl : text.Length;
                    }
                    int s = open + 1;
                    int end = close;
                    while (s < end && char.IsWhiteSpace(text[s])) s++;
                    while (end > s && char.IsWhiteSpace(text[end - 1])) end--;
                    AddRawAttribute(e, "with", TextSpan.FromBounds(s, end));
                    pos = Math.Min(text.Length, close + 1);
                }
                else
                {
                    TextSpan single = ReadTypeSpan();
                    if (single.Length == 0)
                    {
                        Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, "Write the types to build on after 'with', such as with [User, Auditable] or with [int].");
                    }
                    else
                    {
                        AddRawAttribute(e, "with", single);
                    }
                }
            }
            if (doc != null)
            {
                AddAttribute(e, "description", DecodedText.Plain(doc, pendingDocStart), new TextSpan(e.NameSpan.Start, 0));
            }
            SkipSpaces();
            clauseStart = pos;
            if (keyword == "type" && TryWord("extends"))
            {
                TextSpan clause = TextSpan.FromBounds(clauseStart, pos);
                SkipSpaces();
                TextSpan contract = ReadNameSpan(allowDash: false);
                if (contract.Length == 0)
                    Error(contract, DiagnosticCodes.MissingAttribute, "Write a type whose signature this type implements.");
                AddRawAttribute(e, "extends", contract, clause);
                SkipSpaces();
            }
            if (Peek(0) == '{')
            {
                bool wasModel = inModel;
                inModel = keyword == "model";
                ParseBlock(e, fields: true);
                inModel = wasModel;
            }
            else
            {
                // type User(fields: "login: string, id: int") needs no block.
                e.StartTagSpan = TextSpan.FromBounds(start, pos);
            }
            ParseHandlers(e);
            Finish(e, start);
        }

        /// <summary>The keyword of a declaration a component may hold (<c>type Draft</c>, <c>model Comment</c>), or null.</summary>
        private string NestedDeclarationAhead() =>
            ComponentScript.NestedDeclarations.FirstOrDefault(word => Lookahead(word) && StartsDeclaration(word.Length));

        /// <summary>True at <c>construct(</c>, the start of a type's constructor.</summary>
        private bool ConstructAhead()
        {
            if (!Lookahead(ConstructWord)) return false;
            int p = pos + ConstructWord.Length;
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t')) p++;
            return p < text.Length && text[p] == '(';
        }

        public const string ConstructWord = "construct";

        /// <summary>
        /// <c>construct({ note: Note, open: bool = false }) { ... }</c>: a &lt;construct&gt; in a type. Its &lt;field&gt;s are
        /// what a caller may pass, and the optional block runs once for each value made.
        /// </summary>
        private void ParseConstruct(MarkupElement parent)
        {
            int start = pos;
            string doc = TakeDoc();
            MarkupElement e = Begin(parent, ConstructWord, start);
            SkipSpaces();
            int open = pos++;
            SkipTrivia(newlines: true);
            if (Peek(0) != '{')
            {
                Error(new TextSpan(pos, 0), DiagnosticCodes.MarkupSyntax, "List what a caller may pass in braces: construct({ name: string, done: bool = false }).");
            }
            else
            {
                int brace = pos++;
                while (true)
                {
                    commentTarget = e;
                    SkipTrivia(newlines: true);
                    if (pos >= text.Length)
                    {
                        Error(new TextSpan(brace, 1), DiagnosticCodes.UnclosedElement, "This { is missing its closing }.");
                        break;
                    }
                    if (text[pos] == '}')
                    {
                        pos++;
                        break;
                    }
                    if (text[pos] is ',' or ';')
                    {
                        pos++;
                        continue;
                    }
                    ParseField(e, Stop.Rule);
                }
                SkipTrivia(newlines: true);
            }
            if (Peek(0) == ')')
            {
                pos++;
            }
            else
            {
                Error(new TextSpan(open, 1), DiagnosticCodes.MarkupSyntax, "This ( is missing its closing ).");
            }
            if (doc != null)
            {
                AddAttribute(e, "description", DecodedText.Plain(doc, pendingDocStart), new TextSpan(e.NameSpan.Start, 0));
            }
            int save = pos;
            SkipSpaces();
            if (Peek(0) == '{')
            {
                ParseBlock(e);
            }
            else
            {
                pos = save;
                e.StartTagSpan = TextSpan.FromBounds(start, pos);
            }
            Finish(e, start);
        }

        private void ParseDeclarationOptions(MarkupElement declaration)
        {
            int nameEnd = pos;
            SkipSpaces();
            if (Peek(0) == '(')
                ParseAttributeList(declaration);
            else
                pos = nameEnd;
        }

        /// <summary>
        /// <c>error NotFound(status: 404, message: "No {$kind} {$id}") extends Validation { kind: string; id: int }</c>:
        /// an &lt;error&gt;. The options, <c>extends</c> and the block of fields are all optional.
        /// </summary>
        private void ParseError(MarkupElement parent, int start, string doc)
        {
            MarkupElement e = Begin(parent, "error", start);
            SkipSpaces();
            AddRawAttribute(e, "name", ReadNameSpan(allowDash: false));
            ParseDeclarationOptions(e);
            if (doc != null)
            {
                AddAttribute(e, "description", DecodedText.Plain(doc, pendingDocStart), new TextSpan(e.NameSpan.Start, 0));
            }
            int save = pos;
            SkipSpaces();
            int clauseStart = pos;
            if (TryWord("extends"))
            {
                TextSpan clause = TextSpan.FromBounds(clauseStart, pos);
                SkipSpaces();
                TextSpan parentName = ReadNameSpan(allowDash: false);
                if (parentName.Length == 0)
                {
                    Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, "Write the error type it extends after 'extends', such as Validation.");
                }
                AddRawAttribute(e, "extends", parentName, clause);
                save = pos;
                SkipSpaces();
            }
            if (Peek(0) == '{')
            {
                ParseBlock(e, fields: true);
            }
            else
            {
                // error Timeout extends Network needs no block.
                pos = save;
                e.StartTagSpan = TextSpan.FromBounds(start, pos);
            }
            Finish(e, start);
        }

        /// <summary>
        /// <c>job SendWelcome(queue: 'mail', tries: 5) { user_id: int; fn handle() { } }</c>: a &lt;job&gt; (KScript.Queue)
        /// whose block holds its fields, one per line, and its <c>fn</c> methods.
        /// </summary>
        private void ParseJob(MarkupElement parent, int start, string doc)
        {
            MarkupElement e = Begin(parent, "job", start);
            SkipSpaces();
            AddRawAttribute(e, "name", ReadNameSpan(allowDash: false));
            ParseDeclarationOptions(e);
            if (doc != null)
            {
                AddAttribute(e, "description", DecodedText.Plain(doc, pendingDocStart), new TextSpan(e.NameSpan.Start, 0));
            }
            int save = pos;
            SkipSpaces();
            if (Peek(0) == '{')
            {
                ParseBlock(e, fields: true);
            }
            else
            {
                pos = save;
                e.StartTagSpan = TextSpan.FromBounds(start, pos);
            }
            Finish(e, start);
        }

        /// <summary><c>enum Visibility { public, private, internal }</c>: an &lt;enum&gt;; the values are separated by commas.</summary>
        private void ParseEnum(MarkupElement parent, int start, string doc)
        {
            MarkupElement e = Begin(parent, "enum", start);
            SkipSpaces();
            AddRawAttribute(e, "name", ReadNameSpan(allowDash: false));
            if (doc != null)
            {
                AddAttribute(e, "description", DecodedText.Plain(doc, pendingDocStart), new TextSpan(e.NameSpan.Start, 0));
            }
            SkipSpaces();
            e.StartTagSpan = TextSpan.FromBounds(start, pos);
            if (Peek(0) != '{')
            {
                Error(new TextSpan(pos, 0), DiagnosticCodes.MarkupSyntax, "Write the values in braces: enum Size { small, medium, large }.");
                Finish(e, start);
                return;
            }
            int open = pos++;
            int close = text.IndexOf('}', pos);
            if (close < 0)
            {
                Error(new TextSpan(open, 1), DiagnosticCodes.UnclosedElement, "This { is missing its closing }.");
                close = text.Length;
            }
            int s = open + 1;
            int end = close;
            while (s < end && char.IsWhiteSpace(text[s]))
            {
                s++;
            }
            while (end > s && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }
            AddRawAttribute(e, "values", TextSpan.FromBounds(s, end));
            pos = Math.Min(text.Length, close + 1);
            Finish(e, start);
        }

        /// <summary>
        /// One line of a type: <c>name: string</c>, <c>avatar?: string</c>, <c>stars: int from stargazers_count</c>,
        /// <c>tags: string[] = []</c> or <c>label: string => $name + '!'</c>. Becomes a &lt;field&gt;.
        /// </summary>
        private void ParseField(MarkupElement parent, Stop stop = Stop.Line)
        {
            int start = pos;
            string doc = TakeDoc();
            if (!Lexer.IsIdentStart(text[pos]))
            {
                Error(new TextSpan(pos, 1), DiagnosticCodes.MarkupSyntax, DeclarationBlocks.NotAMember(BlockOf(parent)));
                while (pos < text.Length && text[pos] != '\n' && text[pos] != ';' && text[pos] != '}')
                {
                    pos++;
                }
                return;
            }
            MarkupElement e = Begin(parent, "field", start, new TextSpan(start, 0));
            ReadName(allowDash: false);
            if (Peek(0) == '?')
            {
                pos++;
            }
            AddRawAttribute(e, "name", TextSpan.FromBounds(start, pos));
            SkipSpaces();
            if (Peek(0) == ':')
            {
                int colon = pos++;
                SkipSpaces();
                if (stop == Stop.Line && TypeBody.ValueAt(text, pos))
                {
                    // layout: ```text ... ```, symbols: { ... }: a value with no type, so the type is the value's.
                    AddExpressionAttribute(e, "default", stop);
                    if (doc != null)
                    {
                        AddAttribute(e, "description", DecodedText.Plain(doc, pendingDocStart), new TextSpan(start, 0));
                    }
                    Finish(e, start);
                    return;
                }
                int typeStart = pos;
                ReadTypeSpan();
                if (pos == typeStart)
                {
                    Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, "Write the field's type after ':', such as string or int[].");
                }
                // Kept even when empty (as the spaces after ':'), so the editor offers type names at a: |.
                AddRawAttribute(e, "type", TextSpan.FromBounds(pos == typeStart ? colon + 1 : typeStart, pos));
                SkipSpaces();
            }
            if (TryWord("from"))
            {
                SkipSpaces();
                if (Peek(0) == '"')
                {
                    (DecodedText path, TextSpan span) = ReadString();
                    AddAttribute(e, "from", path, span, null, '"');
                }
                else
                {
                    int pathStart = pos;
                    while (pos < text.Length && !char.IsWhiteSpace(text[pos]) && text[pos] is not (';' or '}' or '='))
                    {
                        pos++;
                    }
                    if (pos == pathStart)
                    {
                        Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, "Write where to read the field after 'from', such as owner.login.");
                    }
                    else
                    {
                        AddRawAttribute(e, "from", TextSpan.FromBounds(pathStart, pos));
                    }
                }
                SkipSpaces();
            }
            if (Lookahead("=>"))
            {
                pos += 2;
                AddExpressionAttribute(e, "value", stop);
            }
            else if (Peek(0) == '=')
            {
                pos++;
                AddExpressionAttribute(e, "default", stop);
            }
            if (doc != null)
            {
                AddAttribute(e, "description", DecodedText.Plain(doc, pendingDocStart), new TextSpan(start, 0));
            }
            Finish(e, start);
        }


        /// <summary>True while parsing the block of a model, whose settings are lines too.</summary>
        private bool inModel;

        /// <summary>
        /// The rule a type's line starts with (<c>min: 0</c>, <c>pattern: /^[a-z]+$/</c>, <c>validate: $value > 0, 'too small'</c>),
        /// or null for a field. A line such as <c>max: int</c> is still a field: the value after ':' is a type and nothing more.
        /// </summary>
        private string RuleLineAhead()
        {
            if (inModel && Lexicon.ModelSettingNames.FirstOrDefault(w => Lookahead(w) && pos + w.Length < text.Length && !Lexer.IsIdentChar(text[pos + w.Length])) is string setting)
            {
                int after = pos + setting.Length;
                while (after < text.Length && (text[after] == ' ' || text[after] == '\t')) after++;
                if (after < text.Length && text[after] == ':')
                {
                    return setting;
                }
            }
            string word = Lexicon.TypeRuleWords.FirstOrDefault(w => Lookahead(w) && pos + w.Length < text.Length && !Lexer.IsIdentChar(text[pos + w.Length]));
            if (word == null)
            {
                return null;
            }
            int p = pos + word.Length;
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t')) p++;
            if (p >= text.Length || text[p] != ':')
            {
                return null;
            }
            p++;
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t')) p++;
            if (p >= text.Length || !Lexer.IsIdentStart(text[p]))
            {
                return word;
            }
            int end = TypeEnd(p);
            if (end < 0)
            {
                return word;
            }
            int saved = pos;
            pos = end;
            SkipSpaces();
            // fn(x) is also shaped like a parameterised type; the arrow makes it a normalize or value callback.
            int args = p + 2;
            while (args < text.Length && text[args] is ' ' or '\t') args++;
            bool normalizer = word is "normalize" or "value" && text.AsSpan(p).StartsWith("fn") && args < text.Length
                && text[args] == '(' && Lookahead("=>");
            bool field = !normalizer && (AtStatementEnd() || Peek(0) == '=' || TryWord("from"));
            pos = saved;
            return field ? null : word;
        }

        private bool PeekAfterSpaces(char c)
        {
            int p = pos;
            while (p < text.Length && (text[p] == ' ' || text[p] == '\t')) p++;
            return p < text.Length && text[p] == c;
        }

        /// <summary>
        /// True at <c>factory(label) =&gt;</c> in a type's body: the factory written as a function of the value. A
        /// <c>factory: ...</c> rule line is read by <see cref="ParseRule"/>.
        /// </summary>
        private bool FactoryFunctionAhead()
        {
            string word = KScript.Metadata.TypeFactory.Rule;
            if (!Lookahead(word)) return false;
            int p = pos + word.Length;
            while (p < text.Length && text[p] is ' ' or '\t') p++;
            return p < text.Length && text[p] == '(';
        }

        /// <summary>
        /// <c>factory(label) =&gt; try each $label |&gt; ...</c>: kept as the attribute <c>factory="fn(label) =&gt; ..."</c>,
        /// as XML writes it, so the runtime calls it with the value as <c>normalize: fn(x) =&gt; ...</c> is called.
        /// </summary>
        private void ParseFactoryFunction(MarkupElement type)
        {
            string word = KScript.Metadata.TypeFactory.Rule;
            TextSpan nameSpan = new TextSpan(pos, word.Length);
            pos += word.Length;
            SkipSpaces();
            int open = pos;
            int depth = 0;
            while (pos < text.Length)
            {
                if (text[pos] == '(') depth++;
                else if (text[pos] == ')' && --depth == 0) { pos++; break; }
                else if (text[pos] == '\n') break;
                pos++;
            }
            SkipSpaces();
            if (!Lookahead("=>"))
            {
                Error(new TextSpan(open, Math.Max(1, pos - open)), DiagnosticCodes.MarkupSyntax, $"Write => after factory's parameter: {word}(label) => try each $label |> NumberEntry, MultiplierEntry.");
                return;
            }
            pos += 2;
            (int _, int end) = ReadExpression(Stop.Line);
            if (type.GetAttribute(word) != null)
            {
                Error(nameSpan, DiagnosticCodes.MarkupSyntax, $"This type already has a {word}.");
                return;
            }
            // "fn" is written nowhere: both its letters map to the (, so every position in the rest is the source's own.
            string written = text.Substring(open, end - open);
            int[] map = new int[written.Length + 3];
            map[0] = open;
            map[1] = open;
            for (int i = 0; i <= written.Length; i++) map[i + 2] = open + i;
            AddAttribute(type, word, new DecodedText("fn" + written, map), TextSpan.FromBounds(open, end), nameSpan, '\0');
        }

        /// <summary>True at <c>variants: [...]</c> in a type's body, which the factory replaced.</summary>
        private bool RetiredVariantsAhead()
        {
            string word = KScript.Metadata.TypeFactory.RetiredRule;
            if (!Lookahead(word) || pos + word.Length >= text.Length || Lexer.IsIdentChar(text[pos + word.Length])) return false;
            int p = pos + word.Length;
            while (p < text.Length && text[p] is ' ' or '\t') p++;
            return p < text.Length && text[p] == ':' && text.IndexOf('[', p) is int bracket && bracket > 0 && text.Substring(p + 1, bracket - p - 1).Trim().Length == 0;
        }

        /// <summary><c>variants: [A, B]</c>: reported as replaced by factory, and skipped.</summary>
        private void ParseRetiredVariants()
        {
            TextSpan nameSpan = new TextSpan(pos, KScript.Metadata.TypeFactory.RetiredRule.Length);
            pos = nameSpan.End;
            SkipSpaces();
            pos++; // ':'
            (int s, int end) = ReadExpression(Stop.Line);
            Error(nameSpan, DiagnosticCodes.InvalidAttributeValue, KScript.Metadata.TypeFactory.VariantsRetired(text.Substring(s, end - s)));
        }

        /// <summary>
        /// A rule line of a type. <c>min</c>, <c>max</c>, <c>pattern</c>, <c>one_of</c>, <c>not</c> and <c>parse</c> become
        /// attributes of the &lt;type&gt;; <c>validate: test, 'message'</c>, <c>normalize: value</c> and <c>value: result</c> become
        /// child elements.
        /// </summary>
        private void ParseRule(MarkupElement type, string rule)
        {
            int start = pos;
            TextSpan nameSpan = new TextSpan(pos, rule.Length);
            pos += rule.Length;
            SkipSpaces();
            pos++; // ':'
            SkipSpaces();
            switch (rule)
            {
                case "validate":
                {
                    MarkupElement e = Begin(type, "validate", start, nameSpan);
                    pos = nameSpan.End;
                    SkipSpaces();
                    pos++;
                    AddExpressionAttribute(e, "test", Stop.Rule);
                    if (Peek(0) == ',' && RuleValueFollowsComma())
                    {
                        pos++;
                        SkipTrivia(newlines: true);
                        if (Peek(0) == '\'' || Peek(0) == '"')
                        {
                            // The message is text, as message="..." is in XML: its quotes go, and a \ at a line's end
                            // joins it to the next, as in any string (the formatter breaks long messages that way).
                            int quoteStart = pos;
                            SkipQuoted(Peek(0));
                            TextSpan inner = TextSpan.FromBounds(quoteStart + 1, Math.Max(quoteStart + 1, pos - 1));
                            AddAttribute(e, "message", DecodedText.Plain(LineJoins.Join(text.Substring(inner.Start, inner.Length)), inner.Start), inner, null, '\0');
                        }
                        else
                        {
                            AddExpressionAttribute(e, "message", Stop.Rule);
                        }
                    }
                    Finish(e, start);
                    return;
                }
                case "normalize":
                case "value":
                {
                    MarkupElement e = Begin(type, rule, start, nameSpan);
                    pos = nameSpan.End;
                    SkipSpaces();
                    pos++;
                    AddExpressionAttribute(e, "value", Stop.Rule);
                    Finish(e, start);
                    return;
                }
            }

            TextSpan value;
            if (pos >= text.Length || Peek(0) is '\n' or '\r' or '}' or ';')
            {
                value = new TextSpan(pos, 0);
            }
            else if (Peek(0) == '/' && rule == "pattern")
            {
                value = ReadRegexSpan();
            }
            else if (rule == "pattern" && Lookahead("^/") && TryMisplacedPatternAnchor(out TextSpan misplaced))
            {
                value = misplaced;
            }
            else if ((Peek(0) == '\'' || Peek(0) == '"') && rule is "pattern" or "min" or "max")
            {
                // pattern: '^[a-z]+$' is the pattern itself, without its quotes.
                int quoteStart = pos;
                SkipQuoted(Peek(0));
                value = TextSpan.FromBounds(quoteStart + 1, Math.Max(quoteStart + 1, pos - 1));
            }
            else
            {
                bool plainList = rule is "one_of" or "not" && Peek(0) != '[';
                (int s, int end) = ReadExpression(Lexicon.ModelSettingNames.Contains(rule) || rule == KScript.Metadata.TypeFactory.Rule ? Stop.Line : Stop.Rule, plainList);
                value = TextSpan.FromBounds(s, end);
            }
            if (value.Length == 0)
            {
                Error(new TextSpan(pos, 0), DiagnosticCodes.MissingAttribute, $"Write the value of {rule}, such as {rule}: {RuleExample(rule)}.");
                return;
            }
            if (type.GetAttribute(rule) != null)
            {
                Error(nameSpan, DiagnosticCodes.MarkupSyntax, Lexicon.ModelSettingNames.Contains(rule) && type.Name == "model" ? $"This model already sets {rule}." : $"This type already has a {rule} rule.");
                return;
            }
            AddAttribute(type, rule, DecodedText.Plain(text.Substring(value.Start, value.Length), value.Start), value, nameSpan, '\0');
        }

        // A bare one_of/not list or validate message can continue after a comma, including on
        // the next line. A closing delimiter or a new named member means the comma was trailing.
        private bool RuleValueFollowsComma()
        {
            int comma = pos++;
            SkipTriviaLookingAhead();
            bool follows = pos < text.Length && Peek(0) is not ('}' or ';') && !Lookahead("fn ") && !Lookahead("fn\t");
            if (follows && Lexer.IsIdentStart(Peek(0)))
            {
                ReadName();
                if (Peek(0) == '?') pos++;
                SkipSpaces();
                follows = Peek(0) != ':' || Lexer.AfterUrlScheme(text, pos + 1);
            }
            pos = comma;
            return follows;
        }

        private static string RuleExample(string rule) => rule switch
        {
            "min" => "0",
            "max" => "100",
            "pattern" => "/^[a-z]+$/",
            "parse" => "$value->split('x')",
            _ => "[a, b]",
        };

        // ^/word$/ is commonly intended as /^word$/. Read through the closing slash here:
        // the general expression reader would treat it as division and consume the next line.
        private bool TryMisplacedPatternAnchor(out TextSpan span)
        {
            int start = pos++;
            if (SkipRegex() && (AtStatementEnd() || PeekAfterSpaces(',')))
            {
                int closingSlash = text.LastIndexOf('/', pos - 1, pos - start);
                if (closingSlash > start + 2 && text[closingSlash - 1] == '$' && text[closingSlash - 2] != '\\')
                {
                    span = TextSpan.FromBounds(start, pos);
                    var prefix = new TextSpan(start, 2);
                    Error(prefix, DiagnosticCodes.MarkupSyntax, "Place the ^ anchor inside the regex literal. Start the pattern with /^.",
                        new QuickFix("Move ^ inside the opening slash", new TextChange(prefix, "/^")));
                    return true;
                }
            }
            pos = start;
            span = default;
            return false;
        }

        /// <summary>A regex literal such as <c>/^H(?&lt;h&gt;\d+)$/i</c>: the slashes, escapes, a [class] and the flags.</summary>
        private TextSpan ReadRegexSpan()
        {
            int start = pos++;
            bool inClass = false;
            while (pos < text.Length && text[pos] != '\n')
            {
                char c = text[pos];
                if (c == '\\')
                {
                    pos += 2;
                    continue;
                }
                if (c == '[') inClass = true;
                else if (c == ']') inClass = false;
                else if (c == '/' && !inClass)
                {
                    pos++;
                    while (pos < text.Length && char.IsLetter(text[pos])) pos++;
                    return TextSpan.FromBounds(start, pos);
                }
                pos++;
            }
            Error(new TextSpan(start, 1), DiagnosticCodes.MarkupSyntax, "This regular expression is missing its closing /.");
            return TextSpan.FromBounds(start, pos);
        }
    }
}

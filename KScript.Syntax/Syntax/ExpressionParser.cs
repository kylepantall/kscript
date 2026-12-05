using KScript.Metadata;
using KScript.Syntax.Grammar;
using KScript.Syntax.Text;

namespace KScript.Syntax
{
    /// <summary>
    /// Parser for KScript 2 expressions and statements. It never throws: it returns the best tree it can, with
    /// <see cref="ErrorNode"/> placeholders, and the first syntax error it found (later errors are usually knock-on).
    ///
    /// <code>
    ///   statements := statement ( ';' statement )* ';'?
    ///   statement  := target assign-op expression | expression        assign-op: = += -= *= /= ??=
    ///   expression := conditional ( 'catch' name? ( 'as' name )? '=&gt;' expression )?
    ///   conditional := nullish ( '?' expression ':' conditional )?
    ///   nullish    := or ( '??' or )*
    ///   or         := and ( 'or' and )*
    ///   and        := not ( 'and' not )*
    ///   not        := 'not' not | equality
    ///   equality   := relational ( ( '==' | '!=' | '===' | '!==' | 'eq' | 'ne' ) relational )*
    ///   relational := pipe ( ( 'lt' | 'le' | 'gt' | 'ge' | '&gt;' | '&gt;=' | '&lt;' | '&lt;=' | 'in' ) pipe )*
    ///                 (the words eq ne lt le gt ge are the XML spellings; a .kscript file writes the symbols)
    ///   pipe       := range ( '|&gt;' postfix )*
    ///   range      := additive ( '..' additive ( 'step' additive )? )?
    ///   additive   := term ( ( '+' | '-' ) term )*
    ///   term       := unary ( ( '*' | '/' | '%' | '%%' | '~/' ) unary )*
    ///   unary      := ( '-' | '+' ) unary | power
    ///   power      := postfix ( '**' unary )?
    ///   postfix    := primary ( '-&gt;' name args | '.' name | '?.' name | '[' expression ']' | args | 'as' type )*
    ///   type       := name ( '[]' | '(' rules ')' )* '?'?
    ///   primary    := number | string | true | false | null | $name | @name args? | name | '(' expression ')'
    ///               | '[' list ']' | '{' map '}' | 'fn' '(' params ')' '=&gt;' expression | 'match' nullish '{' arms '}'
    ///   params     := ( name ( ',' name )* )?                           declared bare: fn(a, b) =&gt; $a + $b
    ///   arms       := arm ( ( ',' | new line ) arm )*
    ///   arm        := ( '_' | nullish ( ',' nullish )* ) ( 'when' nullish )? '=&gt;' expression
    ///   args       := '(' ( ( name ':' )? expression ( ',' ... )* )? ')'
    /// </code>
    /// </summary>
    public sealed class ExpressionParser
    {
        private static readonly IReadOnlySet<string> AssignmentOperators = KScript.Syntax.Grammar.OperatorTable.Assignments;

        private readonly Lexer lexer;
        private readonly List<Token> buffer = new List<Token>();
        private readonly List<SyntaxError> errors = new List<SyntaxError>();

        /// <summary>Expressions written in brackets: <c>(1 &lt; 2) &lt; 3</c> is not a chain.</summary>
        private readonly HashSet<ExprNode> grouped = new HashSet<ExprNode>(ReferenceEqualityComparer.Instance);
        private bool textMode;

        // Inside the braces of a match, where a new line ends an arm.
        private bool inMatchArms;
        private int index;
        private int lastEnd;
        private int bracketDepth;
        private Stack<int> pendingConditionalDepths;

        private readonly string source;

        private ExpressionParser(string text, int start, bool textMode)
        {
            source = text;
            lexer = new Lexer(text, start);
            this.textMode = textMode;
            lastEnd = start;
        }

        #region Public API

        /// <summary>Identifies a catch expression's header so block catches keep their own statement boundary.</summary>
        public static bool StartsArrowCatch(string text, int start)
        {
            if (!text.AsSpan(start).StartsWith("catch", StringComparison.Ordinal)) return false;
            Lexer header = new Lexer(text, start);
            if (!header.Next().IsWord("catch")) return false;
            Token next = header.Next();
            if (next.Kind == TokenKind.Identifier && !next.IsWord("as")) next = header.Next();
            if (next.IsWord("as"))
            {
                if (header.Next().Kind != TokenKind.Identifier) return false;
                next = header.Next();
            }
            return next.Is("=>") && text.AsSpan(start, next.Span.Start - start).IndexOfAny('\r', '\n') < 0;
        }

        /// <summary>Parses text that must be exactly one expression (an attribute such as <c>test</c> or <c>value</c>).</summary>
        public static ParseResult ParseExpression(string text)
        {
            ExpressionParser p = new ExpressionParser(text ?? string.Empty, 0, false);
            ExprNode node = p.ParseRootExpression();
            p.ExpectEnd();
            return new ParseResult(text, new List<ExprNode> { node }, p.errors);
        }

        /// <summary>Parses comma separated expressions (for <c>is="2, 3"</c> and <c>args="'World', 'Hi'"</c>).</summary>
        public static ParseResult ParseExpressionList(string text)
        {
            ExpressionParser p = new ExpressionParser(text ?? string.Empty, 0, false);
            List<ExprNode> nodes = new List<ExprNode>();
            while (p.Peek().Kind != TokenKind.EndOfInput)
            {
                nodes.Add(p.ParseRootExpression());
                if (!p.Peek().Is(","))
                {
                    break;
                }
                p.Advance();
            }
            p.ExpectEnd();
            return new ParseResult(text, nodes, p.errors);
        }

        /// <summary>
        /// Parses comma separated named arguments, <c>toggle: $open, emit: 'saved'</c> (a handler's shorthands).
        /// Every node is an <see cref="ArgumentNode"/>; one without a name is an error.
        /// </summary>
        public static ParseResult ParseNamedArguments(string text)
        {
            ExpressionParser p = new ExpressionParser(text ?? string.Empty, 0, false);
            List<ExprNode> nodes = new List<ExprNode>();
            while (p.Peek().Kind != TokenKind.EndOfInput)
            {
                ArgumentNode arg = new ArgumentNode();
                Token first = p.Peek();
                if (p.FlagAhead() is int flagLength)
                {
                    // A bare flag, once or not once, is the option set to true or false.
                    bool negated = flagLength == 2;
                    Token word = p.Peek(flagLength - 1);
                    for (int i = 0; i < flagLength; i++) p.Advance();
                    arg.Name = word.Text;
                    arg.NameSpan = word.Span;
                    arg.Flag = true;
                    arg.Span = TextSpan.FromBounds(first.Span.Start, word.Span.End);
                    arg.Value = new LiteralNode { Kind = LiteralKind.Bool, Value = negated ? "false" : "true", Span = arg.Span };
                    nodes.Add(arg);
                    if (!p.Peek().Is(","))
                    {
                        break;
                    }
                    p.Advance();
                    continue;
                }
                if (first.Kind == TokenKind.Identifier && p.Peek(1).Is(":"))
                {
                    p.Advance();
                    p.Advance();
                    arg.Name = first.Text;
                    arg.NameSpan = first.Span;
                }
                else
                {
                    p.Error(first.Span, "Expected a shorthand such as toggle: $open. Shorthands and statements can't be mixed in one handler.", DiagnosticCodes.StatementSyntax);
                }
                arg.Value = p.ParseRootExpression();
                arg.Span = TextSpan.FromBounds(first.Span.Start, arg.Value.Span.End);
                nodes.Add(arg);
                if (!p.Peek().Is(","))
                {
                    break;
                }
                p.Advance();
            }
            p.ExpectEnd();
            return new ParseResult(text, nodes, p.errors);
        }

        /// <summary>
        /// True when the text starts with a word and a colon (<c>toggle: $open</c>), as named arguments do, or with a
        /// bare flag followed by a comma (<c>once, toggle: $open</c>), which no statement starts with.
        /// </summary>
        public static bool StartsWithNamedArgument(string text)
        {
            ExpressionParser p = new ExpressionParser(text ?? string.Empty, 0, false);
            return p.Peek().Kind == TokenKind.Identifier && p.Peek(1).Is(":") || p.FlagAhead() is int length && p.Peek(length).Is(",");
        }

        /// <summary>
        /// A bare flag at the next token in a list of named arguments: a word (<c>once</c>) or <c>not</c> and a word,
        /// ending the argument. The number of tokens it takes, or null when the next argument isn't one.
        /// </summary>
        private int? FlagAhead()
        {
            int at = Peek().IsWord("not") ? 1 : 0;
            Token word = Peek(at);
            if (word.Kind != TokenKind.Identifier || Lexer.Keywords.Contains(word.Text)) return null;
            Token after = Peek(at + 1);
            return after.Is(",") || after.Kind == TokenKind.EndOfInput ? at + 1 : null;
        }

        /// <summary>Parses <c>;</c>-separated statements: assignments and expressions (for <c>&lt;do&gt;</c>, <c>&lt;let&gt;x = 3&lt;/let&gt;</c>).</summary>
        public static ParseResult ParseStatements(string text)
        {
            ExpressionParser p = new ExpressionParser(text ?? string.Empty, 0, false);
            List<ExprNode> nodes = new List<ExprNode>();
            while (p.Peek().Kind != TokenKind.EndOfInput)
            {
                int before = p.index;
                nodes.Add(p.ParseStatement());
                if (p.Peek().Is(";"))
                {
                    p.Advance();
                    continue;
                }
                if (p.Peek().Kind != TokenKind.EndOfInput)
                {
                    p.Error(p.Peek().Span, p.UnknownUnit(p.Peek().Span) ?? $"Expected ';' between statements, found '{p.Raw(p.Peek())}'.", p.UnknownUnit(p.Peek().Span) != null ? DiagnosticCodes.ExpressionSyntax : DiagnosticCodes.StatementSyntax);
                    if (p.index == before)
                    {
                        p.Advance();
                    }
                    p.SkipTo(";");
                }
            }
            return new ParseResult(text, nodes, p.errors);
        }

        /// <summary>
        /// Parses an expression that starts at <paramref name="start"/> and ends at the first unmatched '}' (for <c>{ expr }</c>).
        /// <paramref name="end"/> receives the offset of that '}', or -1 if it is missing.
        /// </summary>
        public static ParseResult ParseEmbedded(string text, int start, out int end)
        {
            ExpressionParser p = new ExpressionParser(text, start, false);
            ExprNode node = p.ParseRootExpression();
            Token close = p.Peek();
            if (close.Is("}"))
            {
                end = close.Span.Start;
            }
            else
            {
                if (close.Kind == TokenKind.EndOfInput)
                {
                    p.Error(new TextSpan(Math.Max(start - 1, 0), 1), "This '{' is never closed with '}'.");
                }
                else
                {
                    p.Error(close.Span, $"Expected '}}' to end the expression, found '{p.Raw(close)}'.");
                }
                end = -1;
            }
            return new ParseResult(text, new List<ExprNode> { node }, p.errors);
        }

        /// <summary>
        /// Parses a bare <c>$name...</c> or <c>@cmd(...)</c> reference in running text, with only adjacent postfix parts
        /// (<c>.field</c>, <c>-&gt;method()</c>, <c>[i]</c>). <paramref name="end"/> receives where it stops.
        /// </summary>
        public static ParseResult ParseBareReference(string text, int start, out int end)
        {
            ExpressionParser p = new ExpressionParser(text, start, true);
            ExprNode node = p.ParsePostfix(p.ParsePrimary());
            end = p.lastEnd;
            return new ParseResult(text, new List<ExprNode> { node }, p.errors);
        }

        #endregion

        #region Statements and roots

        private ExprNode ParseRootExpression()
        {
            ExprNode node = ParseExpr();
            Token next = Peek();
            if (next.Kind == TokenKind.Punctuation && AssignmentOperators.Contains(next.Text))
            {
                Error(next.Span, next.Text == "="
                    ? new Wording("Assignment isn't allowed here. Use == (or ===) to compare; assign with <let>, <set> or <do>.",
                        "Assignment isn't allowed here. Use == (or ===) to compare; assign on a line of its own: $x = 1.")
                    : new Wording($"'{next.Text}' assigns, which isn't allowed here. Assign with <set> or <do>.",
                        $"'{next.Text}' assigns, which isn't allowed here. Assign on a line of its own: $x += 1."), DiagnosticCodes.AssignmentNotAllowed);
                Advance();
                ParseExpr();
            }
            return node;
        }

        private void ExpectEnd()
        {
            Token next = Peek();
            if (next.Kind != TokenKind.EndOfInput)
            {
                Error(next.Span, next.Kind == TokenKind.Error && next.Error != null ? next.Error : $"Unexpected '{Raw(next)}' after the end of the expression.");
            }
        }

        private ExprNode ParseStatement()
        {
            ExprNode target = ParseExpr();
            Token op = Peek();
            if (op.Kind != TokenKind.Punctuation || !AssignmentOperators.Contains(op.Text))
            {
                return target;
            }

            Advance();
            if (target is LambdaNode { DotName: not null } dot && dot.Body is MemberNode or IndexNode)
            {
                // .slug = ... sets the record's own field: the same as this.slug = ...
                target = OnThis(dot.Body, new TextSpan(dot.Span.Start, 0));
            }
            ExprNode root = target;
            while (root is MemberNode || root is IndexNode)
            {
                root = root is MemberNode m ? m.Target : ((IndexNode)root).Target;
            }

            string name = root is VariableNode v ? v.Name : root is IdentifierNode id ? id.Name : null;
            if (name == null)
            {
                Error(target.Span, "Only a variable can be assigned to, as in $x = 3 or $x.total += 1.", DiagnosticCodes.StatementSyntax);
            }

            ExprNode value = ParseExpr();
            return new AssignmentNode
            {
                Name = name,
                NameSpan = root.Span,
                Target = target,
                Operator = op.Text,
                Value = value,
                Span = TextSpan.FromBounds(target.Span.Start, value.Span.End),
            };
        }

        #endregion

        #region Operators

        private ExprNode ParseExpr()
        {
            ExprNode value = ParseConditional();
            return Peek().IsWord("catch") ? ParseCatchExpression(value) : value;
        }

        private ExprNode ParseConditional()
        {
            ExprNode condition = ParseNullish();
            if (!Peek().Is("?"))
            {
                return condition;
            }
            Advance();
            (pendingConditionalDepths ??= new Stack<int>()).Push(bracketDepth);
            ExprNode whenTrue = ParseExpr();
            pendingConditionalDepths.Pop();
            Expect(":", "in a ? b : c conditional");
            ExprNode whenFalse = ParseConditional();
            return new ConditionalNode
            {
                Condition = condition,
                WhenTrue = whenTrue,
                WhenFalse = whenFalse,
                Span = TextSpan.FromBounds(condition.Span.Start, whenFalse.Span.End),
            };
        }

        private ExprNode ParseCatchExpression(ExprNode body)
        {
            Advance();
            var node = new CatchExpressionNode { Protected = body };
            bool typed = Peek().Kind == TokenKind.Identifier && !Peek().IsWord("as");
            if (typed)
            {
                Token type = Advance();
                node.ErrorType = type.Text;
                node.ErrorTypeSpan = type.Span;
            }
            if (Peek().IsWord("as"))
            {
                Advance();
                if (Peek().Kind == TokenKind.Identifier)
                {
                    Token binding = Advance();
                    node.Binding = binding.Text;
                    node.BindingSpan = binding.Span;
                }
                else Error(Peek().Span, "Write a name after as.");
            }
            Expect("=>", "before the catch expression");
            node.Fallback = ParseExpr();
            node.Span = TextSpan.FromBounds(body.Span.Start, node.Fallback.Span.End);
            return node;
        }

        private ExprNode ParseNullish() => ParseLeftAssociative(ParseOr, t => t.Is("??") ? "??" : null);

        private ExprNode ParseOr() => ParseLeftAssociative(ParseAnd, t =>
        {
            if (t.IsWord("or")) return "or";
            if (t.Is("||")) { Error(t.Span, "Use 'or' instead of '||'."); return "or"; }
            return null;
        });

        private ExprNode ParseAnd() => ParseLeftAssociative(ParseNot, t =>
        {
            if (t.IsWord("and")) return "and";
            if (t.Is("&&")) { Error(t.Span, "Use 'and' instead of '&&'."); return "and"; }
            return null;
        });

        private ExprNode ParseNot()
        {
            Token t = Peek();
            if (t.IsWord("not") || t.Is("!"))
            {
                Advance();
                ExprNode operand = ParseNot();
                return new UnaryNode { Operator = "not", Operand = operand, Span = TextSpan.FromBounds(t.Span.Start, operand.Span.End) };
            }
            return ParseEquality();
        }

        private ExprNode ParseEquality()
        {
            ExprNode left = ParseRelational();
            Token? first = null;
            while (EqualityOperator(Peek()) is string op)
            {
                Token t = Advance();
                if (first is Token earlier)
                {
                    // $a == $b == $c compares true or false with $c, which is never what it reads as.
                    Error(t.Span, $"'{Raw(t)}' can't follow another comparison: '{Raw(earlier)}' gives true or false, and '{Raw(t)}' would compare that with the next value. Join two comparisons with and.");
                }
                first ??= t;
                ExprNode right = ParseRelational();
                left = new BinaryNode { Operator = op, OperatorText = t.Text, OperatorSpan = t.Span, Left = left, Right = right, Span = TextSpan.FromBounds(left.Span.Start, right.Span.End) };
            }
            return left;
        }

        private static string EqualityOperator(Token t)
        {
            if (t.Kind == TokenKind.Punctuation && (t.Text == "==" || t.Text == "!=" || t.Text == "===" || t.Text == "!==")) return t.Text;
            if (t.IsWord("eq")) return "==";
            if (t.IsWord("ne")) return "!=";
            return null;
        }

        private static string RelationalOperator(Token t)
        {
            if (t.Kind == TokenKind.Punctuation && (t.Text == ">" || t.Text == ">=" || t.Text == "<" || t.Text == "<=")) return t.Text;
            switch (t.Kind == TokenKind.Identifier ? t.Text : null)
            {
                case "lt": return "<";
                case "le": return "<=";
                case "gt": return ">";
                case "ge": return ">=";
                case "in": return "in";
                default: return null;
            }
        }

        /// <summary>
        /// <c>&lt; &lt;= &gt; &gt;= in</c>. Two or more ordering comparisons that point one way make a chain, as in maths:
        /// <c>0 &lt;= $score &lt; 100</c>. Pointing both ways (<c>1 &lt; $n &gt; 0</c>) is an error, since it says nothing
        /// about how 1 and 0 compare.
        /// </summary>
        private ExprNode ParseRelational()
        {
            ExprNode left = ParsePipe();
            ChainNode chain = null;
            while (RelationalOperator(Peek()) is string op)
            {
                Token t = Advance();
                ExprNode right = ParsePipe();
                ExprNode middle = chain?.Operands[^1] ?? (left as BinaryNode)?.Right;
                BinaryNode link = new BinaryNode { Operator = op, OperatorText = t.Text, OperatorSpan = t.Span, Right = right };
                if (op != "in" && (chain != null || left is BinaryNode { Operator: "<" or "<=" or ">" or ">=" } && !grouped.Contains(left)))
                {
                    BinaryNode previous = chain?.Links[^1] ?? (BinaryNode)left;
                    if (Direction(previous.Operator) != Direction(op))
                    {
                        Error(t.Span, $"A chain of comparisons goes one way, as in 1 <= $n < 10. '{Raw(t)}' turns it round, so join two comparisons with and.");
                    }
                    if (chain == null)
                    {
                        chain = new ChainNode();
                        chain.Operands.Add(previous.Left);
                        chain.Operands.Add(previous.Right);
                        chain.Links.Add(previous);
                    }
                    link.Left = middle;
                    link.Span = TextSpan.FromBounds(middle.Span.Start, right.Span.End);
                    chain.Operands.Add(right);
                    chain.Links.Add(link);
                    chain.Span = TextSpan.FromBounds(chain.Operands[0].Span.Start, right.Span.End);
                    left = chain;
                    continue;
                }
                link.Left = left;
                link.Span = TextSpan.FromBounds(left.Span.Start, right.Span.End);
                left = link;
                chain = null;
            }
            return left;
        }

        private static int Direction(string op) => op is "<" or "<=" ? -1 : 1;

        private ExprNode ParsePipe()
        {
            ExprNode left = ParseRange();
            while (Peek().Is("|>"))
            {
                Advance();
                ExprNode right = ParsePostfix(ParsePrimary(), allowCast: false);
                left = new PipeNode { Left = left, Right = right, Span = TextSpan.FromBounds(left.Span.Start, right.Span.End) };
                if (Peek().IsWord("as")) left = ParsePostfix(left);
            }
            return left;
        }

        private ExprNode ParseRange()
        {
            ExprNode start = ParseAdditive();
            if (!Peek().Is("..") && !Peek().Is("..="))
            {
                return start;
            }
            Token dots = Advance();
            ExprNode end = ParseAdditive();
            ExprNode step = null;
            if (Peek().IsWord("step"))
            {
                Advance();
                step = ParseAdditive();
            }
            return new RangeNode { Start = start, End = end, Step = step, Inclusive = dots.Text == "..=", OperatorSpan = dots.Span, Span = TextSpan.FromBounds(start.Span.Start, (step ?? end).Span.End) };
        }

        private ExprNode ParseAdditive() => ParseLeftAssociative(ParseTerm, t => t.Kind == TokenKind.Punctuation && OperatorTable.IsAtLevel(t.Text, OperatorTable.SumLevel) ? t.Text : null);

        private ExprNode ParseTerm() => ParseLeftAssociative(ParseUnary, t => t.Kind == TokenKind.Punctuation && OperatorTable.IsAtLevel(t.Text, OperatorTable.TermLevel) ? t.Text : null);

        private ExprNode ParseUnary()
        {
            Token t = Peek();
            // -5->abs() is 5: a minus written straight onto a number, with a method or field after it, is part of the
            // number. -$x->abs() and - 5->abs() still negate what the method gives, and -5 ** 2 is still -25.
            if (t.Is("-") && Peek(1) is { Kind: TokenKind.Number } number && number.Span.Start == t.Span.End
                && (Peek(2).Is("->") || Peek(2).Is(".") || Peek(2).Is("?.")))
            {
                Advance();
                Advance();
                var literal = new LiteralNode { Kind = LiteralKind.Number, Value = number.Text, Span = number.Span };
                var negative = new UnaryNode { Operator = "-", Operand = literal, Span = TextSpan.FromBounds(t.Span.Start, number.Span.End) };
                return PowerOf(ParsePostfix(negative));
            }
            if (t.Is("-") || t.Is("+"))
            {
                Advance();
                ExprNode operand = ParseUnary();
                return new UnaryNode { Operator = t.Text, Operand = operand, Span = TextSpan.FromBounds(t.Span.Start, operand.Span.End) };
            }
            return ParsePower();
        }

        private ExprNode ParsePower() => PowerOf(ParsePostfix(ParsePrimary()));

        private ExprNode PowerOf(ExprNode b)
        {
            if (!Peek().Is("**"))
            {
                return b;
            }
            Token op = Advance();
            ExprNode e = ParseUnary();
            return new BinaryNode { Operator = "**", OperatorText = "**", OperatorSpan = op.Span, Left = b, Right = e, Span = TextSpan.FromBounds(b.Span.Start, e.Span.End) };
        }

        private ExprNode ParseLeftAssociative(Func<ExprNode> operand, Func<Token, string> matchOperator)
        {
            ExprNode left = operand();
            while (true)
            {
                Token t = Peek();
                string op = matchOperator(t);
                if (op == null)
                {
                    return left;
                }
                Advance();
                ExprNode right = operand();
                left = new BinaryNode
                {
                    Operator = op,
                    OperatorText = t.Text,
                    OperatorSpan = t.Span,
                    Left = left,
                    Right = right,
                    Span = TextSpan.FromBounds(left.Span.Start, right.Span.End),
                };
            }
        }

        #endregion

        #region Postfix and primary

        private ExprNode ParsePostfix(ExprNode node, bool allowCast = true)
        {
            while (true)
            {
                Token t = Peek();
                bool adjacent = t.Span.Start == lastEnd;
                if (textMode && !adjacent)
                {
                    return node;
                }

                if (allowCast && !textMode && t.IsWord("as"))
                {
                    node = ParseCast(node);
                    continue;
                }

                if (t.Is("->"))
                {
                    Token bang = Peek(1);
                    bool negate = bang.Is("!") && bang.Span.Start == t.Span.End;
                    Token name = Peek(negate ? 2 : 1);
                    int nameStart = negate ? bang.Span.End : t.Span.End;
                    if (textMode && !(name.Kind == TokenKind.Identifier && name.Span.Start == nameStart))
                    {
                        return node;
                    }
                    Advance();
                    if (negate) Advance();
                    if (name.Kind != TokenKind.Identifier)
                    {
                        Error(name.Span.Length > 0 ? name.Span : t.Span, "Expected a method name after '->'.");
                        return new MethodCallNode { Target = node, Name = string.Empty, NameSpan = new TextSpan(nameStart, 0), Span = TextSpan.FromBounds(node.Span.Start, nameStart) };
                    }
                    Advance();
                    ArgumentList args = null;
                    if (Peek().Is("("))
                    {
                        args = ParseArguments();
                    }
                    else
                    {
                        Error(name.Span, $"Expected '(' after ->{name.Text}. Methods are always called with parentheses: ->{name.Text}().");
                    }
                    node = new MethodCallNode
                    {
                        Target = node,
                        Name = name.Text,
                        NameSpan = name.Span,
                        ArgumentList = args,
                        Span = TextSpan.FromBounds(node.Span.Start, args?.Span.End ?? name.Span.End),
                    };
                    if (negate)
                        node = new UnaryNode { Operator = "not", Operand = node, Span = node.Span };
                    continue;
                }

                if (t.Is(".") && Peek(1).Kind == TokenKind.Number && t.Span.Start == node.Span.End && Peek(1).Span.Start == t.Span.End
                    && node is LiteralNode { Kind: LiteralKind.Number } or BinaryNode { Operator: "." } or IdentifierNode or MemberNode { Target: IdentifierNode })
                {
                    // 10.0.0.1, 1.4.2 and beta.1: words and numbers joined by dots are a value only where the type reads
                    // text (an ip, a semver); the interpreter takes them as written there and reports them anywhere else.
                    Token number = Peek(1);
                    Advance();
                    Advance();
                    var right = new LiteralNode { Kind = LiteralKind.Number, Value = number.Text, Span = number.Span };
                    node = new BinaryNode { Operator = ".", OperatorText = ".", OperatorSpan = t.Span, Left = node, Right = right, Span = TextSpan.FromBounds(node.Span.Start, number.Span.End) };
                    continue;
                }

                if (t.Is(".") && inMatchArms && StartsLine(t) && node is not VariableNode { Name: ItemParameter })
                {
                    // In a match, .red => ... on a new line starts a new arm: it doesn't read a field of the arm above.
                    return node;
                }

                if (t.Is(".") || t.Is("?."))
                {
                    Token name = Peek(1);
                    if (name.Kind != TokenKind.Identifier || (textMode && name.Span.Start != t.Span.End))
                    {
                        if (textMode)
                        {
                            return node;
                        }
                        Advance();
                        Error(name.Span.Length > 0 ? name.Span : t.Span, $"Expected a field name after '{t.Text}'.");
                        return new MemberNode { Target = node, Name = string.Empty, NameSpan = new TextSpan(t.Span.End, 0), NullSafe = t.Text == "?.", Span = TextSpan.FromBounds(node.Span.Start, t.Span.End) };
                    }
                    Advance();
                    Advance();
                    node = new MemberNode { Target = node, Name = name.Text, NameSpan = name.Span, NullSafe = t.Text == "?.", Span = TextSpan.FromBounds(node.Span.Start, name.Span.End) };
                    continue;
                }

                if ((t.Is("[") || t.Is("(")) && inMatchArms && StartsLine(t))
                {
                    // In a match, an arm on a new line starts a new arm: [1, 2] => ... doesn't index the result above.
                    return node;
                }

                if (t.Is("["))
                {
                    Advance();
                    bool outerTextMode = textMode;
                    textMode = false;
                    ExprNode idx = ParseExpr();
                    Token close = Expect("]", "to close the index");
                    textMode = outerTextMode;
                    node = new IndexNode { Target = node, Index = idx, Span = TextSpan.FromBounds(node.Span.Start, Math.Max(close.Span.End, idx.Span.End)) };
                    continue;
                }

                if (t.Is("(") && !textMode && (node is IdentifierNode || node is MemberNode || node is VariableNode))
                {
                    ArgumentList args = ParseArguments();
                    node = new CallNode { Callee = node, ArgumentList = args, Span = TextSpan.FromBounds(node.Span.Start, args.Span.End) };
                    continue;
                }

                return node;
            }
        }

        private CastNode ParseCast(ExprNode value)
        {
            Token op = Advance();
            Token name = Peek();
            var cast = new CastNode { Value = value, OperatorSpan = op.Span };
            if (name.Kind != TokenKind.Identifier)
            {
                Error(name.Span, "Expected a type name after 'as', such as string or ProductName.");
                cast.TypeSpan = new TextSpan(name.Span.Start, 0);
                cast.TypeName = string.Empty;
                cast.Span = TextSpan.FromBounds(value.Span.Start, name.Span.Start);
                return cast;
            }
            Advance();
            // As in a declaration, list and rule suffixes are adjacent to the type. A nonempty
            // index like int[][0] accesses the converted list. A spaced '?' starts a conditional.
            while (Peek().Span.Start == lastEnd)
            {
                if (Peek().Is("[") && Peek(1).Is("]") && Peek().Span.End == Peek(1).Span.Start)
                {
                    Advance();
                    Advance();
                }
                else if (Peek().Is("("))
                {
                    ParseMap(")");
                }
                else break;
            }
            if (NullableCastSuffix()) Advance();
            cast.TypeSpan = TextSpan.FromBounds(name.Span.Start, lastEnd);
            cast.TypeName = lexer.Text.Substring(cast.TypeSpan.Start, cast.TypeSpan.Length);
            cast.Span = TextSpan.FromBounds(value.Span.Start, lastEnd);
            return cast;
        }

        // T? allows null. The same '?' in value as bool?yes:no starts a conditional.
        private bool NullableCastSuffix()
        {
            if (!Peek().Is("?") || Peek().Span.Start != lastEnd) return false;
            Token next = Peek(1);
            if (next.Kind == TokenKind.EndOfInput) return true;
            if (next.Kind == TokenKind.Identifier)
                return next.Text is "as" or "and" or "or" or "in" or "eq" or "ne" or "lt" or "le" or "gt" or "ge" or "step" or "when";
            if (next.Kind != TokenKind.Punctuation) return false;
            if (next.Is("(") || next.Is("{") || next.Is("!")) return false;
            if (!next.Is("[") && !next.Is("+") && !next.Is("-")) return true;

            // Indexing and arithmetic can also start the true branch ([...], +n, -n).
            // A ':' outside any brackets, before the end of this expression, distinguishes it.
            int depth = 0;
            int neededColons = 1 + (pendingConditionalDepths?.Count(d => d == bracketDepth) ?? 0);
            for (int offset = 1; ; offset++)
            {
                Token token = Peek(offset);
                if (token.Kind == TokenKind.EndOfInput) return true;
                if (depth == 0)
                {
                    if (token.Is(",") || token.Is(";")) return true;
                    if (token.Is("?") && !Peek(offset + 1).Is(":")) neededColons++;
                    if (token.Is(":") && --neededColons == 0) return false;
                }
                depth += BracketDelta(token);
                if (depth < 0) return true;
            }
        }

        private static int BracketDelta(Token token) => token.Kind != TokenKind.Punctuation ? 0 : token.Text switch
        {
            "(" or "[" or "{" => 1,
            ")" or "]" or "}" => -1,
            _ => 0,
        };

        private ExprNode ParsePrimary()
        {
            Token t = Peek();
            switch (t.Kind)
            {
                case TokenKind.Number:
                    Advance();
                    return new LiteralNode { Kind = LiteralKind.Number, Value = t.Text, Span = t.Span };

                case TokenKind.String:
                    Advance();
                    return TypedBlock(t, new LiteralNode { Kind = LiteralKind.String, Value = t.Text, Span = t.Span, Template = QuotedTemplate(t) });

                case TokenKind.Regex:
                    Advance();
                    return new LiteralNode { Kind = LiteralKind.Regex, Value = t.Text, Span = t.Span };

                case TokenKind.Email:
                    Advance();
                    return new LiteralNode { Kind = LiteralKind.Email, Value = t.Text, Span = t.Span };

                case TokenKind.Uuid:
                    Advance();
                    return new LiteralNode { Kind = LiteralKind.Uuid, Value = t.Text, Span = t.Span };

                case TokenKind.Url:
                    Advance();
                    return new LiteralNode { Kind = LiteralKind.Url, Value = t.Text, Span = t.Span };

                case TokenKind.Duration:
                    Advance();
                    return new LiteralNode { Kind = LiteralKind.Duration, Value = t.Text, Span = t.Span };

                case TokenKind.SlashPath:
                    Advance();
                    return new LiteralNode { Kind = LiteralKind.SlashPath, Value = t.Text, Span = t.Span, Template = SlashPathTemplate(t) };

                case TokenKind.FilePath:
                    Advance();
                    return new LiteralNode { Kind = LiteralKind.FilePath, Value = t.Text, Span = t.Span, Template = SlashPathTemplate(t) };

                case TokenKind.Variable:
                    Advance();
                    return new VariableNode { Name = t.Text, Span = t.Span };

                case TokenKind.Command:
                {
                    Advance();
                    ArgumentList args = Peek().Is("(") && (!textMode || Peek().Span.Start == t.Span.End) ? ParseArguments() : null;
                    return new CommandCallNode { Name = t.Text, NameSpan = t.Span, ArgumentList = args, Span = TextSpan.FromBounds(t.Span.Start, args?.Span.End ?? t.Span.End) };
                }

                case TokenKind.Identifier:
                    switch (t.Text)
                    {
                        case "true":
                        case "false":
                            Advance();
                            return new LiteralNode { Kind = LiteralKind.Bool, Value = t.Text, Span = t.Span };
                        case "null":
                            Advance();
                            return new LiteralNode { Kind = LiteralKind.Null, Value = "null", Span = t.Span };
                        case "fn" when Peek(1).Is("("):
                            return ParseLambda();
                        case "try" when Peek(1).IsWord("each"):
                            return ParseTryEach();
                        case "throw" when !Peek(1).Is(":") && !Peek(1).Is("=") && !Peek(1).Is("."):
                            return ParseThrow();
                        case "match" when Peek(1).Kind != TokenKind.Punctuation || Peek(1).Is("(") || Peek(1).Is("[")
                            || (Peek(1).Is(".") && Peek(2).Kind == TokenKind.Identifier && Peek(2).Span.Start == Peek(1).Span.End):
                            return ParseMatch();
                    }
                    if (Lexer.Keywords.Contains(t.Text) && t.Text != "fn" && t.Text != "match")
                    {
                        Error(t.Span, $"Expected a value, found the operator '{t.Text}'.");
                        Advance();
                        return new ErrorNode { Span = t.Span };
                    }
                    Advance();
                    // int[], Repo[][]: a list type, written as a declaration writes it (as: int[]). Empty brackets
                    // straight after a name index nothing, so they can only be this.
                    string name = t.Text;
                    int end = t.Span.End;
                    while (Peek().Is("[") && Peek().Span.Start == end && Peek(1).Is("]") && Peek(1).Span.Start == Peek().Span.End)
                    {
                        Advance();
                        end = Advance().Span.End;
                        name += "[]";
                    }
                    return new IdentifierNode { Name = name, Span = TextSpan.FromBounds(t.Span.Start, end) };

                case TokenKind.Punctuation:
                    if (t.Is("("))
                    {
                        Advance();
                        ExprNode inner = ParseExpr();
                        Token close = Expect(")", "to close the bracket");
                        // Keep the bracket in the span so ($a + $b)->round() reports sensibly.
                        grouped.Add(inner);
                        return WithSpan(inner, t.Span.Start, Math.Max(close.Span.End, inner.Span.End));
                    }
                    if (t.Is("["))
                    {
                        return ParseList();
                    }
                    if (t.Is("{"))
                    {
                        return ParseMap();
                    }
                    if ((t.Is(".") || t.Is("->")) && Peek(1).Kind == TokenKind.Identifier && Peek(1).Span.Start == t.Span.End)
                    {
                        return ParseItemFunction(t);
                    }
                    break;

                case TokenKind.Error:
                    Advance();
                    return new ErrorNode { Span = t.Span };

                case TokenKind.EndOfInput:
                    // $a + and nothing more: name what was left unfinished.
                    Error(new TextSpan(t.Span.Start, 0), index > 0 && Raw(buffer[index - 1]) is { Length: > 0 } before
                        ? $"Expected an expression after '{before}'."
                        : "Expected an expression.");
                    return new ErrorNode { Span = new TextSpan(t.Span.Start, 0) };
            }

            if (t.Is(",")) CommaError(t.Span, Commas.Empty);
            else Error(t.Span, $"Expected a value, found '{Raw(t)}'.");
            return new ErrorNode { Span = new TextSpan(t.Span.Start, 0) };
        }

        /// <summary>"Double quotes" fill in <c>$name</c> and <c>{ expr }</c>; 'single quotes' and ``` blocks are kept as written.</summary>
        private Template QuotedTemplate(Token t)
        {
            string text = lexer.Text;
            if (t.Span.Length < 2 || t.Span.End > text.Length || text[t.Span.Start] != '"' || text[t.Span.End - 1] != '"'
                || (t.Text.IndexOf('$') < 0 && t.Text.IndexOf('{') < 0 && t.Text.IndexOf('@') < 0 && t.Text.IndexOf('}') < 0))
            {
                return null;
            }
            Template template = TemplateParser.ParseQuoted(text, t.Span.Start + 1, t.Span.End - 1);
            if (template != null)
            {
                errors.AddRange(template.Errors);
            }
            return template;
        }

        /// <summary>
        /// The parts of a slash path that fills in values (/people/$id/edit, /docs/{ $section }), or null. A route
        /// parameter such as {id} is kept as written; the rest is read the way double quotes are.
        /// </summary>
        private Template SlashPathTemplate(Token t)
        {
            string text = lexer.Text;
            if (t.Span.End > text.Length || !Lexer.SlashPathFillsIn(t.Text)) return null;
            var template = new Template();
            int start = t.Span.Start, end = t.Span.End, chunk = start;
            void Add(int to)
            {
                if (to <= chunk) return;
                Template part = TemplateParser.ParseQuoted(text, chunk, to);
                if (part != null)
                {
                    template.Segments.AddRange(part.Segments);
                    errors.AddRange(part.Errors);
                }
                else
                {
                    template.Segments.Add(new TemplateSegment { Kind = TemplateSegmentKind.Text, Text = text.Substring(chunk, to - chunk), Span = TextSpan.FromBounds(chunk, to) });
                }
            }
            for (int i = start; i < end; i++)
            {
                if (text[i] != '{') continue;
                int close = text.IndexOf('}', i);
                if (close < 0 || close >= end || !Lexer.IsRouteParameter(text.Substring(i, close + 1 - i))) continue;
                Add(i);
                template.Segments.Add(new TemplateSegment { Kind = TemplateSegmentKind.Text, Text = text.Substring(i, close + 1 - i), Span = TextSpan.FromBounds(i, close + 1) });
                chunk = close + 1;
                i = close;
            }
            Add(end);
            return template;
        }

        private static ExprNode WithSpan(ExprNode node, int start, int end)
        {
            // Brackets don't get their own node; widening the span keeps hover and errors pointing at the whole group.
            node.Span = TextSpan.FromBounds(Math.Min(start, node.Span.Start), Math.Max(end, node.Span.End));
            return node;
        }

        /// <summary>The name a short function (<c>.price</c>, <c>->trim()</c>) gives its item. It can't be written, so it hides nothing.</summary>
        public const string ItemParameter = "\0item";

        /// <summary>
        /// <c>.price</c> or <c>->trim()</c> where a value goes: a function of one item that reads that field or calls
        /// that method, and the chain after it (<c>.author.name</c>, <c>->trim()->lower()</c>). Same as
        /// <c>fn(item) => $item.price</c>.
        /// </summary>
        private ExprNode ParseItemFunction(Token start)
        {
            var item = new VariableNode { Name = ItemParameter, Span = new TextSpan(start.Span.Start, 0) };
            ExprNode body = ParsePostfix(item, allowCast: false);
            var lambda = new LambdaNode { Body = body, Span = TextSpan.FromBounds(start.Span.Start, body.Span.End), ItemShorthand = true };
            if (start.Is(".") && FirstOnItem(body) is MemberNode first)
            {
                lambda.DotName = first.Name;
                lambda.DotNameSpan = first.NameSpan;
                // .lines() calls the item's method, as ->lines() does: the same function wherever it is written.
                lambda.Body = DotMethodCalls(body);
            }
            lambda.Parameters.Add(new ParameterNode { Name = ItemParameter, Span = new TextSpan(start.Span.Start, 0) });
            return lambda;
        }

        /// <summary><c>.save()</c> calls the record's method: the call on the item's member becomes <c>->save()</c>.</summary>
        internal static ExprNode DotMethodCalls(ExprNode body)
        {
            if (FirstOnItem(body) is not MemberNode first) return body;
            return Rebuild(body);

            ExprNode Rebuild(ExprNode node) => node switch
            {
                CallNode { Callee: MemberNode m } call when ReferenceEquals(m, first) =>
                    new MethodCallNode { Target = m.Target, Name = m.Name, NameSpan = m.NameSpan, ArgumentList = call.ArgumentList, Span = call.Span },
                MemberNode m when !ReferenceEquals(m, first) => new MemberNode { Target = Rebuild(m.Target), Name = m.Name, NameSpan = m.NameSpan, NullSafe = m.NullSafe, Span = m.Span },
                IndexNode i => new IndexNode { Target = Rebuild(i.Target), Index = i.Index, Span = i.Span },
                MethodCallNode c => new MethodCallNode { Target = Rebuild(c.Target), Name = c.Name, NameSpan = c.NameSpan, ArgumentList = c.ArgumentList, Span = c.Span },
                CallNode c => new CallNode { Callee = Rebuild(c.Callee), ArgumentList = c.ArgumentList, Span = c.Span },
                _ => node,
            };
        }

        /// <summary>The first step of a short function's chain: the member or call made on its item.</summary>
        internal static ExprNode FirstOnItem(ExprNode body)
        {
            ExprNode node = body;
            while (true)
            {
                ExprNode inner = node switch
                {
                    MemberNode m => m.Target,
                    IndexNode i => i.Target,
                    MethodCallNode c => c.Target,
                    CallNode c => c.Callee,
                    CastNode c => c.Value,
                    _ => null,
                };
                if (inner is VariableNode { Name: ItemParameter }) return node;
                if (inner == null) return null;
                node = inner;
            }
        }

        /// <summary>
        /// <c>.slug = ...</c>: the record's own field, written as if it were <c>this.slug</c>, so the assignment sets it.
        /// </summary>
        private static ExprNode OnThis(ExprNode node, TextSpan at) => node switch
        {
            VariableNode { Name: ItemParameter } => new IdentifierNode { Name = "this", Span = at },
            MemberNode m => new MemberNode { Target = OnThis(m.Target, at), Name = m.Name, NameSpan = m.NameSpan, NullSafe = m.NullSafe, Span = m.Span },
            IndexNode i => new IndexNode { Target = OnThis(i.Target, at), Index = i.Index, Span = i.Span },
            _ => node,
        };

        private ExprNode ParseLambda()
        {
            Token fn = Advance();
            LambdaNode lambda = new LambdaNode();
            Advance(); // (
            while (!Peek().Is(")") && Peek().Kind != TokenKind.EndOfInput)
            {
                Token p = Peek();
                if (p.Kind == TokenKind.Variable || (p.Kind == TokenKind.Identifier && !Lexer.Keywords.Contains(p.Text)))
                {
                    Advance();
                    ParameterNode parameter = new ParameterNode { Name = p.Text, Span = p.Span };
                    if (Peek().Is(":")) ReadParameterType(parameter, Advance());
                    lambda.Parameters.Add(parameter);
                }
                else
                {
                    if (p.Is(",")) CommaError(p.Span, Commas.Empty);
                    else Error(p.Span, $"Expected a parameter name such as x, found '{Raw(p)}'.");
                    break;
                }
                if (!Peek().Is(","))
                {
                    break;
                }
                TrailingComma(Advance(), ")");
            }
            Expect(")", "to close the lambda's parameters");
            if (Peek().Is("{"))
            {
                // fn(n) { statements }: a block function. Its statements are the .kscript file's own (CodeParser reads them
                // into the document's FunctionBlocks); here the block is one node that says where it is.
                lambda.Body = SkipFunctionBlock();
                lambda.Span = TextSpan.FromBounds(fn.Span.Start, lambda.Body.Span.End);
                return lambda;
            }
            Expect("=>", "after fn(...), or { to start a block");
            lambda.Body = ParseExpr();
            lambda.Span = TextSpan.FromBounds(fn.Span.Start, lambda.Body.Span.End);
            return lambda;
        }

        /// <summary>
        /// <c>fn(n: int) =&gt; ...</c>: a lambda parameter's type, written as a function's would be (<c>int</c>,
        /// <c>Repo?</c>, <c>string[]</c>, <c>map&lt;string, int&gt;</c>, <c>string(min: 1)</c>). It runs to the comma or
        /// bracket that ends the parameter, and is kept as written.
        /// </summary>
        private void ReadParameterType(ParameterNode parameter, Token colon)
        {
            int depth = 0;
            Token? first = null, last = null;
            while (Peek().Kind != TokenKind.EndOfInput)
            {
                Token t = Peek();
                if (depth == 0 && (t.Is(",") || t.Is(")") || t.Is("=>") || t.Is("{"))) break;
                if (t.Is("(") || t.Is("[") || t.Is("<")) depth++;
                else if (t.Is(")") || t.Is("]") || t.Is(">")) depth--;
                Advance();
                first ??= t;
                last = t;
            }
            if (first == null)
            {
                Error(colon.Span, "Write a type after the colon, such as fn(n: int) => $n * 2.");
                return;
            }
            int start = first.Value.Span.Start, end = last.Value.Span.End;
            parameter.Type = source.Substring(start, end - start);
            parameter.TypeSpan = TextSpan.FromBounds(start, end);
        }

        /// <summary>Moves past a block function's <c>{ ... }</c>, keeping its braces balanced, and returns it as one node.</summary>
        private FunctionBlockNode SkipFunctionBlock()
        {
            Token open = Peek();
            index++;
            int depth = 1;
            Token last = open;
            while (depth > 0)
            {
                Token t = Peek();
                if (t.Kind == TokenKind.EndOfInput)
                {
                    Error(open.Span, "This fn block is missing its closing }.");
                    break;
                }
                index++;
                last = t;
                if (t.Is("{")) depth++;
                else if (t.Is("}")) depth--;
            }
            lastEnd = last.Span.End;
            return new FunctionBlockNode { Span = TextSpan.FromBounds(open.Span.Start, last.Span.End) };
        }

        /// <summary>
        /// <c>match subject { arms }</c>. An arm is <c>pattern =&gt; result</c>: one value or several
        /// (<c>1, 2 =&gt;</c>), <c>_</c> for anything, and an optional <c>when test</c> after the pattern
        /// (<c>_ when $n &gt; 9 =&gt;</c>). Arms are separated by a comma or a new line. The statement form in a .kscript
        /// file (<see cref="Markup.CodeParser"/>) writes its arms the same way.
        /// </summary>
        /// <summary>The one wording for a match with no arms, in an expression and as a statement.</summary>
        public const string EmptyMatch = "This match has no arms, so it never matches anything. Write one arm for each case: match $x { 1 => 'one', _ => 'other' }.";

        private ExprNode ParseMatch()
        {
            Token keyword = Advance();
            MatchNode match = new MatchNode { Subject = ParseNullish() };
            Expect("{", "after the match value");
            bool outer = inMatchArms;
            inMatchArms = true;
            while (!Peek().Is("}") && Peek().Kind != TokenKind.EndOfInput)
            {
                MatchArmNode arm = new MatchArmNode();
                Token first = Peek();
                if (first.IsWord("default") && Peek(1).Is("=>"))
                {
                    Error(first.Span, "Write _ for the arm that matches anything: _ => ...");
                }
                if (first.IsWord("_") || (first.IsWord("default") && Peek(1).Is("=>")))
                {
                    Advance();
                }
                else if (first.IsWord("when"))
                {
                    Error(first.Span, "Write the test after a pattern: _ when $n > 9 => ...");
                }
                else
                {
                    while (true)
                    {
                        arm.Patterns.Add(ParseNullish());
                        if (!Peek().Is(","))
                        {
                            break;
                        }
                        Advance();
                    }
                }
                if (Peek().IsWord("when"))
                {
                    Advance();
                    arm.Guard = ParseNullish();
                }
                Expect("=>", "in a match arm");
                // _ => { statements }: a block, read as statements by the .kscript parser, as fn(n) { } is. Its return
                // gives the arm's value. A map (_ => { name: 'Ada' }) starts with a key and a colon.
                arm.Result = Peek().Is("{") && Markup.BlockFunctions.OpensArmBody(lexer.Text, Peek().Span.Start) ? SkipFunctionBlock() : ParseExpr();
                arm.Span = TextSpan.FromBounds(first.Span.Start, Math.Max(first.Span.End, arm.Result.Span.End));
                match.Arms.Add(arm);
                if (Peek().Is(","))
                {
                    Advance();
                    continue;
                }
                if (Peek().Is("}") || Peek().Kind == TokenKind.EndOfInput || !StartsLine(Peek()))
                {
                    break;
                }
                // An arm that read nothing (a lone . being typed) skips the token, so the next arm starts after it.
                if (Peek().Span.Start == first.Span.Start)
                {
                    Advance();
                }
            }
            inMatchArms = outer;
            if (match.Arms.Count == 0 && Peek().Is("}"))
            {
                // match $x { } gives null for every value: there is nothing to match against.
                Error(TextSpan.FromBounds(keyword.Span.Start, Peek().Span.End), EmptyMatch);
            }
            Token close = Expect("}", "to close the match");
            match.Span = TextSpan.FromBounds(keyword.Span.Start, Math.Max(close.Span.End, lastEnd));
            return match;
        }

        /// <summary>The one wording for a try each with nothing after its |&gt;.</summary>
        public const string EmptyTryEach = "try each needs the types or functions to try after |>, in order: try each $value |> NumberEntry, MultiplierEntry.";

        /// <summary>
        /// <c>try each subject |&gt; item, item, _ =&gt; fallback</c>. Items are separated by commas, and may each go on a
        /// line of their own after the comma. The last may be <c>_ =&gt; value</c>, as in a match, for when none fits.
        /// </summary>
        private ExprNode ParseTryEach()
        {
            Token keyword = Advance();
            Advance(); // each
            var node = new TryEachNode { Subject = ParseRange() };
            if (Peek().Is("|>"))
            {
                Advance();
            }
            else
            {
                Error(Peek().Span, $"Write |> after the value to try: try each {lexer.Text.Substring(node.Subject.Span.Start, Math.Max(0, Math.Min(node.Subject.Span.End, lexer.Text.Length) - node.Subject.Span.Start))} |> NumberEntry, MultiplierEntry.");
            }
            while (Peek().Kind != TokenKind.EndOfInput)
            {
                Token first = Peek();
                if (first.IsWord("_") && Peek(1).Is("=>"))
                {
                    Advance();
                    Advance();
                    node.Fallback = ParseExpr();
                    if (Peek().Is(",") && Peek(1).Kind != TokenKind.EndOfInput && !Peek(1).Is(")") && !Peek(1).Is("]") && !Peek(1).Is("}"))
                    {
                        Error(Peek().Span, "The _ => line comes last in a try each: nothing after it is ever tried.");
                    }
                    break;
                }
                if (first.Is(","))
                {
                    CommaError(first.Span, Commas.Empty);
                    Advance();
                    continue;
                }
                ExprNode item = ParseRange();
                if (item is ErrorNode) break;
                node.Items.Add(item);
                if (!Peek().Is(","))
                {
                    break;
                }
                Advance();
            }
            if (node.Items.Count == 0 && node.Fallback == null)
            {
                Error(TextSpan.FromBounds(keyword.Span.Start, Math.Max(keyword.Span.End, lastEnd)), EmptyTryEach);
            }
            node.Span = TextSpan.FromBounds(keyword.Span.Start, Math.Max(keyword.Span.End, lastEnd));
            return node;
        }

        /// <summary>
        /// <c>throw</c> as a value: <c>throw Validation "Unknown { $button }"</c>, <c>throw "Too short"</c>,
        /// <c>throw NotFound(id: 42)</c>, <c>throw $err</c>, or a bare <c>throw</c> that rethrows. The forms are the
        /// throw statement's, so a match arm or a <c>??</c> can stop with an error where a value was expected.
        /// </summary>
        private ExprNode ParseThrow()
        {
            Token keyword = Advance();
            ThrowNode node = new ThrowNode { Span = keyword.Span };
            Token next = Peek();
            if (EndsThrow(next))
            {
                return node;
            }
            int end;
            if (next.Kind == TokenKind.Identifier && !Lexer.Keywords.Contains(next.Text) && next.Text != "throw"
                && (Peek(1).Kind == TokenKind.String && !StartsLineAfter(next, Peek(1)) || EndsThrowAfter(next, Peek(1))))
            {
                // throw Validation "message", or throw Validation alone: a type, as the statement writes it.
                Advance();
                node.ErrorType = next.Text;
                node.ErrorTypeSpan = next.Span;
                end = next.Span.End;
                if (Peek().Kind == TokenKind.String)
                {
                    node.Message = ParseThrowMessage();
                    end = node.Message.Span.End;
                }
            }
            else if (next.Kind == TokenKind.String)
            {
                node.Message = ParseThrowMessage();
                end = node.Message.Span.End;
            }
            else
            {
                node.Value = ParseNullish();
                end = node.Value.Span.End;
            }
            node.Span = TextSpan.FromBounds(keyword.Span.Start, Math.Max(end, keyword.Span.End));
            return node;
        }

        /// <summary>A throw's message: in double quotes (or a ``` block), as the throw statement writes it, so it can fill in values.</summary>
        private ExprNode ParseThrowMessage()
        {
            Token message = Peek();
            if (message.Span.Start < lexer.Text.Length && lexer.Text[message.Span.Start] == '\'')
            {
                Error(message.Span, ThrowMessageQuotes);
            }
            return ParsePrimary();
        }

        /// <summary>The one wording for a throw's message in single quotes, as a statement and as a value.</summary>
        public const string ThrowMessageQuotes = "Write the message in double quotes: throw Validation \"Age must be positive\".";

        /// <summary>True when nothing of a throw follows: the bare <c>throw</c> that rethrows.</summary>
        private bool EndsThrow(Token next) =>
            next.Kind == TokenKind.EndOfInput || next.Is("}") || next.Is(")") || next.Is("]") || next.Is(",") || next.Is(";") || StartsLine(next);

        /// <summary>True when <paramref name="after"/> can't carry on the value <paramref name="word"/> starts: the type of <c>throw Validation</c>.</summary>
        private bool EndsThrowAfter(Token word, Token after) =>
            after.Kind == TokenKind.EndOfInput || after.Is("}") || after.Is(")") || after.Is("]") || after.Is(",") || after.Is(";") || StartsLineAfter(word, after);

        /// <summary>True when a new line comes between <paramref name="before"/> and <paramref name="t"/>.</summary>
        private bool StartsLineAfter(Token before, Token t) =>
            t.Span.Start <= lexer.Text.Length && before.Span.End <= t.Span.Start && lexer.Text.IndexOf('\n', before.Span.End, t.Span.Start - before.Span.End) >= 0;

        /// <summary>True when a new line comes between the token before and this one.</summary>
        private bool StartsLine(Token t) =>
            t.Span.Start <= lexer.Text.Length && lastEnd <= t.Span.Start && lexer.Text.IndexOf('\n', lastEnd, t.Span.Start - lastEnd) >= 0;

        private ExprNode ParseList()
        {
            Token open = Advance();
            ListNode list = new ListNode();
            while (!Peek().Is("]") && Peek().Kind != TokenKind.EndOfInput)
            {
                list.Items.Add(ParseExpr());
                if (!Peek().Is(","))
                {
                    break;
                }
                TrailingComma(Advance(), "]");
            }
            Token close = Expect("]", "to close the list");
            list.Span = TextSpan.FromBounds(open.Span.Start, Math.Max(close.Span.End, lastEnd));
            return list;
        }

        private ExprNode ParseMap(string closing = "}")
        {
            Token open = Advance();
            MapNode map = new MapNode();
            while (!Peek().Is(closing) && Peek().Kind != TokenKind.EndOfInput)
            {
                Token key = Peek();
                if (key.Kind != TokenKind.Identifier && key.Kind != TokenKind.String && key.Kind != TokenKind.Number)
                {
                    if (key.Is(",")) CommaError(key.Span, Commas.Empty);
                    else Error(key.Span, $"Expected a key such as name: or 'name':, found '{Raw(key)}'.");
                    break;
                }
                Advance();
                Expect(":", $"after the key '{key.Text}'");
                ExprNode value = ParseExpr();
                map.Entries.Add(new MapEntryNode { Key = key.Text, KeySpan = key.Span, Value = value, Span = TextSpan.FromBounds(key.Span.Start, value.Span.End) });
                // A new key on its own line separates braced map entries. Type arguments keep their commas.
                if (closing == "}" && StartsLine(Peek()) && Peek(1).Is(":")) continue;
                if (!Peek().Is(","))
                {
                    break;
                }
                TrailingComma(Advance(), closing);
            }
            Token close = Expect(closing, closing == "}" ? "to close the map" : "to close the type arguments");
            map.Span = TextSpan.FromBounds(open.Span.Start, Math.Max(close.Span.End, lastEnd));
            return map;
        }

        private ArgumentList ParseArguments()
        {
            Token open = Advance(); // (
            ArgumentList list = new ArgumentList();
            bool outerTextMode = textMode;
            textMode = false;
            try
            {
                ParseArgumentsBody(open, list);
            }
            finally
            {
                textMode = outerTextMode;
            }
            return list;
        }

        private void ParseArgumentsBody(Token open, ArgumentList list)
        {
            while (!Peek().Is(")") && Peek().Kind != TokenKind.EndOfInput)
            {
                ArgumentNode arg = new ArgumentNode();
                Token first = Peek();
                // A word followed by ':' at the start of an argument names it. Keywords count too (@range(step: 2)):
                // no expression starts with a keyword and a colon.
                if (first.Kind == TokenKind.Identifier && Peek(1).Is(":"))
                {
                    Advance();
                    Advance();
                    arg.Name = first.Text;
                    arg.NameSpan = first.Span;
                }
                else if (first.Kind == TokenKind.Identifier && Peek(1).Is("=") && Peek(2).Kind != TokenKind.EndOfInput && !Peek(2).Is(")"))
                {
                    // ->common(count = 1): the other spelling of a named argument, from Python and C#.
                    Advance();
                    Token equals = Advance();
                    TextSpan between = TextSpan.FromBounds(first.Span.End, Peek().Span.Start);
                    if (errors.Count == 0)
                    {
                        errors.Add(new SyntaxError(between, $"Write {first.Text}: ...: an argument is named with a colon, not =.", DiagnosticCodes.OneSpelling)
                        {
                            Fix = new SyntaxFix($"Change to {first.Text}:", ": "),
                        });
                    }
                    arg.Name = first.Text;
                    arg.NameSpan = first.Span;
                }
                arg.Value = ParseExpr();
                arg.Span = TextSpan.FromBounds(arg.Name != null ? first.Span.Start : arg.Value.Span.Start, arg.Value.Span.End);
                list.Arguments.Add(arg);
                if (!Peek().Is(","))
                {
                    break;
                }
                TrailingComma(Advance(), ")");
            }

            Token close = Peek();
            if (close.Is(")"))
            {
                Advance();
                list.Closed = true;
                list.Span = TextSpan.FromBounds(open.Span.Start, close.Span.End);
            }
            else
            {
                Error(close.Kind == TokenKind.EndOfInput ? open.Span : close.Span,
                    close.Kind == TokenKind.EndOfInput ? "This '(' is never closed." : $"Expected ',' or ')' in the arguments, found '{Raw(close)}'.");
                list.Span = TextSpan.FromBounds(open.Span.Start, Math.Max(lastEnd, open.Span.End));
            }
        }

        #endregion

        #region Tokens

        private string Raw(Token t) => t.Span.End <= lexer.Text.Length ? lexer.Text.Substring(t.Span.Start, t.Span.Length) : t.Text;

        private Token Peek(int k = 0)
        {
            while (buffer.Count <= index + k)
            {
                buffer.Add(lexer.Next());
            }
            return buffer[index + k];
        }

        /// <summary>
        /// A ``` block tagged with a type parses its text: <c>```&lt;json&gt;</c> is <c>'...'-&gt;convert(from: json)</c> and
        /// <c>```&lt;Repo&gt;</c> is <c>'...'-&gt;convert(from: json, as: Repo)</c>. Document and file fences keep their language tag.
        /// </summary>
        private static ExprNode TypedBlock(Token t, LiteralNode literal)
        {
            string tag = t.Tag;
            if (tag == null || tag.Length < 3 || tag[0] != '<' || tag[tag.Length - 1] != '>')
            {
                if (StringBlock.ValueType(tag) != KType.String) literal.FenceTag = tag;
                return literal;
            }
            string type = tag.Substring(1, tag.Length - 2).Trim();
            if (type is "text" or "string")
            {
                return literal;
            }
            TextSpan at = new TextSpan(t.Span.Start, 0);
            ArgumentList args = new ArgumentList { Span = at, Closed = true };
            args.Arguments.Add(new ArgumentNode { Name = "from", NameSpan = at, Value = new IdentifierNode { Name = "json", Span = at }, Span = at });
            if (type != "json")
            {
                args.Arguments.Add(new ArgumentNode { Name = "as", NameSpan = at, Value = new VariableNode { Name = type, Span = at }, Span = at });
            }
            return new MethodCallNode { Target = literal, Name = "convert", NameSpan = at, ArgumentList = args, Span = t.Span };
        }

        private Token Advance()
        {
            Token t = Peek();
            if (t.Kind != TokenKind.EndOfInput)
            {
                index++;
                lastEnd = t.Span.End;
                bracketDepth += BracketDelta(t);
            }
            if (t.Error != null)
            {
                Error(t.ErrorSpan, t.Error, t.Kind == TokenKind.Error && t.Text.StartsWith("~") ? DiagnosticCodes.RetiredSigil : DiagnosticCodes.ExpressionSyntax);
            }
            return t;
        }

        private Token Expect(string punctuation, string context)
        {
            Token t = Peek();
            if (t.Is(punctuation))
            {
                return Advance();
            }
            Error(t.Kind == TokenKind.EndOfInput ? new TextSpan(lastEnd, 0) : t.Span,
                t.Kind == TokenKind.EndOfInput ? $"Expected '{punctuation}' {context}." : $"Expected '{punctuation}' {context}, found '{Raw(t)}'.");
            return new Token(TokenKind.Punctuation, punctuation, new TextSpan(lastEnd, 0));
        }

        private void SkipTo(string punctuation)
        {
            while (Peek().Kind != TokenKind.EndOfInput && !Peek().Is(punctuation))
            {
                index++;
            }
        }

        /// <summary>
        /// <c>f(a, b,)</c>, <c>fn(a,) =&gt;</c>, <c>[1, 2,]</c>, <c>{ a: 1, }</c> on one line: a trailing comma only follows the
        /// last item of a list written one per line, so before its closing bracket on the same line it is an error.
        /// </summary>
        private void TrailingComma(Token comma, string closing)
        {
            // The error runs to the bracket, so the caret after a space (fn(a, ‸)) is on it and its fix takes the space too.
            if (Peek().Is(closing) && lexer.Text.IndexOf('\n', comma.Span.End, Peek().Span.Start - comma.Span.End) < 0)
                CommaError(TextSpan.FromBounds(comma.Span.Start, Peek().Span.Start), Commas.Trailing);
        }

        /// <summary>A comma out of place: the error comes with a fix that removes it.</summary>
        private void CommaError(TextSpan span, string message)
        {
            if (errors.Count == 0) errors.Add(new SyntaxError(span, message) { RemovesText = true });
        }

        private void Error(TextSpan span, Wording message, string code = DiagnosticCodes.ExpressionSyntax)
        {
            if (errors.Count == 0)
            {
                errors.Add(SplitOperator(span) ?? ForeignOperator(span) ?? Increment(span)
                    ?? (UnknownUnit(span) is string unit ? new SyntaxError(span, unit) : null) ?? new SyntaxError(span, message, code));
            }
        }

        /// <summary>
        /// An operator from C#, JavaScript or Python that KScript writes another way: <c>^</c> (power is <c>**</c>),
        /// <c>&amp;</c> and a lone <c>|</c> (<c>and</c>, <c>or</c>, or <c>->bits()</c>), <c>&lt;&lt;</c> and <c>&gt;&gt;</c>
        /// (<c>->bits(shift:)</c>). The error names what to write, with a fix where one word replaces it. Null for anything else.
        /// </summary>
        private SyntaxError ForeignOperator(TextSpan span)
        {
            string text = lexer.Text;
            int at = span.Start;
            if (at < 0 || at >= text.Length) return null;
            char Char(int i) => i >= 0 && i < text.Length ? text[i] : '\0';
            string Spaced(string word) => (Char(at - 1) is ' ' or '\t' ? string.Empty : " ") + word + (Char(at + 1) is ' ' or '\t' ? string.Empty : " ");
            switch (text[at])
            {
                case '^':
                    return new SyntaxError(new TextSpan(at, 1), "'^' isn't power in KScript. Use **, as in 2 ** 10 (1024). For the bits only one side has, use $a->bits(xor: $b).")
                    {
                        Fix = new SyntaxFix("Change to **", "**"),
                    };
                case '&' when Char(at + 1) != '&' && Char(at - 1) != '&':
                    return new SyntaxError(new TextSpan(at, 1), "'&' isn't an operator in KScript. Join two conditions with and, or keep the bits both numbers have with $a->bits(and: $b).")
                    {
                        Fix = new SyntaxFix("Change to and", Spaced("and")),
                    };
                case '|' when Char(at + 1) is not ('|' or '>') && Char(at - 1) != '|':
                    return new SyntaxError(new TextSpan(at, 1), "'|' isn't an operator between two values. Join two conditions with or, or keep the bits either number has with $a->bits(or: $b).")
                    {
                        Fix = new SyntaxFix("Change to or", Spaced("or")),
                    };
                case '+' or '-' when (Char(at - 1) == text[at] || Char(at + 1) == text[at]) && IncrementTarget(text, Char(at - 1) == text[at] ? at - 1 : at) is string target:
                {
                    // $count++ from C# or JavaScript: KScript adds one with +=.
                    int start = Char(at - 1) == text[at] ? at - 1 : at;
                    string op = text[at] == '+' ? "+=" : "-=";
                    return new SyntaxError(new TextSpan(start, 2), $"KScript has no {text[at]}{text[at]}. Write {target} {op} 1.")
                    {
                        Fix = new SyntaxFix($"Change to {target} {op} 1", $" {op} 1"),
                    };
                }
                case '<' or '>' when Char(at - 1) == text[at] || Char(at + 1) == text[at]:
                {
                    int start = Char(at - 1) == text[at] ? at - 1 : at;
                    string shift = text[at] == '<' ? "2" : "-2";
                    string way = text[at] == '<' ? "left" : "right";
                    return new SyntaxError(new TextSpan(start, 2), $"'{text[at]}{text[at]}' isn't an operator in KScript. Move the bits {way} with $a->bits(shift: {shift}).");
                }
                default:
                    return null;
            }
        }

        /// <summary>
        /// <c>5q</c>: a number with letters straight after it that aren't a unit, so neither a number nor a length of time.
        /// The message for the letters, or null.
        /// </summary>
        private string UnknownUnit(TextSpan span)
        {
            string text = lexer.Text;
            int at = span.Start;
            if (at <= 0 || at >= text.Length || !char.IsLetter(text[at]) || !char.IsDigit(text[at - 1])) return null;
            int start = at;
            while (start > 0 && (char.IsDigit(text[start - 1]) || text[start - 1] == '.' || char.IsLetter(text[start - 1]))) start--;
            if (!char.IsDigit(text[start])) return null;
            int end = at;
            while (end < text.Length && Lexer.IsIdentChar(text[end])) end++;
            string written = text.Substring(start, end - start);
            return $"{written} isn't a number or a length of time: a length of time ends in its unit, one of {string.Join(", ", Lexicon.DurationUnitWords)} (30s, 1h30m, 5y10mo).";
        }

        /// <summary><c>$count++</c> at the end of a statement: the error at its end is about the <c>++</c> before it.</summary>
        private SyntaxError Increment(TextSpan span)
        {
            string text = lexer.Text;
            int p = Math.Min(span.Start, text.Length) - 1;
            while (p >= 0 && text[p] is ' ' or '\t') p--;
            return p >= 1 && text[p] is '+' or '-' && text[p - 1] == text[p] ? ForeignOperator(new TextSpan(p, 1)) : null;
        }

        /// <summary>The <c>$count</c> written straight before <c>++</c> or <c>--</c> at <paramref name="at"/>, or null.</summary>
        private static string IncrementTarget(string text, int at)
        {
            int start = at;
            while (start > 0 && Lexer.IsIdentChar(text[start - 1])) start--;
            if (start == at || start == 0 || text[start - 1] != '$') return null;
            int end = at + 2;
            while (end < text.Length && text[end] is ' ' or '\t') end++;
            return end >= text.Length || text[end] is '\n' or '\r' or ';' or '}' ? text.Substring(start - 1, at - start + 1) : null;
        }

        /// <summary>
        /// <c>2 * * 10</c>, <c>1 &lt; = 2</c>: a space splits one operator into two that never follow each other. The
        /// error, at either half, names the operator and comes with a fix that removes the space.
        /// </summary>
        private SyntaxError SplitOperator(TextSpan span)
        {
            int at = buffer.FindIndex(t => t.Span.Start == span.Start && t.Kind == TokenKind.Punctuation);
            if (at < 0) return null;
            foreach (int first in new[] { at - 1, at })
            {
                if (first < 0) continue;
                while (buffer.Count <= first + 1 && buffer[^1].Kind != TokenKind.EndOfInput) buffer.Add(lexer.Next());
                if (first + 1 >= buffer.Count) continue;
                Token a = buffer[first], b = buffer[first + 1];
                if (a.Kind != TokenKind.Punctuation || b.Kind != TokenKind.Punctuation || b.Span.Start <= a.Span.End) continue;
                string gap = lexer.Text.Substring(a.Span.End, b.Span.Start - a.Span.End);
                if (gap.Any(c => c != ' ' && c != '\t')) continue;
                string joined = OperatorTable.Joined(a.Text, b.Text);
                if (joined == null) continue;
                return new SyntaxError(TextSpan.FromBounds(a.Span.Start, b.Span.End), $"Write '{joined}' without the space inside it.")
                {
                    Fix = new SyntaxFix("Remove the space", joined),
                };
            }
            return null;
        }

        #endregion
    }
}

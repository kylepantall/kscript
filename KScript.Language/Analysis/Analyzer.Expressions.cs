using KScript.Metadata;
using System.Globalization;
using KScript.Language.Catalog;
using KScript.Runtime;
using KScript.Syntax.Markup;
using KScript.Syntax;
using KScript.Syntax.Grammar;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        private enum ExprContext
        {
            Value,
            Argument,
        }


        #region Checking

        private void AnalyzeExpr(ExprNode node, ExpressionRegion region, Scope scope, ExprContext context)
        {
            switch (node)
            {
                case null:
                case ErrorNode _:
                    return;

                case IdentifierNode or BinaryNode when CheckMoneyLiteral(node, region, scope):
                    return;

                case BinaryNode or MemberNode when TryCompoundPatternLiteral(node, region, scope):
                    // my-post, api.corp.com, 1.4.2: words a pattern type reads.
                    return;

                case LiteralNode literal:
                    if (literal.Template != null)
                    {
                        // Each interpolation part is a value of its own.
                        foreach (TemplateSegment part in literal.Template.Expressions.Where(p => p.Node != null))
                        {
                            if (literal.Kind == LiteralKind.String)
                                CheckQuotedInterpolation(region, part);
                            AnalyzeExpr(part.Node, region, scope, ExprContext.Value);
                            CheckFunctionIsCalled(part.Node, region);
                        }
                        return;
                    }
                    if (literal.FenceTag == null) CheckTextIsNotATemplate(literal, region, scope);
                    // A ```csv block is a csv value, so a line that doesn't read is an error where it is written, as the run says.
                    if (StringBlock.ValueType(literal.FenceTag) == KType.Csv && KScript.Runtime.Csv.Problem(literal.Value, out int csvLine) is string csv)
                        Report(FenceLine(region.Source.ToSource(literal.Span), csvLine), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, $"This ```csv block isn't csv: {csv}.");
                    if (literal.Kind == LiteralKind.String && literal.FenceTag == null && region.Kind != RegionKind.Template) CheckPlainTextQuotes(region.Source.ToSource(literal.Span));
                    return;

                case CastNode cast:
                {
                    int offset = region.Source.ToSource(cast.Value.Span.Start);
                    string raw = cast.Value is IdentifierNode word && IsUnboundLiteralWord(word.Name, scope, offset)
                        && RawTextKindOf(cast.TypeName, scope, offset) != null && TypeNamed(cast.TypeName, offset) != null ? word.Name : null;
                    if (raw == null) AnalyzeExpr(cast.Value, region, scope, ExprContext.Value);
                    if (cast.TypeName.Length == 0)
                    {
                        return;
                    }
                    if (cast.TypeName.Contains('(') && KScript.Runtime.TypeRef.Parse(cast.TypeName) == null)
                    {
                        Report(region.Source.ToSource(cast.TypeSpan), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                            $"'{cast.TypeName}' isn't a valid cast type. Type options take literal values.");
                        return;
                    }
                    TextSpan nameSpan = region.Source.ToSource(new TextSpan(cast.TypeSpan.Start, TypeBase(cast.TypeName).Length));
                    if (CheckTypeText(cast.TypeName, nameSpan, nameSpan.Start, scope))
                    {
                        if (raw != null)
                        {
                            CheckLiteralFits(raw, cast.TypeName, region.Source.ToSource(cast.Value.Span), scope, offset);
                        }
                        else
                        {
                            CheckTypedLiteral(cast.Value, cast.TypeName, region.Source, scope, nameSpan.Start);
                        }
                    }
                    return;
                }

                case VariableNode v:
                {
                    TextSpan span = VariableNameSpan(v, region);
                    Symbol read = ReferenceVariable(v.Name, span, scope, isWrite: false, mustBeMutable: false, offset: span.Start);
                    CheckTypeIsBare(read, span);
                    CheckOwnFieldRead(v, read, region);
                    return;
                }

                case IdentifierNode id:
                    AnalyzeBareIdentifier(id, region, scope, context);
                    return;

                case CommandCallNode c:
                    AnalyzeCommand(c, region, scope, piped: 0);
                    FlushBare(c.Arguments, region, scope);
                    return;

                case MethodCallNode m:
                {
                    AnalyzeExpr(m.Target, region, scope, ExprContext.Value);
                    TypeShape receiver = Infer(m.Target, region);
                    NoteListItemArguments(m, receiver, region);
                    AnalyzeArguments(m.Arguments, region, scope, LambdaParameterShapes(m.Name, receiver, m.Arguments, region));
                    if (CheckRetiredConstructor(m, receiver, region))
                    {
                        FlushBare(m.Arguments, region, scope);
                        return;
                    }
                    TypeShape outerReceiver = methodReceiver;
                    methodReceiver = receiver;
                    CheckMethod(m.Name, region.Source.ToSource(m.NameSpan), receiver, m.ArgumentList == null ? -1 : m.Arguments.Count, pipe: false, m.Arguments, region);
                    if (!TakesNull(m.Name)) CheckMaybeNull(m.Target, $"->{m.Name}()", region);
                    CheckMadeAlone(m, receiver, region);
                    methodReceiver = outerReceiver;
                    CheckShapesCall(m, receiver, region);
                    CheckMaskForRegex(m, receiver, region);
                    NoteConversionPackages(m, receiver);
                    if (m.Name == "call" && receiver.Type == KType.Fn && receiver.Arity >= 0 && m.Arguments.All(a => a.Name == null) && m.Arguments.Count > receiver.Arity)
                    {
                        // $f->call(1, 2) for fn(a) => ...: the run stops, because the 2 has nowhere to go.
                        Report(region.Source.ToSource(m.Arguments[receiver.Arity].Value.Span), DiagnosticSeverity.Error, DiagnosticCodes.ArgumentCount,
                            KScript.Runtime.Lambda.TooManyArguments("This fn", receiver.Arity, m.Arguments.Count));
                    }
                    CheckPrivate(receiver, m.Name, method: true, region.Source.ToSource(m.NameSpan), region);
                    if (m.Name == "sql" && receiver.Type == KType.Database)
                    {
                        CheckSqlTextIsNotFilledIn(m.Arguments, region);
                        ReferenceSqlValues(m.Arguments, region, scope);
                    }
                    FlushBare(m.Arguments, region, scope);
                    ForgetBareWordsOfRetiredCall(region.Source.ToSource(m.NameSpan), m.Arguments, region);
                    return;
                }

                case CallNode call:
                    NoteMaskSymbols(call, region);
                    AnalyzeCall(call, region, scope);
                    FlushBare(call.Arguments, region, scope);
                    return;

                case MemberNode member:
                    if (member.Target is IdentifierNode alias && scope.Lookup(alias.Name, region.Source.ToSource(alias.Span.Start)) is Symbol s && s.Kind == SymbolKind.Import)
                    {
                        result.References.Add(new SymbolReference(s, region.Source.ToSource(alias.Span), false, false));
                        TextSpan memberSpan = region.Source.ToSource(member.NameSpan);
                        if (ReferenceMember(s, member.Name, memberSpan) == null && s.Shape.Fields.Count > 0 && member.Name.Length > 0 && !s.Shape.Fields.ContainsKey(member.Name))
                        {
                            Report(memberSpan, DiagnosticSeverity.Error, DiagnosticCodes.UndefinedFunction, $"The import '{alias.Name}' has no '{member.Name}'.",
                                SuggestFix(memberSpan, member.Name, s.Shape.Fields.Keys, n => n));
                        }
                    }
                    else
                    {
                        AnalyzeExpr(member.Target, region, scope, ExprContext.Value);
                        CheckThisMember(member, region, scope);
                        if (!CheckNeighbour(Infer(member.Target, region), member, region, scope)) CheckField(member, region);
                        if (!member.NullSafe && member.Name.Length > 0) CheckMaybeNull(member.Target, "." + member.Name, region);
                        CheckPrivate(Infer(member.Target, region), member.Name, method: false, region.Source.ToSource(member.NameSpan), region);
                    }
                    return;

                case IndexNode index:
                    AnalyzeExpr(index.Target, region, scope, ExprContext.Value);
                    AnalyzeExpr(index.Index, region, scope, ExprContext.Value);
                    CheckIndexable(index, region);
                    return;

                case PipeNode pipe:
                    AnalyzeExpr(pipe.Left, region, scope, ExprContext.Value);
                    AnalyzePipeTarget(pipe, region, scope);
                    return;

                case ThrowNode thrown:
                    // _ => throw Validation "...": the type is checked as the throw statement's is.
                    if (thrown.ErrorType != null) CheckErrorTypeName(thrown.ErrorType, region.Source.ToSource(thrown.ErrorTypeSpan), scope);
                    if (thrown.Message != null)
                    {
                        // A throw's message is in double quotes whether or not it fills anything in, as the statement's is.
                        plainQuoteReports.Add(region.Source.ToSource(thrown.Message.Span).Start);
                        AnalyzeExpr(thrown.Message, region, scope, ExprContext.Value);
                    }
                    if (thrown.Value != null) AnalyzeExpr(thrown.Value, region, scope, ExprContext.Value);
                    return;

                case CatchExpressionNode attempt:
                {
                    AnalyzeExpr(attempt.Protected, region, scope, ExprContext.Value);
                    if (attempt.ErrorType is string type)
                    {
                        TextSpan typeSpan = region.Source.ToSource(attempt.ErrorTypeSpan);
                        if (!ReferenceErrorType(type, typeSpan, scope))
                            Report(typeSpan, DiagnosticSeverity.Warning, DiagnosticCodes.UnknownErrorType, $"Unknown error type '{type}'.");
                    }
                    if (attempt.Fallback != null)
                    {
                        TextSpan range = region.Source.ToSource(attempt.Fallback.Span);
                        Scope handler = new Scope(scope, range);
                        TextSpan binding = attempt.BindingSpan.Length > 0 ? region.Source.ToSource(attempt.BindingSpan) : new TextSpan(range.Start, 0);
                        TypeShape error = scope.Lookup(attempt.ErrorType ?? string.Empty, range.Start)?.Shape.Instance ?? ErrorShape();
                        handler.Declare(NewVariable(attempt.Binding, binding, region.Element, SymbolKind.BuiltIn, error), range.Start);
                        AnalyzeExpr(attempt.Fallback, region, handler, ExprContext.Value);
                    }
                    return;
                }

                case LambdaNode { DotName: not null } dot:
                    AnalyzeDot(dot, region, scope);
                    return;

                case LambdaNode lambda when NormalizerInput(lambda, region) is TypeShape input:
                    AnalyzeLambda(lambda, region, scope, new[] { input });
                    if (lambda.Parameters.Count != 1)
                    {
                        Report(region.Source.ToSource(lambda.Span), DiagnosticSeverity.Error, DiagnosticCodes.ArgumentCount,
                            region.Attribute?.Name == KScript.Metadata.TypeFactory.Rule ? KScript.Metadata.TypeFactory.Arity
                            : region.Element?.Name == KScript.Metadata.ComputedValues.Rule ? KScript.Metadata.ComputedValues.Arity : CodeArguments.NormalizerArity);
                    }
                    return;

                case TryEachNode tryEach:
                    AnalyzeExpr(tryEach.Subject, region, scope, ExprContext.Value);
                    foreach (ExprNode item in tryEach.Items) AnalyzeExpr(item, region, scope, ExprContext.Value);
                    if (tryEach.Fallback != null) AnalyzeExpr(tryEach.Fallback, region, scope, ExprContext.Value);
                    return;

                case LambdaNode lambda:
                    AnalyzeLambda(lambda, region, scope);
                    return;

                case BinaryNode { Operator: "/" or "%" or "%%" or "~/", Right: LiteralNode { Kind: LiteralKind.Number } zero } divide
                    when double.TryParse(zero.Value.Replace("_", string.Empty), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double divisor) && divisor == 0 && !ForTheError(region):
                {
                    // 1 / 0 written out: the run always stops on it, in these words.
                    AnalyzeExpr(divide.Left, region, scope, ExprContext.Value);
                    string written = region.Source.Value.Substring(divide.Span.Start, divide.Span.Length);
                    Report(region.Source.ToSource(zero.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                        $"Division by zero in '{written}'.");
                    return;
                }

                case BinaryNode { Operator: "." } dots when DottedNumbers(dots):
                {
                    // 1.2.3 where no type reads text (an ip or a semver takes it as written): the run stops on it.
                    string written = region.Source.Value.Substring(dots.Span.Start, dots.Span.Length);
                    Report(region.Source.ToSource(dots.Span), DiagnosticSeverity.Error, DiagnosticCodes.ExpressionSyntax,
                        Interpreter.DottedNumberMessage(written),
                        new List<QuickFix> { new QuickFix($"Quote as '{written}'", new TextChange(region.Source.ToSource(dots.Span), "'" + written + "'")) });
                    return;
                }

                case BinaryNode { Operator: "==" or "!=" or "===" or "!==" } compare
                    when HandleSide(compare.Left, compare.Right, region, scope) is CommandCallNode handle:
                {
                    // $user.handle == @kyle: next to a handle, an @name that isn't a function is a handle.
                    AnalyzeExpr(handle == compare.Right ? compare.Left : compare.Right, region, scope, ExprContext.Value);
                    CheckLiteralFits("@" + handle.Name, "handle", region.Source.ToSource(handle.Span), null, 0);
                    return;
                }

                case BinaryNode { Operator: "==" or "!=" or "===" or "!==" } equality:
                    AnalyzeExpr(equality.Left, region, scope, ExprContext.Value);
                    AnalyzeExpr(equality.Right, region, scope, ExprContext.Value);
                    CheckEqualityKinds(equality, region);
                    return;

                case BinaryNode unquoted when OperatorTable.IsArithmetic(unquoted.Operator) && UnquotedWords(unquoted, region, scope) is List<IdentifierNode> words:
                    ReportUnquotedText(unquoted, words, region);
                    return;

                case BinaryNode arithmetic when OperatorTable.IsArithmetic(arithmetic.Operator):
                    AnalyzeExpr(arithmetic.Left, region, scope, ExprContext.Value);
                    AnalyzeExpr(arithmetic.Right, region, scope, ExprContext.Value);
                    CheckArithmetic(arithmetic, region);
                    CheckWrapAround(arithmetic, region);
                    return;

                case UnaryNode { Operator: "-", Operand: BinaryNode { Operator: "**" } power } minus:
                    AnalyzeExpr(power, region, scope, ExprContext.Value);
                    CheckMinusBeforePower(minus, power, region);
                    return;

                case BinaryNode { Operator: "<" or "<=" or ">" or ">=" } comparison:
                    AnalyzeExpr(comparison.Left, region, scope, ExprContext.Value);
                    AnalyzeExpr(comparison.Right, region, scope, ExprContext.Value);
                    CheckNativeOrdering(comparison, region);
                    return;

                case RangeNode range:
                    foreach (ExprNode part in range.Children.Where(c => c != null))
                    {
                        AnalyzeExpr(part, region, scope, ExprContext.Value);
                    }
                    return;

                case ChainNode chain:
                    // 0 <= $score < 100: each value once, then each comparison as if written on its own.
                    foreach (ExprNode operand in chain.Operands)
                    {
                        AnalyzeExpr(operand, region, scope, ExprContext.Value);
                    }
                    foreach (BinaryNode link in chain.Links)
                    {
                        CheckNativeOrdering(link, region);
                    }
                    return;

                case MatchNode match:
                {
                    // As in a match statement, $it is the value being matched.
                    AnalyzeExpr(match.Subject, region, scope, ExprContext.Value);
                    TextSpan matchSpan = region.Source.ToSource(match.Span);
                    Scope arms = new Scope(scope, matchSpan);
                    Symbol it = new Symbol { Name = "it", Kind = SymbolKind.BuiltIn, Description = "The value being matched." };
                    result.Symbols.Add(it);
                    arms.Declare(it, matchSpan.Start);
                    foreach (ExprNode child in match.Children)
                    {
                        if (!ReferenceEquals(child, match.Subject)) AnalyzeExpr(child, region, arms, ExprContext.Value);
                    }
                    CheckMatchArmChoices(match, region);
                    return;
                }

                case FunctionBlockNode armBlock:
                    // _ => { statements }: a match arm's block sees $it and the variables around the match.
                    AnalyzeFunctionBlock(armBlock, region, scope);
                    return;

                default:
                    foreach (ExprNode child in node.Children)
                    {
                        AnalyzeExpr(child, region, scope, ExprContext.Value);
                    }
                    return;
            }
        }

        /// <summary>
        /// <c>match $post.status { 'drat' =&gt; ... }</c>: an arm's text matches a value that can only be some words (an
        /// enum, a word union) only when it is one of them. Completion offers the words where an arm's text goes.
        /// </summary>
        private void CheckMatchArmChoices(MatchNode match, ExpressionRegion region)
        {
            if (match.Subject == null || Infer(match.Subject, region) is not { ValueChoices: { Count: > 0 } choices } shape) return;
            foreach (LambdaNode dot in match.Arms.SelectMany(a => a.Patterns).OfType<LambdaNode>()) ClaimDot(dot, shape, region);
            string written = region.Source.Value.Substring(match.Subject.Span.Start, match.Subject.Span.Length).Trim();
            foreach (LiteralNode text in match.Arms.SelectMany(a => a.Patterns).OfType<LiteralNode>().Where(l => l.Kind == LiteralKind.String && l.Template == null))
            {
                TextSpan span = region.Source.ToSource(text.Span);
                result.ExpectedTypes.Add(new ExpectedType(span, shape.Display(), choices, shape));
                if (choices.Contains(text.Value, StringComparer.Ordinal)) continue;
                string close = Spelling.Closest(text.Value, choices);
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidTypedValue,
                    $"'{text.Value}' isn't one of {written}'s values, so this arm never matches. Use one of: {string.Join(", ", choices)}."
                    + (close != null ? $" Did you mean {close}?" : string.Empty),
                    close == null ? null : new[] { new QuickFix($"Change to {close}", new TextChange(span, $"'{close}'")) });
            }
        }

        /// <summary>The receiver of the method call being checked, so a function filling ->combinations()' picks fits its callback.</summary>
        private TypeShape methodReceiver;

        /// <summary>True when each item of <paramref name="receiver"/> is a pick that fills a function with this many parameters.</summary>
        private static bool FillsPicks(TypeShape receiver, int parameters) =>
            parameters >= 2 && (receiver.Picks == parameters || receiver.Picks == -1);

        /// <summary>
        /// The shapes of a lambda's parameters when it is passed to a list method: in
        /// <c>$people-&gt;filter(fn(p) =&gt; $p.age &gt; 18)</c>, $p is one of $people's items, so $p. completes its fields.
        /// </summary>
        private TypeShape[] LambdaParameterShapes(string method, TypeShape receiver, IReadOnlyList<ArgumentNode> args = null, ExpressionRegion region = null)
        {
            // User->where(fn(u) => u.age >= 18): u is one of the model's records.
            if (method is "where" or "or_where" or "where_not" && DataColumns.RecordOf(receiver) is TypeShape record)
            {
                return new[] { record };
            }
            if (receiver.Type is not (KType.List or KType.Map or KType.Number)) return null;
            // The method's callback says what each parameter is given: fn(total, item), fn(value, key?), fn(i).
            Signature callback = LanguageCatalog.Default.MethodsFor(receiver.Type)
                .Where(c => c.Name == method)
                .SelectMany(c => c.Signatures).SelectMany(s => s.Parameters)
                .Select(p => p.FunctionSignature).FirstOrDefault(f => f != null && f.IsCallback);
            TypeShape item = receiver.Element is { Type: not KType.Any } element ? element : TypeShape.Unknown;
            // ->combinations(2)->count_of(fn(left, right) => ...): a pair fills both parameters, each one of the picked items.
            if (args?.FirstOrDefault(a => a.Name == null)?.Value is LambdaNode lambda && FillsPicks(receiver, lambda.Parameters.Count))
            {
                TypeShape picked = item.Element is { Type: not KType.Any } one ? one : TypeShape.Unknown;
                return picked.Type == KType.Any ? null : Enumerable.Repeat(picked, lambda.Parameters.Count).ToArray();
            }
            // A method whose argument is a value or a function (->index_of(fn(t) => ...), ->count_of(...)): the function gets an item.
            if (callback == null) return receiver.Type == KType.List && item.Type != KType.Any ? new[] { item } : null;
            TypeShape initial = null;
            if (args != null && region != null && method is "reduce" or "scan")
            {
                ArgumentNode given = args.FirstOrDefault(a => a.Name == "initial") ?? args.Where(a => a.Name == null).Skip(1).FirstOrDefault();
                if (given?.Value != null) initial = Infer(given.Value, region);
            }
            TypeShape[] shapes = callback.Parameters.Select(p => p.Name switch
            {
                "item" or "a" or "b" => item,
                "value" => item,
                "index" or "i" => new TypeShape(KType.Number),
                "key" => new TypeShape(KType.String),
                // The running total starts as initial, or as the first item when there's no initial.
                "total" => initial is { Type: not KType.Any } start ? start : item,
                _ => TypeShape.Unknown,
            }).ToArray();
            return shapes.All(s => s.Type == KType.Any) ? null : shapes;
        }

        /// <summary>@view('post'): a view the project's views folder doesn't have, named with the closest one.</summary>
        private void CheckViewName(IReadOnlyList<ArgumentNode> arguments, ExpressionRegion region, TextSpan callSpan)
        {
            if (!result.ReadsDisk || directory == null || ProjectUsage.ProjectRoot(directory, files) is not string root
                || ViewInputs.ViewNames(root, files) is not List<string> views)
            {
                return;
            }
            string source = result.Source.Text;
            int open = callSpan.End;
            while (open < source.Length && source[open] is ' ' or '\t') open++;
            if (arguments.Count == 0 && open < source.Length && source[open] == '(')
            {
                // @view(‸): the name goes here, so completion offers the views (quoted) before anything is typed.
                int at = open + 1;
                result.ExpectedTypes.Add(new ExpectedType(new TextSpan(at, 0), "view", views.Select(v => "'" + v + "'").ToList()));
                return;
            }
            if (arguments.FirstOrDefault(a => a.Name is null or "name")?.Value is not LiteralNode { Kind: LiteralKind.String, Template: null } literal) return;
            TextSpan span = region.Source.ToSource(literal.Span);
            // The views are the values the name takes, so completion offers them.
            result.ExpectedTypes.Add(new ExpectedType(span, "view", views));
            if (literal.Value.Length == 0 || ViewInputs.ViewExists(root, literal.Value, files)) return;
            string close = Spelling.Closest(literal.Value, views);
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidArgumentValue,
                $"There's no view '{literal.Value}' in the views folder." + (close != null ? $" Did you mean {close}?" : views.Count > 0 ? $" Its views are: {string.Join(", ", views.Take(10))}." : string.Empty),
                close == null ? null : new[] { new QuickFix($"Change to {close}", new TextChange(span, "'" + close + "'")) });
        }

        /// <summary>
        /// <c>@env('‸')</c>: the names the project's .env files set, so completion offers them. A name they don't set
        /// isn't an error: the machine's environment may set it.
        /// </summary>
        private void NoteEnvNames(IReadOnlyList<ArgumentNode> arguments, ExpressionRegion region, TextSpan callSpan)
        {
            if (!result.ReadsDisk || directory == null || ProjectUsage.ProjectRoot(directory, files) is not string root) return;
            var names = new List<string>();
            foreach (string file in files.ListFiles(root, ".env*").OrderBy(f => f, StringComparer.Ordinal))
            {
                string text;
                try { text = files.ReadText(file); }
                catch (IOException) { continue; }
                foreach (string line in (text ?? string.Empty).Split('\n'))
                {
                    string t = line.Trim();
                    if (t.StartsWith("export ", StringComparison.Ordinal)) t = t.Substring(7).TrimStart();
                    int eq = t.IndexOf('=');
                    if (t.Length == 0 || t[0] == '#' || eq <= 0) continue;
                    string name = t.Substring(0, eq).Trim();
                    if (name.All(c => char.IsLetterOrDigit(c) || c == '_') && !names.Contains(name)) names.Add(name);
                }
            }
            if (names.Count == 0) return;
            string source = result.Source.Text;
            int open = callSpan.End;
            while (open < source.Length && source[open] is ' ' or '\t') open++;
            if (arguments.Count == 0 && open < source.Length && source[open] == '(')
                result.ExpectedTypes.Add(new ExpectedType(new TextSpan(open + 1, 0), "env", names.Select(n => "'" + n + "'").ToList()));
            else if (arguments.FirstOrDefault(a => a.Name is null or "name")?.Value is LiteralNode { Kind: LiteralKind.String, Template: null } literal)
                result.ExpectedTypes.Add(new ExpectedType(region.Source.ToSource(literal.Span), "env", names));
        }

        /// <summary>
        /// <c>$tags->push({ ‸ })</c>: an item given to a typed list's method is one of its items, so the expected-type
        /// map gets the item type (and completion offers a Tag's keys).
        /// </summary>
        private void NoteListItemArguments(MethodCallNode m, TypeShape receiver, ExpressionRegion region)
        {
            if (receiver.Type != KType.List || receiver.Element is not { Type: not KType.Any } item
                || m.Name is not ("push" or "prepend" or "contains" or "index_of" or "remove")) return;
            foreach (ArgumentNode a in m.Arguments.Where(a => a.Name == null && a.Value != null))
                result.ExpectedTypes.Add(new ExpectedType(region.Source.ToSource(a.Value.Span), item.Display(), item.ValueChoices, item));
        }

        private void AnalyzeArguments(IEnumerable<ArgumentNode> args, ExpressionRegion region, Scope scope, TypeShape[] lambdaParameters = null)
        {
            // What a command does with its text is its own business (@sql binds { } itself), so arguments aren't warned about.
            argumentTexts.UnionWith(args.Select(a => a.Value).OfType<LiteralNode>());
            foreach (ArgumentNode arg in args)
            {
                if (arg.Value is BinaryNode && CheckMoneyLiteral(arg.Value, region, scope)) continue;
                if (BareWord(arg) is (_, false, IdentifierNode typeNode) && (ReferenceDeclaredType(typeNode, region, scope) || ReferenceBareErrorType(typeNode, region, scope)))
                {
                    continue;
                }
                if (BareWord(arg) is var (word, _, node) && scope.Lookup(word, region.Source.ToSource(node.Span.Start))?.Kind != SymbolKind.Import)
                {
                    pendingBare.Add(arg);
                    continue;
                }
                if (arg.Value is BinaryNode && KScript.Runtime.Interpreter.IsRawWord(arg.Value, "word", null, null)
                    && arg.Value.DescendantsAndSelf().OfType<IdentifierNode>().All(i => scope.Lookup(i.Name, region.Source.ToSource(i.Span.Start)) == null))
                {
                    // dd-MM-yyyy, light-blue, 1.4.2: words for a parameter whose type reads text, or else names to report.
                    pendingRaw.Add(arg);
                    continue;
                }
                if (arg.Value is MemberNode { DottedName: not null } field && !(MoneyLiterals.AmountReceiverName(field) is string receiver
                    && IsUnboundLiteralWord(receiver, scope, region.Source.ToSource(field.Span.Start))))
                {
                    // posts.tags: names for a method that reads them (->with), otherwise checked as an expression.
                    pendingBare.Add(arg);
                    continue;
                }
                if (IsUnknownReference(arg.Value, scope, region))
                {
                    pendingHandles.Add(arg);
                    continue;
                }
                if (arg.Value is ListNode list && list.Items.Any(i => i is IdentifierNode))
                {
                    // [large, small]: bare words mean something only if the parameter is a list of an enum.
                    var bare = new List<IdentifierNode>();
                    foreach (ExprNode item in list.Items)
                    {
                        if (item is IdentifierNode id && id.Name != "_" && scope.Lookup(id.Name, region.Source.ToSource(id.Span.Start)) is not { Kind: SymbolKind.Import }
                            && !ReferenceDeclaredType(id, region, scope))
                        {
                            bare.Add(id);
                            continue;
                        }
                        AnalyzeExpr(item, region, scope, ExprContext.Value);
                    }
                    if (bare.Count > 0)
                    {
                        pendingBareItems[arg] = bare;
                    }
                    continue;
                }
                if (lambdaParameters == null && arg.Value is LambdaNode { DotName: not null } dot)
                {
                    // @paint(color: .red): what .red is waits for the call to say what the parameter is.
                    pendingDots[arg] = (dot, scope);
                    continue;
                }
                if (lambdaParameters != null && arg.Value is LambdaNode lambda)
                {
                    // ->map(.name): each item's field.
                    if (lambda.DotName != null && lambdaParameters.Length > 0)
                        result.DotSlots[region.Source.ToSource(lambda.Span.Start)] = new DotSlot(null, null, lambdaParameters[0], Item: true);
                    AnalyzeLambda(lambda, region, scope, lambdaParameters);
                    continue;
                }
                AnalyzeExpr(arg.Value, region, scope, ExprContext.Argument);
            }
        }

        /// <summary>
        /// The bare words of arithmetic that is really unquoted text, such as <c>dd-MM-yyyy</c> or <c>a/b</c>: every
        /// part is a word or a number, and none of the words is a variable, function or type here. Null otherwise.
        /// </summary>
        /// <summary>1.2.3: numbers joined by dots, with no word among them.</summary>
        private static bool DottedNumbers(BinaryNode node) =>
            node.Left is LiteralNode { Kind: LiteralKind.Number } or BinaryNode { Operator: "." } && node.Right is LiteralNode { Kind: LiteralKind.Number }
            && (node.Left is not BinaryNode inner || DottedNumbers(inner));

        private List<IdentifierNode> UnquotedWords(BinaryNode node, ExpressionRegion region, Scope scope)
        {
            List<IdentifierNode> words = new List<IdentifierNode>();
            bool Collect(ExprNode n)
            {
                switch (n)
                {
                    case BinaryNode b when OperatorTable.IsArithmetic(b.Operator):
                        return Collect(b.Left) && Collect(b.Right);
                    case LiteralNode { Kind: LiteralKind.Number }:
                        return true;
                    case IdentifierNode id when id.Name != "_" && scope.Lookup(id.Name, region.Source.ToSource(id.Span.Start)) == null
                        && !TryPatternLiteral(id, region, scope, record: false):
                        words.Add(id);
                        return true;
                    default:
                        return false;
                }
            }
            return Collect(node) && words.Count > 0 ? words : null;
        }

        private bool CheckMoneyLiteral(ExprNode node, ExpressionRegion region, Scope scope, bool record = true)
        {
            if (!MoneyLiterals.TryRead(node, out string name, out string text)) return false;
            int offset = region.Source.ToSource(node.Span.Start);
            scope ??= result.ScopeAt(offset);
            if (!IsUnboundLiteralWord(name, scope, offset)) return false;
            if (!record) return true;
            int start = region.Source.Value.IndexOf(text, node.Span.Start, node.Span.Length, StringComparison.Ordinal);
            if (start < 0) return false;
            TextSpan literal = region.Source.ToSource(new TextSpan(start, text.Length));
            result.MoneyLiterals[region.Source.ToSource(node.Span)] = literal;
            CheckLiteralFits(text, "money", literal, scope, literal.Start);
            return true;
        }

        /// <summary>One problem for the whole of <c>dd-MM-yyyy</c>, with a fix that quotes it, instead of one per word.</summary>
        private void ReportUnquotedText(BinaryNode node, List<IdentifierNode> words, ExpressionRegion region)
        {
            TextSpan span = region.Source.ToSource(node.Span);
            string written = result.Source.Text.Substring(span.Start, span.Length);
            List<string> names = words.Select(w => w.Name).Distinct(StringComparer.Ordinal).ToList();
            string list = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
            List<QuickFix> fixes = new List<QuickFix> { new QuickFix($"Quote as '{written}'", new TextChange(span, "'" + written + "'")) };
            string message = $"{written} isn't a value: {list} {(names.Count == 1 ? "isn't a variable" : "aren't variables")}, so it can't be worked out. Text needs quotes ('{written}').";

            // _day = dd-MM-yyyy reads as a date pattern: offer the type for one when the language has it.
            bool datePattern = written.All(c => "dMyHhmsfaEtz-/.: ".IndexOf(c) >= 0);
            if (datePattern && KScript.Metadata.NativeTypes.Get("date_format") != null)
            {
                string text = result.Source.Text;
                int lineStart = span.Start == 0 ? 0 : text.LastIndexOf('\n', span.Start - 1) + 1;
                System.Text.RegularExpressions.Match assign = System.Text.RegularExpressions.Regex.Match(text.Substring(lineStart, span.Start - lineStart), @"^[ \t]*\$?([A-Za-z_]\w*)[ \t]*=[ \t]*$");
                if (IsCode && assign.Success)
                {
                    int nameEnd = lineStart + assign.Groups[1].Index + assign.Groups[1].Length;
                    fixes.Add(new QuickFix("Make it a date_format", new TextChange(new TextSpan(nameEnd, 0), ": date_format"), new TextChange(span, written)));
                }
                message += " For a date pattern, give the variable the date_format type.";
            }
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.BareIdentifier, message, fixes);
        }

        private void AnalyzeBareIdentifier(IdentifierNode id, ExpressionRegion region, Scope scope, ExprContext context, bool allowPattern = true)
        {
            if ((id.Name == "_" && context == ExprContext.Argument) || ReferenceDeclaredType(id, region, scope) || ReferenceBareErrorType(id, region, scope))
            {
                return;
            }

            TextSpan span = region.Source.ToSource(id.Span);
            // any in a mask's symbols ({ '.': any }) is the word for a cell that isn't part of the shape.
            if (id.Name is MaskContract.Any or MaskContract.Same && maskAnySpans.Contains(span)) return;
            Symbol symbol = scope.Lookup(id.Name, span.Start);
            if (symbol == null && allowPattern && TryPatternLiteral(id, region, scope)) return;
            List<QuickFix> fixes = new List<QuickFix>();
            string hint;
            if (symbol != null && symbol.Kind != SymbolKind.Function && symbol.Kind != SymbolKind.Import)
            {
                fixes.Add(new QuickFix($"Change to ${id.Name}", new TextChange(span, "$" + id.Name)));
                hint = $" Did you mean ${id.Name}?";
            }
            else if (symbol?.Kind == SymbolKind.Function)
            {
                fixes.Add(new QuickFix($"Change to @{id.Name}", new TextChange(span, "@" + id.Name)));
                hint = $" To pass the function, write @{id.Name}.";
            }
            else if (id.Name.EndsWith("[]", StringComparison.Ordinal))
            {
                // int[] is a list type: quoting it would make text, so it only belongs where a type is asked for.
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.BareIdentifier,
                    $"{id.Name} is a list type, not a value. A type goes where one is asked for, such as ->convert(from: json, as: {id.Name}).");
                return;
            }
            else
            {
                fixes.Add(new QuickFix($"Quote as '{id.Name}'", new TextChange(span, "'" + id.Name + "'")));
                if (char.IsUpper(id.Name[0]))
                {
                    // A capitalised word reads as a type, model, enum, error or job: one that isn't declared or imported here.
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UndefinedVariable,
                        $"No type named {id.Name} is declared or imported here." + (NestedElsewhere(id.Name) is { Length: > 0 } nested ? nested
                            : DeclaredElsewhere(id.Name) ?? $" Text needs quotes ('{id.Name}')."),
                        (NestedElsewhereFix(id.Name) ?? ImportTypeFixes(id.Name, span)).Concat(fixes).ToList());
                    return;
                }
                hint = $" Variables start with $ ($" + id.Name + "), and text needs quotes ('" + id.Name + "').";
            }
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.BareIdentifier, $"'{id.Name}' isn't a value." + hint, fixes);
        }

        private static readonly System.Text.RegularExpressions.Regex SqlVariable = new System.Text.RegularExpressions.Regex(@"\$([A-Za-z_][A-Za-z0-9_]*)");

        /// <summary>
        /// @sql("... where email = {$email}"): the { } parts are worked out when the query runs, so the variables in them
        /// are used.
        /// </summary>
        private void ReferenceSqlValues(IReadOnlyList<ArgumentNode> args, ExpressionRegion region, Scope scope)
        {
            if (args.Count == 0 || args[0].Name != null || args[0].Value is not LiteralNode { Kind: LiteralKind.String } literal)
            {
                return;
            }
            string text = literal.Value;
            int depth = 0;
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '{' && depth == 0 && i + 1 < text.Length && text[i + 1] == '{')
                {
                    i++;
                    continue;
                }
                if (text[i] == '{' && depth++ == 0)
                {
                    start = i + 1;
                }
                else if (text[i] == '}' && depth > 0 && --depth == 0)
                {
                    foreach (System.Text.RegularExpressions.Match match in SqlVariable.Matches(text.Substring(start, i - start)))
                    {
                        TextSpan span = region.Source.ToSource(literal.Span);
                        ReferenceVariable(match.Groups[1].Value, span, scope, isWrite: false, mustBeMutable: false, offset: span.Start);
                    }
                }
            }
        }

        /// <summary>
        /// The value a function written as a type's normalize, value or factory gets (<c>normalize: fn(text) =&gt; ...</c>,
        /// <c>value: fn(text) =&gt; ...</c>, <c>factory(label) =&gt; ...</c>): the type's base value (the checked value, for a
        /// type whose values read as what value: gives). Null for any other node.
        /// </summary>
        private TypeShape NormalizerInput(ExprNode node, ExpressionRegion region)
        {
            if (node != region.Parse?.Root) return null;
            if (region.Attribute?.Name == "value" && region.Element?.Parent is { } parent
                && (IsKScriptElementName(region.Element, "normalize") || region.Element.Name == KScript.Metadata.ComputedValues.Rule)
                && result.DeclaredTypes.TryGetValue(parent, out TypeShape refined))
                return refined.CheckedShape ?? refined.RefinementBase;
            return region.Attribute?.Name == KScript.Metadata.TypeFactory.Rule && region.Element != null
                && result.DeclaredTypes.TryGetValue(region.Element, out TypeShape made) ? made.CheckedShape ?? made.RefinementBase : null;
        }

        private void AnalyzeCommand(CommandCallNode c, ExpressionRegion region, Scope scope, int piped, ExprNode pipedValue = null)
        {
            AnalyzeArguments(c.Arguments, region, scope);
            TextSpan full = region.Source.ToSource(c.NameSpan);
            TextSpan nameSpan = TextSpan.FromBounds(full.Start + 1, full.End);
            TypeShape normalizerInput = c.ArgumentList == null ? NormalizerInput(c, region) : null;
            int count = normalizerInput != null ? 1 : c.ArgumentList == null && piped == 0 ? -1 : c.Arguments.Count + piped;

            Symbol fn = scope.Lookup(c.Name, nameSpan.Start, includeMethods: true);
            if (fn != null && fn.Kind == SymbolKind.Function)
            {
                result.References.Add(new SymbolReference(fn, nameSpan, false, false));
                ReportIfDeprecated(fn, nameSpan);
                if (piped == 0) CheckGenericCall(fn, c, region);
                if (count >= 0 && !(fn.SourcePath != null && fn.Parameters.Count == 0 && !result.ExternalDeclarations.ContainsKey(fn))
                    && !CheckNamedArguments($"@{fn.Name}()", c.Arguments, piped, SlotsOf(fn, scope), region, full))
                {
                    CheckFunctionArgumentCount(fn, count, full);
                }
                if (count >= 0)
                {
                    NoteCallArguments(fn, c.Arguments, normalizerInput ?? (pipedValue != null ? Infer(pipedValue, region) : null), region);
                }
                return;
            }

            int dot = c.Name.IndexOf('.');
            if (dot > 0)
            {
                AnalyzeAliasCommand(c, dot, nameSpan, scope, region, normalizerInput, count, piped, pipedValue);
                return;
            }

            CallableInfo command = catalog.GetCommand(c.Name);
            if (command != null)
            {
                RequirePackage(command.Package, full, $"@{command.Name}()", command: true);
                AnalyzeBuiltInCommand(command, c.Name, c.Arguments, count, piped, pipedValue, region, scope, nameSpan, full);
                return;
            }

            RetiredInfo retired = catalog.GetRetiredCommand(c.Name);
            if (retired != null)
            {
                Report(full, DiagnosticSeverity.Error, DiagnosticCodes.RetiredCommand, $"@{c.Name} was removed in KScript 2. {Wording.Prose(retired.Replacement)}");
                return;
            }

            if (ForeignCommandMessage(c.Name) is string foreign)
            {
                Report(full, DiagnosticSeverity.Error, DiagnosticCodes.UnknownCommand, foreign);
                return;
            }

            IEnumerable<string> candidates = catalog.Commands.Select(x => x.Name).Concat(result.VisibleFunctions(nameSpan.Start).Select(s => s.Name));
            string suggestion = Spelling.Closest(c.Name, candidates);
            Report(full, DiagnosticSeverity.Error, DiagnosticCodes.UnknownCommand,
                $"Unknown command @{c.Name}." + (suggestion != null ? $" Did you mean @{suggestion}?" : " Declare it with " + FnHint(c.Name) + "."),
                suggestion != null ? new[] { new QuickFix($"Change to @{suggestion}", new TextChange(nameSpan, suggestion)) } : null);
        }

        private void AnalyzeBuiltInCommand(CallableInfo command, string writtenName, IReadOnlyList<ArgumentNode> arguments,
            int count, int piped, ExprNode pipedValue, ExpressionRegion region, Scope scope, TextSpan nameSpan, TextSpan callSpan)
        {
            if (command.Planned)
                Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.PlannedFeature, $"@{writtenName}() is planned but not built yet, so it can't run.");
            ReportDeprecatedCall(command, $"@{writtenName}", nameSpan, count >= 0 ? arguments : null, piped, region);
            if (command.KeepsBareWords) KeepBareWords(arguments);
            if (TakesUserFields(command)) CheckUserFields(command, arguments, region);
            if (DataTables.IsDb(command)) CheckDbTable(arguments, region);
            if (command.Role == CallableRole.Sql)
            {
                CheckSqlTextIsNotFilledIn(arguments, region);
                ReferenceSqlValues(arguments, region, scope);
            }
            if (count < 0) return;
            if (command.Name == "view" && command.Package == "KScript.Http") CheckViewName(arguments, region, callSpan);
            if (command.Name == "env") NoteEnvNames(arguments, region, callSpan);
            if (command.Role == CallableRole.Inject) CheckInject(arguments, region, callSpan);
            if (command.Role == CallableRole.Ability) CheckAbility(arguments, region);
            // A piped value fills the first parameter: one declared as nonempty text is checked as it would be in its place.
            if (pipedValue != null && command.Signatures.FirstOrDefault()?.Parameters.FirstOrDefault() is { IsNonEmptyText: true } first)
                CheckNonEmptyText(pipedValue, new ParameterSlot(first.Name, true, false, NonEmptyText: true), region);

            if (CheckNamedArguments($"@{writtenName}()", arguments, piped, SlotsOf(new[] { command }), region, callSpan))
                return;

            if (command.Signatures.Count > 0 && !command.Signatures.Any(s => count >= s.MinArgs && count <= s.MaxArgs))
                Report(callSpan, DiagnosticSeverity.Error, DiagnosticCodes.ArgumentCount,
                    $"@{writtenName} doesn't take {count} argument{(count == 1 ? string.Empty : "s")}{(piped > 0 ? " (including the piped value)" : string.Empty)}. Use {string.Join(" or ", command.Labels)}.");
        }

        /// <summary><c>@math.sqrt(2)</c> or <c>@str.slugify($t)</c>: a command of a package or a function of a script imported with as="...".</summary>
        private void AnalyzeAliasCommand(CommandCallNode c, int dot, TextSpan nameSpan, Scope scope, ExpressionRegion region, TypeShape normalizerInput,
            int count, int piped, ExprNode pipedValue)
        {
            string aliasName = c.Name.Substring(0, dot), member = c.Name.Substring(dot + 1);
            TextSpan aliasSpan = new TextSpan(nameSpan.Start, dot);
            TextSpan memberSpan = TextSpan.FromBounds(nameSpan.Start + dot + 1, nameSpan.End);
            Symbol import = scope.Lookup(aliasName, aliasSpan.Start);
            if (import?.Kind != SymbolKind.Import)
            {
                IEnumerable<string> aliases = result.Symbols.Where(s => s.Kind == SymbolKind.Import).Select(s => s.Name);
                Report(aliasSpan, DiagnosticSeverity.Error, DiagnosticCodes.UndefinedFunction,
                    $"Nothing is imported as '{aliasName}'. Import it with " + (IsCode
                        ? $"import KScript.Name as {aliasName} or import \"...\" as {aliasName}."
                        : $"<import package=\"...\" as=\"{aliasName}\" /> or <import path=\"...\" as=\"{aliasName}\" />."),
                    SuggestFix(aliasSpan, aliasName, aliases, n => n));
                return;
            }
            result.References.Add(new SymbolReference(import, aliasSpan, false, false));
            TextSpan callSpan = TextSpan.FromBounds(nameSpan.Start - 1, nameSpan.End);
            if (import.Package != null && catalog.GetCommand(member) is CallableInfo command && command.Package == import.Package)
            {
                usedPackages.Add(import.Package);
                AnalyzeBuiltInCommand(command, c.Name, c.Arguments, count, piped, pipedValue, region, scope, memberSpan, callSpan);
                return;
            }
            if (ReferenceMember(import, member, memberSpan) is Symbol fn && fn.Kind == SymbolKind.Function)
            {
                ReportIfDeprecated(fn, memberSpan);
                if (count >= 0)
                {
                    NoteCallArguments(fn, c.Arguments, normalizerInput ?? (pipedValue != null ? Infer(pipedValue, region) : null), region);
                    if (!CheckNamedArguments($"@{import.Name}.{fn.Name}()", c.Arguments, piped, SlotsOf(fn, scope), region, callSpan))
                    {
                        CheckFunctionArgumentCount(fn, count, callSpan);
                    }
                }
                return;
            }
            if (import.Shape.Fields.Count > 0 && !import.Shape.Fields.ContainsKey(member))
            {
                Report(memberSpan, DiagnosticSeverity.Error, DiagnosticCodes.UndefinedFunction, $"The import '{aliasName}' has no '{member}'.",
                    SuggestFix(memberSpan, member, import.Shape.Fields.Keys, n => n));
            }
        }

        private void AnalyzeCall(CallNode call, ExpressionRegion region, Scope scope, ExprNode pipedValue = null)
        {
            bool piped = pipedValue != null;
            TypeShape left = piped ? Infer(pipedValue, region) : null;
            AnalyzeArguments(call.Arguments, region, scope,
                piped && left != null && call.Callee is IdentifierNode method ? LambdaParameterShapes(method.Name, left) : null);

            switch (call.Callee)
            {
                case IdentifierNode id:
                {
                    TextSpan span = region.Source.ToSource(id.Span);
                    // same(/[a-z]/) in a mask's symbols.
                    if (id.Name == MaskContract.Same && maskAnySpans.Contains(span)) return;
                    Symbol fn = scope.Lookup(id.Name, span.Start, includeMethods: true);
                    if (piped)
                    {
                        if (fn != null && fn.Kind == SymbolKind.Function)
                        {
                            result.References.Add(new SymbolReference(fn, span, false, false));
                            ReportIfDeprecated(fn, span);
                            if (!CheckNamedArguments($"@{fn.Name}()", call.Arguments, 1, SlotsOf(fn, scope), region, region.Source.ToSource(call.Span)))
                            {
                                CheckFunctionArgumentCount(fn, call.Arguments.Count + 1, region.Source.ToSource(call.Span));
                            }
                            NoteCallArguments(fn, call.Arguments, left ?? TypeShape.Unknown, region);
                            return;
                        }
                        if (AnalyzeTypeCall(call, id, region, scope, piped: true))
                        {
                            return;
                        }
                        CheckMethod(id.Name, span, left ?? TypeShape.Unknown, call.Arguments.Count, pipe: true, call.Arguments, region);
                        return;
                    }

                    if (AnalyzeErrorCall(call, id, region, scope) || AnalyzeJobCall(call, id, region, scope) || AnalyzeTypeCall(call, id, region, scope, piped: false))
                    {
                        return;
                    }
                    if (fn != null && fn.Kind == SymbolKind.Function)
                    {
                        result.References.Add(new SymbolReference(fn, span, false, false));
                        Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UnknownCommand, $"Call functions with @: @{id.Name}(...).",
                            new[] { new QuickFix($"Change to @{id.Name}", new TextChange(new TextSpan(span.Start, 0), "@")) });
                    }
                    else if (id.Name == SemanticTypes.Uuid)
                    {
                        Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UnknownCommand,
                            "Use 'value as uuid' to validate text as a UUID. Use @uuid() to generate a UUID.");
                    }
                    else if (!char.IsUpper(id.Name[0]) && catalog.GetCommand(id.Name) != null)
                    {
                        // A capitalised name is a type being called (User($data)), never a command spelt without @.
                        Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UnknownCommand, $"Commands start with @: @{id.Name}(...).",
                            new[] { new QuickFix($"Change to @{id.Name}", new TextChange(new TextSpan(span.Start, 0), "@")) });
                    }
                    else if (catalog.GetMethods(id.Name).Any())
                    {
                        Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UnknownMethod,
                            $"{id.Name}() is a method: call it on a value ($x->{id.Name}()) or pipe into it ($x |> {id.Name}()).");
                    }
                    else
                    {
                        Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UnknownCommand, NestedElsewhere(id.Name) is { Length: > 0 } nested ? $"No type named {id.Name} is declared or imported here.{nested}" : $"Unknown function '{id.Name}'. Declare it with {FnHint(id.Name)}.",
                            NestedElsewhereFix(id.Name) ?? (char.IsUpper(id.Name[0]) ? ImportTypeFixes(id.Name, span) : null));
                    }
                    return;
                }

                case MemberNode member when member.Target is IdentifierNode alias:
                {
                    TextSpan aliasSpan = region.Source.ToSource(alias.Span);
                    Symbol import = scope.Lookup(alias.Name, aliasSpan.Start);
                    if (import?.Kind == SymbolKind.Import)
                    {
                        result.References.Add(new SymbolReference(import, aliasSpan, false, false));
                        if (import.Package != null && catalog.GetCommand(member.Name) is CallableInfo command && command.Package == import.Package)
                        {
                            usedPackages.Add(import.Package);
                            int pipedIn = piped ? 1 : 0;
                            AnalyzeBuiltInCommand(command, alias.Name + "." + member.Name, call.Arguments, call.Arguments.Count + pipedIn,
                                pipedIn, pipedValue, region, scope, region.Source.ToSource(member.NameSpan), region.Source.ToSource(call.Span));
                            return;
                        }
                        if (ReferenceMember(import, member.Name, region.Source.ToSource(member.NameSpan)) is Symbol fn && fn.Kind == SymbolKind.Function)
                        {
                            ReportIfDeprecated(fn, region.Source.ToSource(member.NameSpan));
                            // $title |> str.slugify(): the piped value is the first argument.
                            int pipedIn = piped ? 1 : 0;
                            if (!CheckNamedArguments($"{alias.Name}.{fn.Name}()", call.Arguments, pipedIn, SlotsOf(fn, scope), region, region.Source.ToSource(call.Span)))
                            {
                                CheckFunctionArgumentCount(fn, call.Arguments.Count + pipedIn, region.Source.ToSource(call.Span));
                            }
                            return;
                        }
                        if (import.Shape.Fields.Count > 0 && !import.Shape.Fields.ContainsKey(member.Name))
                        {
                            TextSpan memberSpan = region.Source.ToSource(member.NameSpan);
                            Report(memberSpan, DiagnosticSeverity.Error, DiagnosticCodes.UndefinedFunction, $"The import '{alias.Name}' has no function '{member.Name}'.",
                                SuggestFix(memberSpan, member.Name, import.Shape.Fields.Keys, n => n));
                        }
                        return;
                    }
                    AnalyzeExpr(member, region, scope, ExprContext.Value);
                    return;
                }

                default:
                    // $fn(args): calling a lambda held in a variable.
                    AnalyzeExpr(call.Callee, region, scope, ExprContext.Value);
                    CheckCallable(call, region);
                    return;
            }
        }

        private void AnalyzePipeTarget(PipeNode pipe, ExpressionRegion region, Scope scope)
        {
            switch (pipe.Right)
            {
                case CallNode call:
                    AnalyzeCall(call, region, scope, pipedValue: pipe.Left);
                    FlushBare(call.Arguments, region, scope);
                    return;

                case CommandCallNode command:
                    AnalyzeCommand(command, region, scope, piped: 1, pipedValue: pipe.Left);
                    FlushBare(command.Arguments, region, scope);
                    return;

                case LambdaNode lambda:
                    AnalyzeLambda(lambda, region, scope, new[] { Infer(pipe.Left, region) });
                    if (lambda.Parameters.Count != 1)
                    {
                        Report(region.Source.ToSource(lambda.Span), DiagnosticSeverity.Error, DiagnosticCodes.ArgumentCount, "A lambda that is piped into takes exactly one parameter.");
                    }
                    return;

                case VariableNode _:
                case MethodCallNode _:
                case MemberNode _:
                case IndexNode _:
                    AnalyzeExpr(pipe.Right, region, scope, ExprContext.Value);
                    return;

                case IdentifierNode id:
                    Report(region.Source.ToSource(id.Span), DiagnosticSeverity.Error, DiagnosticCodes.ExpressionSyntax, $"Add parentheses to call it: |> {id.Name}().",
                        new[] { new QuickFix($"Change to {id.Name}()", new TextChange(new TextSpan(region.Source.ToSource(id.Span.End), 0), "()")) });
                    return;

                case ErrorNode _:
                    return;

                default:
                    Report(region.Source.ToSource(pipe.Right.Span), DiagnosticSeverity.Error, DiagnosticCodes.ExpressionSyntax,
                        "A pipe needs a method, function, command or lambda on its right, as in |> upper() or |> convert(from: json).");
                    return;
            }
        }

        /// <summary>True when the text right after <paramref name="node"/> closes a bracket, as in (1 &lt; 2) &lt; 3.</summary>
        private static bool InBrackets(ExprNode node, ExpressionRegion region)
        {
            string text = region.Source.Value;
            int i = node.Span.End;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            return i < text.Length && text[i] == ')';
        }

        /// <summary>The methods called <paramref name="name"/> that the types this file can see declare.</summary>
        private List<Symbol> TypeMethodsNamed(string name) =>
            result.Symbols.Where(s => s.Shape?.Type == KType.Type && s.Shape.Instance != null)
                .Select(s => s.Shape.Instance.Methods.TryGetValue(name, out Symbol method) ? method : null)
                .Where(m => m != null).Distinct().ToList();

        private void AnalyzeLambda(LambdaNode lambda, ExpressionRegion region, Scope scope, TypeShape[] parameterShapes = null)
        {
            TextSpan span = region.Source.ToSource(lambda.Span);
            Scope inner = new Scope(scope, span);
            List<Symbol> declared = new List<Symbol>();
            lambdaParameters.Add(declared);
            for (int i = 0; i < lambda.Parameters.Count; i++)
            {
                ParameterNode p = lambda.Parameters[i];
                TextSpan pSpan = region.Source.ToSource(p.Span);
                if (region.Source.Value.Length > p.Span.Start && region.Source.Value[p.Span.Start] == '$')
                {
                    pSpan = TextSpan.FromBounds(pSpan.Start + 1, pSpan.End);
                }
                TypeShape shape = parameterShapes != null && i < parameterShapes.Length ? parameterShapes[i] : TypeShape.Unknown;
                if (p.Type != null)
                {
                    // fn(n: int) => ...: the written type wins over what the call would give it.
                    TextSpan typeSpan = region.Source.ToSource(p.TypeSpan);
                    CheckTypeText(p.Type, typeSpan, typeSpan.Start, scope);
                    shape = ParameterShape(new FunctionParameter { Name = p.Name, Type = p.Type }, typeSpan.Start);
                }
                Symbol symbol = NewVariable(p.Name, pSpan, region.Element, SymbolKind.Parameter, shape);
                symbol.ParameterType = p.Type;
                inner.Declare(symbol, span.Start);
                declared.Add(symbol);
            }
            if (lambda.Body is FunctionBlockNode block)
            {
                AnalyzeFunctionBlock(block, region, inner);
                return;
            }
            AnalyzeExpr(lambda.Body, region, inner, ExprContext.Value);
        }

        /// <summary>
        /// <c>fn(n) { statements }</c>: the block's statements are walked here, where the function is written, so they
        /// see its parameters with the types the call gives them (<c>$n</c> is a number in <c>$nums->map(...)</c>).
        /// </summary>
        private void AnalyzeFunctionBlock(FunctionBlockNode block, ExpressionRegion region, Scope parameters)
        {
            TextSpan span = region.Source.ToSource(block.Span);
            MarkupElement body = result.Markup.FunctionBlockAt(span.Start);
            if (body == null)
            {
                Report(new TextSpan(span.Start, 1), DiagnosticSeverity.Error, DiagnosticCodes.ExpressionSyntax, BlockFunctions.OnlyInCode);
                return;
            }
            WalkChildren(body.Children, new Scope(parameters, body.ContentSpan), markupMode: false);
        }

        private void CheckMethod(string name, TextSpan nameSpan, TypeShape receiver, int count, bool pipe, IReadOnlyList<ArgumentNode> args = null, ExpressionRegion region = null)
        {
            if (string.IsNullOrEmpty(name) || name == "call")
            {
                return;
            }

            string arrow = pipe ? "|> " : "->";
            Symbol own = result.DeclaredMethod(receiver, name);
            if (own != null && own.SourcePath != null)
            {
                result.References.Add(new SymbolReference(own, nameSpan, false, false));
            }
            if (own != null && own.SourcePath != null && count >= 0 && args != null)
            {
                int needed = own.Parameters.Count(p => !p.HasDefault);
                if (args.Any(a => a.Name != null) || (count >= needed && count <= own.Parameters.Count))
                {
                    return;
                }
                Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.ArgumentCount,
                    $"{arrow}{name}() takes {(needed == own.Parameters.Count ? needed.ToString(CultureInfo.InvariantCulture) : $"{needed} to {own.Parameters.Count}")} argument{(own.Parameters.Count == 1 ? string.Empty : "s")}, but {count} {(count == 1 ? "was" : "were")} given.");
                return;
            }
            if (own != null && own.SourcePath != null)
            {
                return;
            }
            if (own != null)
            {
                // A method the record's <type> declares with <fn>, or a model's scope (which uses the fn it was made from).
                result.References.Add(new SymbolReference(scopeDeclarations.GetValueOrDefault(own) ?? own, nameSpan, false, false));
                if (args != null && region != null) CheckPatternGroup(own, args, region, nameSpan);
                if (count >= 0 && args != null && CheckNamedArguments($"{arrow}{name}()", args, 0, SlotsOf(own, result.RootScope), region, nameSpan))
                {
                    return;
                }
                int required = own.Parameters.Count(p => !p.HasDefault);
                if (count >= 0 && (count < required || count > own.Parameters.Count))
                {
                    Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.ArgumentCount,
                        $"{arrow}{name}() takes {(required == own.Parameters.Count ? required.ToString(CultureInfo.InvariantCulture) : $"{required} to {own.Parameters.Count}")} argument{(own.Parameters.Count == 1 ? string.Empty : "s")}, but {count} {(count == 1 ? "was" : "were")} given.");
                }
                return;
            }

            string type = (types ??= new TypeInference(catalog, result)).ReceiverType(name, receiver);
            List<CallableInfo> candidates = catalog.GetMethods(name, type, receiver.Facts).ToList();
            if (!pipe && (candidates.Count == 0 || (receiver.Type != KType.Any && !candidates.Any(m => m.ReceiverType == receiver.Type || m.ReceiverType == KType.Any))) && FieldOrRetired(name, nameSpan, receiver))
            {
                return;
            }
            // A record or query of a model this file can't see (declared in another file): its relations and scopes aren't known here.
            // A value of no known type may be such a record too, once KScript.Data is imported: $user->posts() in fn(user).
            if (candidates.Count == 0 && (receiver.Type is KType.Record or KType.Query && receiver.Instance == null && receiver.Name == null
                || receiver.Type == KType.Any && !receiver.Declared && importedPackages.Contains("KScript.Data")))
            {
                return;
            }
            // A value of no known type (an item of an untyped list) may be a value of a declared type: its method runs
            // when the value has it, so a method some declared type has is not unknown: $button->apply_to() in fn(button).
            if (candidates.Count == 0 && receiver.Type == KType.Any && !receiver.Declared && TypeMethodsNamed(name) is { Count: > 0 } declaredBy)
            {
                foreach (Symbol method in declaredBy)
                {
                    result.References.Add(new SymbolReference(method, nameSpan, false, false));
                }
                return;
            }
            if (candidates.Count == 0)
            {
                IEnumerable<string> names = catalog.MethodsFor(receiver.Type).Concat(receiver.Kind != null ? catalog.MethodsFor(receiver.Kind) : Enumerable.Empty<CallableInfo>()).Select(m => m.Name).Concat(receiver.Methods.Keys)
                    .Concat(pipe ? result.VisibleFunctions(nameSpan.Start).Select(s => s.Name) : Enumerable.Empty<string>());
                string suggestion = Spelling.Closest(name, names);
                Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.UnknownMethod,
                    $"Unknown method {arrow}{name}()." + (suggestion != null ? $" Did you mean {arrow}{suggestion}()?" : string.Empty),
                    suggestion != null ? new[] { new QuickFix($"Change to {suggestion}", new TextChange(nameSpan, suggestion)) } : null);
                return;
            }

            // A declared type is held to: an int parameter has no string methods.
            // Text with a meaning of its own (an email, a uuid) keeps only the string methods that make sense for it.
            List<CallableInfo> applicable = candidates.Where(m => KType.AcceptsMethod(m.ReceiverType, m.Name, type, receiver.Facts)).ToList();
            usedPackages.UnionWith(applicable.Select(m => m.Package).Where(p => p != null));
            if (IsSemanticText(receiver.Type) && candidates.FirstOrDefault(m => m.ReceiverType == KType.String) is CallableInfo text)
            {
                // ->to_number() is on numbers and strings: a uuid is told about the string one, since it is text.
                candidates.Remove(text);
                candidates.Insert(0, text);
            }
            if (applicable.Count == 0 && receiver.Declared)
            {
                Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    $"{arrow}{name}() works on {Plural(candidates[0].ReceiverType)}, but this value is declared as {Article(type)}." + ToStringHint(candidates[0], type, arrow, name));
                return;
            }
            if (applicable.Count == 0 && receiver.Type is not (KType.String or KType.Number or KType.Any or KType.Map or KType.Record)
                && !IsSemanticText(receiver.Type) && !IsFenceType(type))
            {
                // A date, list or bool is never another type at run time, so a method of another type fails when it
                // runs. When the type has a method that starts the same way, that is what was meant: @now()->is(x) is ->is_null() or ->is_same().
                List<string> ownMethods = catalog.MethodsFor(receiver.Type).Select(m => m.Name).Concat(receiver.Methods.Keys).ToList();
                string meant = ownMethods.FirstOrDefault(m => m.StartsWith(name + "_", StringComparison.Ordinal));
                if (meant != null)
                {
                    string what = Article(type);
                    Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.UnknownMethod,
                        $"{char.ToUpperInvariant(what[0])}{what[1..]} has no {arrow}{name}(). Did you mean {arrow}{meant}()?",
                        new[] { new QuickFix($"Change to {meant}", new TextChange(nameSpan, meant)) });
                }
                else
                {
                    Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                        $"{arrow}{name}() works on {Plural(candidates[0].ReceiverType)}, but this value is {Article(type)}." + ToStringHint(candidates[0], type, arrow, name));
                }
                return;
            }
            if (applicable.Count == 0)
            {
                // A fence's type is certain (only a fence makes one), so a method it hasn't got always fails when it runs.
                Report(nameSpan, IsFenceType(type) ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning, DiagnosticCodes.TypeMismatch,
                    $"{arrow}{name}() works on {Plural(candidates[0].ReceiverType)}, but this value is {Article(type)}." + ToStringHint(candidates[0], type, arrow, name));
                return;
            }

            if (applicable.Any(m => m.KeepsBareWords) && args != null)
            {
                KeepBareWords(args);
            }
            if ((applicable.FirstOrDefault(m => m.Role == CallableRole.Records) ?? applicable.FirstOrDefault(DataColumns.NamesFields)) is CallableInfo data)
            {
                CheckColumns(data, receiver, args, region);
            }
            if (applicable.FirstOrDefault(TakesUserFields) is CallableInfo users)
            {
                CheckUserFields(users, args, region);
            }
            if (ChecksImports && !applicable.Any(m => m.Package == null || importedPackages.Contains(m.Package)))
            {
                RequirePackage(applicable[0].Package, nameSpan, $"{arrow}{name}()");
                return;
            }

            if (applicable.Count == 1 || applicable.All(m => m.Deprecated != null))
            {
                ReportDeprecatedCall(applicable[0], $"->{name}", nameSpan, count >= 0 ? args : null, 0, region);
            }
            if (count >= 0 && args != null && CheckNamedArguments($"{arrow}{name}()", args, 0, SlotsOf(applicable, receiver.Type != KType.Any), region, nameSpan))
            {
                return;
            }
            if (count >= 0 && !applicable.Any(m => count >= m.MinArgs && count <= m.MaxArgs))
            {
                Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.ArgumentCount,
                    $"{arrow}{name}() doesn't take {count} argument{(count == 1 ? string.Empty : "s")}. Use {string.Join(" or ", applicable.SelectMany(m => m.Labels).Distinct())}.");
            }
        }

        /// <summary>
        /// <c>->status()</c> where status is a field (<c>.status</c>), or a method that was renamed (<c>->put()</c> is
        /// <c>->set()</c>): reports it with a fix and returns true.
        /// </summary>
        private bool FieldOrRetired(string name, TextSpan nameSpan, TypeShape receiver)
        {
            bool unknown = receiver.Type == KType.Any;
            // A renamed method of this very type comes first: storage's ->path(name) is ->path_of(name), though .path is a field.
            RetiredInfo retired = catalog.GetRetiredMethod(receiver.Type, name) ?? catalog.GetRetiredMethod(receiver.Kind, name);
            ValueFieldInfo field = retired != null ? null
                : catalog.GetField(receiver.Type, name) ?? catalog.GetField(receiver.Kind, name) ?? (unknown ? catalog.Fields.FirstOrDefault(f => f.Name == name) : null);
            if (field != null)
            {
                Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.UnknownMethod,
                    $"{name} is a field of {Article(field.Receiver)}, not a method. Read it with a dot and no brackets: .{name}",
                    CallToField(nameSpan, name) is TextChange change ? new[] { new QuickFix($"Change to .{name}", change) } : null);
                return true;
            }
            retired ??= unknown ? catalog.GetRetiredMethod(name) : null;
            if (retired == null)
            {
                return false;
            }
            QuickFix fix = retired.Rename == null ? null
                : retired.Rename.Contains('(') ? RetiredCallFix(nameSpan, retired.Rename)
                : retired.Rename.StartsWith('.') ? (CallToField(nameSpan, retired.Rename.Substring(1)) is TextChange toField ? new QuickFix($"Change to {retired.Rename}", toField) : null)
                : new QuickFix($"Change to {retired.Rename}", new TextChange(nameSpan, retired.Rename));
            Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.UnknownMethod, $"->{name}() {Fixer.RetiredMethodText}. {Wording.Prose(retired.Replacement)}", fix != null ? new[] { fix } : null);
            return true;
        }

        /// <summary>
        /// A retired call's arguments were written for its old parameters: <c>->json(as: Price[])</c> or
        /// <c>->csv(not header)</c>. Its fix writes them into the <c>->convert()</c> that takes them, so the bare words in
        /// them aren't reported as well.
        /// </summary>
        private void ForgetBareWordsOfRetiredCall(TextSpan nameSpan, IReadOnlyList<ArgumentNode> args, ExpressionRegion region)
        {
            if (args.Count == 0 || !result.Diagnostics.Any(d => d.Span.Equals(nameSpan) && d.Code == DiagnosticCodes.UnknownMethod && d.Message.Contains(Fixer.RetiredMethodText, StringComparison.Ordinal)))
            {
                return;
            }
            int start = region.Source.ToSource(args[0].Span).Start, end = region.Source.ToSource(args[args.Count - 1].Span).End;
            result.Diagnostics.RemoveAll(d => d.Code == DiagnosticCodes.BareIdentifier && d.Span.Start >= start && d.Span.End <= end);
        }

        /// <summary>The edit that turns <c>->name()</c> at <paramref name="nameSpan"/> into <c>.field</c>, or null when it has arguments.</summary>
        private TextChange CallToField(TextSpan nameSpan, string field)
        {
            string text = result.Source.Text;
            int start = nameSpan.Start;
            while (start > 0 && char.IsWhiteSpace(text[start - 1])) start--;
            if (start < 2 || text[start - 2] != '-' || text[start - 1] != '>') return null;
            start -= 2;
            int end = nameSpan.End;
            while (end < text.Length && char.IsWhiteSpace(text[end])) end++;
            if (end >= text.Length || text[end] != '(') return null;
            end++;
            while (end < text.Length && char.IsWhiteSpace(text[end])) end++;
            if (end >= text.Length || text[end] != ')') return null;
            return new TextChange(TextSpan.FromBounds(start, end + 1), "." + field);
        }

        private void CheckField(MemberNode member, ExpressionRegion region)
        {
            // NoteColor.purple: an enum's members are its words.
            if (member.Target is IdentifierNode owner && member.Name.Length > 0
                && region.Scope.Lookup(owner.Name, region.Source.ToSource(owner.Span.Start)) is { EnumValues: List<string> words }
                && !words.Contains(member.Name, StringComparer.Ordinal))
            {
                TextSpan wordSpan = region.Source.ToSource(member.NameSpan);
                Report(wordSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidTypedValue,
                    KScript.Runtime.EnumType.NoMember(owner.Name, member.Name, words), SuggestFix(wordSpan, member.Name, words, n => n));
                return;
            }
            TypeShape target = Infer(member.Target, region);
            if (target.Type == KType.Null && !member.NullSafe && member.Name.Length > 0)
            {
                // $user = null, then $user.name: the run stops on it, with the same words.
                string written = region.Source.Value.Substring(member.Target.Span.Start, member.Target.Span.Length);
                Report(region.Source.ToSource(member.NameSpan), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    Interpreter.NullFieldMessage(member.Name, written));
                return;
            }
            if (CheckConfigKey(target, member, region)) return;
            CheckRecordField(target, member, region);
            if (member.Name.Length > 0 && target.Fields.TryGetValue(member.Name, out FieldInfo used))
                ReferenceField(used, region.Source.ToSource(member.NameSpan));
            CheckMapField(target, member, region);
            if ((target.Type == KType.Request || target.Type == KType.Error) && member.Name.Length > 0 && !target.Fields.ContainsKey(member.Name))
            {
                TextSpan span = region.Source.ToSource(member.NameSpan);
                string close = Spelling.Closest(member.Name, target.Fields.Keys);
                Report(span, DiagnosticSeverity.Warning, DiagnosticCodes.UnknownField,
                    $"{(target.Type == KType.Request ? "$request" : "An error")} has no field '{member.Name}'." + (close != null ? $" Did you mean {close}?" : string.Empty)
                        + $" It has: {string.Join(", ", target.Fields.Keys)}.",
                    SuggestFix(span, member.Name, target.Fields.Keys, n => n));
                return;
            }
            // $path.extention, $when.hour on a duration: a native type's fields are all it has.
            if (member.Name.Length > 0 && !target.Fields.ContainsKey(member.Name) && KScript.Metadata.NativeTypes.Get(target.Type) is { } native
                && catalog.FieldsOf(target.Type) is var nativeFields && !(nativeFields?.ContainsKey(member.Name) ?? false)
                && !catalog.GetMethods(member.Name, target.Type).Any(m => m.ReceiverType == target.Type))
            {
                TextSpan span = region.Source.ToSource(member.NameSpan);
                IEnumerable<string> names = nativeFields?.Keys ?? Enumerable.Empty<string>();
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UnknownField,
                    $"{char.ToUpperInvariant(native.WithArticle[0])}{native.WithArticle.Substring(1)} has no field '{member.Name}'." + (names.Any() ? $" Its fields are: {string.Join(", ", names)}." : $" {native.Name} has no fields."),
                    SuggestFix(span, member.Name, names, n => n));
                return;
            }
            // $response.json: a method of the value, read as a field.
            if (member.Name.Length > 0 && !target.Fields.ContainsKey(member.Name) && catalog.FieldsOf(target.Type) is { Count: > 0 } builtIn && !builtIn.ContainsKey(member.Name)
                && target.Type != KType.Type && catalog.GetMethods(member.Name, target.Type).Any(m => m.ReceiverType == target.Type))
            {
                TextSpan at = region.Source.ToSource(TextSpan.FromBounds(member.NameSpan.Start - 1, member.NameSpan.End));
                Report(at, DiagnosticSeverity.Warning, DiagnosticCodes.UnknownField,
                    $"{member.Name} is a method of {Article(target.Type)}, not a field. Call it with ->{member.Name}().",
                    member.NullSafe ? null : new[] { new QuickFix($"Change to ->{member.Name}()", new TextChange(at, "->" + member.Name + "()")) });
            }
        }

        /// <summary>The <c>@name</c> side of a comparison with a handle, when nothing is called name; otherwise null.</summary>
        private CommandCallNode HandleSide(ExprNode left, ExprNode right, ExpressionRegion region, Scope scope)
        {
            if (IsUnknownReference(right, scope, region) && Infer(left, region).Type == KType.Handle)
            {
                return (CommandCallNode)right;
            }
            if (IsUnknownReference(left, scope, region) && Infer(right, region).Type == KType.Handle)
            {
                return (CommandCallNode)left;
            }
            return null;
        }

        /// <summary>
        /// For a string method on a value that isn't a string (a uuid, a date, a number): how to call it on the text anyway.
        /// <c>->convert(from: json)</c> reads JSON text, so a value that isn't text is pointed at <c>->convert(to: json)</c> instead.
        /// </summary>
        /// <summary>The types a fence makes: Markdown, LaTeX and other formatted source. Nothing else has them.</summary>
        /// <summary>
        /// The fix for a method retired into another with arguments of its own: <c>->json(as: Repo)</c> becomes
        /// <c>->convert(from: json, as: Repo)</c>, given the rename <c>convert(from: json</c>. Null when no ( follows the name.
        /// </summary>
        private QuickFix RetiredCallFix(TextSpan nameSpan, string rename)
        {
            string text = source.Text;
            int open = nameSpan.End;
            while (open < text.Length && text[open] is ' ' or '\t') open++;
            if (open >= text.Length || text[open] != '(') return null;
            int next = open + 1;
            while (next < text.Length && char.IsWhiteSpace(text[next])) next++;
            bool none = next < text.Length && text[next] == ')';
            // A rename ending in a name takes the first argument as its value: ->column('price') is ->cells(column: 'price').
            string written = rename + (none ? string.Empty : rename.EndsWith(':') ? " " : ", ");
            return new QuickFix($"Change to ->{rename}{(none ? ")" : rename.EndsWith(':') ? " ...)" : ", ...)")}", new TextChange(TextSpan.FromBounds(nameSpan.Start, none ? next : next), written));
        }

        /// <summary>The source of a fence's line <paramref name="line"/> (from 1, the line after the opening ```), without its indent.</summary>
        private TextSpan FenceLine(TextSpan fence, int line)
        {
            string text = source.Text;
            int start = fence.Start;
            for (int i = 0; i < line; i++)
            {
                int next = text.IndexOf('\n', start, fence.End - start);
                if (next < 0) return fence;
                start = next + 1;
            }
            while (start < fence.End && text[start] is ' ' or '\t') start++;
            int end = text.IndexOf('\n', start, fence.End - start);
            end = end < 0 ? fence.End : end;
            if (end > start && text[end - 1] == '\r') end--;
            return end > start ? TextSpan.FromBounds(start, end) : fence;
        }

        private static bool IsFenceType(string type) => type is KType.Markdown or KType.Latex or KType.FormattedFile;

        private static string ToStringHint(CallableInfo method, string type, string arrow, string name)
        {
            if (IsFenceType(type))
            {
                return method.ReceiverType == KType.String ? $" Use .text{arrow}{name}() to work on its source text." : string.Empty;
            }
            if (method.ReceiverType != KType.String || !(IsSemanticText(type) || HasTextForm(type)))
            {
                return string.Empty;
            }
            return string.Equals(name, "json", StringComparison.OrdinalIgnoreCase) && !IsSemanticText(type)
                ? " To write it as JSON text, use ->convert(to: json)."
                : $" Use ->to_string(){arrow}{name}() to work on its text.";
        }

        /// <summary>A number, bool, date or file isn't text, but prints as text with <c>->to_string()</c>.</summary>
        private static bool HasTextForm(string type) => type == KType.Number || type == KType.Bool || type == KType.Date || type == KType.File;

        private static bool IsSemanticText(string type) => KType.IsNativeText(type);

        private static string Plural(string type) => type switch
        {
            _ when type.EndsWith("[]", StringComparison.Ordinal) => $"lists of {type[..^2]} values",
            _ => type + "s",
        };

        private static string Article(string type) =>
            NativeTypes.Get(type)?.WithArticle ?? (type.Length > 0 && "aeiou".Contains(char.ToLowerInvariant(type[0])) ? "an " + type : "a " + type);

        private static TextSpan VariableNameSpan(VariableNode v, ExpressionRegion region) => region.Source.ToSource(v.NameSpan);

        #endregion

        #region Types

        internal TypeShape Infer(ExprNode node, ExpressionRegion region) => (types ??= new TypeInference(catalog, result)).Infer(node, region);

        private TypeInference types;

        #endregion
    }
}

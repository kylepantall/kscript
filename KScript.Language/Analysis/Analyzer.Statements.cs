using KScript.Language.Catalog;
using KScript.Syntax.Markup;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        private void RequireLive(MarkupElement e, MarkupAttribute attr)
        {
            if (!inComponentHtml && !IsComponentPage && !e.Ancestors().Any(a => a.Name == "live"))
            {
                Report(attr.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MisplacedElement,
                    $"{attr.Name} only works inside a <live> block, e.g. <live id=\"counter\">...</live>.");
            }
        }

        private void AnalyzeStatementsContent(MarkupElement e, Scope scope, bool declare)
        {
            MarkupText text = e.SingleText;
            if (text == null || text.IsWhitespace)
            {
                if (e.Name == "do")
                {
                    Report(e.NameSpan, DiagnosticSeverity.Warning, DiagnosticCodes.StatementSyntax, $"<do> is empty.");
                }
                return;
            }
            AnalyzeStatements(text.Content, e, null, scope, declare, requireEffect: e.Name == "do");
        }

        /// <summary>
        /// The element a call statement names (<c>locale(set: $code)</c> in a &lt;do&gt;), as the runtime reads it with
        /// <see cref="StatementElements"/>; null when the name is a function, variable or anything else in scope.
        /// </summary>
        private MarkupElement StatementElementOf(ExprNode node, DecodedText content, Scope scope)
        {
            if (node is not CallNode { Callee: IdentifierNode id }) return null;
            int at = content.ToSource(id.Span.Start);
            if (scope.Lookup(id.Name, at, includeMethods: true) != null || catalog.GetElement(id.Name) == null) return null;
            return StatementElements.Read(content, node, catalog.GetElement);
        }

        /// <summary>Assignments and calls: the content of let/set/do, and on-* handlers in pages.</summary>
        private void AnalyzeStatements(DecodedText content, MarkupElement e, MarkupAttribute attr, Scope scope, bool declare, bool requireEffect)
        {
            if (string.IsNullOrWhiteSpace(content.Value))
            {
                return;
            }
            ExpressionRegion region = NewRegion(RegionKind.Statements, content, e, attr, scope, ExpressionParser.ParseStatements(content.Value));
            ReportSyntaxErrors(region, region.Parse.Errors);

            foreach (ExprNode statement in region.Parse.Nodes)
            {
                ExprNode node = OnLoopItem(statement as AssignmentNode, region, scope) ?? statement;
                if (node is AssignmentNode assign)
                {
                    if (assign.Name != null && assign.Value is LiteralNode { Template: not null })
                    {
                        filledTexts.Add(assign.Name);
                    }
                    else if (assign.Name != null && (assign.Operator == "+=" || JoinsText(assign.Value)))
                    {
                        joinedTexts.Add(assign.Name);
                    }
                    AnalyzeExpr(assign.Value, region, scope, ExprContext.Value);
                    TypeShape shape = Infer(assign.Value, region);
                    AnalyzeAssignmentTarget(assign, region, scope);
                    TextSpan nameSpan = NameSpanOf(assign, region);
                    int after = region.Source.ToSource(assign.Span.End);

                    if (assign.Name == null)
                    {
                        continue;
                    }

                    bool plain = assign.Operator == "=" && (assign.Target is IdentifierNode || assign.Target is VariableNode);
                    // In a .kscript file, x = 3 in a <do> declares x when it isn't in scope yet.
                    bool declareNew = !declare && plain && e.Name == "do" && attr == null && result.Markup.Syntax == SourceSyntax.Code
                        && scope.LookupVariable(assign.Name, nameSpan.Start) == null;
                    if (declare && plain || declareNew)
                    {
                        Symbol symbol = NewVariable(assign.Name, nameSpan, e, SymbolKind.Variable, shape);
                        scope.Declare(symbol, after);
                        if (assign.Value is LiteralNode { Kind: LiteralKind.String, Template: null } text)
                        {
                            literalTexts[symbol] = text.Value;
                        }
                    }
                    else
                    {
                        Symbol assigned = ReferenceVariable(assign.Name, nameSpan, scope, isWrite: true, mustBeMutable: true, offset: nameSpan.Start);
                        if (assign.Target is IdentifierNode) CheckOwnFieldWrite(assign.Name, nameSpan, assigned, region);
                        else if (assign.Target is VariableNode written) CheckOwnFieldWrite(assign.Name, region.Source.ToSource(written.Span), assigned, region);
                        if (plain && assigned?.DeclaredType is string declaredType)
                        {
                            // $count: int = 1, then $count = 'abc': the variable keeps its type, as the run does.
                            KeepsDeclaredType(assign, declaredType, shape, region, scope);
                        }
                        else if (plain)
                        {
                            Widen(assigned, shape);
                        }
                        else if (assign.Operator == "=" && assign.Target is IndexNode { Target: VariableNode or IdentifierNode }
                            && assigned?.DeclaredType is string listType && TypeText.ItemOf(TypeText.WithoutOptional(listType).Trim()) is string itemType)
                        {
                            // $scores: int[], then $scores[0] = 'high': an item keeps the list's item type, as the run does.
                            CheckTypedLiteral(assign.Value, itemType, region.Source, scope, region.Source.ToSource(assign.Span.Start));
                        }
                    }
                }
                else if (StatementElementOf(node, content, scope) is MarkupElement named)
                {
                    // locale(set: $code): a statement, read and checked as the element it names.
                    result.StatementElements.Add(named);
                    WalkElement(named, scope, markupMode: false, previous: null);
                }
                else
                {
                    if (attr != null && requireEffect && region.Parse.Nodes.Count == 1 && node is VariableNode toggled)
                    {
                        // A handler that is one value: on_click: $open flips a bool, on_click: $save calls a function or method.
                        TextSpan name = VariableNameSpan(toggled, region);
                        Symbol variable = scope.Lookup(toggled.Name, name.Start);
                        Symbol called = scope.Lookup(toggled.Name, int.MaxValue, includeMethods: true);
                        if (called?.Kind != SymbolKind.Function && scope.Lookup("this", name.Start)?.Shape is TypeShape self)
                            self.Methods.TryGetValue(toggled.Name, out called);
                        if ((variable == null || variable.Kind == SymbolKind.Function) && called?.Kind == SymbolKind.Function)
                        {
                            result.References.Add(new SymbolReference(called, name, false, false));
                            ReportIfDeprecated(called, name);
                            continue;
                        }
                        AnalyzeExpr(node, region, scope, ExprContext.Value);
                        string type = Infer(node, region).Type;
                        if (handlerShorthand == HandlerShorthands.Call)
                        {
                            if (variable != null && type is not (KType.Fn or KType.Any))
                                Report(name, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                                    $"call: needs a function or one of the component's methods, and ${toggled.Name} is {type}.");
                            continue;
                        }
                        if (type is KType.Bool)
                        {
                            ReferenceVariable(toggled.Name, name, scope, isWrite: true, mustBeMutable: true, offset: name.Start);
                            if (!attr.IsArgument)
                            {
                                // A page handler's value is an action: flipping a bool is toggle: $open.
                                TextSpan whole = region.Source.ToSource(node.Span);
                                Report(whole, DiagnosticSeverity.Error, DiagnosticCodes.StatementSyntax, HandlerShorthands.BareBoolMessage("$" + toggled.Name),
                                    new[] { new QuickFix($"Change to toggle: ${toggled.Name}", new TextChange(new TextSpan(whole.Start, 0), HandlerShorthands.Toggle + ": ")) });
                            }
                        }
                        else if (variable != null && type is not (KType.Fn or KType.Any))
                            Report(name, DiagnosticSeverity.Error, DiagnosticCodes.StatementSyntax,
                                $"A handler that is one value calls a function, and ${toggled.Name} is {type}. Write statements instead, such as {toggled.Name} = ….");
                        continue;
                    }
                    if (requireEffect)
                    {
                        AnalyzeExpr(node, region, scope, ExprContext.Value);
                    }
                    ExprNode effect = node;
                    while (effect is UnaryNode { Operator: "not" } negation) effect = negation.Operand;
                    // .save() in a method calls the record's own method.
                    if (effect is LambdaNode { DotName: not null } dotCall) effect = ExpressionParser.DotMethodCalls(dotCall.Body);
                    // @lib.size or @greet with no brackets names a value or a function without calling it.
                    bool isCall = effect is CommandCallNode { ArgumentList: not null } or MethodCallNode or CallNode or PipeNode;
                    if (requireEffect && effect is MethodCallNode dropped && DroppedResult(dropped, region) is string droppedMessage)
                    {
                        TextSpan whole = region.Source.ToSource(node.Span);
                        string target = dropped.Target is VariableNode held ? "$" + held.Name : null;
                        Report(whole, DiagnosticSeverity.Warning, DiagnosticCodes.StatementSyntax, droppedMessage,
                            target == null ? null : new[] { new QuickFix($"Write {target} = ...", new TextChange(new TextSpan(whole.Start, 0), target + " = ")) });
                    }
                    // $x++ and $total + : the syntax error says what's wrong, so "does nothing" would be a second report of it.
                    if (requireEffect && !isCall && node.DescendantsAndSelf().Any(n => n is ErrorNode)) continue;
                    if (!requireEffect || !isCall)
                    {
                        TextSpan whole = region.Source.ToSource(node.Span);
                        Report(whole, DiagnosticSeverity.Error, DiagnosticCodes.StatementSyntax,
                            !requireEffect ? "Expected an assignment such as $x = 3."
                            : effect is CommandCallNode reference ? NoEffectReference(reference, region, scope)
                            : effect is BinaryNode { Operator: "==" or "===", Left: VariableNode compared }
                                ? $"This compares ${compared.Name} and does nothing with the answer. To give ${compared.Name} a value, write ${compared.Name} = ...; to test it, write if ${compared.Name} == ... {{ }}."
                            : "This statement does nothing. Assign it ($x = ...) or call something.",
                            requireEffect ? NoEffectFixes(effect, whole) : null);
                    }
                }
            }
        }

        /// <summary>Values whose methods all give a new value and leave the one they're called on as it was.</summary>
        private static readonly HashSet<string> UnchangedValues = new(StringComparer.Ordinal) { KType.String, KType.Number, KType.Bool, KType.Date, KType.List, KType.Map };

        /// <summary>
        /// <c>$items->push(2)</c> or <c>$name->upper()</c> on a line of its own: text, numbers, lists and maps never change,
        /// so the method gives a new value, and a statement that drops it does nothing. Null when the call can do
        /// something on its own: it takes a function (<c>->each()</c>), or the script gives the type a method of its own.
        /// </summary>
        /// <summary>
        /// True inside expect_error { }, try { } and expect(..., throws: ...), where code can be there for the error it
        /// raises: ->to_number() on text, or 1 / 0, is what the test checks.
        /// </summary>
        private static bool ForTheError(ExpressionRegion region)
        {
            for (MarkupElement e = region.Element; e != null; e = e.Parent)
                if (e.Name is "expect_error" or "try" || (e.Name == "expect" && e.GetAttribute("throws") != null)) return true;
            return false;
        }

        private string DroppedResult(MethodCallNode call, ExpressionRegion region)
        {
            if (ForTheError(region)) return null;
            TypeShape receiver = Infer(call.Target, region);
            if (!UnchangedValues.Contains(receiver.Type) || receiver.Methods.ContainsKey(call.Name)) return null;
            List<CallableInfo> methods = catalog.MethodsFor(receiver.Type).Where(m => m.Name == call.Name).ToList();
            if (methods.Count == 0 || methods.Any(m => m.Signatures.Any(sig => sig.Parameters.Any(p => p.Type == KType.Fn || p.FunctionSignature != null))))
                return null;
            if (call.Arguments.Any(a => a.Value is LambdaNode or FunctionBlockNode)) return null;
            if (result.Symbols.Any(s => s.Kind == SymbolKind.Function && s.Name == call.Name && s.ExtensionOf != null)) return null;
            (string values, string fresh) = receiver.Type switch
            {
                KType.String => ("text never changes", "new text"),
                KType.List => ("lists never change", "a new list"),
                KType.Map => ("maps never change", "a new map"),
                KType.Date => ("dates never change", "a new date"),
                KType.Bool => ("true and false never change", "a new value"),
                _ => ("numbers never change", "a new number"),
            };
            string written = region.Source.Value.Substring(call.Span.Start, call.Span.Length).Trim();
            return call.Target is VariableNode held
                ? $"->{call.Name}() doesn't change ${held.Name}: {values}, so it gives {fresh}, and this line throws it away. Keep it: ${held.Name} = {written}."
                : $"->{call.Name}() gives {fresh}, and this line throws it away. Keep it: $result = {written}.";
        }

        /// <summary>The message for a statement that only names something: <c>@lib.size</c> reads a constant, <c>@greet</c> names a function.</summary>
        private string NoEffectReference(CommandCallNode reference, ExpressionRegion region, Scope scope)
        {
            string name = reference.Name;
            int dot = name.IndexOf('.');
            int at = region.Source.ToSource(reference.Span.Start);
            Symbol target = dot > 0 && scope.Lookup(name.Substring(0, dot), at) is Symbol { Kind: SymbolKind.Import } import
                ? (import.Members.TryGetValue(name.Substring(dot + 1), out Symbol member) ? member : null)
                : scope.Lookup(name, at, includeMethods: true);
            return target != null && target.Kind != SymbolKind.Function
                ? $"This statement does nothing: it reads @{name} and drops it. Assign it ($x = @{name}) or remove it."
                : $"This statement does nothing: @{name} without brackets is the function itself. Call it with @{name}() or remove it.";
        }

        /// <summary>Quick fixes for a statement with no effect: call it, when it names a function without brackets, and remove it.</summary>
        private IReadOnlyList<QuickFix> NoEffectFixes(ExprNode effect, TextSpan whole)
        {
            var fixes = new List<QuickFix>();
            if (effect is CommandCallNode { ArgumentList: null } reference && (!reference.Name.Contains('.', StringComparison.Ordinal) || IsImportedFunction(reference)))
            {
                fixes.Add(new QuickFix($"Call it: @{reference.Name}()", new TextChange(new TextSpan(whole.End, 0), "()")));
            }
            fixes.Add(new QuickFix("Remove the statement", new TextChange(StatementLine(whole), string.Empty)));
            return fixes;
        }

        private bool IsImportedFunction(CommandCallNode reference)
        {
            int dot = reference.Name.IndexOf('.');
            return result.RootScope.Lookup(reference.Name.Substring(0, dot), int.MaxValue) is Symbol { Kind: SymbolKind.Import } import
                && ((import.Members.TryGetValue(reference.Name.Substring(dot + 1), out Symbol member) && member.Kind == SymbolKind.Function)
                    || (import.Package != null && catalog.GetCommand(reference.Name.Substring(dot + 1)) != null));
        }

        /// <summary>The whole line a statement sits on, with its line break, when nothing else shares the line; else the statement.</summary>
        private TextSpan StatementLine(TextSpan statement)
        {
            string text = source.Text;
            int start = statement.Start;
            while (start > 0 && text[start - 1] is ' ' or '\t') start--;
            int end = statement.End;
            while (end < text.Length && text[end] is ' ' or '\t') end++;
            bool lineStart = start == 0 || text[start - 1] == '\n';
            bool lineEnd = end == text.Length || text[end] is '\r' or '\n';
            if (!lineStart || !lineEnd) return statement;
            if (end < text.Length && text[end] == '\r') end++;
            if (end < text.Length && text[end] == '\n') end++;
            return TextSpan.FromBounds(start, end);
        }

        /// <summary>A new value for a typed variable must fit its type: a literal is checked as the declaration's is, anything else by its kind.</summary>
        private void KeepsDeclaredType(AssignmentNode assign, string type, TypeShape shape, ExpressionRegion region, Scope scope)
        {
            int before = result.Diagnostics.Count;
            CheckTypedLiteral(assign.Value, type, region.Source, scope, region.Source.ToSource(assign.Span.Start));
            if (result.Diagnostics.Count == before) ReportKindForType(assign.Name, assign.Value, shape, type, region);
        }

        /// <summary>
        /// A list or map where a declared type wants one value (<c>$count: int = [1]</c>): the run can't convert it. A
        /// number where text is declared is fine: the run turns it into text.
        /// </summary>
        private void ReportKindForType(string name, ExprNode value, TypeShape shape, string type, ExpressionRegion region)
        {
            string problem = (shape?.Type is KType.List or KType.Map ? AssignProblem(shape, type) : null)
                ?? RecordProblem(shape, type, region.Source.ToSource(value.Span.Start));
            if (problem == null) return;
            Report(region.Source.ToSource(value.Span), DiagnosticSeverity.Error, DiagnosticCodes.InvalidTypedValue,
                $"${name} is declared {type}, but {problem}.");
        }

        private void AnalyzeAssignmentTarget(AssignmentNode assign, ExpressionRegion region, Scope scope)
        {
            // Index and member parts of the target ($x[$i].total = ...) are ordinary expressions.
            ExprNode t = assign.Target;
            // $repo.stras = 3: a record takes only its type's fields, when it is set as when it is read.
            if (t is MemberNode set)
            {
                CheckThisMember(set, region, scope);
                TypeShape record = set.Target is IdentifierNode named
                    ? scope.Lookup(named.Name, region.Source.ToSource(named.Span).Start)?.Shape
                    : Infer(set.Target, region);
                if (record != null)
                {
                    CheckRecordField(record, set, region);
                    if (record.Fields.TryGetValue(set.Name, out FieldInfo written))
                    {
                        ReferenceField(written, region.Source.ToSource(set.NameSpan), write: true);
                        // .color = .red: the field's type says what .red is.
                        if (assign.Operator == "=") ClaimDot(assign.Value, written.Shape, region);
                    }
                    CheckPrivate(record, set.Name, method: false, region.Source.ToSource(set.NameSpan), region);
                }
            }
            while (t is MemberNode || t is IndexNode)
            {
                if (t is IndexNode ix)
                {
                    AnalyzeExpr(ix.Index, region, scope, ExprContext.Value);
                    if (ix.Index is LiteralNode { Kind: LiteralKind.String } key)
                    {
                        writtenFields.Add(key.Value);
                    }
                    t = ix.Target;
                }
                else
                {
                    writtenFields.Add(((MemberNode)t).Name);
                    t = ((MemberNode)t).Target;
                }
            }
        }

        private static TextSpan NameSpanOf(AssignmentNode assign, ExpressionRegion region)
        {
            return region.Source.ToSource(assign.Target is VariableNode variable ? variable.NameSpan : assign.NameSpan);
        }
    }
}

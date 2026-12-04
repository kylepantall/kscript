using System.Linq.Expressions;
using System.Reflection;

using KScript.Syntax;
using KScript.Syntax.Markup;

namespace KScript.Runtime
{
    /// <summary>
    /// The second tier: a region whose statements are compiled into one .NET method (an expression tree), so a loop
    /// turn no longer calls a delegate for each statement and expression in it. Only the hot, plain shapes are
    /// written out here (variables, numbers, arithmetic and comparisons, list items, if, while, for over a range or
    /// list, break, continue, return); everything else calls the delegate the first tier made for it, so the two
    /// tiers behave the same, errors and their places included. A region with a loop in it is compiled the first
    /// time it runs; any other once it has run often enough to pay for the compiling.
    /// </summary>
    internal sealed partial class FastBlocks
    {
        /// <summary>KSCRIPT_NO_TREES=1 keeps regions in the first tier, to compare the two.</summary>
        internal static readonly bool Trees = System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled
            && Environment.GetEnvironmentVariable(EnvironmentVariables.NoTrees) != "1";

        private static readonly System.Reflection.PropertyInfo ChainHasValue = typeof(bool?).GetProperty(nameof(Nullable<bool>.HasValue));
        private static readonly System.Reflection.PropertyInfo ChainValue = typeof(bool?).GetProperty(nameof(Nullable<bool>.Value));

        /// <summary>How often a region without a loop runs before it is compiled to a method.</summary>
        private const int TreeAfter = 64;

        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private static readonly MethodInfo StepMethod = typeof(Interpreter).GetMethod(nameof(Interpreter.Step), Any);
        private static readonly MethodInfo TruthyMethod = typeof(Values).GetMethod(nameof(Values.Truthy), Any);
        private static readonly MethodInfo UnwrapMethod = typeof(Values).GetMethod(nameof(Values.Unwrap), Any, new[] { typeof(object) });
        private static readonly MethodInfo BoxNumber = typeof(Boxes).GetMethod(nameof(Boxes.Of), Any, new[] { typeof(double) });
        private static readonly MethodInfo BoxBool = typeof(Boxes).GetMethod(nameof(Boxes.Of), Any, new[] { typeof(bool) });
        private static readonly MethodInfo PlainNumbersMethod = typeof(Interpreter).GetMethod(nameof(Interpreter.PlainNumbers), Any);
        private static readonly MethodInfo CompareMethod = typeof(double).GetMethod(nameof(double.CompareTo), new[] { typeof(double) });
        private static readonly MethodInfo ReadIndexMethod = typeof(FastBlocks).GetMethod(nameof(ReadIndex), Any);
        private static readonly MethodInfo BinarySlowMethod = typeof(FastBlocks).GetMethod(nameof(BinarySlow), Any);
        private static readonly MethodInfo CombinedMethod = typeof(FastBlocks).GetMethod(nameof(Combined), Any);
        private static readonly MethodInfo AssignOutsideMethod = typeof(FastBlocks).GetMethod(nameof(AssignOutside), Any);
        private static readonly MethodInfo AssignThroughMethod = typeof(FastBlocks).GetMethod(nameof(AssignThrough), Any);
        private static readonly MethodInfo LoopItemsMethod = typeof(FastBlocks).GetMethod(nameof(LoopItems), Any);
        private static readonly MethodInfo StatementErrorMethod = typeof(FastBlocks).GetMethod(nameof(StatementError), Any);
        private static readonly MethodInfo ItemMethod = typeof(IReadOnlyList<object>).GetProperty("Item").GetMethod;
        private static readonly MethodInfo CountMethod = typeof(IReadOnlyCollection<object>).GetProperty("Count").GetMethod;
        private static readonly FieldInfo PendingField = typeof(Interpreter).GetField(nameof(Interpreter.Pending), Any);
        private static readonly FieldInfo SlotsField = typeof(Env).GetField(nameof(Env.Slots));

        /// <summary>A region that starts in the first tier and moves to a compiled method (see the class summary).</summary>
        private sealed class TieredBlock : Block
        {
            private readonly RegionBlock first;
            private readonly int slots;
            private Func<IReadOnlyList<MarkupNode>, Func<Env, ControlSignal>> build;
            private readonly IReadOnlyList<MarkupNode> nodes;
            private Func<Env, ControlSignal> compiled;
            private int runs;

            public TieredBlock(RegionBlock first, int slots, IReadOnlyList<MarkupNode> nodes, bool loops,
                Func<IReadOnlyList<MarkupNode>, Func<Env, ControlSignal>> build)
            {
                this.first = first;
                this.slots = slots;
                this.nodes = nodes;
                this.build = build;
                runs = loops ? TreeAfter : 0;
            }

            public override ControlSignal Run(Scope scope)
            {
                Func<Env, ControlSignal> fn = compiled;
                if (fn == null)
                {
                    var make = build;
                    if (make == null || ++runs < TreeAfter) return first.Run(scope);
                    build = null;
                    try
                    {
                        fn = make(nodes);
                    }
                    catch (Exception)
                    {
                        fn = null;
                    }
                    if (fn == null) return first.Run(scope);
                    compiled = fn;
                }
                object[] frame = new object[slots];
                for (int i = 0; i < frame.Length; i++) frame[i] = Unset;
                return fn(new Env(scope, frame));
            }
        }

        private static bool HasLoop(IReadOnlyList<MarkupNode> nodes) =>
            nodes.OfType<MarkupElement>().Any(e => e.Name is "for" or "while" || HasLoop(e.Children));

        /// <summary>What a tree being built needs at hand: the env, its slots, labels and locals.</summary>
        private sealed class Tree
        {
            public readonly ParameterExpression Env = Expression.Parameter(typeof(Env), "env");
            public readonly ParameterExpression Slots = Expression.Variable(typeof(object[]), "slots");
            // The statement running, for the place of an error that isn't placed yet.
            public readonly ParameterExpression At = Expression.Variable(typeof(int), "at");
            public readonly LabelTarget Exit = Expression.Label(typeof(ControlSignal), "exit");
            public readonly List<MarkupElement> Elements = new List<MarkupElement>();
            public readonly List<ParameterExpression> Locals = new List<ParameterExpression>();
            public readonly Stack<(LabelTarget Break, LabelTarget Continue)> Loops = new Stack<(LabelTarget, LabelTarget)>();

            public ParameterExpression Local(Type type, string name = null)
            {
                ParameterExpression p = Expression.Variable(type, name);
                Locals.Add(p);
                return p;
            }
        }

        /// <summary>The region compiled to one method, or null when it can't be.</summary>
        private Func<Env, ControlSignal> BuildTree(IReadOnlyList<MarkupNode> nodes)
        {
            var region = new Region();
            var root = new Lex(region, null);
            if (!Declare(nodes, root)) return null;
            var t = new Tree();
            Expression body = TreeStatements(nodes.OfType<MarkupElement>(), root, t);
            if (region.Refused) return null;
            ParameterExpression error = Expression.Variable(typeof(Exception), "error");
            Expression method = Expression.Block(typeof(ControlSignal), new[] { t.Slots, t.At }.Concat(t.Locals),
                Expression.Assign(t.Slots, Expression.Field(t.Env, SlotsField)),
                Expression.TryCatch(
                    Expression.Block(typeof(void), body, Expression.Return(t.Exit, Expression.Constant(null, typeof(ControlSignal)))),
                    Expression.Catch(error, Expression.Throw(Expression.Call(Expression.Constant(this), StatementErrorMethod, error,
                        Expression.ArrayIndex(Expression.Constant(t.Elements.ToArray()), t.At))))),
                Expression.Label(t.Exit, Expression.Constant(null, typeof(ControlSignal))));
            return Expression.Lambda<Func<Env, ControlSignal>>(method, t.Env).Compile();
        }

        /// <summary>What a statement's error becomes, as <see cref="Guarded"/> places it: at the statement, unless it has a place.</summary>
        private Exception StatementError(Exception ex, MarkupElement e)
        {
            switch (ex)
            {
                case KScriptException error:
                    Interpreter.Pending = null;
                    return it.DebugThrown(Interpreter.Located(error, module, e.Span.Start));
                case ControlSignal:
                    return ex;
                case OperationCanceledException when it.Options.Cancellation.IsCancellationRequested:
                    Interpreter.Pending = null;
                    return Interpreter.Located(new KScriptException("The script was stopped.", ErrorTypes.Cancelled), module, e.Span.Start);
            }
            if (Interpreter.Wrap(ex) is KScriptException wrapped)
            {
                Interpreter.Pending = null;
                return it.DebugThrown(Interpreter.Located(wrapped, module, e.Span.Start));
            }
            return ex;
        }

        #region Statements

        private Expression TreeStatements(IEnumerable<MarkupElement> elements, Lex lex, Tree t)
        {
            ParameterExpression chain = t.Local(typeof(bool?), "chain");
            var list = new List<Expression> { Expression.Assign(chain, Expression.Constant(null, typeof(bool?))) };
            foreach (MarkupElement e in elements) list.Add(TreeStatement(e, lex, chain, t));
            list.Add(Expression.Empty());
            return Expression.Block(typeof(void), list);
        }

        private Expression Mark(MarkupElement e, Tree t)
        {
            int at = t.Elements.IndexOf(e);
            if (at < 0)
            {
                at = t.Elements.Count;
                t.Elements.Add(e);
            }
            return Expression.Assign(t.At, Expression.Constant(at));
        }

        private Expression TreeStatement(MarkupElement e, Lex lex, ParameterExpression chain, Tree t)
        {
            Expression inline = null;
            try
            {
                ElementDefinition def = it.ResolveElement(module, e);
                if (def.Handler != null && def.Package is CorePackage)
                {
                    it.NormaliseArguments(module, e, def.Info);
                    inline = e.Name switch
                    {
                        "do" => TreeDo(e, lex, chain, t, declare: false, declareNew: module.IsCode),
                        "let" when e.GetAttribute("name") == null => TreeDo(e, lex, chain, t, declare: true, declareNew: false),
                        "set" when e.GetAttribute("name") == null => TreeDo(e, lex, chain, t, declare: false, declareNew: false),
                        "if" => TreeIf(e, lex, chain, t),
                        "elif" => TreeElif(e, lex, chain, t),
                        "else" => TreeElse(e, lex, chain, t),
                        "while" => TreeWhile(e, lex, chain, t),
                        "for" => TreeFor(e, def, lex, chain, t),
                        "break" => TreeLeave(new BreakSignal { Module = module, Offset = e.Span.Start }, chain, t),
                        "continue" => TreeLeave(new ContinueSignal { Module = module, Offset = e.Span.Start }, chain, t),
                        "return" => TreeReturn(e, lex, t),
                        _ => null,
                    };
                }
            }
            catch (Exception)
            {
                inline = null;
            }
            if (inline != null) return Expression.Block(typeof(void), Mark(e, t), Expression.Call(Expression.Constant(it), StepMethod), inline);

            // The first tier's statement, which counts its step and places its errors itself.
            Statement compiled = CompileStatement(e, lex);
            return Expression.Block(typeof(void),
                Mark(e, t),
                Expression.Assign(chain, Expression.Invoke(Expression.Constant(compiled), t.Env, chain)),
                TakePending(t));
        }

        /// <summary>After a first-tier statement: a return, break or continue it left is taken as the interpreter would.</summary>
        private Expression TakePending(Tree t)
        {
            ParameterExpression signal = t.Local(typeof(ControlSignal), "signal");
            Expression pending = Expression.Field(null, PendingField);
            var take = new List<Expression> { Expression.Assign(pending, Expression.Constant(null, typeof(ControlSignal))) };
            if (t.Loops.Count > 0)
            {
                (LabelTarget brk, LabelTarget cont) = t.Loops.Peek();
                take.Add(Expression.IfThen(Expression.TypeIs(signal, typeof(BreakSignal)), Expression.Goto(brk)));
                take.Add(Expression.IfThen(Expression.TypeIs(signal, typeof(ContinueSignal)), Expression.Goto(cont)));
            }
            take.Add(Expression.Return(t.Exit, signal));
            return Expression.Block(typeof(void),
                Expression.Assign(signal, pending),
                Expression.IfThen(Expression.NotEqual(signal, Expression.Constant(null, typeof(ControlSignal))), Expression.Block(typeof(void), take)));
        }

        private Expression TreeLeave(ControlSignal signal, ParameterExpression chain, Tree t)
        {
            var leave = new List<Expression> { Expression.Assign(chain, Expression.Constant(null, typeof(bool?))) };
            if (t.Loops.Count > 0) leave.Add(Expression.Goto(signal is BreakSignal ? t.Loops.Peek().Break : t.Loops.Peek().Continue));
            else leave.Add(Expression.Return(t.Exit, Expression.Constant(signal, typeof(ControlSignal))));
            return Expression.Block(typeof(void), leave);
        }

        private Expression TreeReturn(MarkupElement e, Lex lex, Tree t)
        {
            if (!PlainReturn(e)) return null;
            CorePackage.PlainReturns.AddOrUpdate(e, null);
            Expression value = e.GetAttribute("value") is { } a ? TreeText(a.Value, lex, t) : Expression.Constant(null);
            return Expression.Return(t.Exit, Expression.New(typeof(ReturnSignal).GetConstructor(new[] { typeof(object) }), value));
        }

        // <do>, and <let>/<set> without a name: assignments and expressions, one after another.
        private Expression TreeDo(MarkupElement e, Lex lex, ParameterExpression chain, Tree t, bool declare, bool declareNew)
        {
            DecodedText content = it.ContentOf(module, e);
            if (content == null || content.Value.Trim().Length == 0)
                return e.Name == "do" ? Expression.Assign(chain, Expression.Constant(null, typeof(bool?))) : null;
            ParseResult parsed = it.GetParse(module, content, Interpreter.ParseMode.Statements);
            var ctx = new EvalContext(module, content);
            var steps = new List<Expression>();
            foreach (ExprNode node in parsed.Nodes)
            {
                if (node is CallNode { Callee: IdentifierNode }) return null;
                steps.Add(node is AssignmentNode assignment ? TreeAssignment(assignment, ctx, lex, declare, declareNew, t) : TreeExpr(node, ctx, lex, t));
            }
            steps.Add(Expression.Assign(chain, Expression.Constant(null, typeof(bool?))));
            return Expression.Block(typeof(void), steps);
        }

        private Expression TreeAssignment(AssignmentNode node, EvalContext ctx, Lex lex, bool declare, bool declareNew, Tree t)
        {
            ExprNode target = node.Target;
            string op = node.Operator;
            string binary = op.Length == 2 && op[1] == '=' && op[0] != '?' ? op.Substring(0, 1) : null;
            bool plainTarget = target is VariableNode or IdentifierNode;
            ParameterExpression v = t.Local(typeof(object), "value");

            if (plainTarget)
            {
                bool mayDeclare = declareNew && op == "=";
                int own = lex.Slots.TryGetValue(node.Name, out int slot) ? slot : -1;
                Expression value = TreeExpr(node.Value, ctx, lex, t);
                if (declare) return Expression.Assign(Slot(t, own), value);
                LabelTarget done = Expression.Label("assigned");
                var steps = new List<Expression> { Expression.Assign(v, value) };
                foreach (int c in lex.Candidates(node.Name))
                {
                    ParameterExpression current = t.Local(typeof(object), "current");
                    Expression set = op == "="
                        ? v
                        : Expression.Call(Expression.Constant(this), CombinedMethod, current, v, Expression.Constant(binary, typeof(string)),
                            Expression.Constant(node), Expression.Constant(ctx));
                    steps.Add(Expression.Assign(current, Slot(t, c)));
                    steps.Add(Expression.IfThen(Expression.NotEqual(current, Expression.Constant(Unset)),
                        Expression.Block(Expression.Assign(Slot(t, c), set), Expression.Goto(done))));
                }
                steps.Add(Expression.Call(Expression.Constant(this), AssignOutsideMethod, t.Env, v, Expression.Constant(node), Expression.Constant(ctx),
                    Expression.Constant(lex), Expression.Constant(mayDeclare), Expression.Constant(own), Expression.Constant(binary, typeof(string))));
                steps.Add(Expression.Label(done));
                return Expression.Block(typeof(void), steps);
            }

            ExprNode root = Root(target);
            if (target is IndexNode or MemberNode && root is VariableNode or IdentifierNode && !(root is IdentifierNode { Name: "this", Span.Length: 0 }))
            {
                Expr container = Compile(Interpreter.AssignedThrough(target is IndexNode i ? i.Target : ((MemberNode)target).Target), ctx, lex);
                Expr key = target is IndexNode index ? Compile(index.Index, ctx, lex) : null;
                bool local = lex.Candidates(node.Name).Length > 0;
                string typedItems = !local && target is IndexNode { Target: VariableNode or IdentifierNode } ? node.Name : null;
                return Expression.Call(Expression.Constant(this), AssignThroughMethod, t.Env, TreeExpr(node.Value, ctx, lex, t), Expression.Constant(node),
                    Expression.Constant(target, typeof(ExprNode)), Expression.Constant(container, typeof(Expr)), Expression.Constant(key, typeof(Expr)),
                    Expression.Constant(local), Expression.Constant(typedItems, typeof(string)), Expression.Constant(ctx), Expression.Constant(lex));
            }

            // Anything else, as the first tier does it.
            Action<Env> assign = Assignment(node, ctx, lex, declare, declareNew);
            return Expression.Invoke(Expression.Constant(assign), t.Env);
        }

        private static Expression Slot(Tree t, int slot) => Expression.ArrayAccess(t.Slots, Expression.Constant(slot));

        /// <summary>A block's statements in a region: its own slots emptied, as a new scope would be, then each in turn.</summary>
        private Expression TreeBody(MarkupElement e, Lex lex, Tree t)
        {
            Lex inner = lex.Child(e) ?? throw new InvalidOperationException("A block the region didn't see.");
            return Expression.Block(typeof(void), Reset(inner, t).Append(TreeStatements(e.ChildElements, inner, t)));
        }

        private static IEnumerable<Expression> Reset(Lex lex, Tree t) =>
            lex.Own.Select(slot => (Expression)Expression.Assign(Slot(t, slot), Expression.Constant(Unset))).ToList();

        private Expression TreeIf(MarkupElement e, Lex lex, ParameterExpression chain, Tree t)
        {
            Expression test = TreeAttribute(e, "test", lex, t);
            if (test == null) return null;
            ParameterExpression ok = t.Local(typeof(bool), "ok");
            return Expression.Block(typeof(void),
                Expression.Assign(ok, Truthy(test, t)),
                Expression.IfThen(ok, TreeBody(e, lex, t)),
                Expression.Assign(chain, Expression.Convert(ok, typeof(bool?))));
        }

        private Expression TreeElif(MarkupElement e, Lex lex, ParameterExpression chain, Tree t)
        {
            Expression test = TreeAttribute(e, "test", lex, t);
            if (test == null) return null;
            ParameterExpression ok = t.Local(typeof(bool), "ok");
            return Expression.IfThenElse(Expression.Not(Expression.Property(chain, ChainHasValue)),
                Misplaced(e, lex, chain, t),
                Expression.IfThen(Expression.Not(Expression.Property(chain, ChainValue)),
                    Expression.Block(typeof(void),
                        Expression.Assign(ok, Truthy(test, t)),
                        Expression.IfThen(ok, TreeBody(e, lex, t)),
                        Expression.Assign(chain, Expression.Convert(ok, typeof(bool?))))));
        }

        private Expression TreeElse(MarkupElement e, Lex lex, ParameterExpression chain, Tree t) =>
            Expression.IfThenElse(Expression.Not(Expression.Property(chain, ChainHasValue)),
                Misplaced(e, lex, chain, t),
                Expression.Block(typeof(void),
                    Expression.IfThen(Expression.Not(Expression.Property(chain, ChainValue)), TreeBody(e, lex, t)),
                    Expression.Assign(chain, Expression.Constant(null, typeof(bool?)))));

        // An elif or else with no if before it: the interpreter's error.
        private Expression Misplaced(MarkupElement e, Lex lex, ParameterExpression chain, Tree t)
        {
            Statement misplaced = Interpreted(e, lex);
            return Expression.Block(typeof(void), Expression.Assign(chain, Expression.Invoke(Expression.Constant(misplaced), t.Env, chain)), TakePending(t));
        }

        /// <summary>A loop body, with break and continue thrown by something the interpreter ran inside it taken too.</summary>
        private Expression LoopBody(Expression body, LabelTarget brk, LabelTarget cont) =>
            Expression.TryCatch(Expression.Block(typeof(void), body),
                Expression.Catch(typeof(BreakSignal), Expression.Goto(brk)),
                Expression.Catch(typeof(ContinueSignal), Expression.Goto(cont)));

        private Expression TreeWhile(MarkupElement e, Lex lex, ParameterExpression chain, Tree t)
        {
            Expression test = TreeAttribute(e, "test", lex, t);
            if (test == null) return null;
            LabelTarget brk = Expression.Label("break"), cont = Expression.Label("continue");
            Expression body;
            t.Loops.Push((brk, cont));
            try
            {
                body = TreeBody(e, lex, t);
            }
            finally
            {
                t.Loops.Pop();
            }
            return Expression.Block(typeof(void),
                Expression.Loop(Expression.Block(typeof(void),
                    Mark(e, t),
                    Expression.Call(Expression.Constant(it), StepMethod),
                    Expression.IfThen(Expression.Not(Truthy(test, t)), Expression.Goto(brk)),
                    LoopBody(body, brk, cont),
                    Expression.Label(cont)), brk),
                Expression.Assign(chain, Expression.Constant(null, typeof(bool?))));
        }

        private Expression TreeFor(MarkupElement e, ElementDefinition def, Lex lex, ParameterExpression chain, Tree t)
        {
            if (e.GetAttribute("each") == null || e.GetAttribute("in") == null || e.GetAttribute("at") != null) return null;
            Lex inner = lex.Child(e) ?? throw new InvalidOperationException("A loop the region didn't see.");
            string[] names = e.GetAttribute("each").ValueText.Split(',').Select(n => n.Trim().TrimStart('$')).Where(n => n.Length > 0).ToArray();
            if (names.Length is 0 or > 2 || inner.Slots.ContainsKey("loop") || inner.Slots.ContainsKey(DotMembers.LoopItemVariable)) return null;
            int first = inner.Slots[names[0]];
            int second = names.Length > 1 ? inner.Slots[names[1]] : -1;
            Expr source = LoopSource(e, lex);

            ParameterExpression items = t.Local(typeof(IReadOnlyList<object>), "items");
            ParameterExpression keys = t.Local(typeof(object[]), "keys");
            ParameterExpression count = t.Local(typeof(int), "count");
            ParameterExpression i = t.Local(typeof(int), "i");
            LabelTarget brk = Expression.Label("break"), cont = Expression.Label("continue");
            Expression statements;
            t.Loops.Push((brk, cont));
            try
            {
                statements = TreeStatements(e.ChildElements, inner, t);
            }
            finally
            {
                t.Loops.Pop();
            }

            var turn = new List<Expression>(Reset(inner, t));
            Expression item = Expression.Call(items, ItemMethod, i);
            if (second >= 0)
            {
                turn.Add(Expression.Assign(Slot(t, first), Expression.Condition(Expression.Equal(keys, Expression.Constant(null, typeof(object[]))),
                    Expression.Call(BoxNumber, Expression.Convert(i, typeof(double))), Expression.ArrayIndex(keys, i))));
                turn.Add(Expression.Assign(Slot(t, second), item));
            }
            else turn.Add(Expression.Assign(Slot(t, first), item));
            turn.Add(LoopBody(statements, brk, cont));

            return Expression.Block(typeof(void),
                Expression.Assign(items, Expression.Call(Expression.Constant(this), LoopItemsMethod, Expression.Constant(e), Expression.Constant(def),
                    Expression.Constant(lex), t.Env, chain, Expression.Invoke(Expression.Constant(source), t.Env), keys)),
                Expression.Assign(count, Expression.Property(items, typeof(IReadOnlyCollection<object>).GetProperty("Count"))),
                Expression.Assign(i, Expression.Constant(0)),
                Expression.Loop(Expression.Block(typeof(void),
                    Expression.IfThen(Expression.GreaterThanOrEqual(i, count), Expression.Goto(brk)),
                    Expression.Block(typeof(void), turn),
                    Expression.Label(cont),
                    Expression.PostIncrementAssign(i)), brk),
                Expression.Assign(chain, Expression.Convert(Expression.GreaterThan(count, Expression.Constant(0)), typeof(bool?))));
        }

        /// <summary>What a loop walks, with its value worked out: a range or list as it is, anything else as the interpreter takes it.</summary>
        private IReadOnlyList<object> LoopItems(MarkupElement e, ElementDefinition def, Lex lex, Env env, bool? chain, object source, out object[] keys)
        {
            keys = null;
            switch (Values.Unwrap(source))
            {
                case NumberRange numbers:
                    return numbers;
                case List<object> list:
                    return list.ToArray();
            }
            var run = new ElementRun(it, module, e, def, Materialize(env, lex), chain);
            (IReadOnlyList<object> items, object[] found, _) = CorePackage.ForItems(run, () => source);
            keys = found;
            return items;
        }

        #endregion

        #region Expressions

        private Expression TreeAttribute(MarkupElement e, string name, Lex lex, Tree t)
        {
            MarkupAttribute a = e.GetAttribute(name);
            if (a == null) return null;
            if (a.Value == null) return Expression.Constant(Boxes.True);
            return TreeText(a.Value, lex, t);
        }

        private Expression TreeText(DecodedText text, Lex lex, Tree t)
        {
            ParseResult parsed = it.GetParse(module, text, Interpreter.ParseMode.Expression);
            return TreeExpr(parsed.Root, new EvalContext(module, text), lex, t);
        }

        private static Expression Truthy(Expression value, Tree t)
        {
            // and/or boxes its answer: take the bool before it is boxed.
            if (value is MethodCallExpression call && call.Method == BoxBool) return call.Arguments[0];
            ParameterExpression v = t.Local(typeof(object), "test");
            return Expression.Block(typeof(bool),
                Expression.Assign(v, value),
                Expression.Condition(Expression.TypeIs(v, typeof(bool)), Expression.Unbox(v, typeof(bool)), Expression.Call(TruthyMethod, v)));
        }

        /// <summary>An expression as an object; what isn't written out here calls the first tier's delegate for it.</summary>
        private Expression TreeExpr(ExprNode node, EvalContext ctx, Lex lex, Tree t)
        {
            Expr first = Compile(node, ctx, lex);
            Expression fallback = Expression.Invoke(Expression.Constant(first), t.Env);
            if (node is BinaryNode or MemberNode && Interpreter.MayBeCompound(node)) return fallback;
            switch (node)
            {
                case LiteralNode { FenceTag: null, Kind: LiteralKind.Number, Memo: double } number:
                    return Expression.Constant(number.Memo, typeof(object));

                case VariableNode v when lex != null:
                {
                    int[] candidates = lex.Candidates(v.Name);
                    if (candidates.Length == 0) return fallback;
                    ParameterExpression value = t.Local(typeof(object), v.Name);
                    LabelTarget found = Expression.Label(typeof(object), "found");
                    var steps = new List<Expression>();
                    foreach (int c in candidates)
                    {
                        steps.Add(Expression.Assign(value, Slot(t, c)));
                        steps.Add(Expression.IfThen(Expression.NotEqual(value, Expression.Constant(Unset)), Expression.Return(found, value)));
                    }
                    steps.Add(Expression.Label(found, fallback));
                    return Expression.Block(typeof(object), steps);
                }

                case IndexNode index:
                    return Expression.Call(Expression.Constant(this), ReadIndexMethod,
                        TreeExpr(index.Target, ctx, lex, t), TreeExpr(index.Index, ctx, lex, t), Expression.Constant(index), Expression.Constant(ctx), t.Env);

                case BinaryNode bin:
                    return TreeBinary(bin, ctx, lex, t) ?? fallback;
            }
            return fallback;
        }

        private Expression TreeBinary(BinaryNode bin, EvalContext ctx, Lex lex, Tree t)
        {
            string op = bin.Operator;
            switch (op)
            {
                case "and":
                    return Expression.Call(BoxBool, Expression.AndAlso(Truthy(TreeExpr(bin.Left, ctx, lex, t), t), Truthy(TreeExpr(bin.Right, ctx, lex, t), t)));
                case "or":
                    return Expression.Call(BoxBool, Expression.OrElse(Truthy(TreeExpr(bin.Left, ctx, lex, t), t), Truthy(TreeExpr(bin.Right, ctx, lex, t), t)));
                case "??" or ".":
                    return null;
            }
            if (op is "==" or "!=" or "===" or "!==" && (bin.Left is CommandCallNode { ArgumentList: null } || bin.Right is CommandCallNode { ArgumentList: null }))
                return null;
            ParameterExpression a = t.Local(typeof(object), "a"), b = t.Local(typeof(object), "b");
            ParameterExpression x = t.Local(typeof(double), "x"), y = t.Local(typeof(double), "y");
            ParameterExpression result = t.Local(typeof(object), "result");
            Expression slow = Expression.Call(Expression.Constant(this), BinarySlowMethod, Expression.Constant(op), a, b, Expression.Constant(bin), Expression.Constant(ctx));
            Expression both = Expression.AndAlso(Expression.TypeIs(a, typeof(double)), Expression.TypeIs(b, typeof(double)));
            Expression unboxed = Expression.Block(Expression.Assign(x, Expression.Unbox(a, typeof(double))), Expression.Assign(y, Expression.Unbox(b, typeof(double))));
            Expression plain;
            switch (op)
            {
                case "+" or "-" or "*":
                {
                    // As PlainNumbers: past 2^53 the interpreter works it out exactly.
                    ParameterExpression r = t.Local(typeof(double), "r");
                    Expression computed = op switch
                    {
                        "+" => Expression.Add(x, y),
                        "-" => Expression.Subtract(x, y),
                        _ => Expression.Multiply(x, y),
                    };
                    plain = Expression.Block(typeof(object),
                        unboxed,
                        Expression.Assign(r, computed),
                        Expression.Condition(Expression.GreaterThanOrEqual(Expression.Call(typeof(Math).GetMethod(nameof(Math.Abs), new[] { typeof(double) }), r),
                                Expression.Constant(WholeNumbers.SafeLimit)),
                            slow, Expression.Call(BoxNumber, r)));
                    break;
                }
                case "<" or "<=" or ">" or ">=":
                {
                    Expression compare = Expression.Call(x, CompareMethod, y);
                    Expression zero = Expression.Constant(0);
                    Expression holds = op switch
                    {
                        "<" => Expression.LessThan(compare, zero),
                        "<=" => Expression.LessThanOrEqual(compare, zero),
                        ">" => Expression.GreaterThan(compare, zero),
                        _ => Expression.GreaterThanOrEqual(compare, zero),
                    };
                    plain = Expression.Block(typeof(object), unboxed, Expression.Call(BoxBool, holds));
                    break;
                }
                case "==" or "!=":
                    plain = Expression.Block(typeof(object), unboxed, Expression.Call(BoxBool, op == "==" ? Expression.Equal(x, y) : Expression.NotEqual(x, y)));
                    break;
                default:
                    plain = Expression.Block(typeof(object),
                        unboxed,
                        Expression.Assign(result, Expression.Call(PlainNumbersMethod, Expression.Constant(op), x, y)),
                        Expression.Condition(Expression.NotEqual(result, Expression.Constant(null)), result, slow));
                    break;
            }
            return Expression.Block(typeof(object),
                Expression.Assign(a, TreeExpr(bin.Left, ctx, lex, t)),
                Expression.Assign(b, TreeExpr(bin.Right, ctx, lex, t)),
                Expression.Condition(both, plain, slow));
        }

        #endregion
    }
}

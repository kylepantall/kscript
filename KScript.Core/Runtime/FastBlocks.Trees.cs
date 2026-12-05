using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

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
    /// <para>
    /// In the method each of the region's variables is a pair of .NET locals: the value as an object, and, when it is
    /// a plain number, the number itself with the object set to <see cref="Number"/>. Adding two numbers is then an
    /// add of two doubles with nothing made on the heap. What is written to a local is written to the variable's
    /// <see cref="Cell"/> too, so the first tier's delegates and the interpreter see every variable as it is; the
    /// locals are read back from the cells after a delegate that may have set one.
    /// </para>
    /// </summary>
    internal sealed partial class FastBlocks
    {
        /// <summary>KSCRIPT_NO_TREES=1 keeps regions in the first tier, to compare the two.</summary>
        internal static readonly bool Trees = System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled
            && Environment.GetEnvironmentVariable(EnvironmentVariables.NoTrees) != "1";

        private static readonly System.Reflection.PropertyInfo RangeStart = typeof(NumberRange).GetProperty(nameof(NumberRange.Start), Any);
        private static readonly System.Reflection.PropertyInfo RangeStep = typeof(NumberRange).GetProperty(nameof(NumberRange.Step), Any);
        private static readonly System.Reflection.PropertyInfo RangeCount = typeof(NumberRange).GetProperty(nameof(NumberRange.Count), Any);

        /// <summary>How often a region without a loop runs before it is compiled to a method.</summary>
        private const int TreeAfter = 64;

        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private static readonly MethodInfo StepCheckMethod = typeof(Interpreter).GetMethod(nameof(Interpreter.StepCheck), Any);
        private static readonly MethodInfo StepDueMethod = typeof(FastBlocks).GetMethod(nameof(StepDue), Any);
        private static readonly FieldInfo StepsField = typeof(Interpreter).GetField(nameof(Interpreter.steps), Any);
        private static readonly FieldInfo StepStopField = typeof(Interpreter).GetField(nameof(Interpreter.stepStop), Any);
        private static readonly MethodInfo TruthyMethod = typeof(Values).GetMethod(nameof(Values.Truthy), Any);
        private static readonly MethodInfo BoxNumber = typeof(Boxes).GetMethod(nameof(Boxes.Of), Any, new[] { typeof(double) });
        private static readonly MethodInfo BoxDualMethod = typeof(FastBlocks).GetMethod(nameof(BoxDual), Any);
        private static readonly MethodInfo BoxBool = typeof(Boxes).GetMethod(nameof(Boxes.Of), Any, new[] { typeof(bool) });
        private static readonly MethodInfo AbsMethod = typeof(Math).GetMethod(nameof(Math.Abs), new[] { typeof(double) });
        private static readonly MethodInfo FloorMethod = typeof(Math).GetMethod(nameof(Math.Floor), new[] { typeof(double) });
        private static readonly MethodInfo ReadIndexAtMethod = typeof(FastBlocks).GetMethod(nameof(ReadIndexAt), Any);
        private static readonly MethodInfo BinaryAtMethod = typeof(FastBlocks).GetMethod(nameof(BinaryAt), Any);
        private static readonly MethodInfo NegateAtMethod = typeof(FastBlocks).GetMethod(nameof(NegateAt), Any);
        private static readonly MethodInfo CombinedAtMethod = typeof(FastBlocks).GetMethod(nameof(CombinedAt), Any);
        private static readonly MethodInfo AssignOutsideAtMethod = typeof(FastBlocks).GetMethod(nameof(AssignOutsideAt), Any);
        private static readonly MethodInfo AssignOutsideOrDeclareAtMethod = typeof(FastBlocks).GetMethod(nameof(AssignOutsideOrDeclareAt), Any);
        private static readonly MethodInfo AssignThroughAtMethod = typeof(FastBlocks).GetMethod(nameof(AssignThroughAt), Any);
        private static readonly MethodInfo SetItemAtMethod = typeof(FastBlocks).GetMethod(nameof(SetItemAt), Any);
        private static readonly MethodInfo RunStatementMethod = typeof(FastBlocks).GetMethod(nameof(RunStatement), Any);
        private static readonly MethodInfo RunExprMethod = typeof(FastBlocks).GetMethod(nameof(RunExpr), Any);
        private static readonly MethodInfo RunAssignMethod = typeof(FastBlocks).GetMethod(nameof(RunAssign), Any);
        private static readonly MethodInfo ScopeHasMethod = typeof(FastBlocks).GetMethod(nameof(ScopeHas), Any);
        private static readonly MethodInfo LoopItemsMethod = typeof(FastBlocks).GetMethod(nameof(LoopItems), Any);
        private static readonly MethodInfo LoopRangeMethod = typeof(Interpreter).GetMethod(nameof(Interpreter.LoopRange), Any);
        private static readonly MethodInfo LoopCountMethod = typeof(NumberRange).GetMethod(nameof(NumberRange.LoopCount), Any);
        private static readonly MethodInfo StatementErrorMethod = typeof(FastBlocks).GetMethod(nameof(StatementError), Any);
        private static readonly MethodInfo OuterHasMethod = typeof(FastBlocks).GetMethod(nameof(OuterHas), Any);
        private static readonly MethodInfo ReadOuterMethod = typeof(FastBlocks).GetMethod(nameof(ReadOuter), Any);
        private static readonly MethodInfo SettleMethod = typeof(FastBlocks).GetMethod(nameof(Settle), Any);
        private static readonly MethodInfo ItemMethod = typeof(IReadOnlyList<object>).GetProperty("Item").GetMethod;
        private static readonly PropertyInfo CountProperty = typeof(IReadOnlyCollection<object>).GetProperty("Count");
        private static readonly PropertyInfo ListItem = typeof(List<object>).GetProperty("Item");
        private static readonly PropertyInfo ListCount = typeof(List<object>).GetProperty("Count");
        private static readonly MethodInfo ListAdd = typeof(List<object>).GetMethod("Add");
        private static readonly MethodInfo CallCommandMethod = typeof(FastBlocks).GetMethod(nameof(CallCommand), Any);
        private static readonly MethodInfo CoreMethodMethod = typeof(Interpreter).GetMethod(nameof(Interpreter.CoreMethod), Any);
        private static readonly MethodInfo MethodSlowMethod = typeof(FastBlocks).GetMethod(nameof(MethodSlow), Any);
        private static readonly MethodInfo NewArgsMethod = typeof(FastBlocks).GetMethod(nameof(NewArgs), Any);
        private static readonly MethodInfo MemberAtMethod = typeof(FastBlocks).GetMethod(nameof(MemberAt), Any);
        private static readonly MethodInfo MapTryGet = typeof(Dictionary<string, object>).GetMethod(nameof(Dictionary<string, object>.TryGetValue));
        private static readonly PropertyInfo MapItem = typeof(Dictionary<string, object>).GetProperty("Item");
        private static readonly MethodInfo IsConstMethod = typeof(FastBlocks).GetMethod(nameof(IsConst), Any);
        private static readonly FieldInfo PendingField = typeof(Interpreter).GetField(nameof(Interpreter.Pending), Any);
        private static readonly FieldInfo OuterValueValue = typeof(OuterValue).GetField(nameof(OuterValue.Value));
        private static readonly FieldInfo OuterValueOwn = typeof(OuterValue).GetField(nameof(OuterValue.Own));
        private static readonly FieldInfo EnvScopeField = typeof(Env).GetField(nameof(Env.Scope));
        private static readonly ConstructorInfo EnvConstructor = typeof(Env).GetConstructor(new[] { typeof(Scope), typeof(Cell[]) });
        private static readonly MethodInfo OwnScopeMethod = typeof(FastBlocks).GetMethod(nameof(OwnScope), Any);
        private static readonly MethodInfo ReadAroundMethod = typeof(FastBlocks).GetMethod(nameof(ReadAround), Any);
        private static readonly MethodInfo CallAroundMethod = typeof(FastBlocks).GetMethod(nameof(CallAround), Any);
        private static readonly FieldInfo SlotsField = typeof(Env).GetField(nameof(Env.Slots));
        private static readonly FieldInfo CellO = typeof(Cell).GetField(nameof(Cell.O));
        private static readonly FieldInfo CellD = typeof(Cell).GetField(nameof(Cell.D));

        private static readonly Expression NumberTag = Expression.Constant(Number, typeof(object));
        private static readonly Expression UnsetTag = Expression.Constant(Unset, typeof(object));
        // The chain of an if, elif and else, which the first tier keeps as a bool?, is an int in the method: none, held
        // or not. A bool? in the method is a struct made and read through its address, and kept in the method's frame.
        private static readonly Expression NoChain = Expression.Constant(0), ChainHeld = Expression.Constant(1), ChainFailed = Expression.Constant(2);
        private static readonly MethodInfo ChainOfMethod = typeof(FastBlocks).GetMethod(nameof(ChainOf), Any);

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

            /// <summary>A function's body, whose method can also run a call that has no scope yet (see RunCall).</summary>
            public TieredBlock(RegionBlock first, int slots, IReadOnlyList<MarkupNode> nodes, bool loops, string[] parameters,
                Func<IReadOnlyList<MarkupNode>, string[], FunctionMethod> build)
                : this(first, slots, nodes, loops, null)
            {
                this.parameters = parameters;
                this.build = list =>
                {
                    FunctionMethod method = build(list, parameters);
                    if (method == null) return null;
                    call = method;
                    return env => method(null, env.Scope, null, env.Slots);
                };
            }

            // For a function's body: its parameters' names, and the method once it is made.
            private readonly string[] parameters;
            private FunctionMethod call;

            public override ControlSignal RunCall(Scope closure, string[] names, object[] values, out object returned)
            {
                FunctionMethod method = call;
                if (method == null || !ReferenceEquals(names, parameters) && !names.AsSpan().SequenceEqual(parameters))
                    return base.RunCall(closure, names, values, out returned);
                ControlSignal signal = method(closure, null, values, Frame(slots));
                if (signal != Returning)
                {
                    returned = null;
                    return signal;
                }
                returned = ReturnedValue;
                ReturnedValue = null;
                return null;
            }

            public override ControlSignal Run(Scope scope)
            {
                ControlSignal signal = Execute(scope);
                if (signal != Returning) return signal;
                object value = ReturnedValue;
                ReturnedValue = null;
                return new ReturnSignal(value);
            }

            // The method's return leaves its value aside rather than making a signal (see TreeReturn).
            public override ControlSignal RunFunction(Scope scope, out object returned)
            {
                ControlSignal signal = Execute(scope);
                if (signal != Returning)
                {
                    returned = null;
                    return signal;
                }
                returned = ReturnedValue;
                ReturnedValue = null;
                return null;
            }

            // The block's signal as it ran, with Returning for a return the method made.
            private ControlSignal Execute(Scope scope)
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
                return fn(new Env(scope, Frame(slots)));
            }
        }

        /// <summary>
        /// A function body's method: run with the scope of the call (<c>own</c>), or for a call that gave every
        /// parameter, with the closure and the values, the scope then made only if something could see it.
        /// </summary>
        internal delegate ControlSignal FunctionMethod(Scope closure, Scope own, object[] values, Cell[] slots);

        /// <summary>What a compiled method's return gives back, beside <see cref="Returning"/>, until its block takes it.</summary>
        [ThreadStatic]
        private static object ReturnedValue;

        /// <summary>A compiled method's return: the value is in <see cref="ReturnedValue"/>. Never leaves its block.</summary>
        private static readonly ControlSignal Returning = new ReturnSignal(null);

        private static readonly FieldInfo ReturnedField = typeof(FastBlocks).GetField(nameof(ReturnedValue), Any);

        private static bool HasLoop(IReadOnlyList<MarkupNode> nodes) =>
            nodes.OfType<MarkupElement>().Any(e => e.Name is "for" or "while" || HasLoop(e.Children));

        /// <summary>A variable of the scope the region started in, kept at hand between the calls that could change it.</summary>
        private sealed class Outer
        {
            public ParameterExpression O, D;
            // The count of slow calls (Tree.Calls) the copy was read at; -1 when there is no copy.
            public ParameterExpression Seen;
            // 0 not looked at yet, 1 the scope's own plain variable, which may be kept, 2 anything else.
            public ParameterExpression Own;
        }

        /// <summary>What a tree being built needs at hand: the env, its cells, labels and locals.</summary>
        private sealed class Tree
        {
            public ParameterExpression Env;
            public readonly ParameterExpression Slots = Expression.Variable(typeof(Cell[]), "slots");
            // The env's scope. Calls out of the method are given the env in its parts, scope and slots: an env passed
            // whole is copied for each call, and each copy takes a place in the method's frame that is cleared on entry.
            public readonly ParameterExpression InScope = Expression.Variable(typeof(Scope), "scope");
            // The statement running, for the place of an error that isn't placed yet.
            public readonly ParameterExpression At = Expression.Variable(typeof(int), "at");
            // Counts the calls out of the method that could have run any code at all, so what was read before one
            // (a variable of the scope outside, whether that scope has a name) is read again after it.
            public readonly ParameterExpression Calls = Expression.Variable(typeof(int), "calls");
            public readonly LabelTarget Exit = Expression.Label(typeof(ControlSignal), "exit");
            public readonly List<MarkupElement> Elements = new List<MarkupElement>();
            public readonly List<ParameterExpression> Locals = new List<ParameterExpression>();
            public readonly List<Expression> Start = new List<Expression>();
            public readonly Stack<(LabelTarget Break, LabelTarget Continue)> Loops = new Stack<(LabelTarget, LabelTarget)>();
            // For each loop being written, how many of its own statements were left to the first tier.
            public readonly Stack<int[]> Left = new Stack<int[]>();
            public readonly Stack<List<ParameterExpression>> Temps = new Stack<List<ParameterExpression>>();
            public readonly Dictionary<string, Outer> Outers = new Dictionary<string, Outer>(StringComparer.Ordinal);
            // The slots that keep their value from one turn of their block to the next (see Kept), and for each the
            // count of slow calls at which the scope outside was last seen not to have the name.
            public readonly Dictionary<int, ParameterExpression> Kept = new Dictionary<int, ParameterExpression>();
            public ParameterExpression[] O, D;
            // The nests of number loops being written (see FastBlocks.Loops), innermost last. A nest's second copy
            // hands back to the middle of the first: every local of the first belongs to the method, as a jump can't
            // enter a block that has locals of its own.
            public readonly List<Nest> Nests = new List<Nest>();
            public Nest Nest => Nests.Count > 0 ? Nests[Nests.Count - 1] : null;
            public readonly Dictionary<MarkupElement, LabelTarget> Resume = new Dictionary<MarkupElement, LabelTarget>();
            public readonly Dictionary<MarkupElement, Turn> Turns = new Dictionary<MarkupElement, Turn>();

            /// <summary>Where a nest's second copy hands a statement back.</summary>
            public LabelTarget ResumeAt(MarkupElement e) => Resume.TryGetValue(e, out LabelTarget l) ? l : Resume[e] = Expression.Label("resume");

            public Turn TurnOf(MarkupElement e)
            {
                if (Turns.TryGetValue(e, out Turn turn)) return turn;
                return Turns[e] = new Turn
                {
                    I = Local(typeof(int), "i"),
                    Count = Local(typeof(int), "count"),
                    From = Local(typeof(double), "from"),
                    By = Local(typeof(double), "by"),
                    Items = Local(typeof(IReadOnlyList<object>), "items"),
                };
            }

            public ParameterExpression Local(Type type, string name = null)
            {
                ParameterExpression p = Expression.Variable(type, name);
                Locals.Add(p);
                return p;
            }

            /// <summary>A local for the statement being written; the method reuses it for the next one.</summary>
            public ParameterExpression Temp(Type type, string name = null)
            {
                ParameterExpression p = Expression.Variable(type, name);
                if (Temps.Count > 0 && Nest == null) Temps.Peek().Add(p);
                else Locals.Add(p);
                return p;
            }

            // Steps counted in the method and not yet added to the interpreter's count, and how many more it can
            // count before a check is due: a count kept in the interpreter would be read and written through memory
            // by every statement, each waiting on the one before.
            // In a function's body (see FunctionMethod): its parameters' names, the closure and the call's values. The
            // scope is null until something that could see it is called, and is made then (see Scope).
            public string[] Parameters;
            public ParameterExpression Closure, Values;

            /// <summary>Where a parameter is among the values, or -1 for any other name (and outside a function's body).</summary>
            public int Parameter(string name) => Parameters == null ? -1 : Array.IndexOf(Parameters, name);

            /// <summary>
            /// The scope the region started in, for a call out that is given it. In a function's body that has none yet,
            /// it is made here, as the call would have made it: a child of the closure with the parameters declared.
            /// </summary>
            public Expression Scope() => Parameters == null ? InScope
                : Expression.Coalesce(InScope, Expression.Assign(InScope, Expression.Call(OwnScopeMethod, Closure, Expression.Constant(Parameters), Values)));

            /// <summary>The scope to ask whether a name other than a parameter is there: the closure while there is no scope.</summary>
            public Expression Around() => Parameters == null ? InScope : Expression.Coalesce(InScope, Closure);

            /// <summary>The env, for a call out that is given it whole.</summary>
            public Expression EnvNow() => Parameters == null ? Env : Expression.New(EnvConstructor, Scope(), Slots);

            public readonly ParameterExpression Counted = Expression.Variable(typeof(long), "counted");
            public readonly ParameterExpression Budget = Expression.Variable(typeof(long), "budget");
            public Expression Interpreter;

            private Expression Steps => Expression.Field(Interpreter, StepsField);

            /// <summary>Before a call out of the method: the interpreter's count is brought up to date.</summary>
            public Expression Leaving() => Expression.Block(typeof(void),
                Expression.AddAssign(Steps, Counted),
                // What is left of the budget stays right when nothing sets it again after the call.
                Expression.SubtractAssign(Budget, Counted),
                Expression.Assign(Counted, Expression.Constant(0L)));

            /// <summary>After a call that counts steps but can't change a variable.</summary>
            public Expression Back() => Expression.Assign(Budget, Expression.Subtract(Expression.Field(Interpreter, StepStopField), Steps));

            /// <summary>After a call out of the method that could have run any code.</summary>
            public Expression Called() => Expression.Block(typeof(void), Expression.PreIncrementAssign(Calls), Back());

            /// <summary>As Interpreter.Step; the check that is due now and then is out of the method (see StepDue).</summary>
            public Expression Step() => Expression.IfThen(
                Expression.GreaterThanOrEqual(Expression.PreIncrementAssign(Counted), Budget),
                Expression.Block(typeof(void),
                    Expression.Assign(Budget, Expression.Call(StepDueMethod, Interpreter, Counted)),
                    Expression.Assign(Counted, Expression.Constant(0L))));
        }

        /// <summary>
        /// A step check the method's count came due for: the steps it counted are brought to the interpreter, which checks
        /// them if they reach its stop, and the steps left before the next check are given back. Leaving, the check
        /// and Back, written out of the method.
        /// </summary>
        private static long StepDue(Interpreter it, long counted)
        {
            it.steps += counted;
            if (it.steps >= it.stepStop) it.StepCheck();
            return it.stepStop - it.steps;
        }

        /// <summary>The region compiled to one method, or null when it can't be.</summary>
        private Func<Env, ControlSignal> BuildTree(IReadOnlyList<MarkupNode> nodes)
        {
            var env = Expression.Parameter(typeof(Env), "env");
            Expression method = RegionMethod(nodes, t => t.Env = env,
                t => new Expression[] { Expression.Assign(t.Slots, Expression.Field(t.Env, SlotsField)), Expression.Assign(t.InScope, Expression.Field(t.Env, EnvScopeField)) });
            return method == null ? null : Expression.Lambda<Func<Env, ControlSignal>>(method, env).Compile();
        }

        /// <summary>The body of the method a region is compiled to; null when it can't be. <paramref name="entry"/> sets the slots and the scope.</summary>
        private Expression RegionMethod(IReadOnlyList<MarkupNode> nodes, Action<Tree> setUp, Func<Tree, Expression[]> entry)
        {
            var region = new Region();
            var root = new Lex(region, null);
            if (!Declare(nodes, root)) return null;
            var t = new Tree { O = new ParameterExpression[region.Count], D = new ParameterExpression[region.Count], Interpreter = Expression.Constant(it) };
            setUp(t);
            for (int i = 0; i < region.Count; i++)
            {
                t.O[i] = t.Local(typeof(object), "o" + i);
                t.D[i] = t.Local(typeof(double), "d" + i);
                t.Start.Add(Expression.Assign(t.O[i], UnsetTag));
            }
            Expression body = TreeStatements(nodes.OfType<MarkupElement>(), root, t);
            if (region.Refused) return null;
            ParameterExpression error = Expression.Variable(typeof(Exception), "error");
            var all = new List<Expression>(entry(t))
            {
                Expression.Assign(t.Calls, Expression.Constant(0)),
                Expression.Assign(t.Counted, Expression.Constant(0L)),
                t.Back(),
            };
            all.AddRange(t.Start);
            all.Add(Expression.TryCatch(
                Expression.Block(typeof(void), body, t.Leaving(), Expression.Return(t.Exit, Expression.Constant(null, typeof(ControlSignal)))),
                Expression.Catch(error, Expression.Throw(Expression.Call(Expression.Constant(this), StatementErrorMethod, error,
                    Expression.ArrayIndex(Expression.Constant(t.Elements.ToArray()), t.At))))));
            all.Add(Expression.Label(t.Exit, Expression.Constant(null, typeof(ControlSignal))));
            return Expression.Block(typeof(ControlSignal), new[] { t.Slots, t.InScope, t.At, t.Calls, t.Counted, t.Budget }.Concat(t.Locals), all);
        }

        /// <summary>
        /// A function's body compiled to one method (see <see cref="FunctionMethod"/>), or null when it can't be. As
        /// <see cref="BuildTree"/>, except that until a call out needs the scope it isn't made: the parameters are read
        /// from the call's values, and a name is looked for in the closure, which is where the scope would send it.
        /// </summary>
        private FunctionMethod BuildFunction(IReadOnlyList<MarkupNode> nodes, string[] parameters)
        {
            ParameterExpression closure = Expression.Parameter(typeof(Scope), "closure"), own = Expression.Parameter(typeof(Scope), "own");
            ParameterExpression values = Expression.Parameter(typeof(object[]), "values"), slots = Expression.Parameter(typeof(Cell[]), "cells");
            Expression method = RegionMethod(nodes, t =>
            {
                t.Parameters = parameters;
                t.Closure = closure;
                t.Values = values;
            }, t => new Expression[] { Expression.Assign(t.Slots, slots), Expression.Assign(t.InScope, own) });
            return method == null ? null : Expression.Lambda<FunctionMethod>(method, closure, own, values, slots).Compile();
        }

        /// <summary>A scope made for a function's call when it is needed, as it would have been made when the call started.</summary>
        private static Scope OwnScope(Scope closure, string[] names, object[] values)
        {
            Scope scope = closure.Child();
            scope.DeclareFresh(names, values);
            return scope;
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

        #region Calls out

        /// <summary>
        /// What a call out of the method needs to know of the place it was written for, given to it as one object.
        /// Each object the method passes is a constant it loads, and one typed as anything but object is checked as
        /// it is loaded; the site is one load and no check.
        /// </summary>
        private sealed class Site
        {
            public ExprNode Node;
            public EvalContext Ctx;
            public Lex Lex;
            // The operator of x op= v; the declared type of the items of $x[k] = v.
            public string Text;
            public ExprNode Target;
            public Expr Through, Key;
            public bool Local;
            public CallSite Call;
            public CallCache Cache;
            // For a function's body with no scope yet: where the call's script function was found from the closure.
            public CallCache Around;
        }

        private static Expression SiteOf(Site site) => Expression.Constant(site, typeof(object));

        private static int RunStatement(object statement, Scope scope, Cell[] slots, int chain) => ChainIn(((Statement)statement)(new Env(scope, slots), ChainOf(chain)));

        private static bool? ChainOf(int chain) => chain == 0 ? null : chain == 1;

        private static int ChainIn(bool? chain) => chain == null ? 0 : chain.Value ? 1 : 2;

        private static object RunExpr(object expr, Scope scope, Cell[] slots) => ((Expr)expr)(new Env(scope, slots));

        private static void RunAssign(object assign, Scope scope, Cell[] slots) => ((Action<Env>)assign)(new Env(scope, slots));

        private object BinaryAt(object a, object b, object site)
        {
            var at = (Site)site;
            var bin = (BinaryNode)at.Node;
            return BinarySlow(bin.Operator, a, b, bin, at.Ctx);
        }

        private object CombinedAt(object current, object v, object site)
        {
            var at = (Site)site;
            return Combined(current, v, at.Text, (AssignmentNode)at.Node, at.Ctx);
        }

        private bool AssignOutsideOrDeclareAt(Scope scope, Cell[] slots, object v, object site)
        {
            var at = (Site)site;
            return AssignOutsideOrDeclare(new Env(scope, slots), v, (AssignmentNode)at.Node, at.Ctx, at.Lex, true, at.Text);
        }

        private void AssignOutsideAt(Scope scope, Cell[] slots, object v, object site)
        {
            var at = (Site)site;
            AssignOutside(new Env(scope, slots), v, (AssignmentNode)at.Node, at.Ctx, at.Lex, false, -1, at.Text);
        }

        private void AssignThroughAt(Scope scope, Cell[] slots, object v, object site)
        {
            var at = (Site)site;
            AssignThrough(new Env(scope, slots), v, (AssignmentNode)at.Node, at.Target, at.Through, at.Key, at.Local, at.Text, at.Ctx, at.Lex);
        }

        private void SetItemAt(Scope scope, Cell[] slots, object v, object container, object key, object site)
        {
            var at = (Site)site;
            SetItemSlow(new Env(scope, slots), v, (AssignmentNode)at.Node, (IndexNode)at.Target, container, key, at.Ctx, at.Text);
        }

        private object ReadIndexAt(object target, object key, object site, Scope scope, Cell[] slots)
        {
            var at = (Site)site;
            return ReadIndex(target, key, (IndexNode)at.Node, at.Ctx, new Env(scope, slots));
        }

        private object MemberAt(object target, object site, Scope scope, Cell[] slots)
        {
            var at = (Site)site;
            return MemberSlow(target, new Env(scope, slots), (MemberNode)at.Node, at.Ctx);
        }

        private object NegateAt(object value, object site)
        {
            var at = (Site)site;
            return NegateSlow(value, (UnaryNode)at.Node, at.Ctx);
        }

        #endregion

        #region Values

        private enum Kind { Num, Flag, Dual }

        /// <summary>
        /// A value worked out in the method. Each part is a local or a constant, so it can be read more than once.
        /// <see cref="Kind.Num"/>: a number, in N. <see cref="Kind.Flag"/>: true or false, in N. <see cref="Kind.Dual"/>:
        /// anything; when O is <see cref="Number"/> the value is the number in N, and O is never a boxed number.
        /// </summary>
        private readonly struct Val
        {
            public Val(Kind kind, Expression o, Expression n)
            {
                Kind = kind;
                O = o;
                N = n;
            }

            public readonly Kind Kind;
            public readonly Expression O;
            public readonly Expression N;

            public static Val Num(Expression n) => new Val(Kind.Num, null, n);
            public static Val Flag(Expression n) => new Val(Kind.Flag, null, n);
            public static Val Dual(Expression o, Expression n) => new Val(Kind.Dual, o, n);

            /// <summary>A value that is known not to be a number: text, null.</summary>
            public static Val Fixed(object value) => new Val(Kind.Dual, Expression.Constant(value, typeof(object)), null);

            /// <summary>True, false, or null when only the running method can tell.</summary>
            public bool? IsNumber => Kind == Kind.Num ? true : Kind == Kind.Flag || N == null ? false : null;

            public Expression NumberTest => Expression.ReferenceEqual(O, NumberTag);
        }

        private static Expression Boxed(Val v) => v.Kind switch
        {
            Kind.Num => Expression.Call(BoxNumber, v.N),
            Kind.Flag => Expression.Call(BoxBool, v.N),
            _ => v.N == null ? v.O : Expression.Condition(v.NumberTest, Expression.Call(BoxNumber, v.N), v.O),
        };

        /// <summary>
        /// A value boxed for the call of a slow path: a <see cref="Kind.Dual"/> is boxed by <see cref="BoxDual"/>, out of
        /// the method, which keeps the method small.
        /// </summary>
        private static Expression ColdBoxed(Val v) => v.Kind == Kind.Dual && v.N != null ? Expression.Call(BoxDualMethod, v.O, v.N) : Boxed(v);

        private static object BoxDual(object o, double d) => ReferenceEquals(o, Number) ? Boxes.Of(d) : o;

        /// <summary>An object taken as a value: a boxed number becomes the number.</summary>
        private static Val Taken(Expression value, List<Expression> code, Tree t)
        {
            ParameterExpression o = t.Temp(typeof(object)), d = t.Temp(typeof(double));
            code.Add(Expression.Assign(o, value));
            code.Add(Unboxed(o, d));
            return Val.Dual(o, d);
        }

        private static Expression Unboxed(ParameterExpression o, ParameterExpression d) =>
            Expression.IfThen(Expression.TypeIs(o, typeof(double)),
                Expression.Block(typeof(void), Expression.Assign(d, Expression.Unbox(o, typeof(double))), Expression.Assign(o, NumberTag)));

        /// <summary>The value copied into the locals o and d, which then hold it as a <see cref="Kind.Dual"/>.</summary>
        private static Expression Into(ParameterExpression o, ParameterExpression d, Val v) => v.Kind switch
        {
            Kind.Num => Expression.Block(typeof(void), Expression.Assign(d, v.N), Expression.Assign(o, NumberTag)),
            Kind.Flag => Expression.Block(typeof(void), Expression.Assign(o, Expression.Call(BoxBool, v.N))),
            _ => v.N == null ? Expression.Block(typeof(void), Expression.Assign(o, v.O))
                : Expression.Block(typeof(void), Expression.Assign(o, v.O), Expression.Assign(d, v.N)),
        };

        private static Expression IsTruthy(Val v, List<Expression> code, Tree t)
        {
            switch (v.Kind)
            {
                case Kind.Flag:
                    return v.N;
                case Kind.Num:
                    return NumberTruthy(v.N);
            }
            ParameterExpression ok = t.Temp(typeof(bool));
            Expression other = Expression.Condition(Expression.TypeIs(v.O, typeof(bool)), Expression.Unbox(v.O, typeof(bool)), Expression.Call(TruthyMethod, v.O));
            code.Add(Expression.Assign(ok, v.N == null ? other : Expression.Condition(v.NumberTest, NumberTruthy(v.N), other)));
            return ok;
        }

        // As Values.Truthy: every number but 0 and NaN.
        private static Expression NumberTruthy(Expression n) =>
            Expression.AndAlso(Expression.NotEqual(n, Expression.Constant(0d)), Expression.Equal(n, n));

        private static Expression CellField(Tree t, int slot, FieldInfo field) =>
            Expression.Field(Expression.ArrayAccess(t.Slots, Expression.Constant(slot)), field);

        /// <summary>Sets a variable of the region: its locals, and its cell for whatever reads it from outside the method.</summary>
        private static Expression Store(Tree t, int slot, Val v)
        {
            ParameterExpression o = t.O[slot], d = t.D[slot];
            Expression number(Expression n) => Expression.Block(typeof(void),
                Expression.Assign(d, n),
                Expression.Assign(CellField(t, slot, CellD), d),
                Expression.IfThen(Expression.Not(Expression.ReferenceEqual(o, NumberTag)),
                    Expression.Block(typeof(void), Expression.Assign(o, NumberTag), Expression.Assign(CellField(t, slot, CellO), NumberTag))));
            Expression other(Expression value) => Expression.Block(typeof(void),
                Expression.Assign(o, value),
                Expression.Assign(CellField(t, slot, CellO), o));
            switch (v.Kind)
            {
                case Kind.Num:
                    return number(v.N);
                case Kind.Flag:
                    return other(Expression.Call(BoxBool, v.N));
            }
            if (v.N == null) return other(v.O);
            return Expression.IfThenElse(v.NumberTest, number(v.N), other(v.O));
        }

        private static Expression Unset_(Tree t, int slot) =>
            Expression.IfThen(Expression.Not(Expression.ReferenceEqual(t.O[slot], UnsetTag)),
                Expression.Block(typeof(void), Expression.Assign(t.O[slot], UnsetTag), Expression.Assign(CellField(t, slot, CellO), UnsetTag)));

        /// <summary>The locals of every variable the block can see, read back from their cells.</summary>
        private static Expression Reload(Lex lex, Tree t)
        {
            var steps = new List<Expression> { Expression.Call(SettleMethod, t.Slots) };
            for (Lex l = lex; l != null; l = l.Parent)
            {
                foreach (int slot in l.Slots.Values)
                {
                    steps.Add(Expression.Assign(t.O[slot], CellField(t, slot, CellO)));
                    steps.Add(Expression.Assign(t.D[slot], CellField(t, slot, CellD)));
                }
            }
            return Expression.Block(typeof(void), steps);
        }

        /// <summary>A number the first tier put in a cell as an object becomes the number, as the method's locals hold it.</summary>
        private static void Settle(Cell[] cells)
        {
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i].O is double d)
                {
                    cells[i].D = d;
                    cells[i].O = Number;
                }
            }
        }

        private static bool OuterHas(Env env, string name) => env.Scope.Has(name);

        private static bool ScopeHas(Scope scope, string name) => scope.Has(name);

        /// <summary>Where a variable of the scope outside was found among that scope's own, last time.</summary>
        private sealed class ReadHint
        {
            public int At;
        }

        /// <summary>
        /// A variable of the scope the region started in, when that scope holds it itself as a plain value that
        /// OuterVariable's read would give as it is (a function's parameters): the scope's own variable is the one
        /// TryGet finds first. False when the read has to be made.
        /// </summary>
        private static bool ReadOwn(Env env, string name, ReadHint hint, out object value) =>
            env.Scope.TryGetOwnPlain(name, ref hint.At, out value) && (value is double || value is not IDeclaredType);

        private static bool OuterOwn(Env env, string name) => env.Scope.HasOwnPlain(name);

        /// <summary>A read of a variable of the scope outside (see TreeVariable).</summary>
        private sealed class OuterRead
        {
            public string Name;
            public readonly ReadHint Hint = new ReadHint();
            public Expr Read;
        }

        /// <summary>
        /// A variable of the scope outside, read again: found among the scope's own plain variables it is what the read
        /// gives, with no step counted. <see cref="OuterValue.Own"/> is <paramref name="own"/> once it is known whether
        /// the variable is one of those, which may then be kept (1), or not (2), and 0 until then. The env comes in
        /// parts and the site as an object, which spares the method a copy of the env and a check of the site's type.
        /// </summary>
        private static OuterValue ReadOuter(Scope scope, Cell[] slots, object site, int own)
        {
            var env = new Env(scope, slots);
            var read = (OuterRead)site;
            if (ReadOwn(env, read.Name, read.Hint, out object value))
            {
                if (own == 0) own = 1;
            }
            else value = read.Read(env);
            if (own == 0) own = OuterOwn(env, read.Name) ? 1 : 2;
            return new OuterValue { Value = value, Own = own };
        }

        /// <summary>What <see cref="ReadOuter"/> gives back.</summary>
        private struct OuterValue
        {
            public object Value;
            public int Own;
        }

        #endregion

        #region Statements

        private Expression TreeStatements(IEnumerable<MarkupElement> elements, Lex lex, Tree t)
        {
            ParameterExpression chain = t.Local(typeof(int), "chain");
            var list = new List<Expression> { Expression.Assign(chain, NoChain) };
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
            t.Temps.Push(new List<ParameterExpression>());
            List<ParameterExpression> temps;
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
            finally
            {
                temps = t.Temps.Pop();
            }
            if (inline != null)
            {
                Expression written = Expression.Block(typeof(void), temps, Mark(e, t), t.Step(), inline);
                if (t.Nest == null) return written;
                // Where the nest's second copy hands this statement back.
                if (e.Name != "elif") return Expression.Block(typeof(void), Expression.Label(t.ResumeAt(e)), written);
                // An elif that is handed back is one whose turn has come: nothing before it held.
                LabelTarget reached = Expression.Label("reached");
                return Expression.Block(typeof(void),
                    Expression.Goto(reached),
                    Expression.Label(t.ResumeAt(e)),
                    Expression.Assign(chain, ChainFailed),
                    Expression.Label(reached),
                    written);
            }
            foreach (Nest nest in t.Nests) nest.Left++;

            // The first tier's statement, which counts its step and places its errors itself. It may set any
            // variable it can see, so the locals are read back after it.
            Statement compiled = CompileStatement(e, lex);
            if (t.Left.Count > 0) t.Left.Peek()[0]++;
            return Expression.Block(typeof(void),
                Mark(e, t),
                t.Leaving(),
                Expression.Assign(chain, Expression.Call(RunStatementMethod, Expression.Constant(compiled, typeof(object)), t.Scope(), t.Slots, chain)),
                Reload(lex, t),
                t.Called(),
                TakePending(t));
        }

        /// <summary>After a first-tier statement: a return, break or continue it left is taken as the interpreter would.</summary>
        private Expression TakePending(Tree t)
        {
            ParameterExpression signal = Expression.Variable(typeof(ControlSignal), "signal");
            Expression pending = Expression.Field(null, PendingField);
            var take = new List<Expression> { Expression.Assign(pending, Expression.Constant(null, typeof(ControlSignal))) };
            if (t.Loops.Count > 0)
            {
                (LabelTarget brk, LabelTarget cont) = t.Loops.Peek();
                take.Add(Expression.IfThen(Expression.TypeIs(signal, typeof(BreakSignal)), Expression.Goto(brk)));
                take.Add(Expression.IfThen(Expression.TypeIs(signal, typeof(ContinueSignal)), Expression.Goto(cont)));
            }
            take.Add(Expression.Return(t.Exit, signal));
            return Expression.Block(typeof(void), new[] { signal },
                Expression.Assign(signal, pending),
                Expression.IfThen(Expression.NotEqual(signal, Expression.Constant(null, typeof(ControlSignal))), Expression.Block(typeof(void), take)));
        }

        private Expression TreeLeave(ControlSignal signal, ParameterExpression chain, Tree t)
        {
            var leave = new List<Expression> { Expression.Assign(chain, NoChain) };
            if (t.Loops.Count > 0) leave.Add(Expression.Goto(signal is BreakSignal ? t.Loops.Peek().Break : t.Loops.Peek().Continue));
            else
            {
                leave.Add(t.Leaving());
                leave.Add(Expression.Return(t.Exit, Expression.Constant(signal, typeof(ControlSignal))));
            }
            return Expression.Block(typeof(void), leave);
        }

        private Expression TreeReturn(MarkupElement e, Lex lex, Tree t)
        {
            if (!PlainReturn(e)) return null;
            CorePackage.PlainReturns.AddOrUpdate(e, null);
            var code = new List<Expression>();
            Expression value = e.GetAttribute("value") is { } a ? Boxed(TreeText(a.Value, lex, t, code)) : Expression.Constant(null);
            code.Add(Expression.Assign(Expression.Field(null, ReturnedField), value));
            code.Add(t.Leaving());
            code.Add(Expression.Return(t.Exit, Expression.Constant(Returning, typeof(ControlSignal))));
            return Expression.Block(typeof(void), code);
        }

        // <do>, and <let>/<set> without a name: assignments and expressions, one after another.
        private Expression TreeDo(MarkupElement e, Lex lex, ParameterExpression chain, Tree t, bool declare, bool declareNew)
        {
            DecodedText content = it.ContentOf(module, e);
            if (content == null || content.Value.Trim().Length == 0)
                return e.Name == "do" ? Expression.Assign(chain, NoChain) : null;
            ParseResult parsed = it.GetParse(module, content, Interpreter.ParseMode.Statements);
            var ctx = new EvalContext(module, content);
            var steps = new List<Expression>();
            foreach (ExprNode node in parsed.Nodes)
            {
                if (node is CallNode { Callee: IdentifierNode }) return null;
                if (node is AssignmentNode assignment) TreeAssignment(assignment, ctx, lex, declare, declareNew, t, steps);
                else TreeExpr(node, ctx, lex, t, steps);
            }
            steps.Add(Expression.Assign(chain, NoChain));
            return Expression.Block(typeof(void), steps);
        }

        private void TreeAssignment(AssignmentNode node, EvalContext ctx, Lex lex, bool declare, bool declareNew, Tree t, List<Expression> code)
        {
            ExprNode target = node.Target;
            string op = node.Operator;
            string binary = op.Length == 2 && op[1] == '=' && op[0] != '?' ? op.Substring(0, 1) : null;
            Expression self = Expression.Constant(this);

            if (target is VariableNode or IdentifierNode)
            {
                string name = node.Name;
                bool mayDeclare = declareNew && op == "=";
                int own = lex.Slots.TryGetValue(name, out int slot) ? slot : -1;
                Val value = TreeExpr(node.Value, ctx, lex, t, code);
                if (declare)
                {
                    code.Add(Store(t, own, value));
                    return;
                }
                LabelTarget done = Expression.Label("assigned"), outside = Expression.Label("outside");
                Expression boxed = ColdBoxed(value);
                Expression site = SiteOf(new Site { Node = node, Ctx = ctx, Lex = lex, Text = binary });
                foreach (int c in lex.Candidates(name))
                {
                    var set = new List<Expression>();
                    // A slot that keeps its value between turns stands in for a new variable each turn, which is only
                    // right while the scope outside has no variable of the name: looked at again after any call out.
                    if (t.Kept.TryGetValue(c, out ParameterExpression seen))
                    {
                        set.Add(Expression.IfThen(Expression.NotEqual(seen, t.Calls),
                            Expression.Block(typeof(void),
                                Expression.IfThen(Expression.Call(ScopeHasMethod, t.Parameter(name) >= 0 ? t.Scope() : t.Around(), Expression.Constant(name)),
                                    Expression.Block(typeof(void), Unset_(t, c), Expression.Goto(outside))),
                                Expression.Assign(seen, t.Calls))));
                    }
                    if (op == "=") set.Add(Store(t, c, value));
                    else
                    {
                        Val current = Val.Dual(t.O[c], t.D[c]);
                        Val combined = Arithmetic(binary, current, value,
                            () => Expression.Call(self, CombinedAtMethod, ColdBoxed(current), boxed, site), set, t);
                        set.Add(Store(t, c, combined));
                    }
                    set.Add(Expression.Goto(done));
                    code.Add(Expression.IfThen(Expression.Not(Expression.ReferenceEqual(t.O[c], UnsetTag)), Expression.Block(typeof(void), set)));
                }
                code.Add(Expression.Label(outside));
                code.Add(t.Leaving());
                if (mayDeclare && own >= 0)
                {
                    var declared = new List<Expression> { Store(t, own, value) };
                    if (t.Kept.TryGetValue(own, out ParameterExpression seen)) declared.Add(Expression.Assign(seen, t.Calls));
                    Expression declares = Expression.Call(self, AssignOutsideOrDeclareAtMethod, t.Scope(), t.Slots, boxed, site);
                    // Before a function's scope is made, a name other than a parameter is the closure's if anything's.
                    if (t.Parameters != null && t.Parameter(name) < 0)
                        declares = Expression.OrElse(Expression.AndAlso(Expression.ReferenceEqual(t.InScope, Expression.Constant(null, typeof(Scope))),
                            Expression.Not(Expression.Call(ScopeHasMethod, t.Closure, Expression.Constant(name)))), declares);
                    code.Add(Expression.IfThenElse(declares, Expression.Block(typeof(void), declared), t.Called()));
                }
                else
                {
                    code.Add(Expression.Call(self, AssignOutsideAtMethod, t.Scope(), t.Slots, boxed, site));
                    code.Add(t.Called());
                }
                code.Add(Expression.Label(done));
                return;
            }

            ExprNode root = Root(target);
            if (target is IndexNode or MemberNode && root is VariableNode or IdentifierNode && !(root is IdentifierNode { Name: "this", Span.Length: 0 }))
            {
                bool local = lex.Candidates(node.Name).Length > 0;
                string typedItems = !local && target is IndexNode { Target: VariableNode or IdentifierNode } ? node.Name : null;
                Val value = TreeExpr(node.Value, ctx, lex, t, code);

                // $list[i] = v on a list the region made: set (or added at the end) here.
                if (local && op == "=" && target is IndexNode index && !Interpreter.MayBeCompound(index.Target))
                {
                    Val container = TreeExpr(Interpreter.AssignedThrough(index.Target), ctx, lex, t, code);
                    Val key = TreeExpr(index.Index, ctx, lex, t, code);
                    SetItem(node, index, value, container, key, null, ctx, t, code);
                    return;
                }

                // $t.cover[i] = v and $index[k] = v on a variable from outside the region: the same, once it is
                // known not to be a const, which is what AssignThrough asks first.
                if (!local && op == "=" && target is IndexNode outside && !Interpreter.MayBeCompound(outside.Target))
                {
                    LabelTarget done = Expression.Label("set");
                    ParameterExpression constant = t.Temp(typeof(bool));
                    string written = string.Intern(node.Name);
                    // A function's parameter, before the scope that would hold it is made, isn't a const.
                    code.Add(Expression.Assign(constant, t.Parameter(written) >= 0
                        ? Expression.AndAlso(Expression.NotEqual(t.InScope, Expression.Constant(null, typeof(Scope))), Expression.Call(IsConstMethod, t.InScope, Expression.Constant(written)))
                        : Expression.Call(IsConstMethod, t.Around(), Expression.Constant(written))));
                    var slowly = new List<Expression>();
                    Expr through0 = Compile(Interpreter.AssignedThrough(outside.Target), ctx, lex);
                    Expr key0 = Compile(outside.Index, ctx, lex);
                    slowly.Add(t.Leaving());
                    slowly.Add(Expression.Call(self, AssignThroughAtMethod, t.Scope(), t.Slots, ColdBoxed(value), SiteOf(new Site
                    {
                        Node = node, Target = target, Through = through0, Key = key0, Local = false, Text = typedItems, Ctx = ctx, Lex = lex,
                    })));
                    slowly.Add(t.Called());
                    slowly.Add(Expression.Goto(done));
                    code.Add(Expression.IfThen(constant, Expression.Block(typeof(void), slowly)));
                    Val container = TreeExpr(Interpreter.AssignedThrough(outside.Target), ctx, lex, t, code);
                    Val key = TreeExpr(outside.Index, ctx, lex, t, code);
                    SetItem(node, outside, value, container, key, typedItems, ctx, t, code);
                    code.Add(Expression.Label(done));
                    return;
                }

                Expr through = Compile(Interpreter.AssignedThrough(target is IndexNode ix ? ix.Target : ((MemberNode)target).Target), ctx, lex);
                Expr keyOf = target is IndexNode keyed ? Compile(keyed.Index, ctx, lex) : null;
                code.Add(t.Leaving());
                code.Add(Expression.Call(self, AssignThroughAtMethod, t.Scope(), t.Slots, ColdBoxed(value), SiteOf(new Site
                {
                    Node = node, Target = target, Through = through, Key = keyOf, Local = local, Text = typedItems, Ctx = ctx, Lex = lex,
                })));
                code.Add(t.Called());
                return;
            }

            // Anything else, as the first tier does it.
            Action<Env> assign = Assignment(node, ctx, lex, declare, declareNew);
            code.Add(t.Leaving());
            code.Add(Expression.Call(RunAssignMethod, Expression.Constant(assign, typeof(object)), t.Scope(), t.Slots));
            code.Add(Reload(lex, t));
            code.Add(t.Called());
        }

        /// <summary>
        /// $x[k] = v with x and k worked out: an item of a list (or one added at its end) or a key of a plain map set
        /// here, as SetIndex would set it, and anything else left to SetIndex.
        /// </summary>
        private void SetItem(AssignmentNode node, IndexNode index, Val value, Val container, Val key, string typedItems, EvalContext ctx, Tree t, List<Expression> code)
        {
            LabelTarget slow = Expression.Label("slow"), done = Expression.Label("set");
            // Every way through sets the value once, boxed here once.
            Expression boxed = Boxed(value);
            if (boxed is not ParameterExpression and not ConstantExpression)
            {
                ParameterExpression box = t.Temp(typeof(object));
                code.Add(Expression.Assign(box, boxed));
                boxed = box;
            }
            // A map's key: SetIndex guards a record's private fields and lets a record check the value, and a plain map has neither.
            if (container.Kind == Kind.Dual && key.Kind == Kind.Dual && key.IsNumber != true)
            {
                LabelTarget notMap = Expression.Label("notMap");
                code.Add(Expression.IfThen(Expression.Not(Expression.TypeEqual(container.O, typeof(Dictionary<string, object>))), Expression.Goto(notMap)));
                code.Add(Expression.IfThen(Expression.Not(Expression.TypeIs(key.O, typeof(string))), Expression.Goto(slow)));
                code.Add(Expression.Assign(Expression.Property(Expression.Convert(container.O, typeof(Dictionary<string, object>)), MapItem,
                    Expression.Convert(key.O, typeof(string))), boxed));
                code.Add(Expression.Goto(done));
                code.Add(Expression.Label(notMap));
            }
            // A list's item, when its items keep no declared type.
            if (typedItems == null && key.IsNumber != false && container.Kind == Kind.Dual)
            {
                ParameterExpression list = t.Temp(typeof(List<object>)), i = t.Temp(typeof(int)), n = t.Temp(typeof(int));
                code.Add(Expression.IfThen(Expression.Not(Expression.TypeEqual(container.O, typeof(List<object>))), Expression.Goto(slow)));
                if (key.IsNumber == null) code.Add(Expression.IfThen(Expression.Not(key.NumberTest), Expression.Goto(slow)));
                code.Add(Expression.Assign(i, Expression.Convert(key.N, typeof(int))));
                code.Add(Expression.IfThen(Expression.NotEqual(Expression.Convert(i, typeof(double)), key.N), Expression.Goto(slow)));
                code.Add(Expression.Assign(list, Expression.Convert(container.O, typeof(List<object>))));
                code.Add(Expression.Assign(n, Expression.Property(list, ListCount)));
                code.Add(Expression.IfThen(
                    Expression.LessThan(Expression.Convert(i, typeof(uint)), Expression.Convert(n, typeof(uint))),
                    Expression.Block(typeof(void), Expression.Assign(Expression.Property(list, ListItem, i), boxed), Expression.Goto(done))));
                code.Add(Expression.IfThen(Expression.Equal(i, n),
                    Expression.Block(typeof(void), Expression.Call(list, ListAdd, boxed), Expression.Goto(done))));
            }
            code.Add(Expression.Label(slow));
            code.Add(t.Leaving());
            code.Add(Expression.Call(Expression.Constant(this), SetItemAtMethod, t.Scope(), t.Slots, boxed, ColdBoxed(container), ColdBoxed(key),
                SiteOf(new Site { Node = node, Target = index, Ctx = ctx, Text = typedItems })));
            code.Add(t.Called());
            code.Add(Expression.Label(done));
        }

        private static bool IsConst(Scope scope, string name) => scope.IsConst(name);

        /// <summary>$x[k] = v with x and k worked out, for what the method doesn't set itself.</summary>
        private void SetItemSlow(Env env, object v, AssignmentNode node, IndexNode target, object container, object key, EvalContext ctx, string typedItems)
        {
            try
            {
                SetIndex(node, target, Values.Unwrap(container), key, v, env.Scope, ctx, typedItems);
            }
            catch (KScriptException ex) when (ex.Offset == null && !ex.HasLocation)
            {
                // As the interpreter's statement does: an error without a place points at the assignment.
                ex.Offset = ctx.ToSource(Interpreter.PointAt(node, ex, ctx.Origin?.Value));
                ex.OffsetModule = ctx.Module;
                throw;
            }
        }

        /// <summary>
        /// A block's statements in a region. A new scope would start it with none of its own variables set; here the
        /// ones that could be read before they are set again are emptied, and the rest keep their value (see Kept).
        /// </summary>
        private Expression TreeBody(MarkupElement e, Lex lex, Tree t)
        {
            Lex inner = lex.Child(e) ?? throw new InvalidOperationException("A block the region didn't see.");
            HashSet<int> kept = Kept(e, inner, t);
            var steps = new List<Expression>();
            foreach (int slot in inner.Own)
            {
                if (!kept.Contains(slot)) steps.Add(Unset_(t, slot));
            }
            steps.Add(TreeStatements(e.ChildElements, inner, t));
            return Expression.Block(typeof(void), steps);
        }

        /// <summary>
        /// The block's own variables that are always set before anything in the block reads them: the first
        /// statement to name one is a plain <c>x = value</c> of the block itself, whose value doesn't name it. Such a
        /// variable needn't be emptied when the block starts again, which saves writing to it twice a turn.
        /// </summary>
        private HashSet<int> Kept(MarkupElement block, Lex inner, Tree t)
        {
            var kept = new HashSet<int>();
            string text = module.Source?.Text;
            if (text == null) return kept;
            foreach (KeyValuePair<string, int> slot in inner.Slots)
            {
                string name = slot.Key;
                if (inner.Candidates(name).Length != 1) continue;
                foreach (MarkupElement e in block.ChildElements)
                {
                    if (e.Span.Start < 0 || e.Span.End > text.Length) break;
                    if (!Mentions(text.AsSpan(e.Span.Start, e.Span.Length), name)) continue;
                    if (FirstSets(e, name))
                    {
                        kept.Add(slot.Value);
                        if (!t.Kept.ContainsKey(slot.Value))
                        {
                            ParameterExpression seen = t.Local(typeof(int), "seen");
                            t.Start.Add(Expression.Assign(seen, Expression.Constant(-1)));
                            t.Kept[slot.Value] = seen;
                        }
                    }
                    break;
                }
            }
            return kept;
        }

        /// <summary>
        /// Whether the text has the name in it as a word of its own, however it is used there: a longer name that
        /// only has it inside (the t of $nxt) is a different variable.
        /// </summary>
        private static bool Mentions(ReadOnlySpan<char> text, string name)
        {
            for (int from = 0; from <= text.Length - name.Length;)
            {
                int at = text.Slice(from).IndexOf(name.AsSpan(), StringComparison.Ordinal);
                if (at < 0) return false;
                at += from;
                int end = at + name.Length;
                if ((at == 0 || !NameChar(text[at - 1])) && (end == text.Length || !NameChar(text[end]))) return true;
                from = at + 1;
            }
            return false;
        }

        private static bool NameChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        // Whether the first thing in the statement to name the variable is a plain assignment to it.
        private bool FirstSets(MarkupElement e, string name)
        {
            if (e.Name is not ("do" or "let") || e.GetAttribute("name") != null) return false;
            try
            {
                DecodedText content = it.ContentOf(module, e);
                if (content == null) return false;
                foreach (ExprNode node in it.GetParse(module, content, Interpreter.ParseMode.Statements).Nodes)
                {
                    if (!Names(node, name)) continue;
                    return node is AssignmentNode { Operator: "=", Target: VariableNode or IdentifierNode } a && a.Name == name && !Names(a.Value, name);
                }
            }
            catch (Exception)
            {
                // Not kept.
            }
            return false;
        }

        // Whether anything in the expression could read or set the variable; what can't be seen into counts as naming it.
        private static bool Names(ExprNode node, string name)
        {
            foreach (ExprNode n in node.DescendantsAndSelf())
            {
                switch (n)
                {
                    case VariableNode v when v.Name == name:
                    case IdentifierNode i when i.Name == name:
                    case AssignmentNode a when a.Name == name:
                    case CommandCallNode c when c.Name == name:
                        return true;
                    case LiteralNode { FenceTag: null }:
                    case VariableNode or IdentifierNode or AssignmentNode or CommandCallNode or ArgumentNode or MethodCallNode or CallNode or MemberNode
                        or IndexNode or UnaryNode or ChainNode or BinaryNode or ConditionalNode or ListNode or MapNode or MapEntryNode or RangeNode:
                        break;
                    default:
                        return true;
                }
            }
            return false;
        }

        private Expression TreeIf(MarkupElement e, Lex lex, ParameterExpression chain, Tree t)
        {
            var code = new List<Expression>();
            Expression test = TreeTest(e, lex, t, code);
            if (test == null) return null;
            code.Add(Branch(test, TreeBody(e, lex, t), chain));
            return Expression.Block(typeof(void), code);
        }

        // The body when the test holds, and the chain told either way. Nothing is read after the body but the chain,
        // so a statement in it can be taken up from the nest's second copy.
        private static Expression Branch(Expression test, Expression body, ParameterExpression chain) =>
            Expression.IfThenElse(test,
                Expression.Block(typeof(void), body, Expression.Assign(chain, ChainHeld)),
                Expression.Assign(chain, ChainFailed));

        private Expression TreeElif(MarkupElement e, Lex lex, ParameterExpression chain, Tree t)
        {
            var code = new List<Expression>();
            Expression test = TreeTest(e, lex, t, code);
            if (test == null) return null;
            code.Add(Branch(test, TreeBody(e, lex, t), chain));
            return Expression.IfThenElse(Expression.Equal(chain, NoChain),
                Misplaced(e, lex, chain, t),
                Expression.IfThen(Expression.Equal(chain, ChainFailed), Expression.Block(typeof(void), code)));
        }

        private Expression TreeElse(MarkupElement e, Lex lex, ParameterExpression chain, Tree t) =>
            Expression.IfThenElse(Expression.Equal(chain, NoChain),
                Misplaced(e, lex, chain, t),
                Expression.Block(typeof(void),
                    Expression.IfThen(Expression.Equal(chain, ChainFailed), TreeBody(e, lex, t)),
                    Expression.Assign(chain, NoChain)));

        // An elif or else with no if before it: the interpreter's error.
        private Expression Misplaced(MarkupElement e, Lex lex, ParameterExpression chain, Tree t)
        {
            Statement misplaced = Interpreted(e, lex);
            return Expression.Block(typeof(void), t.Leaving(),
                Expression.Assign(chain, Expression.Call(RunStatementMethod, Expression.Constant(misplaced, typeof(object)), t.Scope(), t.Slots, chain)),
                t.Back(), TakePending(t));
        }

        /// <summary>
        /// A loop body. When one of its statements was left to the first tier, a break or continue thrown by what
        /// that ran is taken too; a body the method wrote out whole can't throw one, and is left without the handler,
        /// which would keep every variable the loop uses out of the processor's registers.
        /// </summary>
        private Expression LoopBody(Func<Expression> write, Lex inner, LabelTarget brk, LabelTarget cont, Tree t)
        {
            Expression body;
            var left = new int[1];
            t.Loops.Push((brk, cont));
            t.Left.Push(left);
            try
            {
                body = write();
            }
            finally
            {
                t.Left.Pop();
                t.Loops.Pop();
            }
            if (left[0] == 0) return Expression.Block(typeof(void), body);
            return Expression.TryCatch(Expression.Block(typeof(void), body),
                Expression.Catch(typeof(BreakSignal), Expression.Block(typeof(void), Reload(inner, t), t.Called(), Expression.Goto(brk))),
                Expression.Catch(typeof(ContinueSignal), Expression.Block(typeof(void), Reload(inner, t), t.Called(), Expression.Goto(cont))));
        }

        private Expression TreeWhile(MarkupElement e, Lex lex, ParameterExpression chain, Tree t)
        {
            var code = new List<Expression>();
            Expression test = TreeTest(e, lex, t, code);
            if (test == null) return null;
            Lex inner = lex.Child(e) ?? throw new InvalidOperationException("A loop the region didn't see.");
            LabelTarget brk = Expression.Label("break"), cont = Expression.Label("continue");
            Nest nest = PlanNest(e, lex, t);
            if (nest != null)
            {
                // The test was written before the nest was known, with locals of the statement's own.
                t.Nests.Add(nest);
                code.Clear();
                test = TreeTest(e, lex, t, code);
            }
            try
            {
                Expression body = LoopBody(() => TreeBody(e, lex, t), inner, brk, cont, t);
                var turn = new List<Expression>();
                if (t.Nest != null) turn.Add(TurnStart(nest, e, t));
                turn.Add(Mark(e, t));
                turn.Add(t.Step());
                turn.AddRange(code);
                turn.Add(Expression.IfThen(Expression.Not(test), Expression.Goto(brk)));
                turn.Add(body);
                turn.Add(Expression.Label(cont));
                var all = new List<Expression>();
                if (nest != null) all.Add(Expression.Assign(nest.Bails, Expression.Constant(0)));
                all.Add(Expression.Loop(Expression.Block(typeof(void), turn), brk));
                if (nest != null) all.AddRange(SecondCopy(nest, lex, t));
                all.Add(Expression.Assign(chain, NoChain));
                return Expression.Block(typeof(void), all);
            }
            finally
            {
                if (nest != null) t.Nests.Remove(nest);
            }
        }

        // After the first copy of a nest's outermost loop: where the second copy's return is taken (only ever jumped
        // to), and where the loop is carried on from when the second copy finished it.
        private IEnumerable<Expression> SecondCopy(Nest nest, Lex lex, Tree t)
        {
            LabelTarget past = Expression.Label("past");
            return new[]
            {
                Expression.Goto(past),
                FinishNest(nest, lex, t),
                Expression.Label(past),
                Expression.Label(nest.After),
                Expression.Empty(),
            };
        }

        private Expression TreeFor(MarkupElement e, ElementDefinition def, Lex lex, ParameterExpression chain, Tree t)
        {
            if (e.GetAttribute("each") == null || e.GetAttribute("in") == null || e.GetAttribute("at") != null) return null;
            Lex inner = lex.Child(e) ?? throw new InvalidOperationException("A loop the region didn't see.");
            string[] names = e.GetAttribute("each").ValueText.Split(',').Select(n => n.Trim().TrimStart('$')).Where(n => n.Length > 0).ToArray();
            if (names.Length is 0 or > 2 || inner.Slots.ContainsKey("loop") || inner.Slots.ContainsKey(DotMembers.LoopItemVariable)) return null;
            int first = inner.Slots[names[0]];
            int second = names.Length > 1 ? inner.Slots[names[1]] : -1;
            Expression self = Expression.Constant(this);
            Nest nest = PlanNest(e, lex, t);
            if (nest != null) t.Nests.Add(nest);
            try
            {
                return TreeFor(e, def, lex, chain, t, inner, names, first, second, nest);
            }
            finally
            {
                if (nest != null) t.Nests.Remove(nest);
            }
        }

        private Expression TreeFor(MarkupElement e, ElementDefinition def, Lex lex, ParameterExpression chain, Tree t, Lex inner, string[] names,
            int first, int second, Nest nest)
        {
            Expression self = Expression.Constant(this);
            Turn fast = t.Nest != null ? t.TurnOf(e) : null;

            // What the loop walks: the numbers of a range, counted here, or the items of anything else.
            ParameterExpression items = fast?.Items ?? t.Temp(typeof(IReadOnlyList<object>), "items");
            ParameterExpression range = t.Temp(typeof(NumberRange), "range");
            ParameterExpression keys = t.Local(typeof(object[]), "keys");
            ParameterExpression count = fast?.Count ?? t.Temp(typeof(int), "count");
            ParameterExpression from = fast?.From ?? t.Temp(typeof(double), "from"), by = fast?.By ?? t.Temp(typeof(double), "by");
            ParameterExpression i = fast?.I ?? t.Temp(typeof(int), "i");
            var code = new List<Expression> { Expression.Assign(items, Expression.Constant(null, typeof(IReadOnlyList<object>))) };

            Expression walked(Expression source) => Expression.Block(typeof(void),
                t.Leaving(),
                Expression.Assign(items, Expression.Call(self, LoopItemsMethod, Expression.Constant(e), Expression.Constant(def),
                    Expression.Constant(lex), t.EnvNow(), Expression.Call(ChainOfMethod, chain), source, keys)),
                t.Called(),
                Expression.Assign(range, Expression.TypeAs(items, typeof(NumberRange))),
                Expression.IfThenElse(Expression.NotEqual(range, Expression.Constant(null, typeof(NumberRange))),
                    Expression.Block(typeof(void),
                        Expression.Assign(from, Expression.Property(range, RangeStart)),
                        Expression.Assign(by, Expression.Property(range, RangeStep)),
                        Expression.Assign(count, Expression.Property(range, RangeCount)),
                        Expression.Assign(items, Expression.Constant(null, typeof(IReadOnlyList<object>)))),
                    Expression.Assign(count, Expression.Property(items, CountProperty))));

            MarkupAttribute source = e.GetAttribute("in");
            RangeNode numbers = source.Value != null
                && it.GetParse(module, source.Value, Interpreter.ParseMode.Expression).Root is RangeNode { Start: not null, End: not null } r ? r : null;
            if (numbers != null)
            {
                var ctx = new EvalContext(module, source.Value);
                Val start = TreeExpr(numbers.Start, ctx, lex, t, code), end = TreeExpr(numbers.End, ctx, lex, t, code);
                Val step = numbers.Step != null ? TreeExpr(numbers.Step, ctx, lex, t, code) : default;
                Expression slow = walked(Expression.Call(Expression.Constant(it), LoopRangeMethod, Expression.Constant(numbers), ColdBoxed(start), ColdBoxed(end),
                    numbers.Step != null ? ColdBoxed(step) : Expression.Constant(null), Expression.Constant(ctx)));
                Expression plain = null;
                foreach (Val v in numbers.Step != null ? new[] { start, end, step } : new[] { start, end })
                {
                    if (v.IsNumber == false) plain = Expression.Constant(false);
                    else if (v.IsNumber == null) plain = plain == null ? v.NumberTest : Expression.AndAlso(plain, v.NumberTest);
                }
                if (plain is ConstantExpression) code.Add(slow);
                else
                {
                    Expression counted = Expression.Block(typeof(void),
                        Expression.Assign(from, start.N),
                        Expression.Assign(by, numbers.Step != null ? step.N
                            : Expression.Condition(Expression.GreaterThanOrEqual(end.N, start.N), Expression.Constant(1d), Expression.Constant(-1d))),
                        Expression.Assign(count, Expression.Call(LoopCountMethod, from, end.N, by, Expression.Constant(numbers.Inclusive))),
                        Expression.IfThen(Expression.LessThan(count, Expression.Constant(0)), slow));
                    code.Add(plain == null ? counted : Expression.IfThenElse(plain, counted, slow));
                }
            }
            else
            {
                Expr sourceOf = LoopSource(e, lex);
                ParameterExpression walk = t.Temp(typeof(object), "walk");
                code.Add(t.Leaving());
                code.Add(Expression.Assign(walk, Expression.Call(RunExprMethod, Expression.Constant(sourceOf, typeof(object)), t.Scope(), t.Slots)));
                if (!Pure(it.GetParse(module, source.Value, Interpreter.ParseMode.Expression).Root)) code.Add(Reload(lex, t));
                // A list is copied here: the loop walks it as it was, whatever the body then does to it.
                ParameterExpression copy = t.Temp(typeof(object[]), "copy");
                code.Add(Expression.IfThenElse(Expression.TypeEqual(walk, typeof(List<object>)),
                    Expression.Block(typeof(void),
                        Expression.Assign(copy, Expression.Call(Expression.Convert(walk, typeof(List<object>)), ListToArray)),
                        Expression.Assign(items, copy),
                        Expression.Assign(keys, Expression.Constant(null, typeof(object[]))),
                        Expression.Assign(count, Expression.ArrayLength(copy)),
                        t.Called()),
                    walked(walk)));
            }

            LabelTarget brk = Expression.Label("break"), cont = Expression.Label("continue");
            HashSet<int> kept = Kept(e, inner, t);
            var turn = new List<Expression>();
            foreach (int slot in inner.Own)
            {
                if (slot != first && slot != second && !kept.Contains(slot)) turn.Add(Unset_(t, slot));
            }
            Val number = Val.Num(Expression.Add(from, Expression.Multiply(Expression.Convert(i, typeof(double)), by)));
            Expression item(int slot)
            {
                var take = new List<Expression>();
                var taken = new List<ParameterExpression>();
                t.Temps.Push(taken);
                Val v = Taken(Expression.Call(items, ItemMethod, i), take, t);
                t.Temps.Pop();
                take.Add(Store(t, slot, v));
                return Expression.IfThenElse(Expression.Equal(items, Expression.Constant(null, typeof(IReadOnlyList<object>))),
                    Store(t, slot, number), Expression.Block(typeof(void), taken, take));
            }
            if (second >= 0)
            {
                ParameterExpression key = Expression.Variable(typeof(object), "key"), keyNumber = Expression.Variable(typeof(double), "keyNumber");
                turn.Add(Expression.IfThenElse(Expression.Equal(keys, Expression.Constant(null, typeof(object[]))),
                    Store(t, first, Val.Num(Expression.Convert(i, typeof(double)))),
                    Expression.Block(typeof(void), new[] { key, keyNumber },
                        Expression.Assign(key, Expression.ArrayIndex(keys, i)),
                        Unboxed(key, keyNumber),
                        Store(t, first, Val.Dual(key, keyNumber)))));
                turn.Add(item(second));
            }
            else turn.Add(item(first));
            turn.Add(LoopBody(() => TreeStatements(e.ChildElements, inner, t), inner, brk, cont, t));

            code.Add(Expression.Assign(i, Expression.Constant(0)));
            if (nest != null) code.Add(Expression.Assign(nest.Bails, Expression.Constant(0)));
            code.Add(Expression.Loop(Expression.Block(typeof(void),
                Expression.IfThen(Expression.GreaterThanOrEqual(i, count), Expression.Goto(brk)),
                fast != null ? TurnStart(nest, e, t) : Expression.Empty(),
                Expression.Block(typeof(void), turn),
                Expression.Label(cont),
                Expression.PreIncrementAssign(i)), brk));
            if (nest != null) code.AddRange(SecondCopy(nest, lex, t));
            code.Add(Expression.Assign(chain, Expression.Condition(Expression.GreaterThan(count, Expression.Constant(0)), ChainHeld, ChainFailed)));
            // The loop's own locals are the block's, not the statement's: a loop inside this one must not reuse them.
            return Expression.Block(typeof(void), code);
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

        // A test attribute as a bool; null when the element has none.
        private Expression TreeTest(MarkupElement e, Lex lex, Tree t, List<Expression> code)
        {
            MarkupAttribute a = e.GetAttribute("test");
            if (a == null) return null;
            if (a.Value == null) return Expression.Constant(true);
            ParseResult parsed = it.GetParse(module, a.Value, Interpreter.ParseMode.Expression);
            return TreeTruthy(parsed.Root, new EvalContext(module, a.Value), lex, t, code);
        }

        private Val TreeText(DecodedText text, Lex lex, Tree t, List<Expression> code)
        {
            ParseResult parsed = it.GetParse(module, text, Interpreter.ParseMode.Expression);
            return TreeExpr(parsed.Root, new EvalContext(module, text), lex, t, code);
        }

        // Whether an expression only reads: nothing in it sets a variable, and there is nothing it can't be seen into.
        private static bool Pure(ExprNode node) => !Names(node, null) && !node.DescendantsAndSelf().Any(n => n is AssignmentNode);

        /// <summary>The first tier's delegate for an expression the method doesn't write out.</summary>
        private Val Fallback(ExprNode node, EvalContext ctx, Lex lex, Tree t, List<Expression> code)
        {
            Expr first = Compile(node, ctx, lex);
            ParameterExpression o = t.Temp(typeof(object)), d = t.Temp(typeof(double));
            code.Add(t.Leaving());
            code.Add(Expression.Assign(o, Expression.Call(RunExprMethod, Expression.Constant(first, typeof(object)), t.Scope(), t.Slots)));
            if (!Pure(node)) code.Add(Reload(lex, t));
            code.Add(t.Called());
            code.Add(Unboxed(o, d));
            return Val.Dual(o, d);
        }

        /// <summary>Whether an expression holds, as a bool that was never an object when the method can tell it is one.</summary>
        private Expression TreeTruthy(ExprNode node, EvalContext ctx, Lex lex, Tree t, List<Expression> code)
        {
            if (!(node is BinaryNode or MemberNode && Interpreter.MayBeCompound(node)))
            {
                switch (node)
                {
                    case UnaryNode { Operator: "not" } not:
                        return Expression.Not(TreeTruthy(not.Operand, ctx, lex, t, code));

                    case BinaryNode { Operator: "and" or "or" } logic:
                    {
                        ParameterExpression ok = t.Temp(typeof(bool));
                        code.Add(Expression.Assign(ok, TreeTruthy(logic.Left, ctx, lex, t, code)));
                        var right = new List<Expression>();
                        Expression holds = TreeTruthy(logic.Right, ctx, lex, t, right);
                        right.Add(Expression.Assign(ok, holds));
                        code.Add(Expression.IfThen(logic.Operator == "and" ? ok : Expression.Not(ok), Expression.Block(typeof(void), right)));
                        return ok;
                    }

                    case BinaryNode { Operator: "<" or "<=" or ">" or ">=" or "==" or "!=" } compare when Comparable(compare):
                    {
                        Val a = TreeExpr(compare.Left, ctx, lex, t, code), b = TreeExpr(compare.Right, ctx, lex, t, code);
                        Expression slow = Expression.Call(TruthyMethod, SlowBinary(compare, a, b, ctx));
                        Expression both = BothNumbers(a, b);
                        if (both is ConstantExpression { Value: false })
                        {
                            ParameterExpression held = t.Temp(typeof(bool));
                            code.Add(t.Leaving());
                            code.Add(Expression.Assign(held, slow));
                            code.Add(t.Called());
                            return held;
                        }
                        Expression fast = Compared(compare.Operator, a.N, b.N);
                        if (both == null) return fast;
                        ParameterExpression ok = t.Temp(typeof(bool));
                        code.Add(Expression.IfThenElse(both, Expression.Assign(ok, fast), Expression.Block(typeof(void), t.Leaving(), Expression.Assign(ok, slow), t.Called())));
                        return ok;
                    }
                }
            }
            return IsTruthy(TreeExpr(node, ctx, lex, t, code), code, t);
        }

        // $user.handle == @kyle: whether @kyle is a handle depends on the scope, so the interpreter decides.
        private static bool Comparable(BinaryNode bin) =>
            !(bin.Operator is "==" or "!=" && (bin.Left is CommandCallNode { ArgumentList: null } || bin.Right is CommandCallNode { ArgumentList: null }));

        private Expression SlowBinary(BinaryNode bin, Val a, Val b, EvalContext ctx) =>
            Expression.Call(Expression.Constant(this), BinaryAtMethod, ColdBoxed(a), ColdBoxed(b), SiteOf(new Site { Node = bin, Ctx = ctx }));

        // Null when both are known to be numbers, a false constant when one is known not to be, else the test.
        private static Expression BothNumbers(Val a, Val b)
        {
            if (a.IsNumber == false || b.IsNumber == false) return Expression.Constant(false);
            if (a.IsNumber == true) return b.IsNumber == true ? null : b.NumberTest;
            return b.IsNumber == true ? a.NumberTest : Expression.AndAlso(a.NumberTest, b.NumberTest);
        }

        // As x.CompareTo(y) orders them, which puts NaN below every number and equal to itself.
        private static Expression Compared(string op, Expression x, Expression y) => op switch
        {
            "<" => Expression.OrElse(Expression.LessThan(x, y), Expression.AndAlso(Expression.NotEqual(x, x), Expression.Equal(y, y))),
            "<=" => Expression.OrElse(Expression.LessThanOrEqual(x, y), Expression.NotEqual(x, x)),
            ">" => Expression.OrElse(Expression.GreaterThan(x, y), Expression.AndAlso(Expression.NotEqual(y, y), Expression.Equal(x, x))),
            ">=" => Expression.OrElse(Expression.GreaterThanOrEqual(x, y), Expression.NotEqual(y, y)),
            "==" => Expression.Equal(x, y),
            _ => Expression.NotEqual(x, y),
        };

        /// <summary>
        /// a op b for + - * / % %% ~/: the numbers' own arithmetic when both are plain numbers and
        /// <see cref="Interpreter.PlainNumbers"/> would answer, else <paramref name="slow"/>, which is the interpreter's.
        /// Null for any other operator.
        /// </summary>
        private static Val Arithmetic(string op, Val a, Val b, Func<Expression> slow, List<Expression> code, Tree t)
        {
            ParameterExpression o = t.Temp(typeof(object)), d = t.Temp(typeof(double));
            Expression both = op is "+" or "-" or "*" or "/" or "%" or "%%" or "~/" ? BothNumbers(a, b) : Expression.Constant(false);
            LabelTarget slowly = Expression.Label("slowly"), done = Expression.Label("worked");
            if (both is not ConstantExpression)
            {
                if (both != null) code.Add(Expression.IfThen(Expression.Not(both), Expression.Goto(slowly)));
                Expression x = a.N, y = b.N;
                Expression zero = Expression.Constant(0d);
                switch (op)
                {
                    case "+" or "-" or "*":
                        // Past 2^53 the interpreter works it out exactly.
                        code.Add(Expression.Assign(d, op == "+" ? Expression.Add(x, y) : op == "-" ? Expression.Subtract(x, y) : Expression.Multiply(x, y)));
                        code.Add(Expression.IfThen(Expression.GreaterThanOrEqual(Expression.Call(AbsMethod, d), Expression.Constant(WholeNumbers.SafeLimit)),
                            Expression.Goto(slowly)));
                        break;
                    case "/":
                        code.Add(Expression.IfThen(Expression.Equal(y, zero), Expression.Goto(slowly)));
                        code.Add(Expression.Assign(d, Expression.Divide(x, y)));
                        break;
                    case "%":
                        code.Add(Expression.IfThen(Expression.Equal(y, zero), Expression.Goto(slowly)));
                        code.Add(Expression.Assign(d, Expression.Modulo(x, y)));
                        break;
                    case "%%":
                        code.Add(Expression.IfThen(Expression.Equal(y, zero), Expression.Goto(slowly)));
                        code.Add(Expression.Assign(d, Expression.Modulo(x, y)));
                        code.Add(Expression.IfThen(
                            Expression.AndAlso(Expression.NotEqual(d, zero), Expression.NotEqual(Expression.LessThan(d, zero), Expression.LessThan(y, zero))),
                            Expression.Assign(d, Expression.Add(d, y))));
                        break;
                    default:
                        code.Add(Expression.IfThen(Expression.Equal(y, zero), Expression.Goto(slowly)));
                        code.Add(Expression.Assign(d, Expression.Call(FloorMethod, Expression.Divide(x, y))));
                        break;
                }
                code.Add(Expression.Assign(o, NumberTag));
                code.Add(Expression.Goto(done));
            }
            code.Add(Expression.Label(slowly));
            code.Add(t.Leaving());
            code.Add(Expression.Assign(o, slow()));
            code.Add(t.Called());
            code.Add(Unboxed(o, d));
            code.Add(Expression.Label(done));
            return Val.Dual(o, d);
        }

        /// <summary>
        /// An expression worked out in the method; what isn't written out here calls the first tier's delegate for it.
        /// The code that works it out is added to <paramref name="code"/>, and the value it leaves is returned.
        /// </summary>
        private Val TreeExpr(ExprNode node, EvalContext ctx, Lex lex, Tree t, List<Expression> code)
        {
            if (node is BinaryNode or MemberNode && Interpreter.MayBeCompound(node)) return Fallback(node, ctx, lex, t, code);
            switch (node)
            {
                case LiteralNode { FenceTag: null, Kind: LiteralKind.Number } number:
                {
                    object n = number.Memo ??= WholeNumbers.TryParseBig(number.Value, out object big) ? big
                        : double.Parse(number.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
                    return n is double d ? Val.Num(Expression.Constant(d)) : Val.Fixed(n);
                }

                case LiteralNode { FenceTag: null, Kind: LiteralKind.String, Template: null } text:
                    return Val.Fixed(text.Value);

                case LiteralNode { FenceTag: null, Kind: LiteralKind.Bool } flag:
                    return Val.Flag(Expression.Constant(flag.Value == "true"));

                case LiteralNode { FenceTag: null, Kind: LiteralKind.Null }:
                    return Val.Fixed(null);

                case VariableNode v when lex != null:
                    return TreeVariable(v, ctx, lex, t, code);

                case IndexNode index:
                {
                    Val target = TreeExpr(index.Target, ctx, lex, t, code), key = TreeExpr(index.Index, ctx, lex, t, code);
                    ParameterExpression o = t.Temp(typeof(object)), d = t.Temp(typeof(double));
                    LabelTarget slow = Expression.Label("slow"), done = Expression.Label("read");
                    // As ReadIndex: a plain map's key that is text is looked up, and one it hasn't reads null.
                    LabelTarget map = Expression.Label("map");
                    if (target.Kind == Kind.Dual && key.IsNumber != true && key.Kind == Kind.Dual)
                    {
                        code.Add(Expression.IfThen(Expression.Not(Expression.TypeEqual(target.O, typeof(Dictionary<string, object>))), Expression.Goto(map)));
                        code.Add(Expression.IfThen(Expression.Not(Expression.TypeIs(key.O, typeof(string))), Expression.Goto(slow)));
                        code.Add(Expression.Call(Expression.Convert(target.O, typeof(Dictionary<string, object>)), MapTryGet,
                            Expression.Convert(key.O, typeof(string)), o));
                        code.Add(Unboxed(o, d));
                        code.Add(Expression.Goto(done));
                    }
                    code.Add(Expression.Label(map));
                    if (target.Kind == Kind.Dual && key.IsNumber != false)
                    {
                        ParameterExpression list = t.Temp(typeof(List<object>)), i = t.Temp(typeof(int)), n = t.Temp(typeof(int));
                        code.Add(Expression.IfThen(Expression.Not(Expression.TypeEqual(target.O, typeof(List<object>))), Expression.Goto(slow)));
                        if (key.IsNumber == null) code.Add(Expression.IfThen(Expression.Not(key.NumberTest), Expression.Goto(slow)));
                        code.Add(Expression.Assign(i, Expression.Convert(key.N, typeof(int))));
                        code.Add(Expression.IfThen(Expression.NotEqual(Expression.Convert(i, typeof(double)), key.N), Expression.Goto(slow)));
                        code.Add(Expression.Assign(list, Expression.Convert(target.O, typeof(List<object>))));
                        code.Add(Expression.Assign(n, Expression.Property(list, ListCount)));
                        // As ReadIndex: a negative index counts from the end, and one outside the list reads null.
                        code.Add(Expression.IfThen(Expression.LessThan(i, Expression.Constant(0)), Expression.AddAssign(i, n)));
                        code.Add(Expression.IfThenElse(Expression.LessThan(Expression.Convert(i, typeof(uint)), Expression.Convert(n, typeof(uint))),
                            Expression.Block(typeof(void), Expression.Assign(o, Expression.Property(list, ListItem, i)), Unboxed(o, d)),
                            Expression.Assign(o, Expression.Constant(null))));
                        code.Add(Expression.Goto(done));
                    }
                    code.Add(Expression.Label(slow));
                    code.Add(t.Leaving());
                    code.Add(Expression.Assign(o, Expression.Call(Expression.Constant(this), ReadIndexAtMethod, ColdBoxed(target), ColdBoxed(key),
                        SiteOf(new Site { Node = index, Ctx = ctx }), t.Scope(), t.Slots)));
                    code.Add(t.Called());
                    code.Add(Unboxed(o, d));
                    code.Add(Expression.Label(done));
                    return Val.Dual(o, d);
                }

                case MemberNode member:
                {
                    // As the first tier: a field of a plain map is looked up here, anything else is MemberSlow's.
                    Val target = TreeExpr(member.Target, ctx, lex, t, code);
                    ParameterExpression o = t.Temp(typeof(object)), d = t.Temp(typeof(double));
                    LabelTarget slow = Expression.Label("slow"), done = Expression.Label("read");
                    if (target.Kind == Kind.Dual)
                    {
                        code.Add(Expression.IfThen(Expression.Not(Expression.TypeEqual(target.O, typeof(Dictionary<string, object>))), Expression.Goto(slow)));
                        code.Add(Expression.Call(Expression.Convert(target.O, typeof(Dictionary<string, object>)), MapTryGet, Expression.Constant(member.Name), o));
                        code.Add(Unboxed(o, d));
                        code.Add(Expression.Goto(done));
                    }
                    code.Add(Expression.Label(slow));
                    code.Add(t.Leaving());
                    code.Add(Expression.Assign(o, Expression.Call(Expression.Constant(this), MemberAtMethod, ColdBoxed(target),
                        SiteOf(new Site { Node = member, Ctx = ctx }), t.Scope(), t.Slots)));
                    code.Add(t.Called());
                    code.Add(Unboxed(o, d));
                    code.Add(Expression.Label(done));
                    return Val.Dual(o, d);
                }

                case UnaryNode { Operator: "not" } not:
                    return Val.Flag(Expression.Not(TreeTruthy(not.Operand, ctx, lex, t, code)));

                case UnaryNode { Operator: "-" } minus:
                {
                    Val operand = TreeExpr(minus.Operand, ctx, lex, t, code);
                    ParameterExpression o = t.Temp(typeof(object)), d = t.Temp(typeof(double));
                    Expression slow = Expression.Block(typeof(void),
                        t.Leaving(),
                        Expression.Assign(o, Expression.Call(Expression.Constant(this), NegateAtMethod, ColdBoxed(operand), SiteOf(new Site { Node = minus, Ctx = ctx }))),
                        t.Called(),
                        Unboxed(o, d));
                    if (operand.IsNumber == false) code.Add(slow);
                    else
                    {
                        // -0 is left to the slow path, as the first tier leaves it.
                        Expression plain = Expression.NotEqual(operand.N, Expression.Constant(0d));
                        if (operand.IsNumber == null) plain = Expression.AndAlso(operand.NumberTest, plain);
                        code.Add(Expression.IfThenElse(plain,
                            Expression.Block(typeof(void), Expression.Assign(d, Expression.Negate(operand.N)), Expression.Assign(o, NumberTag)), slow));
                    }
                    return Val.Dual(o, d);
                }

                case ConditionalNode conditional:
                {
                    Expression test = TreeTruthy(conditional.Condition, ctx, lex, t, code);
                    ParameterExpression o = t.Temp(typeof(object)), d = t.Temp(typeof(double));
                    var yes = new List<Expression>();
                    yes.Add(Into(o, d, TreeExpr(conditional.WhenTrue, ctx, lex, t, yes)));
                    var no = new List<Expression>();
                    no.Add(Into(o, d, TreeExpr(conditional.WhenFalse, ctx, lex, t, no)));
                    code.Add(Expression.IfThenElse(test, Expression.Block(typeof(void), yes), Expression.Block(typeof(void), no)));
                    return Val.Dual(o, d);
                }

                case BinaryNode { Operator: "and" or "or" }:
                    return Val.Flag(TreeTruthy(node, ctx, lex, t, code));

                case BinaryNode { Operator: "??" or "." }:
                    break;

                case BinaryNode { Operator: "<" or "<=" or ">" or ">=" or "==" or "!=" } compare when Comparable(compare):
                {
                    Val a = TreeExpr(compare.Left, ctx, lex, t, code), b = TreeExpr(compare.Right, ctx, lex, t, code);
                    Expression both = BothNumbers(a, b);
                    if (both == null) return Val.Flag(Compared(compare.Operator, a.N, b.N));
                    ParameterExpression o = t.Temp(typeof(object)), d = t.Temp(typeof(double));
                    Expression slow = Expression.Block(typeof(void), t.Leaving(), Expression.Assign(o, SlowBinary(compare, a, b, ctx)), t.Called(), Unboxed(o, d));
                    code.Add(both is ConstantExpression ? slow
                        : Expression.IfThenElse(both, Expression.Assign(o, Expression.Call(BoxBool, Compared(compare.Operator, a.N, b.N))), slow));
                    return Val.Dual(o, d);
                }

                case BinaryNode bin when Comparable(bin) && bin.Operator is not ("===" or "!=="):
                {
                    Val a = TreeExpr(bin.Left, ctx, lex, t, code), b = TreeExpr(bin.Right, ctx, lex, t, code);
                    return Arithmetic(bin.Operator, a, b, () => SlowBinary(bin, a, b, ctx), code, t);
                }

                case CommandCallNode { ArgumentList: not null } command
                    when !lex.Region.Names.Contains(command.Name) && PlainArguments(command.Arguments, command.Name, ctx, lex) != null:
                    return TreeCommand(command, ctx, lex, t, code);

                case MethodCallNode method when Interpreter.CoreMethodCode(method.Name, method.Arguments.Count) != 0
                    && PlainArguments(method.Arguments, method.Name, ctx, lex) != null:
                    return TreeMethod(method, ctx, lex, t, code);
            }
            return Fallback(node, ctx, lex, t, code);
        }

        /// <summary>@name(values): the values worked out here, then the call made as the first tier makes it.</summary>
        private Val TreeCommand(CommandCallNode command, EvalContext ctx, Lex lex, Tree t, List<Expression> code)
        {
            ParameterExpression args = t.Temp(typeof(object[]), "args");
            int n = command.Arguments.Count;
            // A new array each call: the callee may keep it as its parameters.
            code.Add(Expression.Assign(args, n == 0 ? Expression.Constant(Array.Empty<object>()) : Expression.Call(NewArgsMethod, Expression.Constant(n))));
            for (int i = 0; i < n; i++)
            {
                Val value = TreeExpr(command.Arguments[i].Value, ctx, lex, t, code);
                code.Add(Expression.Assign(Expression.ArrayAccess(args, Expression.Constant(i)), Boxed(value)));
            }
            ParameterExpression o = t.Temp(typeof(object)), d = t.Temp(typeof(double));
            bool dotted = command.Name.Contains('.');
            Expression site = SiteOf(new Site
            {
                Node = command, Ctx = ctx, Call = new CallSite(command, command.Arguments, ctx), Cache = dotted ? null : new CallCache(),
                Around = dotted || t.Parameter(command.Name) >= 0 ? null : new CallCache(),
            });
            code.Add(t.Leaving());
            Expression call = Expression.Call(Expression.Constant(this), CallCommandMethod, t.Scope(), args, site);
            if (t.Parameters != null)
            {
                // A function's body with no scope yet calls a script function without making one (see CallAround).
                code.Add(Expression.Assign(o, Expression.Condition(Expression.ReferenceEqual(t.InScope, Expression.Constant(null, typeof(Scope))),
                    Expression.Call(Expression.Constant(this), CallAroundMethod, t.Closure, args, site), NotCalledTag)));
                code.Add(Expression.IfThen(Expression.ReferenceEqual(o, NotCalledTag), Expression.Assign(o, call)));
            }
            else code.Add(Expression.Assign(o, call));
            // The callee may run a closure that changes the region's variables, as Fallback allows for.
            code.Add(Reload(lex, t));
            code.Add(t.Called());
            code.Add(Unboxed(o, d));
            return Val.Dual(o, d);
        }

        /// <summary>
        /// value->count(), ->has(key), ->to_string(): answered here when CoreMethod can (no call out, so nothing to
        /// reload), else as the first tier calls it.
        /// </summary>
        private Val TreeMethod(MethodCallNode method, EvalContext ctx, Lex lex, Tree t, List<Expression> code)
        {
            int n = method.Arguments.Count;
            ParameterExpression target = t.Temp(typeof(object)), arg = t.Temp(typeof(object));
            code.Add(Expression.Assign(target, Boxed(TreeExpr(method.Target, ctx, lex, t, code))));
            code.Add(Expression.Assign(arg, n == 1 ? Boxed(TreeExpr(method.Arguments[0].Value, ctx, lex, t, code)) : Expression.Constant(null)));
            ParameterExpression o = t.Temp(typeof(object)), d = t.Temp(typeof(double));
            code.Add(Expression.Assign(o, Expression.Call(Expression.Constant(it), CoreMethodMethod, target,
                Expression.Constant(Interpreter.CoreMethodCode(method.Name, n)), arg, Expression.Constant(ctx.Module, typeof(Module)))));
            code.Add(Expression.IfThen(Expression.ReferenceEqual(o, Expression.Constant(Interpreter.NotCore)),
                Expression.Block(typeof(void),
                    t.Leaving(),
                    Expression.Assign(o, Expression.Call(Expression.Constant(this), MethodSlowMethod, t.Scope(), target, arg, SiteOf(new Site { Node = method, Ctx = ctx }))),
                    Reload(lex, t),
                    t.Called())));
            code.Add(Unboxed(o, d));
            return Val.Dual(o, d);
        }

        /// <summary>A method TreeMethod left: called as the first tier calls it, with its target and arguments worked out.</summary>
        private object MethodSlow(Scope scope, object target, object arg, object site)
        {
            var at = (Site)site;
            var method = (MethodCallNode)at.Node;
            EvalContext ctx = at.Ctx;
            int count = method.Arguments.Count;
            var args = new List<object>(count);
            if (count == 1) args.Add(arg);
            try
            {
                return it.InvokeMethod(target, method.Name, args, null, scope, ctx, method);
            }
            catch (Exception ex) when (NeedsPlace(ex))
            {
                throw Place(ex, method, ctx);
            }
        }

        // Made here rather than with Expression.NewArrayBounds, which native AOT refuses.
        private static object[] NewArgs(int n) => new object[n];

        /// <summary>Where an undotted call's script function was last found (see <see cref="Scope.SeenFunction"/>).</summary>
        private sealed class CallCache
        {
            public Scope.FunctionSeen Seen;
        }

        /// <summary>A call TreeCommand made; the site's cache is null for a dotted name.</summary>
        private object CallCommand(Scope scope, object[] args, object at)
        {
            var site = (Site)at;
            var command = (CommandCallNode)site.Node;
            EvalContext ctx = site.Ctx;
            CallCache cache = site.Cache;
            try
            {
                string name = command.Name;
                object target;
                if (cache == null) target = it.ResolveCallable(name, scope, ctx, command);
                // The same function ResolveUndotted would find first, without looking it up by name again.
                else if (cache.Seen is { } seen && scope.SeenFunction(name, seen) is UserFunction known) target = known;
                else
                {
                    target = it.ResolveUndotted(name, scope, ctx, command);
                    if (target is UserFunction && scope.SeeFunction(name) is { } found && ReferenceEquals(found.Function, target)) cache.Seen = found;
                }
                return it.CallResolvedPlain(target, name, args, scope, ctx, command, site.Call);
            }
            catch (Exception ex) when (NeedsPlace(ex))
            {
                throw Place(ex, command, ctx);
            }
        }

        /// <summary>What <see cref="CallAround"/> gives when it can't make the call without the function's scope.</summary>
        private static readonly object NotCalled = new object();

        private static readonly Expression NotCalledTag = Expression.Constant(NotCalled, typeof(object));

        /// <summary>
        /// A call CallCommand would make from a function's scope that isn't made yet, when the name finds a script
        /// function given only values in their places: that scope holds only the parameters, which the name isn't one
        /// of, so the name finds what it finds from the closure, and the call is given no scope. Anything else, or a
        /// debugger, is <see cref="NotCalled"/>, having done nothing, and is called from the scope.
        /// </summary>
        private object CallAround(Scope closure, object[] args, object at)
        {
            var site = (Site)at;
            CallCache cache = site.Around;
            if (cache == null) return NotCalled;
            var command = (CommandCallNode)site.Node;
            string name = command.Name;
            UserFunction target = cache.Seen is { } seen ? closure.SeenFunction(name, seen) : null;
            if (target == null)
            {
                if (closure.SeeFunction(name) is not { } found) return NotCalled;
                cache.Seen = found;
                target = found.Function;
            }
            if (it.Options.Debugger != null || !target.TakesPlain(args)) return NotCalled;
            try
            {
                return it.CallPlain(target, args);
            }
            catch (Exception ex) when (NeedsPlace(ex))
            {
                throw Place(ex, command, site.Ctx);
            }
        }

        /// <summary>
        /// A variable that isn't a parameter, read before a function's scope is made: from the closure, as the scope
        /// would find it, when that is the plain value ReadOuter would give. Own is 0 when it has to be read from the scope.
        /// </summary>
        private static OuterValue ReadAround(Scope closure, object site)
        {
            var read = (OuterRead)site;
            if (closure.TryGet(read.Name, out object value) && (value is double || value is not IDeclaredType)) return new OuterValue { Value = value, Own = 2 };
            return default;
        }

        // -x for anything but a plain number other than 0, as the first tier works it out.
        private object NegateSlow(object value, UnaryNode unary, EvalContext ctx)
        {
            object o = Values.Unwrap(value);
            if (o is double d && d != 0) return Boxes.Of(-d);
            try
            {
                if (NativeTypeRegistry.TryNegate(o, out object negated)) return negated;
                if (o is System.Numerics.BigInteger big) return WholeNumbers.Settle(-big);
                return -Values.ToNumber(o, $"'-'{Interpreter.Where(unary, ctx)}");
            }
            catch (Exception ex) when (NeedsPlace(ex))
            {
                throw Place(ex, unary, ctx);
            }
        }

        /// <summary>
        /// A variable: the innermost block of the region that has it, else the scope the region started in. The
        /// scope's own plain variables (a function's parameters) are read once and kept until a call out of the
        /// method, which is the only thing that could change one.
        /// </summary>
        private Val TreeVariable(VariableNode v, EvalContext ctx, Lex lex, Tree t, List<Expression> code)
        {
            string name = string.Intern(v.Name);
            if (!t.Outers.TryGetValue(name, out Outer outer))
            {
                outer = new Outer { O = t.Local(typeof(object), name), D = t.Local(typeof(double)), Seen = t.Local(typeof(int)), Own = t.Local(typeof(int)) };
                t.Start.Add(Expression.Assign(outer.Seen, Expression.Constant(-1)));
                t.Start.Add(Expression.Assign(outer.Own, Expression.Constant(0)));
                t.Outers[name] = outer;
            }
            // The read itself is out of the method, which keeps a method with many reads small.
            var site = new OuterRead { Name = name, Read = OuterVariable(v, ctx, lex) };
            ParameterExpression read = t.Temp(typeof(OuterValue));
            Expression readOuter = Expression.Block(typeof(void),
                t.Leaving(),
                Expression.Assign(read, Expression.Call(ReadOuterMethod, t.Scope(), t.Slots, Expression.Constant(site, typeof(object)), outer.Own)),
                t.Back(),
                Expression.Assign(outer.O, Expression.Field(read, OuterValueValue)),
                Expression.Assign(outer.Own, Expression.Field(read, OuterValueOwn)));
            Expression noScope = Expression.ReferenceEqual(t.InScope, Expression.Constant(null, typeof(Scope)));
            int parameter = t.Parameter(name);
            if (parameter >= 0)
            {
                // Before a function's scope is made, its parameter is the call's value, which the scope would hold as
                // its own: read as ReadOwn reads it, with no call out.
                readOuter = Expression.IfThenElse(
                    Expression.AndAlso(noScope, Expression.Block(typeof(bool),
                        Expression.Assign(outer.O, Expression.ArrayIndex(t.Values, Expression.Constant(parameter))),
                        Expression.OrElse(Expression.TypeIs(outer.O, typeof(double)), Expression.Not(Expression.TypeIs(outer.O, typeof(IDeclaredType)))))),
                    Expression.Assign(outer.Own, Expression.Constant(1)),
                    readOuter);
            }
            else if (t.Parameters != null)
            {
                // Any other name, before the scope is made, is the closure's: the scope would hold only the parameters.
                readOuter = Expression.Block(typeof(void),
                    Expression.IfThenElse(noScope,
                        Expression.Assign(read, Expression.Call(ReadAroundMethod, t.Closure, Expression.Constant(site, typeof(object)))),
                        Expression.Assign(read, Expression.Default(typeof(OuterValue)))),
                    Expression.IfThenElse(Expression.Equal(Expression.Field(read, OuterValueOwn), Expression.Constant(0)),
                        readOuter,
                        Expression.Block(typeof(void),
                            Expression.Assign(outer.O, Expression.Field(read, OuterValueValue)),
                            Expression.Assign(outer.Own, Expression.Field(read, OuterValueOwn)))));
            }
            Expression outside = Expression.IfThen(Expression.NotEqual(outer.Seen, t.Calls),
                Expression.Block(typeof(void),
                    readOuter,
                    Unboxed(outer.O, outer.D),
                    Expression.IfThen(Expression.Equal(outer.Own, Expression.Constant(1)), Expression.Assign(outer.Seen, t.Calls))));

            ParameterExpression o = t.Temp(typeof(object)), d = t.Temp(typeof(double));
            Expression found = Expression.Block(typeof(void), outside, Expression.Assign(o, outer.O), Expression.Assign(d, outer.D));
            int[] candidates = lex.Candidates(name);
            for (int i = candidates.Length - 1; i >= 0; i--)
            {
                int c = candidates[i];
                found = Expression.IfThenElse(Expression.Not(Expression.ReferenceEqual(t.O[c], UnsetTag)),
                    Expression.Block(typeof(void), Expression.Assign(o, t.O[c]), Expression.Assign(d, t.D[c])),
                    found);
            }
            code.Add(found);
            return Val.Dual(o, d);
        }

        #endregion
    }
}

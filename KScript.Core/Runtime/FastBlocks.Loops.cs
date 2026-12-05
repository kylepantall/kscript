using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

using KScript.Syntax;
using KScript.Syntax.Markup;

namespace KScript.Runtime
{
    /// <summary>
    /// The second tier's number loops. A loop made only of the plain shapes (assignments, arithmetic, comparisons,
    /// list items, if, while, for over a range, break, continue) is written out twice: once in the region's method
    /// as every other statement is, ready for any value, and once more, in a small method of its own, for the values
    /// such a loop nearly always has, with each variable a single .NET local of one type (a double, or an object)
    /// and no call anywhere in the loop, so the processor keeps the variables in its registers from one turn to the
    /// next. (In the region's method, which is long and full of calls, it keeps next to nothing in them.)
    /// <para>
    /// The second copy assumes, and checks as it goes: a variable it treats as a number is one, a list is a list, a
    /// sum stays below 2^53. When a check fails, nothing of the statement has happened yet; the variables are written
    /// back and the first copy carries on from the start of that same statement, so what the script does, the errors
    /// it raises and where they point are the first copy's. The first copy tries the second again at the start of
    /// each turn of a loop. Steps are counted in both, and the second hands back before the count could pass a limit.
    /// </para>
    /// </summary>
    internal sealed partial class FastBlocks
    {

        // How many times a nest's second copy may hand back on a failed check before the first copy stops trying it.
        private const int MostBails = 8;

        private static readonly FieldInfo StepLimitField = typeof(Interpreter).GetField(nameof(Interpreter.stepLimit), Any);
        private static readonly MethodInfo ImportNumberMethod = typeof(FastBlocks).GetMethod(nameof(ImportNumber), Any);
        private static readonly MethodInfo ImportObjectMethod = typeof(FastBlocks).GetMethod(nameof(ImportObject), Any);
        private static readonly MethodInfo CeilingMethod = typeof(Math).GetMethod(nameof(Math.Ceiling), new[] { typeof(double) });
        private static readonly MethodInfo BitsMethod = typeof(BitConverter).GetMethod(nameof(BitConverter.DoubleToInt64Bits), new[] { typeof(double) });
        // Unsafe.As for each type it is used with, named so that nothing is made from a generic method while running.
        private static readonly MethodInfo AsListMethod = ((Func<object, List<object>>)Unsafe.As<List<object>>).Method;

        // The runtime doesn't inline a call made from a compiled expression tree, not even a list's Count, and a call
        // of any kind in a loop costs the loop its registers. So the second copy reads a list's array and length
        // themselves, and reads a boxed number or bool in place: a box is laid out as a StrongBox of the same type.
        private static readonly FieldInfo ListItems = typeof(List<object>).GetField("_items", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo ListSize = typeof(List<object>).GetField("_size", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo ListVersion = typeof(List<object>).GetField("_version", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo AsNumberBox = ((Func<object, StrongBox<double>>)Unsafe.As<StrongBox<double>>).Method;
        private static readonly MethodInfo AsFlagBox = ((Func<object, StrongBox<bool>>)Unsafe.As<StrongBox<bool>>).Method;
        private static readonly FieldInfo NumberBoxValue = typeof(StrongBox<double>).GetField(nameof(StrongBox<double>.Value));
        private static readonly FieldInfo FlagBoxValue = typeof(StrongBox<bool>).GetField(nameof(StrongBox<bool>.Value));
        private static readonly MethodInfo NewStateMethod = typeof(FastBlocks).GetMethod(nameof(NewState), Any);

        private static double[] NewState(int size) => new double[size];

        /// <summary>Off with KSCRIPT_NO_LOOPS=1, which leaves every loop to the method's first copy. Declared after the fields it reads; a test sets it to compare the two.</summary>
        internal static bool Loops = Environment.GetEnvironmentVariable(EnvironmentVariables.NoLoops) != "1"
            && ListItems != null && ListSize != null && ListVersion != null;

        private static Expression BoxedNumber(Expression o) => Expression.Field(Expression.Call(AsNumberBox, o), NumberBoxValue);

        private static Expression BoxedFlag(Expression o) => Expression.Field(Expression.Call(AsFlagBox, o), FlagBoxValue);

        private sealed class NotFast : Exception
        {
            public static NotFast Instance => new NotFast();
        }

        private enum FKind { Num, Obj, List }

        private enum FType { Num, Bool, Obj, List }

        /// <summary>A variable of a nest: a slot of the region, or (Slot below 0) one of the scope outside, only read.</summary>
        private sealed class FVar
        {
            public string Name;
            public int Slot = -1;
            public FKind Kind = FKind.Num;
            // Owned by a block of the nest: a loop's own variable, or one its block always sets before reading (Kept).
            public bool Inside, LoopVar, Kept;
            public bool Assigned, Indexed, NotNumber;
            public Lex Owner;
            // For a variable from outside the nest: its slot and those of the same name further out, innermost first.
            public int[] Outer;
            public int FirstSet;
            public FLoop Loop;
            private ParameterExpression n, o, l;

            public ParameterExpression Local(Nest nest) => Kind switch
            {
                FKind.Num => n ??= nest.Local(typeof(double), "n_" + Name),
                FKind.Obj => o ??= nest.Local(typeof(object), "o_" + Name),
                _ => l ??= nest.Local(typeof(List<object>), "l_" + Name),
            };

            public FType Type => Kind switch { FKind.Num => FType.Num, FKind.Obj => FType.Obj, _ => FType.List };
        }

        private sealed class FLoop
        {
            public MarkupElement E;
            public Lex Lex;
            public FLoop Parent;
            public bool While;
            public int Index;
            // The loop's state in the second copy, and in the first; it passes between them in the nest's array.
            public ParameterExpression I, Count, From, By;
            public Turn First;
        }

        /// <summary>A loop of a nest as the first copy has it: its state, and the places in a turn the second copy hands back to.</summary>
        private sealed class Turn
        {
            public ParameterExpression I, Count, From, By, Items;
            // Where a turn carries on in the first copy, and, before that, where it is tried in the second copy again
            // once the steps counted there have had their checks.
            public LabelTarget Stay = Expression.Label("stay"), Again = Expression.Label("again");
        }

        private sealed class Nest
        {
            public MarkupElement Root;
            public readonly Dictionary<int, FVar> Slots = new Dictionary<int, FVar>();
            public readonly Dictionary<string, FVar> Imports = new Dictionary<string, FVar>(StringComparer.Ordinal);
            // Slots of the nest's blocks that stay empty while it runs: a name set in a block goes to the variable outside.
            public readonly HashSet<int> Empty = new HashSet<int>();
            public readonly Dictionary<MarkupElement, FLoop> Loops = new Dictionary<MarkupElement, FLoop>();
            public readonly Dictionary<Lex, MarkupElement> Blocks = new Dictionary<Lex, MarkupElement>();
            public readonly Dictionary<Lex, HashSet<int>> KeptIn = new Dictionary<Lex, HashSet<int>>();
            public LabelTarget After = Expression.Label("after"), Dispatch = Expression.Label("dispatch");
            // The second copy's method: its parameters and locals.
            public readonly ParameterExpression Env = Expression.Parameter(typeof(Env), "env"), State = Expression.Parameter(typeof(double[]), "state"),
                Entry = Expression.Parameter(typeof(int), "entry");
            public readonly ParameterExpression Cells = Expression.Variable(typeof(Cell[]), "cells");
            public readonly List<ParameterExpression> Locals = new List<ParameterExpression>();
            public ParameterExpression Fc, Fb, Code, Numbers, True, False;
            // In the first copy: the state array, what the second copy came back with, and how often it gave up.
            public ParameterExpression FirstState, FirstCode, Bails;
            public readonly FastLoop Method = new FastLoop();

            public ParameterExpression Local(Type type, string name = null)
            {
                ParameterExpression p = Expression.Variable(type, name);
                Locals.Add(p);
                return p;
            }

            // The array's places: steps first (how many it may count going in, how many it counted coming out),
            // then four for each loop.
            public int StateSize => 1 + 4 * Loops.Count;
            public int Slack;
            // Statements of the nest the first copy left to the first tier; with any, there is no second copy.
            public int Left;
            public bool Changed;

        }

        /// <summary>One writing-out of a nest's second copy.</summary>
        private sealed class FRun
        {
            public Nest N;
            public Tree T;
            public List<Expression> Code;
            public LabelTarget Bail;
            public readonly List<Expression> Blocks = new List<Expression>();
            public readonly List<LabelTarget> Targets = new List<LabelTarget>();
            public readonly Dictionary<FLoop, LabelTarget> Tops = new Dictionary<FLoop, LabelTarget>();
            public readonly LabelTarget Return = Expression.Label(typeof(int), "return");
            public readonly Stack<(LabelTarget Break, LabelTarget Continue)> Loops = new Stack<(LabelTarget, LabelTarget)>();
            public readonly Dictionary<Type, Stack<ParameterExpression>> Pool = new Dictionary<Type, Stack<ParameterExpression>>();
            public readonly List<ParameterExpression> Used = new List<ParameterExpression>();
            public LabelTarget GuardBail = Expression.Label("guard"), Flush = Expression.Label("flush");
            public FLoop Current;
            public int Steps;

            public ParameterExpression Temp(Type type)
            {
                ParameterExpression p = Pool.TryGetValue(type, out Stack<ParameterExpression> free) && free.Count > 0 ? free.Pop() : N.Local(type);
                Used.Add(p);
                return p;
            }

            /// <summary>The temporaries taken since <paramref name="mark"/> are free for the next statement.</summary>
            public void Release(int mark)
            {
                for (int i = Used.Count - 1; i >= mark; i--)
                {
                    ParameterExpression p = Used[i];
                    if (!Pool.TryGetValue(p.Type, out Stack<ParameterExpression> free)) Pool[p.Type] = free = new Stack<ParameterExpression>();
                    free.Push(p);
                }
                Used.RemoveRange(mark, Used.Count - mark);
            }

            public int Target(LabelTarget target)
            {
                Targets.Add(target);
                return Targets.Count - 1;
            }

            public Expression Leave(LabelTarget target, bool guard) => Expression.Block(typeof(void),
                Expression.Assign(N.Code, Expression.Constant(Target(target))), Expression.Goto(guard ? GuardBail : Flush));

            /// <summary>Where a failed check in a statement goes: back to the first copy, at <paramref name="target"/>.</summary>
            public LabelTarget BailTo(LabelTarget target, Expression first = null)
            {
                LabelTarget bail = Expression.Label("bail");
                var block = new List<Expression> { Expression.Label(bail) };
                if (first != null) block.Add(first);
                block.Add(Leave(target, guard: true));
                Blocks.Add(Expression.Block(typeof(void), block));
                return bail;
            }

            public Expression Step()
            {
                Steps++;
                return Expression.PreIncrementAssign(N.Fc);
            }

            public Expression Fail => Expression.Goto(Bail);
        }

        /// <summary>A nest's second copy: compiled the first time a loop of the nest turns.</summary>
        private sealed class FastLoop
        {
            public Expression<Func<Env, double[], int, int>> Tree;
            private Func<Env, double[], int, int> compiled;

            public static readonly MethodInfo RunMethod = typeof(FastLoop).GetMethod(nameof(Run));

            /// <summary>Below 0 when the turn isn't taken; else where the first copy carries on, plus <see cref="Gave"/> after a failed check.</summary>
            public int Run(Env env, double[] state, int entry)
            {
                Func<Env, double[], int, int> run = compiled;
                if (run == null)
                {
                    if (Tree == null) return -1;
                    compiled = run = Tree.Compile();
                }
                return run(env, state, entry);
            }
        }

        // Added to what the second copy returns when it came back on a failed check.
        private const int Gave = 1 << 20;
        private static readonly MethodInfo OutsideMethod = typeof(FastBlocks).GetMethod(nameof(Outside), Any);

        private readonly struct FVal
        {
            public FVal(FType type, Expression e, bool elem = false, bool constant = false, FVar variable = null)
            {
                Type = type;
                E = e;
                Elem = elem;
                Const = constant;
                Var = variable;
            }

            public readonly FType Type;
            public readonly Expression E;
            // Read from a list: an object that is a number more often than not.
            public readonly bool Elem;
            // A null or a text written in the script.
            public readonly bool Const;
            public readonly FVar Var;

            public bool IsNull => Const && E is ConstantExpression { Value: null };

            public static FVal Num(Expression e) => new FVal(FType.Num, e);
            public static FVal Flag(Expression e) => new FVal(FType.Bool, e);
        }

        private static bool ImportNumber(Env env, string name, out double number)
        {
            if (env.Scope.TryGet(name, out object value) && value is double d)
            {
                number = d;
                return true;
            }
            number = 0;
            return false;
        }

        // A variable from outside the nest as the first copy reads it: the innermost slot of its name that is filled,
        // and the scope's when none is.
        private static object Outside(Env env, int[] slots, string name, out double number)
        {
            Cell[] cells = env.Slots;
            foreach (int slot in slots)
            {
                if (ReferenceEquals(cells[slot].O, Unset)) continue;
                number = cells[slot].D;
                return cells[slot].O;
            }
            number = 0;
            if (!env.Scope.TryGet(name, out object value) || value is IDeclaredType) return Unset;
            if (value is not double d) return value;
            number = d;
            return Number;
        }

        private static object ImportObject(Env env, string name) =>
            env.Scope.TryGet(name, out object value) && value is not IDeclaredType ? value : Unset;

        #region The plan

        /// <summary>
        /// The nest a loop starts, when the whole of it can have a second copy: null when anything in it is beyond
        /// the plain shapes. Writing the copy out is how that is found; it is written again until the types it gives
        /// the variables stop changing, and once more when the first copy is done.
        /// </summary>
        private Nest PlanNest(MarkupElement e, Lex lex, Tree t)
        {
            if (!Loops) return null;
            var nest = new Nest { Root = e };
            try
            {
                for (int pass = 0; pass < 64; pass++)
                {
                    nest.Changed = false;
                    try
                    {
                        FRun run = WriteNest(nest, lex, t);
                        nest.Slack = run.Steps + 1;
                    }
                    catch (NotFast) when (nest.Changed)
                    {
                        // Written with a type that has since changed: again, with the new one.
                    }
                    if (!nest.Changed) return nest;
                }
            }
            catch (NotFast)
            {
                // Left to the first copy.
            }
            catch (Exception)
            {
                // The same.
            }
            return null;
        }

        private FRun WriteNest(Nest nest, Lex lex, Tree t)
        {
            nest.Fc ??= nest.Local(typeof(long), "fc");
            nest.Fb ??= nest.Local(typeof(long), "fb");
            nest.Code ??= nest.Local(typeof(int), "code");
            nest.Numbers ??= nest.Local(typeof(object[]), "numbers");
            nest.True ??= nest.Local(typeof(object), "yes");
            nest.False ??= nest.Local(typeof(object), "no");
            nest.FirstState ??= t.Local(typeof(double[]), "state");
            nest.FirstCode ??= t.Local(typeof(int), "code");
            nest.Bails ??= t.Local(typeof(int), "bails");
            var run = new FRun { N = nest, T = t, Code = new List<Expression>() };
            ElementDefinition def = Core(nest.Root);
            if (nest.Root.Name == "for") FastFor(nest.Root, def, lex, run, outermost: true);
            else FastWhile(nest.Root, lex, run, outermost: true);
            return run;
        }

        private static Expression CellOf(Nest nest, int slot, FieldInfo field) =>
            Expression.Field(Expression.ArrayAccess(nest.Cells, Expression.Constant(slot)), field);

        private static Expression StateAt(Expression state, int at) => Expression.ArrayAccess(state, Expression.Constant(at));

        /// <summary>
        /// Once a nest's first copy is written: the second copy is made into its method, and what is returned is the
        /// first copy's side of coming back from it, which reads back what the second set and carries on at the
        /// statement the second names.
        /// </summary>
        private Expression FinishNest(Nest nest, Lex lex, Tree t)
        {
            FRun run = null;
            if (nest.Left == 0)
            {
                try
                {
                    nest.Changed = false;
                    run = WriteNest(nest, lex, t);
                    if (nest.Changed || run.Steps + 1 != nest.Slack) run = null;
                }
                catch (NotFast)
                {
                    run = null;
                }
            }
            var back = new List<Expression> { Expression.Label(nest.Dispatch) };
            if (run == null)
            {
                back.Add(Expression.Goto(nest.After));
                return Expression.Block(typeof(void), back);
            }

            // The second copy's method.
            var all = new List<Expression> { Expression.Assign(nest.Cells, Expression.Field(nest.Env, SlotsField)) };
            all.Add(EnterLoop(nest.Loops[nest.Root], Expression.Label("enter"), run));
            all.AddRange(run.Code);
            all.AddRange(run.Blocks);
            // A failed check: the statement's step was counted, and the first copy counts it again.
            all.Add(Expression.Label(run.GuardBail));
            all.Add(Expression.PreDecrementAssign(nest.Fc));
            all.Add(Expression.AddAssign(nest.Code, Expression.Constant(Gave)));
            all.Add(Expression.Label(run.Flush));
            FVar[] set = nest.Slots.Values.Where(v => v.Assigned).OrderBy(v => v.Slot).ToArray();
            all.AddRange(WriteCells(nest));
            all.Add(Expression.Assign(StateAt(nest.State, 0), Expression.Convert(nest.Fc, typeof(double))));
            foreach (FLoop loop in nest.Loops.Values)
            {
                if (loop.While) continue;
                int at = 1 + 4 * loop.Index;
                all.Add(Expression.Assign(StateAt(nest.State, at), Expression.Convert(loop.I, typeof(double))));
                all.Add(Expression.Assign(StateAt(nest.State, at + 1), Expression.Convert(loop.Count, typeof(double))));
                all.Add(Expression.Assign(StateAt(nest.State, at + 2), loop.From));
                all.Add(Expression.Assign(StateAt(nest.State, at + 3), loop.By));
            }
            all.Add(Expression.Return(run.Return, nest.Code));
            all.Add(Expression.Label(run.Return, Expression.Constant(-1)));
            nest.Method.Tree = Expression.Lambda<Func<Env, double[], int, int>>(
                Expression.Block(typeof(int), new[] { nest.Cells }.Concat(nest.Locals), all), nest.Env, nest.State, nest.Entry);

            // And the first copy's side of its return.
            foreach (FVar v in set)
            {
                back.Add(Expression.Assign(t.O[v.Slot], CellField(t, v.Slot, CellO)));
                back.Add(Expression.Assign(t.D[v.Slot], CellField(t, v.Slot, CellD)));
            }
            foreach (FLoop loop in nest.Loops.Values)
            {
                if (loop.While) continue;
                int at = 1 + 4 * loop.Index;
                back.Add(Expression.Assign(loop.First.Items, Expression.Constant(null, typeof(IReadOnlyList<object>))));
                back.Add(Expression.Assign(loop.First.I, Expression.Convert(StateAt(nest.FirstState, at), typeof(int))));
                back.Add(Expression.Assign(loop.First.Count, Expression.Convert(StateAt(nest.FirstState, at + 1), typeof(int))));
                back.Add(Expression.Assign(loop.First.From, StateAt(nest.FirstState, at + 2)));
                back.Add(Expression.Assign(loop.First.By, StateAt(nest.FirstState, at + 3)));
            }
            back.Add(Expression.AddAssign(t.Counted, Expression.Convert(StateAt(nest.FirstState, 0), typeof(long))));
            back.Add(t.Back());
            back.Add(Expression.IfThen(Expression.GreaterThanOrEqual(nest.FirstCode, Expression.Constant(Gave)),
                Expression.Block(typeof(void),
                    Expression.PreIncrementAssign(nest.Bails),
                    Expression.SubtractAssign(nest.FirstCode, Expression.Constant(Gave)))));
            back.Add(Expression.Switch(typeof(void), nest.FirstCode, Expression.Goto(nest.After), null,
                run.Targets.Select((target, i) => Expression.SwitchCase(Expression.Goto(target), Expression.Constant(i)))));
            return Expression.Block(typeof(void), back);
        }

        /// <summary>
        /// Into the second copy at the start of a turn of the loop: every variable it will read is checked to be what
        /// the copy takes it for and copied into its local. Anything else, and the turn stays in the first copy.
        /// </summary>
        private static Expression EnterLoop(FLoop loop, LabelTarget enter, FRun run)
        {
            Nest nest = run.N;
            Expression failed = Expression.Return(run.Return, Expression.Constant(-1));
            var code = new List<Expression> { Expression.Label(enter) };
            ParameterExpression held = nest.Local(typeof(object)), outside = nest.Local(typeof(double));
            // What takes a call first: a value held in a register across a call is put on the stack for it, and the
            // loop would then start with it there.
            code.Add(Expression.Assign(nest.Numbers, Expression.Constant(Boxes.Numbers)));
            code.Add(Expression.Assign(nest.True, Expression.Constant(Boxes.True, typeof(object))));
            code.Add(Expression.Assign(nest.False, Expression.Constant(Boxes.False, typeof(object))));
            foreach (FVar v in nest.Imports.Values.OrderBy(v => v.Name, StringComparer.Ordinal))
            {
                Expression name = Expression.Constant(v.Name);
                if (v.Kind == FKind.Num)
                {
                    code.Add(Expression.IfThen(Expression.Not(Expression.Call(ImportNumberMethod, nest.Env, name, v.Local(nest))), failed));
                    continue;
                }
                code.Add(Expression.Assign(held, Expression.Call(ImportObjectMethod, nest.Env, name)));
                if (v.Kind == FKind.Obj)
                {
                    code.Add(Expression.IfThen(Expression.ReferenceEqual(held, UnsetTag), failed));
                    code.Add(Expression.Assign(v.Local(nest), held));
                }
                else
                {
                    code.Add(Expression.IfThen(Expression.Not(Expression.TypeEqual(held, typeof(List<object>))), failed));
                    code.Add(Expression.Assign(v.Local(nest), Expression.Call(AsListMethod, held)));
                }
            }
            foreach (FVar v in nest.Slots.Values.OrderBy(v => v.Slot))
            {
                if (!Needed(v, loop) || v.Kind != FKind.Obj) continue;
                // One the nest never sets may be the scope's, with its slot here left empty.
                Expression number = CellOf(nest, v.Slot, CellD);
                if (v.Outer != null && !v.Assigned)
                {
                    code.Add(Expression.Assign(held, Expression.Call(OutsideMethod, nest.Env, Expression.Constant(v.Outer), Expression.Constant(v.Name), outside)));
                    number = outside;
                }
                else code.Add(Expression.Assign(held, CellOf(nest, v.Slot, CellO)));
                switch (v.Kind)
                {
                    case FKind.Num:
                        code.Add(Expression.IfThen(Expression.Not(Expression.ReferenceEqual(held, NumberTag)), failed));
                        code.Add(Expression.Assign(v.Local(nest), number));
                        break;
                    case FKind.Obj:
                        code.Add(Expression.IfThen(Expression.ReferenceEqual(held, UnsetTag), failed));
                        code.Add(Expression.Assign(v.Local(nest),
                            Expression.Condition(Expression.ReferenceEqual(held, NumberTag), Expression.Call(BoxNumber, number), held)));
                        break;
                    default:
                        code.Add(Expression.IfThen(Expression.Not(Expression.TypeEqual(held, typeof(List<object>))), failed));
                        code.Add(Expression.Assign(v.Local(nest), Expression.Call(AsListMethod, held)));
                        break;
                }
            }
            foreach (FVar v in nest.Slots.Values.OrderBy(v => v.Slot))
            {
                if (!Needed(v, loop) || v.Kind == FKind.Obj) continue;
                // One the nest never sets may be the scope's, with its slot here left empty.
                Expression number = CellOf(nest, v.Slot, CellD);
                if (v.Outer != null && !v.Assigned)
                {
                    code.Add(Expression.Assign(held, Expression.Call(OutsideMethod, nest.Env, Expression.Constant(v.Outer), Expression.Constant(v.Name), outside)));
                    number = outside;
                }
                else code.Add(Expression.Assign(held, CellOf(nest, v.Slot, CellO)));
                switch (v.Kind)
                {
                    case FKind.Num:
                        code.Add(Expression.IfThen(Expression.Not(Expression.ReferenceEqual(held, NumberTag)), failed));
                        code.Add(Expression.Assign(v.Local(nest), number));
                        break;
                    case FKind.Obj:
                        code.Add(Expression.IfThen(Expression.ReferenceEqual(held, UnsetTag), failed));
                        code.Add(Expression.Assign(v.Local(nest),
                            Expression.Condition(Expression.ReferenceEqual(held, NumberTag), Expression.Call(BoxNumber, number), held)));
                        break;
                    default:
                        code.Add(Expression.IfThen(Expression.Not(Expression.TypeEqual(held, typeof(List<object>))), failed));
                        code.Add(Expression.Assign(v.Local(nest), Expression.Call(AsListMethod, held)));
                        break;
                }
            }
            for (FLoop l = loop; l != null; l = l.Parent)
            {
                if (l.While) continue;
                int at = 1 + 4 * l.Index;
                code.Add(Expression.Assign(l.I, Expression.Convert(StateAt(nest.State, at), typeof(int))));
                code.Add(Expression.Assign(l.Count, Expression.Convert(StateAt(nest.State, at + 1), typeof(int))));
                code.Add(Expression.Assign(l.From, StateAt(nest.State, at + 2)));
                code.Add(Expression.Assign(l.By, StateAt(nest.State, at + 3)));
            }
            code.Add(Expression.Assign(nest.Fb, Expression.Convert(StateAt(nest.State, 0), typeof(long))));
            code.Add(Expression.Assign(nest.Fc, Expression.Constant(0L)));
            code.Add(Expression.Goto(run.Tops[loop]));
            return Expression.Block(typeof(void), code);
        }

        /// <summary>
        /// In the first copy, at the start of a turn of a loop that is in a nest. When the loop has a second copy of
        /// its own (<paramref name="nest"/>), the turn and the rest of the loop are taken there when they can be.
        /// A second copy that has counted all the steps it may comes back to just before that, for the checks steps
        /// are due, and is tried again.
        /// </summary>
        private Expression TurnStart(Nest nest, MarkupElement e, Tree t)
        {
            Turn turn = t.TurnOf(e);
            LabelTarget attempt = Expression.Label("attempt");
            var start = new List<Expression>
            {
                Expression.Goto(attempt),
                Expression.Label(turn.Again),
                Mark(e, t),
                t.Leaving(),
                Expression.IfThen(Expression.GreaterThanOrEqual(Expression.Field(t.Interpreter, StepsField), Expression.Field(t.Interpreter, StepStopField)),
                    Expression.Call(t.Interpreter, StepCheckMethod)),
                t.Back(),
                Expression.Label(attempt),
            };
            if (nest != null) start.Add(TryFast(nest, nest.Loops[e], t));
            start.Add(Expression.Label(turn.Stay));
            return Expression.Block(typeof(void), start);
        }

        private Expression TryFast(Nest nest, FLoop loop, Tree t)
        {
            LabelTarget fail = Expression.Label("fail");
            Expression failed = Expression.Goto(fail);
            var code = new List<Expression>();
            for (FLoop l = loop; l != null; l = l.Parent)
            {
                if (!l.While) code.Add(Expression.IfThen(Expression.NotEqual(l.First.Items, Expression.Constant(null, typeof(IReadOnlyList<object>))), failed));
            }
            // What the second copy takes as read: a block's own slot it never fills is empty, and a variable a block
            // always sets first isn't one the scope outside has.
            foreach (int slot in nest.Empty.OrderBy(s => s)) code.Add(Unset_(t, slot));
            foreach (FVar v in nest.Slots.Values.OrderBy(v => v.Slot))
            {
                if (!v.Kept || !t.Kept.TryGetValue(v.Slot, out ParameterExpression seen)) continue;
                code.Add(Expression.IfThen(Expression.NotEqual(seen, t.Calls),
                    Expression.Block(typeof(void),
                        Expression.IfThen(Expression.Call(OuterHasMethod, t.Env, Expression.Constant(v.Name)), failed),
                        Expression.Assign(seen, t.Calls))));
            }
            // As many steps as may be counted before the next check is due, less the most one path through the
            // nest counts between two looks at the count, so no limit on steps is ever passed in there.
            ParameterExpression most = t.Local(typeof(long), "most");
            code.Add(t.Leaving());
            code.Add(t.Back());
            code.Add(Expression.Assign(most, Expression.Subtract(Expression.Field(t.Interpreter, StepLimitField), Expression.Field(t.Interpreter, StepsField))));
            code.Add(Expression.IfThen(Expression.GreaterThan(most, Expression.Constant(Interpreter.StepBatch)), Expression.Assign(most, Expression.Constant(Interpreter.StepBatch))));
            code.Add(Expression.SubtractAssign(most, Expression.Constant((long)nest.Slack)));
            code.Add(Expression.IfThen(Expression.LessThanOrEqual(most, Expression.Constant(0L)), Expression.Goto(loop.First.Stay)));
            code.Add(Expression.IfThen(Expression.Equal(nest.FirstState, Expression.Constant(null, typeof(double[]))),
                Expression.Assign(nest.FirstState, Expression.Call(NewStateMethod, Expression.Constant(nest.StateSize)))));
            code.Add(Expression.Assign(StateAt(nest.FirstState, 0), Expression.Convert(most, typeof(double))));
            for (FLoop l = loop; l != null; l = l.Parent)
            {
                if (l.While) continue;
                int at = 1 + 4 * l.Index;
                code.Add(Expression.Assign(StateAt(nest.FirstState, at), Expression.Convert(l.First.I, typeof(double))));
                code.Add(Expression.Assign(StateAt(nest.FirstState, at + 1), Expression.Convert(l.First.Count, typeof(double))));
                code.Add(Expression.Assign(StateAt(nest.FirstState, at + 2), l.First.From));
                code.Add(Expression.Assign(StateAt(nest.FirstState, at + 3), l.First.By));
            }
            code.Add(Expression.Assign(nest.FirstCode, Expression.Call(Expression.Constant(nest.Method), FastLoop.RunMethod, t.Env, nest.FirstState, Expression.Constant(loop.Index))));
            code.Add(Expression.IfThen(Expression.GreaterThanOrEqual(nest.FirstCode, Expression.Constant(0)), Expression.Goto(nest.Dispatch)));
            code.Add(Expression.Label(fail));
            code.Add(Expression.PreIncrementAssign(nest.Bails));
            return Expression.IfThen(Expression.LessThan(nest.Bails, Expression.Constant(MostBails)), Expression.Block(typeof(void), code));
        }

        // Whether the variable has its value when a turn of the loop starts.
        private static bool Needed(FVar v, FLoop loop)
        {
            if (!v.Inside) return true;
            if (v.LoopVar)
            {
                for (FLoop l = loop.Parent; l != null; l = l.Parent)
                {
                    if (l == v.Loop) return true;
                }
                return false;
            }
            if (v.FirstSet >= loop.E.Span.Start) return false;
            for (Lex l = loop.Lex; l != null; l = l.Parent)
            {
                if (l == v.Owner) return true;
            }
            return false;
        }

        private ElementDefinition Core(MarkupElement e)
        {
            ElementDefinition def = it.ResolveElement(module, e);
            if (def.Handler == null || def.Package is not CorePackage) throw NotFast.Instance;
            it.NormaliseArguments(module, e, def.Info);
            return def;
        }

        /// <summary>
        /// The one variable a name stands for at a place in the nest, which the first copy finds as it runs: the
        /// innermost block that has the name set. Here that is known ahead: a block's own slot counts when the block
        /// always sets it first (or it is the loop's variable), a slot outside the nest when it is set as the nest is
        /// entered, and any other slot on the way stays empty.
        /// </summary>
        private FVar Resolve(string name, Lex lex, FRun run)
        {
            Nest nest = run.N;
            for (Lex l = lex; l != null; l = l.Parent)
            {
                if (!l.Slots.TryGetValue(name, out int slot)) continue;
                if (nest.Slots.TryGetValue(slot, out FVar known)) return known;
                if (!nest.Blocks.TryGetValue(l, out MarkupElement block))
                    return nest.Slots[slot] = new FVar { Name = name, Slot = slot, Outer = l.Candidates(name) };
                if (nest.Loops.TryGetValue(block, out FLoop loop) && !loop.While && LoopName(block) == name)
                    return nest.Slots[slot] = new FVar { Name = name, Slot = slot, Inside = true, LoopVar = true, Loop = loop, Assigned = true };
                if (!nest.KeptIn.TryGetValue(l, out HashSet<int> kept)) nest.KeptIn[l] = kept = Kept(block, l, run.T);
                if (kept.Contains(slot))
                    return nest.Slots[slot] = new FVar { Name = name, Slot = slot, Inside = true, Kept = true, Owner = l, FirstSet = FirstNamed(block, name) };
                nest.Empty.Add(slot);
            }
            if (nest.Imports.TryGetValue(name, out FVar import)) return import;
            return nest.Imports[name] = new FVar { Name = name };
        }

        private static string LoopName(MarkupElement loop)
        {
            string[] names = loop.GetAttribute("each").ValueText.Split(',').Select(n => n.Trim().TrimStart('$')).Where(n => n.Length > 0).ToArray();
            return names.Length == 1 ? names[0] : null;
        }

        // Where the block's first statement to name the variable starts, as Kept looks for it.
        private int FirstNamed(MarkupElement block, string name)
        {
            string text = module.Source?.Text;
            foreach (MarkupElement e in block.ChildElements)
            {
                if (text == null || e.Span.Start < 0 || e.Span.End > text.Length) break;
                if (Mentions(text.AsSpan(e.Span.Start, e.Span.Length), name)) return e.Span.Start;
            }
            return int.MaxValue;
        }

        // The type a variable's local has, from how the nest uses it; a change means the nest is written out again.
        private static void Retype(FVar v, FRun run)
        {
            FKind kind = v.NotNumber || (v.Indexed && v.Assigned) ? FKind.Obj : v.Indexed ? FKind.List : FKind.Num;
            if (kind == v.Kind) return;
            v.Kind = kind;
            run.N.Changed = true;
        }

        #endregion

        #region Statements

        private void FastStatements(IReadOnlyList<MarkupElement> list, Lex lex, FRun run)
        {
            for (int k = 0; k < list.Count; k++)
            {
                MarkupElement e = list[k];
                ElementDefinition def = Core(e);
                int mark = run.Used.Count;
                switch (e.Name)
                {
                    case "do":
                        FastDo(e, lex, run, declare: false, declareNew: module.IsCode);
                        break;
                    case "let" when e.GetAttribute("name") == null:
                        FastDo(e, lex, run, declare: true, declareNew: false);
                        break;
                    case "set" when e.GetAttribute("name") == null:
                        FastDo(e, lex, run, declare: false, declareNew: false);
                        break;
                    case "if":
                    {
                        int end = k + 1;
                        while (end < list.Count && list[end].Name is "elif" or "else" && list[end - 1].Name != "else") end++;
                        var chain = new List<MarkupElement>();
                        for (int i = k; i < end; i++) chain.Add(list[i]);
                        FastChain(chain, lex, run);
                        k = end - 1;
                        break;
                    }
                    case "while":
                        FastWhile(e, lex, run, outermost: false);
                        break;
                    case "for":
                        FastFor(e, def, lex, run, outermost: false);
                        break;
                    case "break" when run.Loops.Count > 0:
                        run.Code.Add(run.Step());
                        run.Code.Add(Expression.Goto(run.Loops.Peek().Break));
                        break;
                    case "continue" when run.Loops.Count > 0:
                        run.Code.Add(run.Step());
                        run.Code.Add(Expression.Goto(run.Loops.Peek().Continue));
                        break;
                    case "return":
                        // Left to the first copy, which leaves the method.
                        run.Code.Add(run.Step());
                        run.Code.Add(Expression.Goto(run.BailTo(run.T.ResumeAt(e))));
                        break;
                    default:
                        throw NotFast.Instance;
                }
                run.Release(mark);
            }
        }

        private void FastBody(MarkupElement e, Lex lex, FRun run)
        {
            Lex inner = lex.Child(e) ?? throw NotFast.Instance;
            run.N.Blocks[inner] = e;
            FastStatements(e.ChildElements.ToList(), inner, run);
        }

        private void FastDo(MarkupElement e, Lex lex, FRun run, bool declare, bool declareNew)
        {
            run.Code.Add(run.Step());
            DecodedText content = it.ContentOf(module, e);
            if (content == null || content.Value.Trim().Length == 0)
            {
                if (e.Name == "do") return;
                throw NotFast.Instance;
            }
            ParseResult parsed = it.GetParse(module, content, Interpreter.ParseMode.Statements);
            var ctx = new EvalContext(module, content);
            run.Bail = run.BailTo(run.T.ResumeAt(e));
            // A statement of several parts would have done some of them by the time a later one failed a check.
            if (parsed.Nodes.Count != 1) throw NotFast.Instance;
            foreach (ExprNode node in parsed.Nodes)
            {
                if (node is AssignmentNode assignment) FastAssignment(assignment, ctx, lex, declare, run);
                else if (node is CallNode) throw NotFast.Instance;
                else FastExpr(node, ctx, lex, run);
            }
        }

        private void FastAssignment(AssignmentNode node, EvalContext ctx, Lex lex, bool declare, FRun run)
        {
            ExprNode target = node.Target;
            string op = node.Operator;
            string binary = op.Length == 2 && op[1] == '=' && op[0] != '?' ? op.Substring(0, 1) : null;
            if (op != "=" && binary == null) throw NotFast.Instance;
            Tree t = run.T;

            if (target is VariableNode or IdentifierNode)
            {
                FVar v = Resolve(node.Name, lex, run);
                if (v.Slot < 0) throw NotFast.Instance;
                if (declare && !(lex.Slots.TryGetValue(node.Name, out int own) && own == v.Slot)) throw NotFast.Instance;
                if (!v.Assigned)
                {
                    v.Assigned = true;
                    run.N.Changed = true;
                    Retype(v, run);
                }
                FVal value = FastExpr(node.Value, ctx, lex, run);
                if (op != "=")
                {
                    if (v.Kind != FKind.Num)
                    {
                        // Text joined on with +=, say: not a loop of numbers.
                        if (value.Type != FType.Num && !value.Elem) throw NotFast.Instance;
                        Expression held = AsNumber(new FVal(FType.Obj, v.Local(run.N)), run);
                        run.Code.Add(Expression.Assign(v.Local(run.N), Box(FVal.Num(Arithmetic(binary, held, AsNumber(value, run), run)), run)));
                        return;
                    }
                    run.Code.Add(Expression.Assign(v.Local(run.N), Arithmetic(binary, v.Local(run.N), AsNumber(value, run), run)));
                    return;
                }
                if (v.Kind == FKind.Num)
                {
                    if (value.Type == FType.Num || value.Elem)
                    {
                        run.Code.Add(Expression.Assign(v.Local(run.N), AsNumber(value, run)));
                        return;
                    }
                    v.NotNumber = true;
                    Retype(v, run);
                    return;
                }
                if (v.Kind == FKind.List) throw NotFast.Instance;
                run.Code.Add(Expression.Assign(v.Local(run.N), Box(value, run)));
                return;
            }

            ExprNode root = Root(target);
            if (op == "=" && target is IndexNode index && root is VariableNode or IdentifierNode && !(root is IdentifierNode { Name: "this", Span.Length: 0 })
                && !Interpreter.MayBeCompound(index.Target))
            {
                FVal value = FastExpr(node.Value, ctx, lex, run);
                Expression list = AsList(FastExpr(Interpreter.AssignedThrough(index.Target), ctx, lex, run), run);
                ParameterExpression i = Whole(FastExpr(index.Index, ctx, lex, run), run), n = run.Temp(typeof(int));
                Expression boxed = Box(value, run);
                run.Code.Add(Expression.Assign(n, Expression.Field(list, ListSize)));
                // As the first copy: an item of the list is set, one past the end is added, anything else is its to say.
                run.Code.Add(Expression.IfThenElse(
                    Expression.LessThan(Expression.Convert(i, typeof(uint)), Expression.Convert(n, typeof(uint))),
                    Expression.Block(typeof(void),
                        Expression.Assign(Expression.ArrayAccess(Expression.Field(list, ListItems), i), boxed),
                        Expression.PreIncrementAssign(Expression.Field(list, ListVersion))),
                    Expression.IfThenElse(Expression.Equal(i, n), Expression.Call(list, ListAdd, boxed), run.Fail)));
                return;
            }
            throw NotFast.Instance;
        }

        private Expression FastTest(MarkupElement e, Lex lex, FRun run)
        {
            MarkupAttribute a = e.GetAttribute("test") ?? throw NotFast.Instance;
            if (a.Value == null) return Expression.Constant(true);
            ParseResult parsed = it.GetParse(module, a.Value, Interpreter.ParseMode.Expression);
            return Truthy(parsed.Root, new EvalContext(module, a.Value), lex, run);
        }

        // if, with the elifs and the else after it. Each of them is a statement and counts a step when it is reached,
        // which those after the branch taken are as well.
        private void FastChain(List<MarkupElement> chain, Lex lex, FRun run)
        {
            LabelTarget end = Expression.Label("endif");
            for (int j = 0; j < chain.Count; j++)
            {
                MarkupElement e = chain[j];
                if (j > 0) Core(e);
                LabelTarget next = Expression.Label("next");
                run.Code.Add(run.Step());
                if (e.Name != "else")
                {
                    int mark = run.Used.Count;
                    run.Bail = run.BailTo(run.T.ResumeAt(e), null);
                    Expression test = FastTest(e, lex, run);
                    run.Code.Add(Expression.IfThen(Expression.Not(test), Expression.Goto(next)));
                    run.Release(mark);
                }
                FastBody(e, lex, run);
                int after = chain.Count - 1 - j;
                if (after > 0)
                {
                    run.Code.Add(Expression.AddAssign(run.N.Fc, Expression.Constant((long)after)));
                    run.Code.Add(Expression.Goto(end));
                }
                run.Code.Add(Expression.Label(next));
            }
            run.Code.Add(Expression.Label(end));
        }

        private FLoop LoopOf(MarkupElement e, Lex lex, FRun run, bool isWhile)
        {
            if (!run.N.Loops.TryGetValue(e, out FLoop loop))
            {
                Tree t = run.T;
                loop = new FLoop { E = e, Lex = lex, While = isWhile, Parent = run.Current, First = t.TurnOf(e) };
                loop.Index = run.N.Loops.Count;
                if (!isWhile)
                {
                    Nest nest = run.N;
                    loop.I = nest.Local(typeof(int), "i");
                    loop.Count = nest.Local(typeof(int), "count");
                    loop.From = nest.Local(typeof(double), "from");
                    loop.By = nest.Local(typeof(double), "by");
                }
                run.N.Loops[e] = loop;
            }
            return loop;
        }

        // Before a loop goes round again: when the steps counted here are as many as were allowed, the first copy
        // takes the loop back, makes the checks steps are due, and tries the second copy again from there.
        private static Expression Due(FLoop loop, FRun run) =>
            Expression.IfThen(Expression.GreaterThanOrEqual(run.N.Fc, run.N.Fb), run.Leave(loop.First.Again, guard: false));

        // Every variable the second copy sets, written to its cell.
        private static IEnumerable<Expression> WriteCells(Nest nest)
        {
            foreach (FVar v in nest.Slots.Values.Where(v => v.Assigned).OrderBy(v => v.Slot))
            {
                if (v.Kind == FKind.Num)
                {
                    yield return Expression.Assign(CellOf(nest, v.Slot, CellD), v.Local(nest));
                    yield return Expression.Assign(CellOf(nest, v.Slot, CellO), NumberTag);
                    continue;
                }
                ParameterExpression held = v.Local(nest);
                yield return Expression.IfThenElse(Expression.TypeIs(held, typeof(double)),
                    Expression.Block(typeof(void),
                        Expression.Assign(CellOf(nest, v.Slot, CellD), BoxedNumber(held)),
                        Expression.Assign(CellOf(nest, v.Slot, CellO), NumberTag)),
                    Expression.Assign(CellOf(nest, v.Slot, CellO), held));
            }
        }

        private void FastWhile(MarkupElement e, Lex lex, FRun run, bool outermost)
        {
            FLoop loop = LoopOf(e, lex, run, isWhile: true);
            LabelTarget top = Expression.Label("turn"), done = Expression.Label("done"), cont = Expression.Label("continue");
            run.Tops[loop] = top;
            if (!outermost) run.Code.Add(run.Step());
            run.Code.Add(Expression.Label(top));
            run.Code.Add(run.Step());
            int mark = run.Used.Count;
            run.Bail = run.BailTo(loop.First.Stay);
            Expression test = FastTest(e, lex, run);
            run.Code.Add(Expression.IfThen(Expression.Not(test), Expression.Goto(done)));
            run.Release(mark);
            FLoop outer = run.Current;
            run.Current = loop;
            run.Loops.Push((done, cont));
            FastBody(e, lex, run);
            run.Loops.Pop();
            run.Current = outer;
            run.Code.Add(Expression.Label(cont));
            run.Code.Add(Due(loop, run));
            run.Code.Add(Expression.Goto(top));
            run.Code.Add(Expression.Label(done));
            if (outermost) run.Code.Add(run.Leave(run.N.After, guard: false));
        }

        private void FastFor(MarkupElement e, ElementDefinition def, Lex lex, FRun run, bool outermost)
        {
            if (e.GetAttribute("each") == null || e.GetAttribute("in") == null || e.GetAttribute("at") != null) throw NotFast.Instance;
            Lex inner = lex.Child(e) ?? throw NotFast.Instance;
            string name = LoopName(e);
            if (name == null || inner.Slots.ContainsKey("loop") || inner.Slots.ContainsKey(DotMembers.LoopItemVariable)) throw NotFast.Instance;
            MarkupAttribute source = e.GetAttribute("in");
            if (source.Value == null || it.GetParse(module, source.Value, Interpreter.ParseMode.Expression).Root is not RangeNode { Start: not null, End: not null } numbers)
                throw NotFast.Instance;

            Tree t = run.T;
            FLoop loop = LoopOf(e, lex, run, isWhile: false);
            run.N.Blocks[inner] = e;
            LabelTarget top = Expression.Label("turn"), done = Expression.Label("done"), cont = Expression.Label("continue");
            run.Tops[loop] = top;
            if (!outermost)
            {
                // The numbers to walk, counted as NumberRange.LoopCount counts them.
                run.Code.Add(run.Step());
                int mark = run.Used.Count;
                run.Bail = run.BailTo(run.T.ResumeAt(e));
                var ctx = new EvalContext(module, source.Value);
                Expression start = AsNumber(FastExpr(numbers.Start, ctx, lex, run), run), end = Held(AsNumber(FastExpr(numbers.End, ctx, lex, run), run), run);
                Expression zero = Expression.Constant(0d), tiny = Expression.Constant(1e-12);
                ParameterExpression span = run.Temp(typeof(double)), size = run.Temp(typeof(double)), count = run.Temp(typeof(double));
                run.Code.Add(Expression.Assign(loop.From, start));
                if (numbers.Step != null)
                {
                    run.Code.Add(Expression.Assign(loop.By, AsNumber(FastExpr(numbers.Step, ctx, lex, run), run)));
                    run.Code.Add(Expression.IfThen(Expression.Equal(loop.By, zero), run.Fail));
                }
                else
                {
                    run.Code.Add(Expression.Assign(loop.By,
                        Expression.Condition(Expression.GreaterThanOrEqual(end, loop.From), Expression.Constant(1d), Expression.Constant(-1d))));
                }
                run.Code.Add(Expression.Assign(span, Expression.Divide(Expression.Subtract(end, loop.From), loop.By)));
                run.Code.Add(Expression.Assign(size, Expression.Call(AbsMethod, span)));
                run.Code.Add(Expression.Assign(count, numbers.Inclusive
                    ? Expression.Condition(Expression.LessThan(span, Expression.Multiply(Expression.Negate(size), tiny)), zero,
                        Expression.Add(Expression.Call(FloorMethod, Expression.Add(span,
                            Expression.Multiply(Expression.Condition(Expression.GreaterThan(size, Expression.Constant(1d)), size, Expression.Constant(1d)), tiny))),
                            Expression.Constant(1d)))
                    : Expression.Call(CeilingMethod, Expression.Subtract(span, Expression.Multiply(size, tiny)))));
                // Not a number, or more than a loop can walk: the first copy's to say.
                run.Code.Add(Expression.IfThen(Expression.Not(Expression.LessThanOrEqual(count, Expression.Constant(NumberRange.Limit))), run.Fail));
                run.Code.Add(Expression.Assign(loop.Count, Expression.Condition(Expression.GreaterThan(count, zero), Expression.Convert(count, typeof(int)), Expression.Constant(0))));
                run.Code.Add(Expression.Assign(loop.I, Expression.Constant(0)));
                run.Code.Add(Expression.IfThen(Expression.GreaterThanOrEqual(loop.I, loop.Count), Expression.Goto(done)));
                run.Release(mark);
            }

            FLoop outer = run.Current;
            run.Current = loop;
            FVar v = Resolve(name, inner, run);
            if (!v.LoopVar) throw NotFast.Instance;
            run.Code.Add(Expression.Label(top));
            Expression number = Expression.Add(loop.From, Expression.Multiply(Expression.Convert(loop.I, typeof(double)), loop.By));
            int taken = run.Used.Count;
            run.Code.Add(Expression.Assign(v.Local(run.N), v.Kind == FKind.Num ? number : Box(FVal.Num(number), run)));
            run.Release(taken);
            run.Loops.Push((done, cont));
            FastStatements(e.ChildElements.ToList(), inner, run);
            run.Loops.Pop();
            run.Current = outer;
            run.Code.Add(Expression.Label(cont));
            run.Code.Add(Expression.PreIncrementAssign(loop.I));
            run.Code.Add(Expression.IfThen(Expression.GreaterThanOrEqual(loop.I, loop.Count), Expression.Goto(done)));
            run.Code.Add(Due(loop, run));
            run.Code.Add(Expression.Goto(top));
            run.Code.Add(Expression.Label(done));
            if (outermost) run.Code.Add(run.Leave(run.N.After, guard: false));
        }

        #endregion

        #region Expressions

        private static Expression Held(Expression e, FRun run)
        {
            if (e is ParameterExpression or ConstantExpression) return e;
            ParameterExpression held = run.Temp(e.Type);
            run.Code.Add(Expression.Assign(held, e));
            return held;
        }

        /// <summary>The value as a number; a value that might not be one is checked.</summary>
        private static Expression AsNumber(FVal v, FRun run)
        {
            if (v.Type == FType.Num) return v.E;
            if (v.Type != FType.Obj || v.Const) throw NotFast.Instance;
            Expression o = Held(v.E, run);
            ParameterExpression d = run.Temp(typeof(double));
            run.Code.Add(Expression.IfThen(Expression.Not(Expression.TypeIs(o, typeof(double))), run.Fail));
            run.Code.Add(Expression.Assign(d, BoxedNumber(o)));
            return d;
        }

        /// <summary>The value as a whole number that can index a list.</summary>
        private static ParameterExpression Whole(FVal v, FRun run)
        {
            Expression n = Held(AsNumber(v, run), run);
            ParameterExpression i = run.Temp(typeof(int));
            run.Code.Add(Expression.Assign(i, Expression.Convert(n, typeof(int))));
            run.Code.Add(Expression.IfThen(Expression.NotEqual(Expression.Convert(i, typeof(double)), n), run.Fail));
            return i;
        }

        private static Expression AsList(FVal v, FRun run)
        {
            if (v.Var != null && !v.Var.Indexed)
            {
                v.Var.Indexed = true;
                Retype(v.Var, run);
            }
            if (v.Type == FType.List) return v.E;
            if (v.Type != FType.Obj || v.Const) throw NotFast.Instance;
            Expression o = Held(v.E, run);
            ParameterExpression list = run.Temp(typeof(List<object>));
            run.Code.Add(Expression.IfThen(Expression.Not(Expression.TypeEqual(o, typeof(List<object>))), run.Fail));
            run.Code.Add(Expression.Assign(list, Expression.Call(AsListMethod, o)));
            return list;
        }

        /// <summary>The value as the object a list or an untyped variable holds, numbers boxed as Boxes.Of boxes them.</summary>
        private static Expression Box(FVal v, FRun run)
        {
            switch (v.Type)
            {
                case FType.Bool:
                    return Expression.Condition(v.E, run.N.True, run.N.False);
                case FType.Obj:
                    return v.E;
                case FType.List:
                    return Expression.Convert(v.E, typeof(object));
            }
            Expression n = Held(v.E, run);
            if (n is ConstantExpression { Value: double fixedNumber }) return Expression.Constant(Boxes.Of(fixedNumber), typeof(object));
            ParameterExpression i = run.Temp(typeof(int)), o = run.Temp(typeof(object));
            run.Code.Add(Expression.Assign(i, Expression.Convert(n, typeof(int))));
            run.Code.Add(Expression.IfThenElse(
                Expression.AndAlso(
                    Expression.AndAlso(
                        Expression.Equal(Expression.Convert(i, typeof(double)), n),
                        Expression.LessThan(Expression.Convert(Expression.Subtract(i, Expression.Constant(Boxes.Low)), typeof(uint)),
                            Expression.Constant((uint)(Boxes.High - Boxes.Low)))),
                    // -0 keeps a box of its own.
                    Expression.OrElse(Expression.NotEqual(i, Expression.Constant(0)), Expression.Equal(Expression.Call(BitsMethod, n), Expression.Constant(0L)))),
                Expression.Assign(o, Expression.ArrayIndex(run.N.Numbers, Expression.Subtract(i, Expression.Constant(Boxes.Low)))),
                Expression.Assign(o, Expression.Convert(n, typeof(object)))));
            return o;
        }

        private static Expression TruthyOf(FVal v, FRun run)
        {
            switch (v.Type)
            {
                case FType.Bool:
                    return v.E;
                case FType.Num:
                    return NumberTruthy(Held(v.E, run));
                case FType.List:
                    throw NotFast.Instance;
            }
            if (v.IsNull) return Expression.Constant(false);
            if (v.Const) throw NotFast.Instance;
            Expression o = Held(v.E, run);
            ParameterExpression ok = run.Temp(typeof(bool)), d = run.Temp(typeof(double));
            run.Code.Add(Expression.IfThenElse(Expression.TypeIs(o, typeof(bool)),
                Expression.Assign(ok, BoxedFlag(o)),
                Expression.IfThenElse(Expression.ReferenceEqual(o, Expression.Constant(null)),
                    Expression.Assign(ok, Expression.Constant(false)),
                    Expression.IfThenElse(Expression.TypeIs(o, typeof(double)),
                        Expression.Block(typeof(void), Expression.Assign(d, BoxedNumber(o)), Expression.Assign(ok, NumberTruthy(d))),
                        run.Fail))));
            return ok;
        }

        private Expression Truthy(ExprNode node, EvalContext ctx, Lex lex, FRun run)
        {
            if (!(node is BinaryNode or MemberNode && Interpreter.MayBeCompound(node)))
            {
                switch (node)
                {
                    case UnaryNode { Operator: "not" } not:
                        return Expression.Not(Truthy(not.Operand, ctx, lex, run));

                    case BinaryNode { Operator: "and" or "or" } logic:
                    {
                        ParameterExpression ok = run.Temp(typeof(bool));
                        run.Code.Add(Expression.Assign(ok, Truthy(logic.Left, ctx, lex, run)));
                        List<Expression> before = run.Code;
                        run.Code = new List<Expression>();
                        Expression holds = Truthy(logic.Right, ctx, lex, run);
                        run.Code.Add(Expression.Assign(ok, holds));
                        Expression right = Expression.Block(typeof(void), run.Code);
                        run.Code = before;
                        run.Code.Add(Expression.IfThen(logic.Operator == "and" ? ok : Expression.Not(ok), right));
                        return ok;
                    }

                    case BinaryNode { Operator: "<" or "<=" or ">" or ">=" or "==" or "!=" } compare when Comparable(compare):
                        return Compare(compare, ctx, lex, run);
                }
            }
            return TruthyOf(FastExpr(node, ctx, lex, run), run);
        }

        private static void NotNumber(FVal v, FRun run)
        {
            if (v.Var == null || v.Var.NotNumber) return;
            v.Var.NotNumber = true;
            Retype(v.Var, run);
        }

        private Expression Compare(BinaryNode compare, EvalContext ctx, Lex lex, FRun run)
        {
            FVal a = FastExpr(compare.Left, ctx, lex, run), b = FastExpr(compare.Right, ctx, lex, run);
            if (compare.Operator is "==" or "!=")
            {
                bool same = compare.Operator == "==";
                if (a.IsNull || b.IsNull)
                {
                    // Nothing equals null but null.
                    FVal other = a.IsNull ? b : a;
                    if (other.IsNull) return Expression.Constant(same);
                    NotNumber(other, run);
                    if (other.Type != FType.Obj) return Expression.Constant(!same);
                    if (other.Const) throw NotFast.Instance;
                    Expression isNull = Expression.ReferenceEqual(other.E, Expression.Constant(null));
                    return same ? isNull : Expression.Not(isNull);
                }
                if (a.Type == FType.Bool || b.Type == FType.Bool)
                {
                    if (a.Type == b.Type) return same ? Expression.Equal(a.E, b.E) : Expression.NotEqual(a.E, b.E);
                    FVal flag = a.Type == FType.Bool ? a : b, other = a.Type == FType.Bool ? b : a;
                    if (other.Type != FType.Obj || other.Const) throw NotFast.Instance;
                    NotNumber(other, run);
                    Expression o = Held(other.E, run), wanted = Held(flag.E, run);
                    ParameterExpression ok = run.Temp(typeof(bool));
                    Expression equal = Expression.Equal(BoxedFlag(o), wanted);
                    run.Code.Add(Expression.IfThenElse(Expression.TypeIs(o, typeof(bool)),
                        Expression.Assign(ok, same ? equal : Expression.Not(equal)),
                        Expression.IfThenElse(Expression.ReferenceEqual(o, Expression.Constant(null)),
                            Expression.Assign(ok, Expression.Constant(!same)), run.Fail)));
                    return ok;
                }
            }
            Expression x = Held(AsNumber(a, run), run), y = Held(AsNumber(b, run), run);
            return Compared(compare.Operator, x, y);
        }

        /// <summary>x op y for + - * / % %% ~/ where the numbers' own arithmetic is the answer, as the first copy has it.</summary>
        private static Expression Arithmetic(string op, Expression x, Expression y, FRun run)
        {
            x = Held(x, run);
            y = Held(y, run);
            ParameterExpression d = run.Temp(typeof(double));
            Expression zero = Expression.Constant(0d);
            switch (op)
            {
                case "+" or "-" or "*":
                    run.Code.Add(Expression.Assign(d, op == "+" ? Expression.Add(x, y) : op == "-" ? Expression.Subtract(x, y) : Expression.Multiply(x, y)));
                    // Past 2^53 (and for what isn't a number at all) the interpreter works it out.
                    run.Code.Add(Expression.IfThen(Expression.Not(Expression.LessThan(Expression.Call(AbsMethod, d), Expression.Constant(WholeNumbers.SafeLimit))), run.Fail));
                    break;
                case "/":
                    run.Code.Add(Expression.IfThen(Expression.Equal(y, zero), run.Fail));
                    run.Code.Add(Expression.Assign(d, Expression.Divide(x, y)));
                    break;
                case "%":
                    run.Code.Add(Expression.IfThen(Expression.Equal(y, zero), run.Fail));
                    run.Code.Add(Expression.Assign(d, Expression.Modulo(x, y)));
                    break;
                case "%%":
                    run.Code.Add(Expression.IfThen(Expression.Equal(y, zero), run.Fail));
                    run.Code.Add(Expression.Assign(d, Expression.Modulo(x, y)));
                    run.Code.Add(Expression.IfThen(
                        Expression.AndAlso(Expression.NotEqual(d, zero), Expression.NotEqual(Expression.LessThan(d, zero), Expression.LessThan(y, zero))),
                        Expression.Assign(d, Expression.Add(d, y))));
                    break;
                case "~/":
                    run.Code.Add(Expression.IfThen(Expression.Equal(y, zero), run.Fail));
                    run.Code.Add(Expression.Assign(d, Expression.Call(FloorMethod, Expression.Divide(x, y))));
                    break;
                default:
                    throw NotFast.Instance;
            }
            return d;
        }

        private FVal FastExpr(ExprNode node, EvalContext ctx, Lex lex, FRun run)
        {
            if (node is BinaryNode or MemberNode && Interpreter.MayBeCompound(node)) throw NotFast.Instance;
            switch (node)
            {
                case LiteralNode { FenceTag: null, Kind: LiteralKind.Number } number:
                {
                    object n = number.Memo ??= WholeNumbers.TryParseBig(number.Value, out object big) ? big
                        : double.Parse(number.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
                    return n is double d ? FVal.Num(Expression.Constant(d)) : throw NotFast.Instance;
                }

                case LiteralNode { FenceTag: null, Kind: LiteralKind.String, Template: null } text:
                    return new FVal(FType.Obj, Expression.Constant(text.Value, typeof(object)), constant: true);

                case LiteralNode { FenceTag: null, Kind: LiteralKind.Bool } flag:
                    return FVal.Flag(Expression.Constant(flag.Value == "true"));

                case LiteralNode { FenceTag: null, Kind: LiteralKind.Null }:
                    return new FVal(FType.Obj, Expression.Constant(null), constant: true);

                case VariableNode v:
                {
                    FVar variable = Resolve(v.Name, lex, run);
                    return new FVal(variable.Type, variable.Local(run.N), variable: variable);
                }

                case IndexNode index:
                {
                    Expression list = AsList(FastExpr(index.Target, ctx, lex, run), run);
                    ParameterExpression i = Whole(FastExpr(index.Index, ctx, lex, run), run), n = run.Temp(typeof(int)), o = run.Temp(typeof(object));
                    run.Code.Add(Expression.Assign(n, Expression.Field(list, ListSize)));
                    // As ReadIndex: a negative index counts from the end, and one outside the list reads null.
                    run.Code.Add(Expression.IfThen(Expression.LessThan(i, Expression.Constant(0)), Expression.AddAssign(i, n)));
                    run.Code.Add(Expression.IfThenElse(Expression.LessThan(Expression.Convert(i, typeof(uint)), Expression.Convert(n, typeof(uint))),
                        Expression.Assign(o, Expression.ArrayIndex(Expression.Field(list, ListItems), i)),
                        Expression.Assign(o, Expression.Constant(null))));
                    return new FVal(FType.Obj, o, elem: true);
                }

                case UnaryNode { Operator: "not" } not:
                    return FVal.Flag(Expression.Not(Truthy(not.Operand, ctx, lex, run)));

                case UnaryNode { Operator: "-" } minus:
                {
                    // -0 is the first copy's, as it is the first tier's.
                    Expression x = Held(AsNumber(FastExpr(minus.Operand, ctx, lex, run), run), run);
                    run.Code.Add(Expression.IfThen(Expression.Equal(x, Expression.Constant(0d)), run.Fail));
                    return FVal.Num(Expression.Negate(x));
                }

                case ConditionalNode conditional:
                {
                    Expression test = Truthy(conditional.Condition, ctx, lex, run);
                    List<Expression> before = run.Code, yes = new List<Expression>(), no = new List<Expression>();
                    run.Code = yes;
                    FVal a = FastExpr(conditional.WhenTrue, ctx, lex, run);
                    run.Code = no;
                    FVal b = FastExpr(conditional.WhenFalse, ctx, lex, run);
                    FType type = a.Type == b.Type && a.Type is FType.Num or FType.Bool ? a.Type : FType.Obj;
                    ParameterExpression result = run.Temp(type == FType.Num ? typeof(double) : type == FType.Bool ? typeof(bool) : typeof(object));
                    run.Code = yes;
                    yes.Add(Expression.Assign(result, type == FType.Obj ? Box(a, run) : a.E));
                    run.Code = no;
                    no.Add(Expression.Assign(result, type == FType.Obj ? Box(b, run) : b.E));
                    run.Code = before;
                    run.Code.Add(Expression.IfThenElse(test, Expression.Block(typeof(void), yes), Expression.Block(typeof(void), no)));
                    return new FVal(type, result);
                }

                case BinaryNode { Operator: "and" or "or" }:
                    return FVal.Flag(Truthy(node, ctx, lex, run));

                case BinaryNode { Operator: "<" or "<=" or ">" or ">=" or "==" or "!=" } compare when Comparable(compare):
                    return FVal.Flag(Compare(compare, ctx, lex, run));

                case BinaryNode { Operator: "+" or "-" or "*" or "/" or "%" or "%%" or "~/" } bin when Comparable(bin):
                {
                    Expression x = Held(AsNumber(FastExpr(bin.Left, ctx, lex, run), run), run);
                    Expression y = AsNumber(FastExpr(bin.Right, ctx, lex, run), run);
                    return FVal.Num(Arithmetic(bin.Operator, x, y, run));
                }
            }
            throw NotFast.Instance;
        }

        #endregion
    }
}

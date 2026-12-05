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
        private static readonly MethodInfo BuiltInsMethod = typeof(FastBlocks).GetMethod(nameof(BuiltIns), Any);
        private static readonly MethodInfo PowMethod = typeof(Math).GetMethod(nameof(Math.Pow), new[] { typeof(double), typeof(double) });
        private static readonly MethodInfo CeilingMethod = typeof(Math).GetMethod(nameof(Math.Ceiling), new[] { typeof(double) });
        private static readonly MethodInfo BitsMethod = typeof(BitConverter).GetMethod(nameof(BitConverter.DoubleToInt64Bits), new[] { typeof(double) });
        // Unsafe.As for each type it is used with, named so that nothing is made from a generic method while running.
        private static readonly MethodInfo AsListMethod = ((Func<object, List<object>>)Unsafe.As<List<object>>).Method;

        // The runtime doesn't inline a call made from a compiled expression tree, not even a list's Count, and a call
        // of any kind in a loop costs the loop its registers. So the second copy reads a list's array and length
        // themselves, and reads a boxed number or bool in place: a box is laid out as a StrongBox of the same type.
        private static readonly FieldInfo ListItems = typeof(List<object>).GetField("_items", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo ListSize = typeof(List<object>).GetField("_size", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo ListToArray = typeof(List<object>).GetMethod(nameof(List<object>.ToArray), Type.EmptyTypes);
        private static readonly FieldInfo ListVersion = typeof(List<object>).GetField("_version", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo AsNumberBox = ((Func<object, StrongBox<double>>)Unsafe.As<StrongBox<double>>).Method;
        private static readonly MethodInfo AsFlagBox = ((Func<object, StrongBox<bool>>)Unsafe.As<StrongBox<bool>>).Method;
        private static readonly FieldInfo NumberBoxValue = typeof(StrongBox<double>).GetField(nameof(StrongBox<double>.Value));
        private static readonly FieldInfo FlagBoxValue = typeof(StrongBox<bool>).GetField(nameof(StrongBox<bool>.Value));
        private static readonly MethodInfo NewStateMethod = typeof(FastBlocks).GetMethod(nameof(NewState), Any);

        private static readonly MethodInfo NewListsMethod = typeof(FastBlocks).GetMethod(nameof(NewLists), Any);

        private static double[] NewState(int size) => new double[size];

        private static object[][] NewLists(int size) => new object[size][];

        /// <summary>Off with KSCRIPT_NO_LOOPS=1, which leaves every loop to the method's first copy. Declared after the fields it reads; a test sets it to compare the two.</summary>
        internal static bool Loops = Environment.GetEnvironmentVariable(EnvironmentVariables.NoLoops) != "1"
            && ListItems != null && ListSize != null && ListVersion != null;

        private static Expression BoxedNumber(Expression o) => Expression.Field(Expression.Call(AsNumberBox, o), NumberBoxValue);

        private static Expression BoxedFlag(Expression o) => Expression.Field(Expression.Call(AsFlagBox, o), FlagBoxValue);

        private sealed class NotFast : Exception
        {
            public static NotFast Instance => new NotFast();
        }

        // Int: a whole number below 2^53 in size and not -0, held as a long; Num any other number.
        private enum FKind { Int, Num, Obj, List }

        private enum FType { Int, Num, Bool, Obj, List }

        /// <summary>A variable of a nest: a slot of the region, or (Slot below 0) one of the scope outside, only read.</summary>
        private sealed class FVar
        {
            public string Name;
            public int Slot = -1;
            public FKind Kind = FKind.Int;
            // Owned by a block of the nest: a loop's own variable, or one its block always sets before reading (Kept).
            public bool Inside, LoopVar, Kept;
            public bool Assigned, Indexed, NotNumber, Fraction;
            // Set from a list read, which is only worth reading as a whole number when the variable goes to index a
            // list: a plain number until then.
            public bool FromList;
            // A loop's variable that a statement of the loop sets as well.
            public bool Written;
            // Read where a list is indexed, so what it is set to is worth having whole.
            public bool Indexes;
            public Lex Owner;
            // For a variable from outside the nest: its slot and those of the same name further out, innermost first.
            public int[] Outer;
            public int FirstSet;
            public FLoop Loop;
            private ParameterExpression z, n, o, l;

            public ParameterExpression Local(Nest nest) => Kind switch
            {
                FKind.Int => z ??= nest.Local(typeof(long), "z_" + Name),
                FKind.Num => n ??= nest.Local(typeof(double), "n_" + Name),
                FKind.Obj => o ??= nest.Local(typeof(object), "o_" + Name),
                _ => l ??= nest.Local(typeof(List<object>), "l_" + Name),
            };

            public FType Type => Kind switch { FKind.Int => FType.Int, FKind.Num => FType.Num, FKind.Obj => FType.Obj, _ => FType.List };

            // For a list: its array, read once when the copy starts and again whenever a list grows.
            private ParameterExpression items;
            // For a number the nest never sets: its box, made once when the copy starts rather than at each use.
            private ParameterExpression boxed;

            public ParameterExpression Boxed(Nest nest) => boxed ??= nest.Local(typeof(object), "boxed_" + Name);

            public bool HasBox => boxed != null;

            public ParameterExpression Items(Nest nest) => items ??= nest.Local(typeof(object[]), "items_" + Name);

            public Expression Refresh(Nest nest) =>
                Kind == FKind.List && items != null ? Expression.Assign(items, Expression.Field(Local(nest), ListItems)) : null;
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
            // For a variable that is whole: where it starts and its step, as whole numbers.
            public ParameterExpression WholeFrom, WholeBy, Whole;
            // For a loop over a list: the items it walks, taken as it started.
            public bool Each;
            public ParameterExpression Items;
            public FVar Var;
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
            // The items each loop over a list walks, which the first copy took as the loop started; for the second
            // copy as it is entered, and back from it.
            public readonly ParameterExpression Lists = Expression.Parameter(typeof(object[][]), "lists");
            public readonly ParameterExpression Cells = Expression.Variable(typeof(Cell[]), "cells");
            public readonly List<ParameterExpression> Locals = new List<ParameterExpression>();
            public ParameterExpression Fc, Fb, Code, Numbers, True, False;
            // In the first copy: the state array, what the second copy came back with, and how often it gave up.
            public ParameterExpression FirstState, FirstLists, FirstCode, Bails;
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

            // The places in the first copy the second hands back to, numbered once for every writing-out.
            public readonly Dictionary<LabelTarget, int> Targets = new Dictionary<LabelTarget, int>();
            // What the copy takes to be whole until a value says otherwise: variables, and the list reads in Fractions.
            public readonly List<object> Demotable = new List<object>();
            public readonly HashSet<ExprNode> Fractions = new HashSet<ExprNode>();
            // The list reads whose numbers go to index a list, the only ones worth reading as whole numbers: anywhere
            // else a double does as well, without the check.
            public readonly HashSet<ExprNode> Indexing = new HashSet<ExprNode>();
            // The commands the copy works out itself, as the module had them; and, when it counts lists itself, how
            // many methods the module had then. Both are looked at again as the copy is entered.
            public readonly Dictionary<string, CommandDefinition> Commands = new Dictionary<string, CommandDefinition>(StringComparer.Ordinal);
            public int Methods = -1;

            public int Target(LabelTarget target)
            {
                if (!Targets.TryGetValue(target, out int index)) Targets[target] = index = Targets.Count;
                return index;
            }

            public int DemoteId(object what)
            {
                int id = Demotable.IndexOf(what);
                if (id >= 0) return id;
                if (Demotable.Count >= MostDemotable) throw NotFast.Instance;
                Demotable.Add(what);
                return Demotable.Count - 1;
            }

        }

        /// <summary>One writing-out of a nest's second copy.</summary>
        private sealed class FRun
        {
            public Nest N;
            public Tree T;
            public Module Module;
            public List<Expression> Code;
            // Where a failed check of the statement being written has the first copy carry on.
            public LabelTarget Resume;
            public readonly List<Expression> Blocks = new List<Expression>();
            public readonly Dictionary<FLoop, LabelTarget> Tops = new Dictionary<FLoop, LabelTarget>();
            public readonly LabelTarget Return = Expression.Label(typeof(int), "return");
            public readonly Stack<(LabelTarget Break, LabelTarget Continue)> Loops = new Stack<(LabelTarget, LabelTarget)>();
            public readonly Dictionary<Type, Stack<ParameterExpression>> Pool = new Dictionary<Type, Stack<ParameterExpression>>();
            public readonly List<ParameterExpression> Used = new List<ParameterExpression>();
            private readonly Dictionary<(LabelTarget, int, int), LabelTarget> bails = new Dictionary<(LabelTarget, int, int), LabelTarget>();
            public readonly LabelTarget Flush = Expression.Label("flush");
            // Where an item is added to a list: done aside, where the arrays of the lists are read again after it.
            public readonly List<(LabelTarget At, LabelTarget Back, Expression List, Expression Item)> Adds = new List<(LabelTarget, LabelTarget, Expression, Expression)>();
            public FLoop Current;
            public int Steps;
            // Writing what goes to index a list.
            public bool InIndex;
            // Steps taken on the straight stretch being written that aren't yet added to the count: it is added once,
            // where the stretch ends, rather than a statement at a time.
            public int Pending;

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

            private Expression Add(int steps) => Expression.AddAssign(N.Fc, Expression.Constant((long)steps));

            /// <summary>Back to the first copy at <paramref name="target"/>, with nothing pending.</summary>
            public Expression Leave(LabelTarget target) => Expression.Block(typeof(void),
                Expression.Assign(N.Code, Expression.Constant(N.Target(target))), Expression.Goto(Flush));

            public void Step()
            {
                Steps++;
                Pending++;
            }

            /// <summary>The pending steps, added.</summary>
            public Expression Settle()
            {
                if (Pending == 0) return Expression.Empty();
                Expression add = Add(Pending);
                Pending = 0;
                return add;
            }

            /// <summary>A label other places jump to: they come with their steps added, and so does the way in from above.</summary>
            public void Place(LabelTarget label)
            {
                Code.Add(Settle());
                Code.Add(Expression.Label(label));
            }

            /// <summary>A jump the stretch ends with.</summary>
            public void GoTo(LabelTarget label)
            {
                Code.Add(Settle());
                Code.Add(Expression.Goto(label));
            }

            /// <summary>
            /// A jump when <paramref name="test"/> holds. The pending steps are added before it rather than on the way
            /// out, so the way on is a plain fall through.
            /// </summary>
            public void Branch(Expression test, LabelTarget label)
            {
                Code.Add(Settle());
                Code.Add(Expression.IfThen(test, Expression.Goto(label)));
            }

            /// <summary>Back to the first copy on a failed check: it does the statement from its start and counts its step again.</summary>
            public Expression Fail => FailTo(Resume, -1);

            /// <summary>The same, after a value that isn't whole where the copy took one to be, which it is written without from then on.</summary>
            public Expression Demote(object what) => FailTo(Resume, N.DemoteId(what));

            public Expression FailTo(LabelTarget target, int demote)
            {
                if (!bails.TryGetValue((target, Pending, demote), out LabelTarget bail))
                {
                    bails[(target, Pending, demote)] = bail = Expression.Label("bail");
                    int code = N.Target(target) + Gave + (demote + 1) * Demoted;
                    Blocks.Add(Expression.Block(typeof(void),
                        Expression.Label(bail),
                        Pending == 1 ? Expression.Empty() : Add(Pending - 1),
                        Expression.Assign(N.Code, Expression.Constant(code)),
                        Expression.Goto(Flush)));
                }
                return Expression.Goto(bail);
            }
        }

        /// <summary>A nest's second copy: compiled the first time a loop of the nest turns.</summary>
        private sealed class FastLoop
        {
            public Expression<Func<Env, double[], object[][], int, int>> Tree;
            private Func<Env, double[], object[][], int, int> compiled;
            // Writes the copy out again with one more thing no longer taken to be whole; false when it can't be.
            public Func<int, Expression<Func<Env, double[], object[][], int, int>>> Rewrite;

            public static readonly MethodInfo RunMethod = typeof(FastLoop).GetMethod(nameof(Run));
            public static readonly MethodInfo DemoteMethod = typeof(FastLoop).GetMethod(nameof(Demote));

            public void Demote(int id)
            {
                Expression<Func<Env, double[], object[][], int, int>> tree = null;
                try
                {
                    tree = Rewrite?.Invoke(id);
                }
                catch (Exception)
                {
                    // Then there is no second copy.
                }
                Tree = tree;
                compiled = null;
            }

            /// <summary>Below 0 when the turn isn't taken; else where the first copy carries on, plus <see cref="Gave"/> after a failed check.</summary>
            public int Run(Env env, double[] state, object[][] lists, int entry)
            {
                Func<Env, double[], object[][], int, int> run = compiled;
                if (run == null)
                {
                    if (Tree == null) return -1;
                    compiled = run = Tree.Compile();
                }
                return run(env, state, lists, entry);
            }
        }

        // Added to what the second copy returns when it came back on a failed check, and, times one more than its
        // number, for what it found wasn't whole.
        private const int Gave = 1 << 20, Demoted = 1 << 21, MostDemotable = 1000;
        private static readonly MethodInfo OutsideMethod = typeof(FastBlocks).GetMethod(nameof(Outside), Any);

        private readonly struct FVal
        {
            public FVal(FType type, Expression e, bool elem = false, bool constant = false, FVar variable = null, ExprNode site = null, bool real = false,
                double bound = WholeLimit)
            {
                Type = type;
                Bound = bound;
                Real = real || type == FType.Int;
                E = e;
                Elem = elem;
                Const = constant;
                Var = variable;
                Site = site;
            }

            public readonly FType Type;
            public readonly Expression E;
            // Read from a list: an object that is a number more often than not.
            public readonly bool Elem;
            // A null or a text written in the script.
            public readonly bool Const;
            public readonly FVar Var;
            // The list read an Elem is.
            public readonly ExprNode Site;
            // A number that isn't NaN.
            public readonly bool Real;
            // For a whole number: the most it may be, either way from 0.
            public readonly double Bound;

            public bool IsNull => Const && E is ConstantExpression { Value: null };

            public static FVal Num(Expression e) => new FVal(FType.Num, e);
            public static FVal Int(Expression e, double bound = WholeLimit) => new FVal(FType.Int, e, bound: bound);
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

        // Whether the commands and ->count() still mean what they meant when the copy was written: nothing in scope
        // has a command's name, the module has the same command, and nothing has been added for counting.
        private static bool BuiltIns(Env env, Module module, string[] names, CommandDefinition[] commands, int methods)
        {
            for (int k = 0; k < names.Length; k++)
            {
                if (env.Scope.TryGet(names[k], out object stored, includeMethods: true) && Values.Unwrap(stored) is ICallable) return false;
                if (!module.Commands.TryGetValue(names[k], out CommandDefinition found) || found != commands[k]) return false;
            }
            if (methods < 0) return true;
            if (module.Methods.Count != methods || CountExtended(module)) return false;
            if (module.ProjectExtensions == null) return true;
            foreach (Module other in module.ProjectExtensions.Modules)
            {
                if (CountExtended(other)) return false;
            }
            return true;
        }

        private static bool CountExtended(Module module)
        {
            foreach (string key in module.Extensions.Keys)
            {
                if (key.EndsWith(":count", StringComparison.Ordinal)) return true;
            }
            return false;
        }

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
            nest.FirstLists ??= t.Local(typeof(object[][]), "lists");
            nest.FirstCode ??= t.Local(typeof(int), "code");
            nest.Bails ??= t.Local(typeof(int), "bails");
            var run = new FRun { N = nest, T = t, Module = module, Code = new List<Expression>() };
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

            FVar[] set = nest.Slots.Values.Where(v => v.Assigned).OrderBy(v => v.Slot).ToArray();
            nest.Method.Tree = MethodOf(nest, run);
            int targets = nest.Targets.Count;
            nest.Method.Rewrite = id => Rewrite(nest, lex, t, id, targets, set.Length);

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
                back.Add(Expression.Assign(loop.First.Items, loop.Each
                    ? Expression.ArrayIndex(nest.FirstLists, Expression.Constant(loop.Index))
                    : Expression.Constant(null, typeof(IReadOnlyList<object>))));
                back.Add(Expression.Assign(loop.First.I, Expression.Convert(StateAt(nest.FirstState, at), typeof(int))));
                back.Add(Expression.Assign(loop.First.Count, Expression.Convert(StateAt(nest.FirstState, at + 1), typeof(int))));
                back.Add(Expression.Assign(loop.First.From, StateAt(nest.FirstState, at + 2)));
                back.Add(Expression.Assign(loop.First.By, StateAt(nest.FirstState, at + 3)));
            }
            back.Add(Expression.AddAssign(t.Counted, Expression.Convert(StateAt(nest.FirstState, 0), typeof(long))));
            back.Add(t.Back());
            // A failed check counts against the copy; something taken for whole that wasn't has it written again.
            back.Add(Expression.IfThen(Expression.GreaterThanOrEqual(nest.FirstCode, Expression.Constant(Gave)),
                Expression.Block(typeof(void),
                    Expression.IfThenElse(Expression.GreaterThanOrEqual(nest.FirstCode, Expression.Constant(Demoted)),
                        Expression.Call(Expression.Constant(nest.Method), FastLoop.DemoteMethod,
                            Expression.Subtract(Expression.Divide(nest.FirstCode, Expression.Constant(Demoted)), Expression.Constant(1))),
                        Expression.PreIncrementAssign(nest.Bails)),
                    Expression.AndAssign(nest.FirstCode, Expression.Constant(Gave - 1)))));
            back.Add(Expression.Switch(typeof(void), nest.FirstCode, Expression.Goto(nest.After), null,
                nest.Targets.Select(target => Expression.SwitchCase(Expression.Goto(target.Key), Expression.Constant(target.Value)))));
            return Expression.Block(typeof(void), back);
        }

        /// <summary>The second copy's method, from one writing-out.</summary>
        private static Expression<Func<Env, double[], object[][], int, int>> MethodOf(Nest nest, FRun run)
        {
            var all = new List<Expression> { Expression.Assign(nest.Cells, Expression.Field(nest.Env, SlotsField)) };
            all.Add(EnterLoop(nest.Loops[nest.Root], Expression.Label("enter"), run));
            all.AddRange(run.Code);
            all.AddRange(run.Blocks);
            foreach (var add in run.Adds)
            {
                var grown = new List<Expression> { Expression.Label(add.At), Expression.Call(add.List, ListAdd, add.Item) };
                grown.AddRange(Refreshes(nest));
                grown.Add(Expression.Goto(add.Back));
                all.Add(Expression.Block(typeof(void), grown));
            }
            all.Add(Expression.Label(run.Flush));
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
            return Expression.Lambda<Func<Env, double[], object[][], int, int>>(
                Expression.Block(typeof(int), new[] { nest.Cells }.Concat(nest.Locals), all), nest.Env, nest.State, nest.Lists, nest.Entry);
        }

        // The arrays of the nest's lists, read again: any of them may be the list that grew.
        private static IEnumerable<Expression> Refreshes(Nest nest) =>
            nest.Imports.Values.OrderBy(v => v.Name, StringComparer.Ordinal).Concat(nest.Slots.Values.OrderBy(v => v.Slot))
                .Select(v => v.Refresh(nest)).Where(e => e != null);

        /// <summary>
        /// The second copy written out again once a value it took to be whole wasn't: that variable or list read is a
        /// plain number from then on. Null when the new copy wouldn't fit the first copy's side as it was compiled.
        /// </summary>
        private Expression<Func<Env, double[], object[][], int, int>> Rewrite(Nest nest, Lex lex, Tree t, int id, int targets, int set)
        {
            if (id < 0 || id >= nest.Demotable.Count) return null;
            switch (nest.Demotable[id])
            {
                case FVar v when !v.Fraction:
                    v.Fraction = true;
                    Retype(v, nest);
                    break;
                case ExprNode site when nest.Fractions.Add(site):
                    break;
                default:
                    return null;
            }
            for (int pass = 0; pass < 64; pass++)
            {
                nest.Changed = false;
                FRun run;
                try
                {
                    run = WriteNest(nest, lex, t);
                }
                catch (NotFast) when (nest.Changed)
                {
                    continue;
                }
                if (nest.Changed) continue;
                if (run.Steps + 1 != nest.Slack || nest.Targets.Count != targets || nest.Slots.Values.Count(v => v.Assigned) != set) return null;
                return MethodOf(nest, run);
            }
            return null;
        }

        /// <summary>
        /// Into the second copy at the start of a turn of the loop: every variable it will read is checked to be what
        /// the copy takes it for and copied into its local. Anything else, and the turn stays in the first copy.
        /// </summary>
        private static Expression EnterLoop(FLoop loop, LabelTarget enter, FRun run)
        {
            Nest nest = run.N;
            Expression failed = Expression.Return(run.Return, Expression.Constant(-1));
            // Not whole after all: the turn stays in the first copy, which has this copy written again without it.
            Expression demoted(object what) => Expression.Return(run.Return, Expression.Constant(-2 - nest.DemoteId(what)));
            var code = new List<Expression> { Expression.Label(enter) };
            ParameterExpression held = nest.Local(typeof(object)), outside = nest.Local(typeof(double));
            // What takes a call first: a value held in a register across a call is put on the stack for it, and the
            // loop would then start with it there.
            code.Add(Expression.Assign(nest.Numbers, Expression.Constant(Boxes.Numbers)));
            code.Add(Expression.Assign(nest.True, Expression.Constant(Boxes.True, typeof(object))));
            code.Add(Expression.Assign(nest.False, Expression.Constant(Boxes.False, typeof(object))));
            if (nest.Commands.Count > 0 || nest.Methods >= 0)
            {
                code.Add(Expression.IfThen(Expression.Not(Expression.Call(BuiltInsMethod, nest.Env, Expression.Constant(run.Module),
                    Expression.Constant(nest.Commands.Keys.ToArray()), Expression.Constant(nest.Commands.Values.ToArray()), Expression.Constant(nest.Methods))), failed));
            }
            foreach (FVar v in nest.Imports.Values.OrderBy(v => v.Name, StringComparer.Ordinal))
            {
                Expression name = Expression.Constant(v.Name);
                if (v.Kind is FKind.Num or FKind.Int)
                {
                    code.Add(Expression.IfThen(Expression.Not(Expression.Call(ImportNumberMethod, nest.Env, name, outside)), failed));
                    if (v.HasBox) code.Add(Expression.Assign(v.Boxed(nest), Expression.Call(BoxNumber, outside)));
                    code.Add(TakeNumber(v, outside, nest, demoted));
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
            foreach (bool objects in new[] { true, false })
            {
                foreach (FVar v in nest.Slots.Values.OrderBy(v => v.Slot))
                {
                    if (!Needed(v, loop) || (v.Kind == FKind.Obj || v.HasBox) != objects) continue;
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
                        case FKind.Num or FKind.Int:
                            code.Add(Expression.IfThen(Expression.Not(Expression.ReferenceEqual(held, NumberTag)), failed));
                            if (v.HasBox) code.Add(Expression.Assign(v.Boxed(nest), Expression.Call(BoxNumber, number)));
                            code.Add(TakeNumber(v, number, nest, demoted));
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
            }
            code.AddRange(Refreshes(nest));
            for (FLoop l = loop; l != null; l = l.Parent)
            {
                if (l.While) continue;
                int at = 1 + 4 * l.Index;
                code.Add(Expression.Assign(l.I, Expression.Convert(StateAt(nest.State, at), typeof(int))));
                code.Add(Expression.Assign(l.Count, Expression.Convert(StateAt(nest.State, at + 1), typeof(int))));
                code.Add(Expression.Assign(l.From, StateAt(nest.State, at + 2)));
                code.Add(Expression.Assign(l.By, StateAt(nest.State, at + 3)));
                if (l.Each) code.Add(Expression.Assign(l.Items, Expression.ArrayIndex(nest.Lists, Expression.Constant(l.Index))));
                if (l.Var.Kind != FKind.Int) continue;
                code.Add(Expression.IfThen(Expression.Not(WholeRange(l)), demoted(l.Var)));
                code.Add(Expression.Assign(l.Whole, Expression.Add(l.WholeFrom, Expression.Multiply(Expression.Convert(l.I, typeof(long)), l.WholeBy))));
            }
            code.Add(Expression.Assign(nest.Fb, Expression.Convert(StateAt(nest.State, 0), typeof(long))));
            code.Add(Expression.Assign(nest.Fc, Expression.Constant(0L)));
            code.Add(Expression.Goto(run.Tops[loop]));
            return Expression.Block(typeof(void), code);
        }

        // A number into the local of a variable the copy holds as one, which may take it to be whole.
        private static Expression TakeNumber(FVar v, Expression number, Nest nest, Func<object, Expression> demoted)
        {
            if (v.Kind == FKind.Num) return Expression.Assign(v.Local(nest), number);
            ParameterExpression whole = v.Local(nest);
            return Expression.Block(typeof(void),
                Expression.Assign(whole, Expression.Convert(number, typeof(long))),
                Expression.IfThen(Expression.Not(IsWhole(number, whole)), demoted(v)));
        }

        private const long WholeLimit = (1L << 53) - 1;
        // What a whole number read from a list, or a range's variable, is checked to be below; sums of a few of them
        // then need no check.
        private const double SmallLimit = 2147483648d;

        // Whether n, converted to the long l, is whole, below 2^53 in size and not -0: what the copy holds as a long.
        private static Expression IsWhole(Expression n, Expression l) => Expression.AndAlso(
            Expression.AndAlso(
                Expression.Equal(Expression.Convert(l, typeof(double)), n),
                Expression.LessThanOrEqual(Expression.Convert(Expression.Add(l, Expression.Constant(WholeLimit)), typeof(ulong)),
                    Expression.Constant((ulong)(2 * WholeLimit)))),
            Expression.OrElse(Expression.NotEqual(l, Expression.Constant(0L)), Expression.Equal(Expression.Call(BitsMethod, n), Expression.Constant(0L))));

        // Whether a range's numbers are all whole and below 2^31 in size. When they are, its start and step are set as
        // whole numbers too.
        private static Expression WholeRange(FLoop loop)
        {
            Expression limit = Expression.Constant(SmallLimit);
            return Expression.AndAlso(
                Expression.AndAlso(
                    Expression.AndAlso(
                        Expression.Equal(Expression.Convert(Expression.Assign(loop.WholeFrom, Expression.Convert(loop.From, typeof(long))), typeof(double)), loop.From),
                        Expression.Equal(Expression.Convert(Expression.Assign(loop.WholeBy, Expression.Convert(loop.By, typeof(long))), typeof(double)), loop.By)),
                    Expression.AndAlso(
                        Expression.LessThan(Expression.Call(AbsMethod, loop.From), limit),
                        Expression.LessThan(Expression.Call(AbsMethod,
                            Expression.Add(loop.From, Expression.Multiply(Expression.Convert(loop.Count, typeof(double)), loop.By))), limit))),
                Expression.OrElse(Expression.NotEqual(loop.WholeFrom, Expression.Constant(0L)),
                    Expression.Equal(Expression.Call(BitsMethod, loop.From), Expression.Constant(0L))));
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
                if (l.Each) code.Add(Expression.IfThen(Expression.Not(Expression.TypeEqual(l.First.Items, typeof(object[]))), failed));
                else if (!l.While) code.Add(Expression.IfThen(Expression.NotEqual(l.First.Items, Expression.Constant(null, typeof(IReadOnlyList<object>))), failed));
            }
            // What the second copy takes as read: a block's own slot it never fills is empty, and a variable a block
            // always sets first isn't one the scope outside has.
            foreach (int slot in nest.Empty.OrderBy(s => s)) code.Add(Unset_(t, slot));
            foreach (FVar v in nest.Slots.Values.OrderBy(v => v.Slot))
            {
                if (!v.Kept || !t.Kept.TryGetValue(v.Slot, out ParameterExpression seen)) continue;
                code.Add(Expression.IfThen(Expression.NotEqual(seen, t.Calls),
                    Expression.Block(typeof(void),
                        Expression.IfThen(Expression.Call(OuterHasMethod, t.EnvNow(), Expression.Constant(v.Name)), failed),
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
            if (nest.Loops.Values.Any(l => l.Each))
            {
                code.Add(Expression.IfThen(Expression.Equal(nest.FirstLists, Expression.Constant(null, typeof(object[][]))),
                    Expression.Assign(nest.FirstLists, Expression.Call(NewListsMethod, Expression.Constant(nest.Loops.Count)))));
            }
            code.Add(Expression.Assign(StateAt(nest.FirstState, 0), Expression.Convert(most, typeof(double))));
            for (FLoop l = loop; l != null; l = l.Parent)
            {
                if (l.While) continue;
                int at = 1 + 4 * l.Index;
                code.Add(Expression.Assign(StateAt(nest.FirstState, at), Expression.Convert(l.First.I, typeof(double))));
                code.Add(Expression.Assign(StateAt(nest.FirstState, at + 1), Expression.Convert(l.First.Count, typeof(double))));
                code.Add(Expression.Assign(StateAt(nest.FirstState, at + 2), l.First.From));
                code.Add(Expression.Assign(StateAt(nest.FirstState, at + 3), l.First.By));
                if (l.Each) code.Add(Expression.Assign(Expression.ArrayAccess(nest.FirstLists, Expression.Constant(l.Index)), Expression.Convert(l.First.Items, typeof(object[]))));
            }
            code.Add(Expression.Assign(nest.FirstCode, Expression.Call(Expression.Constant(nest.Method), FastLoop.RunMethod, t.EnvNow(), nest.FirstState, nest.FirstLists, Expression.Constant(loop.Index))));
            code.Add(Expression.IfThen(Expression.GreaterThanOrEqual(nest.FirstCode, Expression.Constant(0)), Expression.Goto(nest.Dispatch)));
            // A variable it took to be whole wasn't: written again without that, and tried from the next turn.
            code.Add(Expression.IfThen(Expression.LessThanOrEqual(nest.FirstCode, Expression.Constant(-2)),
                Expression.Block(typeof(void),
                    Expression.Call(Expression.Constant(nest.Method), FastLoop.DemoteMethod, Expression.Subtract(Expression.Constant(-2), nest.FirstCode)),
                    Expression.Goto(loop.First.Stay))));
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
        private static void Retype(FVar v, FRun run) => Retype(v, run.N);

        private static void Retype(FVar v, Nest nest)
        {
            FKind kind = v.NotNumber || (v.Indexed && v.Assigned) ? FKind.Obj : v.Indexed ? FKind.List
                : v.Fraction || (v.FromList && !v.Indexes) ? FKind.Num : FKind.Int;
            if (kind == v.Kind) return;
            v.Kind = kind;
            nest.Changed = true;
        }

        #endregion

        #region Statements

        private void FastStatements(IReadOnlyList<MarkupElement> list, Lex lex, FRun run)
        {
            for (int k = 0; k < list.Count; k++)
            {
                MarkupElement e = list[k];
                ElementDefinition def = Core(e);
                Resumable(e, run);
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
                        run.Step();
                        run.GoTo(run.Loops.Peek().Break);
                        break;
                    case "continue" when run.Loops.Count > 0:
                        run.Step();
                        run.GoTo(run.Loops.Peek().Continue);
                        break;
                    case "return":
                        // Left to the first copy, which leaves the method.
                        run.Step();
                        run.Code.Add(run.FailTo(run.T.ResumeAt(e), -1));
                        run.Pending = 0;
                        break;
                    default:
                        throw NotFast.Instance;
                }
                run.Release(mark);
            }
        }

        // Every statement is a place the first copy may be handed back to, numbered as the plan first writes it: a copy
        // written again once something isn't whole may fail a check where this one had none, and must find the
        // place already in the first copy's list.
        private static void Resumable(MarkupElement e, FRun run) => run.N.Target(run.T.ResumeAt(e));

        private void FastBody(MarkupElement e, Lex lex, FRun run)
        {
            Lex inner = lex.Child(e) ?? throw NotFast.Instance;
            run.N.Blocks[inner] = e;
            FastStatements(e.ChildElements.ToList(), inner, run);
        }

        private void FastDo(MarkupElement e, Lex lex, FRun run, bool declare, bool declareNew)
        {
            run.Step();
            DecodedText content = it.ContentOf(module, e);
            if (content == null || content.Value.Trim().Length == 0)
            {
                if (e.Name == "do") return;
                throw NotFast.Instance;
            }
            ParseResult parsed = it.GetParse(module, content, Interpreter.ParseMode.Statements);
            var ctx = new EvalContext(module, content);
            run.Resume = run.T.ResumeAt(e);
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
                if (v.LoopVar && !v.Written)
                {
                    v.Written = true;
                    run.N.Changed = true;
                }
                FVal value = v.Indexes ? Indexing(node.Value, ctx, lex, run) : FastExpr(node.Value, ctx, lex, run);
                if (op != "=")
                {
                    // Text joined on with +=, say: not a loop of numbers.
                    if (v.Kind is FKind.Obj or FKind.List && value.Type is not (FType.Num or FType.Int) && !value.Elem) throw NotFast.Instance;
                    value = Binary(binary, new FVal(v.Type, v.Local(run.N), variable: v), value, run);
                }
                Store(v, value, run);
                return;
            }

            ExprNode root = Root(target);
            if (op == "=" && target is IndexNode index && root is VariableNode or IdentifierNode && !(root is IdentifierNode { Name: "this", Span.Length: 0 })
                && !Interpreter.MayBeCompound(index.Target))
            {
                FVal value = FastExpr(node.Value, ctx, lex, run);
                FVal of = FastExpr(Interpreter.AssignedThrough(index.Target), ctx, lex, run);
                Expression list = AsList(of, run);
                ParameterExpression i = Index(Indexing(index.Index, ctx, lex, run), run, out _, out _), n = run.Temp(typeof(long));
                Expression boxed = Held(Box(value, run), run), items = ItemsOf(of, list, run);
                run.Code.Add(Expression.Assign(n, Expression.Convert(Expression.Field(list, ListSize), typeof(long))));
                // As the first copy: an item of the list is set, one past the end is added, anything else is its to say.
                LabelTarget add = Expression.Label("add"), back = Expression.Label("added");
                run.Code.Add(Expression.IfThenElse(
                    Expression.LessThan(Expression.Convert(i, typeof(ulong)), Expression.Convert(n, typeof(ulong))),
                    Expression.Block(typeof(void),
                        Expression.Assign(Expression.ArrayAccess(items, Expression.Convert(i, typeof(int))), boxed),
                        Expression.PreIncrementAssign(Expression.Field(list, ListVersion))),
                    Expression.IfThenElse(Expression.Equal(i, n), Expression.Goto(add), run.Fail)));
                run.Code.Add(Expression.Label(back));
                run.Adds.Add((add, back, list, boxed));
                return;
            }
            throw NotFast.Instance;
        }

        /// <summary>A value into a variable's local, as the type the variable has; a value that doesn't fit it changes the type.</summary>
        private static void Store(FVar v, FVal value, FRun run)
        {
            ParameterExpression local = v.Local(run.N);
            switch (v.Kind)
            {
                case FKind.Int when IntLike(value, run):
                    run.Code.Add(Expression.Assign(local, AsInt(value, run)));
                    return;
                case FKind.Int when value.Type == FType.Num || value.Elem:
                    // A list read that isn't taken to be whole yet may be once the variable is seen to index a list.
                    if (value.Type != FType.Num && value.Site != null && !v.Indexes && !run.N.Fractions.Contains(value.Site)) v.FromList = true;
                    else v.Fraction = true;
                    Retype(v, run);
                    return;
                case FKind.Num when value.Type is FType.Num or FType.Int || value.Elem:
                    run.Code.Add(Expression.Assign(local, AsNumber(value, run)));
                    return;
                case FKind.Int or FKind.Num:
                    v.NotNumber = true;
                    Retype(v, run);
                    return;
                case FKind.List:
                    throw NotFast.Instance;
            }
            run.Code.Add(Expression.Assign(local, Box(value, run)));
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
                if (j > 0)
                {
                    Core(e);
                    Resumable(e, run);
                }
                LabelTarget next = Expression.Label("next");
                run.Step();
                if (e.Name != "else")
                {
                    int mark = run.Used.Count;
                    run.Resume = run.T.ResumeAt(e);
                    Expression test = FastTest(e, lex, run);
                    run.Branch(Expression.Not(test), next);
                    run.Release(mark);
                }
                FastBody(e, lex, run);
                int after = chain.Count - 1 - j;
                if (after > 0)
                {
                    run.Pending += after;
                    run.GoTo(end);
                }
                run.Place(next);
            }
            run.Place(end);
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
                    loop.WholeFrom = nest.Local(typeof(long), "wholeFrom");
                    loop.WholeBy = nest.Local(typeof(long), "wholeBy");
                    loop.Whole = nest.Local(typeof(long), "whole");
                }
                run.N.Loops[e] = loop;
            }
            return loop;
        }

        // Before a loop goes round again: when the steps counted here are as many as were allowed, the first copy
        // takes the loop back, makes the checks steps are due, and tries the second copy again from there.
        private static Expression Due(FLoop loop, FRun run) =>
            Expression.IfThen(Expression.GreaterThanOrEqual(run.N.Fc, run.N.Fb), run.Leave(loop.First.Again));

        // Every variable the second copy sets, written to its cell.
        private static IEnumerable<Expression> WriteCells(Nest nest)
        {
            foreach (FVar v in nest.Slots.Values.Where(v => v.Assigned).OrderBy(v => v.Slot))
            {
                if (v.Kind is FKind.Num or FKind.Int)
                {
                    yield return Expression.Assign(CellOf(nest, v.Slot, CellD), v.Kind == FKind.Int ? Expression.Convert(v.Local(nest), typeof(double)) : v.Local(nest));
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
            run.N.Target(loop.First.Stay);
            if (!outermost) run.Step();
            run.Place(top);
            run.Step();
            int mark = run.Used.Count;
            run.Resume = loop.First.Stay;
            Expression test = FastTest(e, lex, run);
            run.Branch(Expression.Not(test), done);
            run.Release(mark);
            FLoop outer = run.Current;
            run.Current = loop;
            run.Loops.Push((done, cont));
            FastBody(e, lex, run);
            run.Loops.Pop();
            run.Current = outer;
            run.Place(cont);
            run.Code.Add(Due(loop, run));
            run.GoTo(top);
            run.Place(done);
            if (outermost) run.Code.Add(run.Leave(run.N.After));
        }

        private void FastFor(MarkupElement e, ElementDefinition def, Lex lex, FRun run, bool outermost)
        {
            if (e.GetAttribute("each") == null || e.GetAttribute("in") == null || e.GetAttribute("at") != null) throw NotFast.Instance;
            Lex inner = lex.Child(e) ?? throw NotFast.Instance;
            string name = LoopName(e);
            if (name == null || inner.Slots.ContainsKey("loop") || inner.Slots.ContainsKey(DotMembers.LoopItemVariable)) throw NotFast.Instance;
            MarkupAttribute source = e.GetAttribute("in");
            ExprNode walked = source.Value == null ? null : it.GetParse(module, source.Value, Interpreter.ParseMode.Expression).Root;
            RangeNode numbers = walked as RangeNode;
            // A range of numbers, or the items of a list in a variable.
            bool each = walked is VariableNode;
            if (!each && numbers is not { Start: not null, End: not null }) throw NotFast.Instance;

            FLoop loop = LoopOf(e, lex, run, isWhile: false);
            run.N.Blocks[inner] = e;
            FVar v = Resolve(name, inner, run);
            if (!v.LoopVar) throw NotFast.Instance;
            loop.Var = v;
            if (each && !loop.Each)
            {
                loop.Each = true;
                loop.Items = run.N.Local(typeof(object[]), "walked");
            }
            if (each && !v.NotNumber)
            {
                v.NotNumber = true;
                Retype(v, run);
            }
            LabelTarget top = Expression.Label("turn"), done = Expression.Label("done"), cont = Expression.Label("continue");
            run.Tops[loop] = top;
            if (!outermost && each)
            {
                // As the first copy: the list's items as they are now, whatever the loop then does to the list.
                run.Step();
                int mark = run.Used.Count;
                run.Resume = run.T.ResumeAt(e);
                Expression list = AsList(FastExpr(walked, new EvalContext(module, source.Value), lex, run), run);
                run.Code.Add(Expression.Assign(loop.Items, Expression.Call(list, ListToArray)));
                run.Code.Add(Expression.Assign(Expression.ArrayAccess(run.N.Lists, Expression.Constant(loop.Index)), loop.Items));
                run.Code.Add(Expression.Assign(loop.Count, Expression.ArrayLength(loop.Items)));
                run.Code.Add(Expression.Assign(loop.I, Expression.Constant(0)));
                run.Branch(Expression.GreaterThanOrEqual(loop.I, loop.Count), done);
                run.Release(mark);
            }
            else if (!outermost)
            {
                // The numbers to walk, counted as NumberRange.LoopCount counts them.
                run.Step();
                int mark = run.Used.Count;
                run.Resume = run.T.ResumeAt(e);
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
                if (v.Kind == FKind.Int)
                {
                    run.Code.Add(Expression.IfThen(Expression.Not(WholeRange(loop)), run.Demote(v)));
                    run.Code.Add(Expression.Assign(loop.Whole, loop.WholeFrom));
                }
                run.Code.Add(Expression.Assign(loop.I, Expression.Constant(0)));
                run.Branch(Expression.GreaterThanOrEqual(loop.I, loop.Count), done);
                run.Release(mark);
            }

            FLoop outer = run.Current;
            run.Current = loop;
            run.Place(top);
            Expression index = Expression.Convert(loop.I, typeof(double));
            int taken = run.Used.Count;
            run.Code.Add(Expression.Assign(v.Local(run.N), each ? Expression.ArrayIndex(loop.Items, loop.I) : v.Kind switch
            {
                FKind.Int => loop.Whole,
                FKind.Num => Expression.Add(loop.From, Expression.Multiply(index, loop.By)),
                _ => Box(FVal.Num(Expression.Add(loop.From, Expression.Multiply(index, loop.By))), run),
            }));
            run.Release(taken);
            run.Loops.Push((done, cont));
            FastStatements(e.ChildElements.ToList(), inner, run);
            run.Loops.Pop();
            run.Current = outer;
            run.Place(cont);
            run.Code.Add(Expression.PreIncrementAssign(loop.I));
            if (v.Kind == FKind.Int) run.Code.Add(Expression.AddAssign(loop.Whole, loop.WholeBy));
            run.Code.Add(Expression.IfThen(Expression.GreaterThanOrEqual(loop.I, loop.Count), Expression.Goto(done)));
            run.Code.Add(Due(loop, run));
            run.GoTo(top);
            run.Place(done);
            if (outermost) run.Code.Add(run.Leave(run.N.After));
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
            if (v.Type == FType.Int)
                return v.E is ConstantExpression { Value: long whole } ? Expression.Constant((double)whole) : Expression.Convert(v.E, typeof(double));
            if (v.Type != FType.Obj || v.Const) throw NotFast.Instance;
            Expression o = Held(v.E, run);
            ParameterExpression d = run.Temp(typeof(double));
            run.Code.Add(Expression.IfThen(Expression.Not(Expression.TypeIs(o, typeof(double))), run.Fail));
            run.Code.Add(Expression.Assign(d, BoxedNumber(o)));
            return d;
        }

        // Whether the value is taken to be whole: it is known to be, or it is read from a list where the numbers have
        // been whole so far.
        private static bool IntLike(FVal v, FRun run) =>
            v.Type == FType.Int || (v.Elem && v.Site != null && run.N.Indexing.Contains(v.Site) && !run.N.Fractions.Contains(v.Site));

        /// <summary>Writes what goes to index a list, noting what it reads.</summary>
        private FVal Indexing(ExprNode node, EvalContext ctx, Lex lex, FRun run)
        {
            bool was = run.InIndex;
            run.InIndex = true;
            try
            {
                return FastExpr(node, ctx, lex, run);
            }
            finally
            {
                run.InIndex = was;
            }
        }

        /// <summary>A value <see cref="IntLike"/> takes to be whole, as a long; one read from a list is checked.</summary>
        private static Expression AsInt(FVal v, FRun run)
        {
            if (v.Type == FType.Int) return v.E;
            // Read as an int, which checks its size too: a number past an int's reach converts to one that differs.
            Expression o = Held(v.E, run);
            ParameterExpression d = run.Temp(typeof(double)), k = run.Temp(typeof(int));
            run.Code.Add(Expression.IfThen(Expression.Not(Expression.TypeIs(o, typeof(double))), run.Fail));
            run.Code.Add(Expression.Assign(d, BoxedNumber(o)));
            run.Code.Add(Expression.Assign(k, Expression.Convert(d, typeof(int))));
            run.Code.Add(Expression.IfThen(Expression.OrElse(
                Expression.NotEqual(Expression.Convert(k, typeof(double)), d),
                Expression.AndAlso(Expression.Equal(k, Expression.Constant(0)), Expression.NotEqual(Expression.Call(BitsMethod, d), Expression.Constant(0L)))),
                run.Demote(v.Site)));
            return Expression.Convert(k, typeof(long));
        }

        /// <summary>
        /// The value as a whole number that can index a list, in a temporary of its own. <paramref name="wide"/> when
        /// it may be past what an int holds, <paramref name="exact"/> when it is known not to be.
        /// </summary>
        private static ParameterExpression Index(FVal v, FRun run, out bool wide, out bool exact)
        {
            ParameterExpression i = run.Temp(typeof(long));
            wide = IntLike(v, run);
            exact = !wide || v.Type != FType.Int || v.Bound <= int.MaxValue;
            if (wide)
            {
                run.Code.Add(Expression.Assign(i, AsInt(v, run)));
                return i;
            }
            Expression n = Held(AsNumber(v, run), run);
            ParameterExpression small = run.Temp(typeof(int));
            run.Code.Add(Expression.Assign(small, Expression.Convert(n, typeof(int))));
            run.Code.Add(Expression.IfThen(Expression.NotEqual(Expression.Convert(small, typeof(double)), n), run.Fail));
            run.Code.Add(Expression.Assign(i, Expression.Convert(small, typeof(long))));
            return i;
        }

        // A list's array: a list variable's is kept, any other is read here.
        private static Expression ItemsOf(FVal of, Expression list, FRun run) =>
            of.Type == FType.List && of.Var != null ? of.Var.Items(run.N) : Held(Expression.Field(list, ListItems), run);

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
                case FType.Int or FType.Num when v.Var is { Assigned: false, Kind: FKind.Int or FKind.Num }:
                    return v.Var.Boxed(run.N);
                case FType.Int:
                {
                    if (v.E is ConstantExpression { Value: long whole }) return Expression.Constant(Boxes.Of(whole), typeof(object));
                    Expression l = Held(v.E, run);
                    ParameterExpression boxed = run.Temp(typeof(object)), at = run.Temp(typeof(long));
                    run.Code.Add(Expression.Assign(at, Expression.Subtract(l, Expression.Constant((long)Boxes.Low))));
                    run.Code.Add(Expression.IfThenElse(
                        Expression.LessThan(Expression.Convert(at, typeof(ulong)), Expression.Constant((ulong)(Boxes.High - Boxes.Low))),
                        Expression.Assign(boxed, Expression.ArrayIndex(run.N.Numbers, Expression.Convert(at, typeof(int)))),
                        Expression.Assign(boxed, Expression.Convert(Expression.Convert(l, typeof(double)), typeof(object)))));
                    return boxed;
                }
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
                case FType.Int:
                    return Expression.NotEqual(v.E, Expression.Constant(0L));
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
            if (a.Type == FType.Int && b.Type == FType.Int) return Compared(compare.Operator, Held(a.E, run), Held(b.E, run));
            Expression x = Held(AsNumber(a, run), run), y = Held(AsNumber(b, run), run);
            return Compared(compare.Operator, x, y, a.Real, b.Real);
        }

        // As Compared, for a side known not to be NaN: then the comparison itself is the answer.
        // With one side a number, an unordered comparison means the other is NaN, which the other order then answers.
        private static Expression Compared(string op, Expression x, Expression y, bool realX, bool realY) => op switch
        {
            "<" when realX => Expression.LessThan(x, y),
            "<=" when realX => Expression.LessThanOrEqual(x, y),
            ">" when realY => Expression.GreaterThan(x, y),
            ">=" when realY => Expression.GreaterThanOrEqual(x, y),
            "<" when realY => Expression.Not(Expression.GreaterThanOrEqual(x, y)),
            "<=" when realY => Expression.Not(Expression.GreaterThan(x, y)),
            ">" when realX => Expression.Not(Expression.LessThanOrEqual(x, y)),
            ">=" when realX => Expression.Not(Expression.LessThan(x, y)),
            _ => Compared(op, x, y),
        };

        /// <summary>a op b for + - * / % %% ~/: as whole numbers when both are taken to be whole and the answer is one, else as plain numbers.</summary>
        private static FVal Binary(string op, FVal a, FVal b, FRun run)
        {
            if (op is not "/" && IntLike(a, run) && IntLike(b, run))
            {
                Expression x = Held(AsInt(a, run), run), y = Held(AsInt(b, run), run);
                double bx = Bound(a, x), by = Bound(b, y);
                return FVal.Int(WholeArithmetic(op, x, y, bx, by, run, out double bound), bound);
            }
            Expression m = Held(AsNumber(a, run), run), n = AsNumber(b, run);
            return new FVal(FType.Num, Arithmetic(op, m, n, run), real: op is "+" or "-" or "*");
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

        private static double Bound(FVal v, Expression e) =>
            e is ConstantExpression { Value: long c } ? Math.Abs((double)c) : v.Type == FType.Int ? v.Bound : SmallLimit;

        // Whether a long is in the range whole numbers are held in: below 2^53 in size.
        // As a double, which needs no register of the loop's for the constants, and is exact this side of 2^53.
        private static Expression Outside53(Expression l) => Expression.Not(Expression.LessThan(
            Expression.Call(AbsMethod, Expression.Convert(l, typeof(double))), Expression.Constant(WholeNumbers.SafeLimit)));

        /// <summary>
        /// x op y for whole x and y, giving what the same arithmetic on doubles gives. Where that wouldn't be a whole
        /// number below 2^53 (-0 included), the first copy works it out.
        /// </summary>
        private static Expression WholeArithmetic(string op, Expression x, Expression y, double bx, double by, FRun run, out double bound)
        {
            ParameterExpression r = run.Temp(typeof(long));
            Expression zero = Expression.Constant(0L);
            bound = WholeLimit;
            switch (op)
            {
                case "+" or "-":
                    run.Code.Add(Expression.Assign(r, op == "+" ? Expression.Add(x, y) : Expression.Subtract(x, y)));
                    // Two that are small enough can't make one too large.
                    if (bx + by <= WholeLimit) bound = bx + by;
                    else run.Code.Add(Expression.IfThen(Outside53(r), run.Fail));
                    break;
                case "*":
                {
                    if (x is ConstantExpression) (x, y) = (y, x);
                    bool small = bx * by <= WholeLimit;
                    if (small) bound = bx * by;
                    if (y is ConstantExpression { Value: long c })
                    {
                        if (c == 0)
                        {
                            // 0 times a negative number is -0.
                            run.Code.Add(Expression.IfThen(Expression.LessThan(x, zero), run.Fail));
                            bound = 0;
                            return zero;
                        }
                        long most = WholeLimit / Math.Abs(c);
                        Expression tooBig = Expression.GreaterThan(Expression.Convert(Expression.Add(x, Expression.Constant(most)), typeof(ulong)),
                            Expression.Constant((ulong)(2 * most)));
                        if (c < 0) run.Code.Add(Expression.IfThen(small ? Expression.Equal(x, zero) : Expression.OrElse(tooBig, Expression.Equal(x, zero)), run.Fail));
                        else if (!small) run.Code.Add(Expression.IfThen(tooBig, run.Fail));
                        run.Code.Add(Expression.Assign(r, Expression.Multiply(x, y)));
                        break;
                    }
                    if (!small)
                    {
                        run.Code.Add(Expression.IfThen(Expression.Not(Expression.LessThan(
                            Expression.Call(AbsMethod, Expression.Multiply(Expression.Convert(x, typeof(double)), Expression.Convert(y, typeof(double)))),
                            Expression.Constant(WholeNumbers.SafeLimit))), run.Fail));
                    }
                    run.Code.Add(Expression.Assign(r, Expression.Multiply(x, y)));
                    run.Code.Add(Expression.IfThen(Expression.AndAlso(Expression.Equal(r, zero), Expression.LessThan(Expression.Or(x, y), zero)), run.Fail));
                    break;
                }
                case "%" or "%%":
                    // %% takes y's sign: below y in size, but it may be past x (1 %% -9 is -8).
                    bound = op == "%" ? Math.Min(bx, by) : by;
                    run.Code.Add(Expression.IfThen(Expression.Equal(y, zero), run.Fail));
                    run.Code.Add(Expression.Assign(r, Expression.Modulo(x, y)));
                    // A negative number with nothing over is -0.
                    run.Code.Add(Expression.IfThen(Expression.AndAlso(Expression.Equal(r, zero), Expression.LessThan(x, zero)), run.Fail));
                    if (op == "%%")
                    {
                        run.Code.Add(Expression.IfThen(
                            Expression.AndAlso(Expression.NotEqual(r, zero), Expression.NotEqual(Expression.LessThan(r, zero), Expression.LessThan(y, zero))),
                            Expression.AddAssign(r, y)));
                    }
                    break;
                case "~/":
                {
                    bound = bx;
                    // Below 2^52 the double quotient never rounds across a whole number, so its floor is this one.
                    Expression limit = Expression.Constant(1L << 52), twice = Expression.Constant((ulong)(1L << 53));
                    Expression wide(Expression e) => Expression.GreaterThanOrEqual(Expression.Convert(Expression.Add(e, limit), typeof(ulong)), twice);
                    run.Code.Add(Expression.IfThen(Expression.OrElse(Expression.OrElse(wide(x), wide(y)), Expression.Equal(y, zero)), run.Fail));
                    // 0 over a negative number is -0.
                    run.Code.Add(Expression.IfThen(Expression.AndAlso(Expression.Equal(x, zero), Expression.LessThan(y, zero)), run.Fail));
                    run.Code.Add(Expression.Assign(r, Expression.Divide(x, y)));
                    run.Code.Add(Expression.IfThen(
                        Expression.AndAlso(Expression.NotEqual(Expression.Modulo(x, y), zero), Expression.NotEqual(Expression.LessThan(x, zero), Expression.LessThan(y, zero))),
                        Expression.PreDecrementAssign(r)));
                    break;
                }
                default:
                    throw NotFast.Instance;
            }
            return r;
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
                    if (n is not double d) throw NotFast.Instance;
                    long whole = (long)d;
                    return whole == d && Math.Abs(whole) <= WholeLimit && !(whole == 0 && double.IsNegative(d))
                        ? FVal.Int(Expression.Constant(whole))
                        : FVal.Num(Expression.Constant(d));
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
                    if (run.InIndex && !variable.Indexes)
                    {
                        variable.Indexes = true;
                        run.N.Changed = true;
                        Retype(variable, run);
                    }
                    return new FVal(variable.Type, variable.Local(run.N), variable: variable, bound: variable.LoopVar && !variable.Written ? SmallLimit - 1 : WholeLimit);
                }

                case IndexNode index:
                {
                    FVal of = FastExpr(index.Target, ctx, lex, run);
                    Expression list = AsList(of, run);
                    ParameterExpression i = Index(Indexing(index.Index, ctx, lex, run), run, out bool wide, out bool exact);
                    if (run.InIndex && run.N.Indexing.Add(index)) run.N.Changed = true;
                    ParameterExpression k = run.Temp(typeof(int)), o = run.Temp(typeof(object));
                    Expression items = ItemsOf(of, list, run);
                    // A list's array past its end holds nulls, which is what reading past the end gives: so the
                    // array's own length is the check, the one the runtime then leaves out of the read. As ReadIndex:
                    // a negative index counts from the end, and one past what an int holds is the first copy's to say.
                    // All of that is off the loop's way.
                    LabelTarget aside = Expression.Label("aside"), back = Expression.Label("back");
                    if (!exact) run.Code.Add(Expression.IfThen(Expression.NotEqual(Expression.Convert(Expression.Convert(i, typeof(int)), typeof(long)), i), Expression.Goto(aside)));
                    run.Code.Add(Expression.Assign(k, Expression.Convert(i, typeof(int))));
                    // Two plain comparisons, which the runtime recognises as covering the read's own bounds check.
                    run.Code.Add(Expression.IfThen(Expression.LessThan(k, Expression.Constant(0)), Expression.Goto(aside)));
                    run.Code.Add(Expression.IfThen(Expression.GreaterThanOrEqual(k, Expression.ArrayLength(items)), Expression.Goto(aside)));
                    run.Code.Add(Expression.Assign(o, Expression.ArrayIndex(items, k)));
                    run.Code.Add(Expression.Label(back));
                    ParameterExpression n = run.Temp(typeof(long));
                    var cold = new List<Expression> { Expression.Label(aside) };
                    if (wide)
                    {
                        cold.Add(Expression.IfThen(Expression.OrElse(
                            Expression.GreaterThan(i, Expression.Constant((long)int.MaxValue)),
                            Expression.LessThan(i, Expression.Constant((long)int.MinValue))), run.Fail));
                    }
                    cold.Add(Expression.Assign(n, Expression.Convert(Expression.Field(list, ListSize), typeof(long))));
                    cold.Add(Expression.IfThen(Expression.LessThan(i, Expression.Constant(0L)), Expression.AddAssign(i, n)));
                    cold.Add(Expression.IfThenElse(Expression.LessThan(Expression.Convert(i, typeof(ulong)), Expression.Convert(n, typeof(ulong))),
                        Expression.Assign(o, Expression.ArrayIndex(items, Expression.Convert(i, typeof(int)))),
                        Expression.Assign(o, Expression.Constant(null))));
                    cold.Add(Expression.Goto(back));
                    run.Blocks.Add(Expression.Block(typeof(void), cold));
                    return new FVal(FType.Obj, o, elem: true, site: index);
                }

                case UnaryNode { Operator: "not" } not:
                    return FVal.Flag(Expression.Not(Truthy(not.Operand, ctx, lex, run)));

                case UnaryNode { Operator: "-" } minus:
                {
                    // -0 is the first copy's, as it is the first tier's.
                    FVal operand = FastExpr(minus.Operand, ctx, lex, run);
                    if (operand.Type == FType.Int)
                    {
                        if (operand.E is ConstantExpression { Value: long c } && c != 0) return FVal.Int(Expression.Constant(-c));
                        Expression l = Held(operand.E, run);
                        run.Code.Add(Expression.IfThen(Expression.Equal(l, Expression.Constant(0L)), run.Fail));
                        return FVal.Int(Expression.Negate(l));
                    }
                    Expression x = Held(AsNumber(operand, run), run);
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
                    FType type = a.Type == b.Type && a.Type is FType.Num or FType.Bool or FType.Int ? a.Type
                        : a.Type is FType.Num or FType.Int && b.Type is FType.Num or FType.Int ? FType.Num : FType.Obj;
                    Expression of(FVal v) => type switch { FType.Obj => Box(v, run), FType.Num => AsNumber(v, run), _ => v.E };
                    ParameterExpression result = run.Temp(type switch { FType.Num => typeof(double), FType.Bool => typeof(bool), FType.Int => typeof(long), _ => typeof(object) });
                    run.Code = yes;
                    yes.Add(Expression.Assign(result, of(a)));
                    run.Code = no;
                    no.Add(Expression.Assign(result, of(b)));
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
                    FVal a = FastExpr(bin.Left, ctx, lex, run), b = FastExpr(bin.Right, ctx, lex, run);
                    return Binary(bin.Operator, a, b, run);
                }

                case BinaryNode { Operator: "**" } power:
                    return Power(power, FastExpr(power.Left, ctx, lex, run), FastExpr(power.Right, ctx, lex, run), run);

                case CommandCallNode { ArgumentList: not null, Name: "min" or "max" or "abs" or "floor" or "ceil" } command:
                    return BuiltIn(command, ctx, lex, run);

                case MethodCallNode { Name: "count", ArgumentList: not null } count when count.Arguments.Count == 0:
                {
                    FVal of = FastExpr(count.Target, ctx, lex, run);
                    CountIsCore(run);
                    Expression list = AsList(of, run);
                    return FVal.Int(Expression.Convert(Expression.Field(list, ListSize), typeof(long)), int.MaxValue);
                }
            }
            throw NotFast.Instance;
        }

        /// <summary>
        /// a ** b as the numbers' own power, which is what the interpreter gives below 2^53; past that it works it
        /// out exactly. Whole numbers to a power that isn't negative stay whole.
        /// </summary>
        private static FVal Power(BinaryNode site, FVal a, FVal b, FRun run)
        {
            bool whole = IntLike(a, run) && IntLike(b, run) && !run.N.Fractions.Contains(site);
            Expression x, y;
            if (whole)
            {
                x = Held(AsInt(a, run), run);
                y = Held(AsInt(b, run), run);
            }
            else
            {
                x = Held(AsNumber(a, run), run);
                y = Held(AsNumber(b, run), run);
            }
            ParameterExpression d = run.Temp(typeof(double));
            run.Code.Add(Expression.Assign(d, Expression.Call(PowMethod,
                whole ? Expression.Convert(x, typeof(double)) : x, whole ? Expression.Convert(y, typeof(double)) : y)));
            run.Code.Add(Expression.IfThen(Expression.GreaterThanOrEqual(Expression.Call(AbsMethod, d), Expression.Constant(WholeNumbers.SafeLimit)), run.Fail));
            if (!whole) return FVal.Num(d);
            ParameterExpression r = run.Temp(typeof(long));
            run.Code.Add(Expression.Assign(r, Expression.Convert(d, typeof(long))));
            // A negative power is a fraction, or -0 for a negative number: from then on this one is a plain number.
            run.Code.Add(Expression.IfThen(Expression.OrElse(Expression.LessThan(y, Expression.Constant(0L)),
                Expression.NotEqual(Expression.Convert(r, typeof(double)), d)), run.Demote(site)));
            return FVal.Int(r);
        }

        /// <summary>
        /// The module's own @min, @max and KScript.Math's @abs, @floor, @ceil, worked out here when the name is the
        /// command's wherever the copy is entered: no block of the method has the name, and the entry checks the scope
        /// and the module again.
        /// </summary>
        private FVal BuiltIn(CommandCallNode command, EvalContext ctx, Lex lex, FRun run)
        {
            string name = command.Name;
            IReadOnlyList<ArgumentNode> args = command.Arguments;
            bool one = name is "abs" or "floor" or "ceil";
            if (one ? args.Count != 1 : args.Count < 2) throw NotFast.Instance;
            foreach (ArgumentNode a in args)
            {
                if (a.Name != null || a.Flag || a.Value == null || Interpreter.TextAsWritten(a.Value, name) != null) throw NotFast.Instance;
            }
            for (Lex l = lex; l != null; l = l.Parent)
            {
                if (l.Slots.ContainsKey(name) || l.Region.Names.Contains(name)) throw NotFast.Instance;
            }
            if (!module.Commands.TryGetValue(name, out CommandDefinition def) || def.Name != name
                || (one ? def.Package?.Name != "KScript.Math" : def.Package is not CorePackage)) throw NotFast.Instance;
            run.N.Commands[name] = def;

            var values = new List<FVal>();
            foreach (ArgumentNode a in args) values.Add(FastExpr(a.Value, ctx, lex, run));
            if (one)
            {
                FVal v = values[0];
                if (IntLike(v, run))
                {
                    Expression l = Held(AsInt(v, run), run);
                    if (name != "abs") return FVal.Int(l, v.Type == FType.Int ? v.Bound : SmallLimit);
                    return FVal.Int(Expression.Condition(Expression.LessThan(l, Expression.Constant(0L)), Expression.Negate(l), l),
                        v.Type == FType.Int ? v.Bound : SmallLimit);
                }
                Expression n = AsNumber(v, run);
                MethodInfo m = name switch { "abs" => AbsMethod, "floor" => FloorMethod, _ => CeilingMethod };
                return new FVal(FType.Num, Expression.Call(m, n), real: v.Real);
            }

            // As MinMax: the one kept so far, unless the next is below it (above it for @max) as numbers compare.
            bool min = name == "min";
            if (values.All(v => IntLike(v, run)))
            {
                ParameterExpression best = run.Temp(typeof(long));
                double bound = 0;
                for (int k = 0; k < values.Count; k++)
                {
                    Expression l = Held(AsInt(values[k], run), run);
                    bound = Math.Max(bound, values[k].Type == FType.Int ? values[k].Bound : SmallLimit);
                    if (k == 0) run.Code.Add(Expression.Assign(best, l));
                    else run.Code.Add(Expression.IfThen(min ? Expression.LessThan(l, best) : Expression.GreaterThan(l, best), Expression.Assign(best, l)));
                }
                return FVal.Int(best, bound);
            }
            ParameterExpression kept = run.Temp(typeof(double));
            bool real = true;
            for (int k = 0; k < values.Count; k++)
            {
                Expression n = Held(AsNumber(values[k], run), run);
                if (k == 0) run.Code.Add(Expression.Assign(kept, n));
                else run.Code.Add(Expression.IfThen(Expression.Not(Compared(min ? "<=" : ">=", kept, n, real, values[k].Real)), Expression.Assign(kept, n)));
                real &= values[k].Real;
            }
            return new FVal(FType.Num, kept, real: real);
        }

        // ->count() on a list is the core method's when nothing the module or its project has adds one, which the
        // entry checks again: methods are only ever added, so the same number of them is the same methods.
        private void CountIsCore(FRun run)
        {
            if (!module.Methods.TryGetValue("list:count", out MethodDefinition def) || def.Package is not CorePackage) throw NotFast.Instance;
            // A list's methods are looked for under its items' type (semver[]), list, then any.
            foreach (string key in module.Methods.Keys)
            {
                if (key == "any:count" || key.EndsWith("[]:count", StringComparison.Ordinal)) throw NotFast.Instance;
            }
            run.N.Methods = module.Methods.Count;
        }

        #endregion

    }
}

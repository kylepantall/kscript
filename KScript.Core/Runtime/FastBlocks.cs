using System.Runtime.CompilerServices;

using KScript.Syntax;
using KScript.Syntax.Markup;

namespace KScript.Runtime
{
    /// <summary>
    /// Compiles a block of statements into .NET delegates the first time it runs, so a loop or function body stops
    /// paying for reading its elements and walking its expression trees on every turn. Only the statements and
    /// expressions whose meaning is plain are compiled (variables, numbers, lists, maps, if, while, for, return);
    /// anything else runs through the interpreter as it always did, so a compiled block behaves exactly like an
    /// interpreted one, errors and their positions included. Not used under a debugger.
    /// <para>
    /// A block whose scope is thrown away when it ends (a function or loop body) and which holds nothing that could
    /// look its variables up by name (a lambda, an element the compiler doesn't know) is a <em>region</em>: the
    /// variables it declares live in an array, found by position, instead of in scopes found by name. The scopes the
    /// interpreter would make for its inner blocks are modelled by which slots each block owns: a block's slots are
    /// emptied when it starts, as a new scope would be, and a name is looked for from the innermost block outwards
    /// and then in the scope the region started in, which is the order the interpreter looks in.
    /// </para>
    /// </summary>
    internal enum Compilation
    {
        /// <summary>Regions, and loop-heavy regions compiled on to methods (see FastBlocks.Trees).</summary>
        Full,
        /// <summary>Regions, kept in the first tier.</summary>
        Regions,
        /// <summary>Compiled, with every variable in scopes.</summary>
        Scopes,
        Off,
    }

    internal sealed partial class FastBlocks
    {
        /// <summary>KSCRIPT_INTERPRET=1 turns compilation off, to compare against the interpreter.</summary>
        internal static readonly bool Enabled = Environment.GetEnvironmentVariable(EnvironmentVariables.Interpret) != "1";

        /// <summary>KSCRIPT_NO_REGIONS=1 keeps every variable in scopes, to compare the two compiled forms.</summary>
        internal static readonly bool Regions = Environment.GetEnvironmentVariable(EnvironmentVariables.NoRegions) != "1";

        /// <summary>Where a compiled statement runs: its scope, and in a region the region's slots.</summary>
        internal readonly struct Env
        {
            public Env(Scope scope, Cell[] slots)
            {
                Scope = scope;
                Slots = slots;
            }

            public readonly Scope Scope;
            public readonly Cell[] Slots;
        }

        /// <summary>
        /// One variable of a region. A plain number is kept as the number itself, in <see cref="D"/>, with
        /// <see cref="O"/> set to <see cref="Number"/>, so a loop that only counts and adds makes no objects.
        /// </summary>
        internal struct Cell
        {
            public object O;
            public double D;

            /// <summary>The variable's value, or <see cref="Unset"/>.</summary>
            public readonly object Value => O == Number ? Boxes.Of(D) : O;
        }

        /// <summary>In a <see cref="Cell"/>: the value is the number beside it.</summary>
        internal static readonly object Number = new object();

        private static Cell[] Frame(int slots)
        {
            if (slots == 0) return Array.Empty<Cell>();
            var frame = new Cell[slots];
            for (int i = 0; i < frame.Length; i++) frame[i].O = Unset;
            return frame;
        }

        internal delegate bool? Statement(Env env, bool? chain);
        internal delegate object Expr(Env env);

        /// <summary>A slot that holds no variable: the name isn't declared in that block (yet).</summary>
        private static readonly object Unset = new object();

        private readonly Interpreter it;
        private readonly Module module;
        private readonly BlockTable blocks;
        private readonly BlockTable regions;
        private readonly BlockTable functions;

        internal FastBlocks(Interpreter interpreter, Module module)
        {
            it = interpreter;
            this.module = module;
            bool shared = interpreter.Options.Scripts != null;
            blocks = new BlockTable(shared);
            regions = new BlockTable(shared);
            functions = new BlockTable(shared);
        }

        /// <summary>
        /// The compiled blocks of one interpreter, by the statements they were compiled from. A compiled block holds
        /// its interpreter. Kept weakly by default, so a block goes when its statements do (code a long script made
        /// and dropped). But a server's interpreters share their parsed scripts (<see cref="Dependencies.ScriptCache"/>),
        /// which outlive every request: a weak table keeps a value for as long as its key lives, so those statements
        /// would hold each request's blocks, and through them its interpreter and everything it made, for good. There
        /// the blocks are held by the table alone, and go with the interpreter.
        /// </summary>
        private sealed class BlockTable
        {
            private readonly ConditionalWeakTable<IReadOnlyList<MarkupNode>, Block> weak;
            private readonly Dictionary<IReadOnlyList<MarkupNode>, Block> owned;

            public BlockTable(bool sharedStatements)
            {
                if (sharedStatements) owned = new Dictionary<IReadOnlyList<MarkupNode>, Block>(ReferenceEqualityComparer.Instance);
                else weak = new ConditionalWeakTable<IReadOnlyList<MarkupNode>, Block>();
            }

            public bool TryGetValue(IReadOnlyList<MarkupNode> nodes, out Block block)
            {
                if (weak != null) return weak.TryGetValue(nodes, out block);
                lock (owned)
                {
                    return owned.TryGetValue(nodes, out block);
                }
            }

            /// <summary>The block kept for <paramref name="nodes"/>, compiled with <paramref name="compile"/> the first time.</summary>
            public Block GetValue(IReadOnlyList<MarkupNode> nodes, Func<IReadOnlyList<MarkupNode>, Block> compile)
            {
                if (weak != null) return weak.GetValue(nodes, list => compile(list));
                lock (owned)
                {
                    if (owned.TryGetValue(nodes, out Block known)) return known;
                }
                // Compiled outside the lock, as the weak table does: compiling a block can ask for the blocks inside it.
                Block made = compile(nodes);
                lock (owned)
                {
                    if (owned.TryGetValue(nodes, out Block known)) return known;
                    owned[nodes] = made;
                    return made;
                }
            }
        }

        #region Blocks

        /// <summary>What <see cref="Get"/> gave for a function's body, kept by the function.</summary>
        internal sealed record Compiled(FastBlocks Fast, Compilation Mode, Block Block);

        /// <summary>A block of statements, compiled.</summary>
        internal abstract class Block
        {
            public abstract ControlSignal Run(Scope scope);

            /// <summary>
            /// For a function's body: as <see cref="Run"/>, but a return may come back as its value with no signal
            /// (null then, and <paramref name="returned"/> set), saving the signal a call would make and drop.
            /// </summary>
            public virtual ControlSignal RunFunction(Scope scope, out object returned)
            {
                returned = null;
                return Run(scope);
            }

            /// <summary>
            /// A function's body for a call that gave every parameter: as <see cref="RunFunction"/> in a child of
            /// <paramref name="closure"/> that declares <paramref name="names"/> with <paramref name="values"/>. A
            /// compiled method makes that scope only when something could see it (see FastBlocks.Trees).
            /// </summary>
            public virtual ControlSignal RunCall(Scope closure, string[] names, object[] values, out object returned)
            {
                Scope scope = closure.Child();
                scope.DeclareFresh(names, values);
                return RunFunction(scope, out returned);
            }
        }

        private sealed class NotCompiled : Block
        {
            public static readonly NotCompiled Instance = new NotCompiled();
            public override ControlSignal Run(Scope scope) => throw new InvalidOperationException();
        }

        private static ControlSignal RunStatements(Statement[] all, Env env)
        {
            bool? chain = null;
            for (int i = 0; i < all.Length; i++)
            {
                chain = all[i](env, chain);
                if (Interpreter.Pending is ControlSignal signal)
                {
                    Interpreter.Pending = null;
                    return signal;
                }
            }
            return null;
        }

        /// <summary>Statements whose variables live in scopes, as the interpreter's do.</summary>
        private sealed class ScopeBlock : Block
        {
            private readonly Statement[] statements;

            public ScopeBlock(Statement[] statements) => this.statements = statements;

            public override ControlSignal Run(Scope scope) => RunStatements(statements, new Env(scope, null));
        }

        /// <summary>A region: the variables its blocks declare live in slots.</summary>
        private sealed class RegionBlock : Block
        {
            private readonly Statement[] statements;
            private readonly int slots;

            public RegionBlock(Statement[] statements, int slots)
            {
                this.statements = statements;
                this.slots = slots;
            }

            public override ControlSignal Run(Scope scope)
            {
                return RunStatements(statements, new Env(scope, Frame(slots)));
            }
        }

        /// <summary>
        /// The block, compiled; null when it declares functions or types, which the interpreter hoists.
        /// <paramref name="scratch"/> says the scope is the block's own and is thrown away after it, so the block may
        /// be a region.
        /// </summary>
        internal Block Get(IReadOnlyList<MarkupNode> nodes, bool scratch)
        {
            // Looked up before GetValue, which would make a new delegate on every call of a function.
            if (scratch && it.Options.Compile is Compilation.Full or Compilation.Regions)
            {
                if (!regions.TryGetValue(nodes, out Block region)) region = regions.GetValue(nodes, CompileRegion);
                if (region is not NotCompiled) return region;
            }
            if (!blocks.TryGetValue(nodes, out Block block)) block = blocks.GetValue(nodes, list => CompileBlock(list) ?? NotCompiled.Instance);
            return block is NotCompiled ? null : block;
        }

        /// <summary>
        /// <see cref="Get"/> with scratch for the body of a function whose parameters are <paramref name="names"/>
        /// (null when they can't be declared together): its method can run a call before the call's scope is made.
        /// </summary>
        internal Block GetFunction(IReadOnlyList<MarkupNode> nodes, string[] names)
        {
            if (names == null || it.Options.Compile != Compilation.Full) return Get(nodes, scratch: true);
            if (!functions.TryGetValue(nodes, out Block function))
                function = functions.GetValue(nodes, list => CompileRegion(list, names));
            return function is NotCompiled ? Get(nodes, scratch: true) : function;
        }

        private Block CompileBlock(IReadOnlyList<MarkupNode> nodes)
        {
            if (!Plain(nodes)) return null;
            var statements = new List<Statement>();
            foreach (MarkupNode node in nodes)
            {
                if (node is MarkupElement e) statements.Add(CompileStatement(e, null));
            }
            return new ScopeBlock(statements.ToArray());
        }

        private Block CompileRegion(IReadOnlyList<MarkupNode> nodes) => CompileRegion(nodes, null);

        private Block CompileRegion(IReadOnlyList<MarkupNode> nodes, string[] parameters)
        {
            if (!Plain(nodes)) return NotCompiled.Instance;
            var region = new Region();
            var root = new Lex(region, null);
            try
            {
                if (!Declare(nodes, root)) return NotCompiled.Instance;
                var statements = new List<Statement>();
                foreach (MarkupNode node in nodes)
                {
                    if (node is MarkupElement e) statements.Add(CompileStatement(e, root));
                }
                if (region.Refused) return NotCompiled.Instance;
                var block = new RegionBlock(statements.ToArray(), region.Count);
                if (it.Options.Compile != Compilation.Full) return block;
                if (parameters != null) return new TieredBlock(block, region.Count, nodes, HasLoop(nodes), parameters, BuildFunction);
                return new TieredBlock(block, region.Count, nodes, HasLoop(nodes), BuildTree);
            }
            catch (Exception)
            {
                return NotCompiled.Instance;
            }
        }

        // No imports, functions or types: those the interpreter hoists before the statements run.
        private bool Plain(IReadOnlyList<MarkupNode> nodes)
        {
            foreach (MarkupNode node in nodes)
            {
                if (node is MarkupElement e && (e.Name is "import" or "fn" or "extend" or "type" or "enum" or "error" or "job" or "event"
                    || module.DefinitionOf(e)?.Hoisted == true)) return false;
            }
            return true;
        }

        /// <summary>A body: compiled when it can be, else run by the interpreter. It runs in a new child scope.</summary>
        private Func<Scope, ControlSignal> ScopeBody(MarkupElement e)
        {
            IReadOnlyList<MarkupNode> children = e.Children;
            Block block = Get(children, scratch: true);
            if (block != null) return block.Run;
            return scope => it.ExecuteNodesSignalled(children, scope, module, scratch: true);
        }

        #endregion

        #region Regions

        private sealed class Region
        {
            public int Count;
            // Set when something in the region needs its variables by name; the block is then compiled with scopes.
            public bool Refused;
            public readonly HashSet<string> Names = new HashSet<string>(StringComparer.Ordinal);
            // How many places set each name: a lambda may read a region's variable only when it is set in one place.
            public readonly Dictionary<string, int> Assigned = new Dictionary<string, int>(StringComparer.Ordinal);
            public readonly List<(LambdaNode Lambda, string[] Reads, HashSet<string> Visible)> Lambdas =
                new List<(LambdaNode, string[], HashSet<string>)>();
            // The lambdas that can keep a copy of the region's variables, made when they are: see Settle.
            public readonly HashSet<LambdaNode> SafeLambdas = new HashSet<LambdaNode>(ReferenceEqualityComparer.Instance);

            public void Assign(string name) => Assigned[name] = Assigned.TryGetValue(name, out int n) ? n + 1 : 1;
        }

        /// <summary>The region's declarations, then which of its lambdas may keep a copy of its variables.</summary>
        private bool Declare(IReadOnlyList<MarkupNode> nodes, Lex root)
        {
            if (!Declarations(nodes, root)) return false;
            Region region = root.Region;
            // A lambda keeps the scope it was made in. In a region it gets a copy of the variables as they are then,
            // which is the same thing when each variable it reads is set once, before it, and never again: a loop's
            // body starts with fresh variables each time round, as a new scope would.
            foreach ((LambdaNode lambda, string[] reads, HashSet<string> visible) in region.Lambdas)
            {
                bool safe = reads.All(name => !region.Names.Contains(name)
                    || visible.Contains(name) && region.Assigned.TryGetValue(name, out int n) && n == 1);
                if (!safe) continue;
                foreach (LambdaNode inner in lambda.DescendantsAndSelf().OfType<LambdaNode>()) region.SafeLambdas.Add(inner);
            }
            return true;
        }

        private static void Vet(ExprNode node, Lex lex)
        {
            if (node == null) return;
            foreach (LambdaNode lambda in node.DescendantsAndSelf().OfType<LambdaNode>())
            {
                // A body of statements can set any variable, and what it reads isn't in the expression to be seen.
                if (lambda.DescendantsAndSelf().Any(n => n is AssignmentNode or FunctionBlockNode)) continue;
                string[] reads = lambda.DescendantsAndSelf()
                    .Select(n => n switch { VariableNode v => v.Name, IdentifierNode i => i.Name, _ => null })
                    .Where(n => n != null && lambda.Parameters.All(p => p.Name != n)).Distinct().ToArray();
                var visible = new HashSet<string>(StringComparer.Ordinal);
                for (Lex l = lex; l != null; l = l.Parent) visible.UnionWith(l.Slots.Keys);
                lex.Region.Lambdas.Add((lambda, reads, visible));
            }
        }

        private static void CountAssignments(ExprNode node, Region region)
        {
            foreach (AssignmentNode a in node.DescendantsAndSelf().OfType<AssignmentNode>())
            {
                if (a.Target is VariableNode or IdentifierNode) region.Assign(a.Name);
            }
        }

        private static bool UnsafeLambda(ExprNode node, Lex lex) =>
            node.DescendantsAndSelf().Any(n => n is LambdaNode l && !lex.Region.SafeLambdas.Contains(l));

        /// <summary>A block inside a region, and the slots of the names it declares.</summary>
        private sealed class Lex
        {
            public Lex(Region region, Lex parent)
            {
                Region = region;
                Parent = parent;
            }

            public readonly Region Region;
            public readonly Lex Parent;
            public readonly Dictionary<string, int> Slots = new Dictionary<string, int>(StringComparer.Ordinal);
            // The blocks inside this one, in the order Declarations met them, for the compile pass to take in turn.
            public readonly Dictionary<MarkupElement, Lex> Children = new Dictionary<MarkupElement, Lex>();

            public int Declare(string name)
            {
                if (Slots.TryGetValue(name, out int slot)) return slot;
                Region.Names.Add(name);
                return Slots[name] = Region.Count++;
            }

            public int[] Own => Slots.Values.ToArray();

            /// <summary>The slots a name can be in from this block, innermost first.</summary>
            public int[] Candidates(string name)
            {
                var found = new List<int>();
                for (Lex l = this; l != null; l = l.Parent)
                {
                    if (l.Slots.TryGetValue(name, out int slot)) found.Add(slot);
                }
                return found.ToArray();
            }

            public Lex Child(MarkupElement e) => Children.TryGetValue(e, out Lex child) ? child : null;
        }

        private static readonly HashSet<string> RegionStatements = new HashSet<string>(StringComparer.Ordinal)
        {
            "do", "let", "set", "if", "elif", "else", "while", "for", "break", "continue", "return", "echo",
        };

        /// <summary>
        /// Finds the names each block of the region declares, and whether the region can be one at all. A .kscript
        /// <c>x = 1</c> declares x in its block when nothing outside has it; <c>let</c> always does; a <c>for</c>
        /// declares its names in its body.
        /// </summary>
        private bool Declarations(IReadOnlyList<MarkupNode> nodes, Lex lex)
        {
            foreach (MarkupNode node in nodes)
            {
                if (node is not MarkupElement e) continue;
                ElementDefinition def;
                try
                {
                    def = it.ResolveElement(module, e);
                    if (def.Handler == null || def.Package is not CorePackage || !RegionStatements.Contains(e.Name)) return false;
                    it.NormaliseArguments(module, e, def.Info);
                }
                catch (Exception)
                {
                    return false;
                }

                switch (e.Name)
                {
                    case "do":
                    case "let" when e.GetAttribute("name") == null:
                    case "set" when e.GetAttribute("name") == null:
                    {
                        if (e.Name != "do" && (e.GetAttribute("type") != null || e.GetAttribute("const") != null)) return false;
                        DecodedText content = it.ContentOf(module, e);
                        if (content == null || content.Value.Trim().Length == 0) break;
                        ParseResult parsed = it.GetParse(module, content, Interpreter.ParseMode.Statements);
                        bool declare = e.Name == "let";
                        bool declareNew = e.Name == "do" && module.IsCode;
                        foreach (ExprNode statement in parsed.Nodes)
                        {
                            if (statement is CallNode { Callee: IdentifierNode }) return false;
                            Vet(statement, lex);
                            CountAssignments(statement, lex.Region);
                            if (statement is AssignmentNode { Target: VariableNode or IdentifierNode } assignment
                                && (declare || declareNew && assignment.Operator == "="))
                                lex.Declare(assignment.Name);
                        }
                        break;
                    }
                    case "let":
                    {
                        if (e.GetAttribute("type") != null || e.GetAttribute("const") != null) return false;
                        string declared = new ElementRun(it, module, e, def, null, null).VariableName("name");
                        lex.Region.Assign(declared);
                        lex.Declare(declared);
                        break;
                    }
                    case "set":
                        if (e.GetAttribute("type") != null) return false;
                        lex.Region.Assign(new ElementRun(it, module, e, def, null, null).VariableName("name"));
                        break;
                    case "return" when !PlainReturn(e):
                        return false;
                    case "return":
                        VetAttribute(e, "value", lex);
                        break;
                    case "if" or "elif" or "else" or "while":
                    {
                        var body = new Lex(lex.Region, lex);
                        lex.Children[e] = body;
                        if (!Declarations(e.Children, body)) return false;
                        break;
                    }
                    case "for":
                    {
                        var body = new Lex(lex.Region, lex);
                        lex.Children[e] = body;
                        string each = e.GetAttribute("each")?.ValueText;
                        if (each == null || e.GetAttribute("in") == null) return false;
                        VetAttribute(e, "in", lex);
                        foreach (string name in each.Split(',').Select(n => n.Trim().TrimStart('$')).Where(n => n.Length > 0))
                        {
                            lex.Region.Assign(name);
                            body.Declare(name);
                        }
                        string at = e.GetAttribute("at")?.ValueText?.Trim().TrimStart('$');
                        if (!string.IsNullOrEmpty(at))
                        {
                            lex.Region.Assign(at);
                            body.Declare(at);
                        }
                        if (ReadsLoop(e))
                        {
                            lex.Region.Assign("loop");
                            body.Declare("loop");
                        }
                        // An <echo> runs in a scope made from the slots, and its text may read .name of the item.
                        if (HasEcho(e)) body.Declare(DotMembers.LoopItemVariable);
                        if (!Declarations(e.Children, body)) return false;
                        break;
                    }
                }
            }
            return true;
        }

        private void VetAttribute(MarkupElement e, string name, Lex lex)
        {
            if (e.GetAttribute(name)?.Value is not { } text) return;
            try
            {
                Vet(it.GetParse(module, text, Interpreter.ParseMode.Expression).Root, lex);
            }
            catch (Exception)
            {
                // Not vetted: a lambda in it refuses the region, as before.
            }
        }

        private static bool HasEcho(MarkupElement e) => e.ChildElements.Any(c => c.Name == "echo" || HasEcho(c));

        // A return is plain unless it gives a component's template, style or source, which the interpreter builds.
        private static bool PlainReturn(MarkupElement e)
        {
            MarkupElement fn = e.Ancestors().FirstOrDefault(a => a.Name == "fn");
            DecodedText origin = e.GetAttribute("value")?.Value;
            return ComponentScript.HtmlBlock(fn, origin) is not { Error: null } && ComponentScript.StyleBlock(fn, origin) is not { Error: null }
                && ComponentScript.SourceBlock(fn, origin) is not { Error: null };
        }

        private bool ReadsLoop(MarkupElement e)
        {
            string text = module.Source?.Text;
            return text == null || e.Span.Start < 0 || e.Span.End > text.Length
                || text.AsSpan(e.Span.Start, e.Span.Length).Contains("loop".AsSpan(), StringComparison.Ordinal);
        }

        /// <summary>
        /// A scope holding what a region block sees, for the things that need one by name: an expression the compiler
        /// leaves to the interpreter, an &lt;echo&gt;, an error message that suggests a name. Only read, never kept.
        /// </summary>
        private static Scope Materialize(Env env, Lex lex)
        {
            if (lex == null) return env.Scope;
            Scope scope = env.Scope.Child();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var chain = new List<Lex>();
            for (Lex l = lex; l != null; l = l.Parent) chain.Add(l);
            // Outermost first, so an inner block's variable is declared over an outer one of the same name.
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                foreach (KeyValuePair<string, int> slot in chain[i].Slots)
                {
                    object value = env.Slots[slot.Value].Value;
                    if (value != Unset) scope.Declare(slot.Key, value);
                }
            }
            return scope;
        }

        private static void Reset(Cell[] slots, int[] own)
        {
            for (int i = 0; i < own.Length; i++) slots[own[i]].O = Unset;
        }

        #endregion

        #region Statements

        private Statement Interpreted(MarkupElement e, Lex lex)
        {
            if (lex == null) return (env, chain) => it.ExecuteElement(e, env.Scope, module, chain, signalled: true);
            return (env, chain) => it.ExecuteElement(e, Materialize(env, lex), module, chain, signalled: true);
        }

        private Statement CompileStatement(MarkupElement e, Lex lex)
        {
            ElementDefinition def;
            Statement compiled;
            try
            {
                def = it.ResolveElement(module, e);
                if (def.Handler == null || def.Package is not CorePackage) return Refuse(e, lex);
                it.NormaliseArguments(module, e, def.Info);
                compiled = e.Name switch
                {
                    "do" => Statements(e, lex, declare: false, declareNew: module.IsCode),
                    "let" => LetOrSet(e, def, lex, declare: true),
                    "set" => LetOrSet(e, def, lex, declare: false),
                    "if" => If(e, lex),
                    "elif" => Elif(e, lex),
                    "else" => Else(e, lex),
                    "while" => While(e, lex),
                    "for" => For(e, def, lex),
                    // One signal per statement, made once: a signal is an exception, and making one costs far more than the loop turn.
                    "break" => Leave(new BreakSignal { Module = module, Offset = e.Span.Start }),
                    "continue" => Leave(new ContinueSignal { Module = module, Offset = e.Span.Start }),
                    "return" => Return(e, lex),
                    _ => null,
                };
            }
            catch (Exception)
            {
                // Whatever is wrong with it, the interpreter reports it when the statement runs.
                return Refuse(e, lex);
            }
            return compiled == null ? Refuse(e, lex) : Guarded(e, compiled);
        }

        private static Statement Leave(ControlSignal signal) => (_, _) =>
        {
            Interpreter.Pending = signal;
            return null;
        };

        // Left to the interpreter. In a region only an <echo> may be: anything else could declare or keep variables.
        private Statement Refuse(MarkupElement e, Lex lex)
        {
            if (lex != null && e.Name != "echo") lex.Region.Refused = true;
            return Interpreted(e, lex);
        }

        /// <summary>The step count, and errors placed at the statement, as <see cref="Interpreter.ExecuteElement(MarkupElement, Scope, Module, bool?)"/> does.</summary>
        private Statement Guarded(MarkupElement e, Statement inner)
        {
            Interpreter interpreter = it;
            Module m = module;
            return (env, chain) =>
            {
                interpreter.Step();
                try
                {
                    return inner(env, chain);
                }
                catch (KScriptException ex)
                {
                    Interpreter.Pending = null;
                    throw interpreter.DebugThrown(Interpreter.Located(ex, m, e.Span.Start));
                }
                catch (ControlSignal)
                {
                    throw;
                }
                catch (OperationCanceledException) when (interpreter.Options.Cancellation.IsCancellationRequested)
                {
                    Interpreter.Pending = null;
                    throw Interpreter.Located(new KScriptException("The script was stopped.", ErrorTypes.Cancelled), m, e.Span.Start);
                }
                catch (Exception ex) when (Interpreter.Wrap(ex) is KScriptException wrapped)
                {
                    Interpreter.Pending = null;
                    throw interpreter.DebugThrown(Interpreter.Located(wrapped, m, e.Span.Start));
                }
            };
        }

        private ElementRun Run(MarkupElement e, Scope scope, bool? chain = null) =>
            new ElementRun(it, module, e, it.ResolveElement(module, e), scope, chain);

        /// <summary>An attribute as an expression; a bare attribute is true. Null when it isn't there.</summary>
        private Expr Attribute(MarkupElement e, string name, Lex lex)
        {
            MarkupAttribute a = e.GetAttribute(name);
            if (a == null) return null;
            if (a.Value == null) return _ => Boxes.True;
            return Text(a.Value, lex);
        }

        private Expr Text(DecodedText text, Lex lex)
        {
            ParseResult parsed = it.GetParse(module, text, Interpreter.ParseMode.Expression);
            return Compile(parsed.Root, new EvalContext(module, text), lex);
        }

        /// <summary>A nested block's statements, run in a child scope or, in a region, in the block's own slots.</summary>
        private Func<Env, ControlSignal> Body(MarkupElement e, Lex lex)
        {
            if (lex == null)
            {
                Func<Scope, ControlSignal> body = ScopeBody(e);
                return env => body(env.Scope.Child());
            }
            Lex inner = lex.Child(e) ?? throw new InvalidOperationException("A block the region didn't see.");
            Statement[] statements = e.Children.OfType<MarkupElement>().Select(child => CompileStatement(child, inner)).ToArray();
            int[] own = inner.Own;
            return env =>
            {
                Reset(env.Slots, own);
                return RunStatements(statements, env);
            };
        }

        // <do>, and <let>/<set> without a name: assignment statements and calls.
        private Statement Statements(MarkupElement e, Lex lex, bool declare, bool declareNew)
        {
            DecodedText content = it.ContentOf(module, e);
            if (content == null || content.Value.Trim().Length == 0)
            {
                // <let>/<set> with neither: the interpreter's error.
                return e.Name == "do" ? (_, _) => null : null;
            }
            ParseResult parsed = it.GetParse(module, content, Interpreter.ParseMode.Statements);
            var ctx = new EvalContext(module, content);
            var steps = new List<Action<Env>>();
            foreach (ExprNode node in parsed.Nodes)
            {
                if (node is AssignmentNode assignment) steps.Add(Assignment(assignment, ctx, lex, declare, declareNew));
                // locale(set: 'fr'): a call that may name a statement, which depends on the scope.
                else if (node is CallNode { Callee: IdentifierNode }) return null;
                else
                {
                    Expr expr = Compile(node, ctx, lex);
                    steps.Add(env => expr(env));
                }
            }
            Action<Env>[] all = steps.ToArray();
            if (all.Length == 1)
            {
                Action<Env> only = all[0];
                return (env, _) => { only(env); return null; };
            }
            return (env, _) =>
            {
                foreach (Action<Env> step in all) step(env);
                return null;
            };
        }

        private Action<Env> Assignment(AssignmentNode node, EvalContext ctx, Lex lex, bool declare, bool declareNew)
        {
            Interpreter interpreter = it;
            Expr value = Compile(node.Value, ctx, lex);
            ExprNode target = node.Target;
            string name = node.Name;
            string op = node.Operator;
            string binary = op.Length == 2 && op[1] == '=' && op[0] != '?' ? op.Substring(0, 1) : null;
            bool plainTarget = target is VariableNode or IdentifierNode;
            bool mayDeclare = declareNew && op == "=" && plainTarget;

            if (plainTarget && lex != null) return RegionAssignment(node, ctx, lex, value, declare, mayDeclare, binary);

            if (plainTarget)
            {
                return env =>
                {
                    Scope scope = env.Scope;
                    bool d = declare || (mayDeclare && !scope.Has(name));
                    object v = value(env);
                    if (d)
                    {
                        try
                        {
                            scope.Declare(name, v);
                        }
                        catch (KScriptException ex) when (ex.Offset == null && !ex.HasLocation)
                        {
                            ex.Offset = ctx.ToSource(Interpreter.PointAt(target, null, ctx.Origin?.Value));
                            ex.OffsetModule = ctx.Module;
                            throw;
                        }
                        return;
                    }
                    if (op == "=")
                    {
                        if (!scope.TryAssignPlain(name, v)) interpreter.AssignValue(node, v, scope, ctx, false);
                        return;
                    }
                    if (scope.TryGet(name, out object current))
                    {
                        object combined = binary != null && current is double x && v is double y
                            && Interpreter.PlainNumbers(binary, x, y) is object plain ? plain : interpreter.Combine(current, op, v, node, ctx);
                        if (scope.TryAssignPlain(name, combined)) return;
                    }
                    interpreter.AssignValue(node, v, scope, ctx, false);
                };
            }

            ExprNode root = Root(target);
            if (target is IndexNode or MemberNode && root is VariableNode or IdentifierNode && !(root is IdentifierNode { Name: "this", Span.Length: 0 }))
            {
                Expr container = Compile(Interpreter.AssignedThrough(target is IndexNode i ? i.Target : ((MemberNode)target).Target), ctx, lex);
                Expr key = target is IndexNode index ? Compile(index.Index, ctx, lex) : null;
                // A variable of the region is never const.
                bool local = lex != null && lex.Candidates(name).Length > 0;
                // $scores[0] = ... on a list declared int[]: a variable of the region has no declared type.
                string typedItems = !local && target is IndexNode { Target: VariableNode or IdentifierNode } ? name : null;
                return env => AssignThrough(env, value(env), node, target, container, key, local, typedItems, ctx, lex);
            }

            if (lex != null) lex.Region.Refused = true;
            return env => interpreter.AssignValue(node, value(env), env.Scope, ctx, declare);
        }

        /// <summary>$list[i] = v, $map.name = v: the container and key worked out, then set as the interpreter would.</summary>
        private void AssignThrough(Env env, object v, AssignmentNode node, ExprNode target, Expr container, Expr key, bool local, string typedItems,
            EvalContext ctx, Lex lex)
        {
            if (!local && env.Scope.IsConst(node.Name))
            {
                it.AssignValue(node, v, Materialize(env, lex), ctx, false);
                return;
            }
            try
            {
                object c = Values.Unwrap(container(env));
                if (key == null)
                {
                    SetMember(node, (MemberNode)target, c, v, env.Scope, ctx);
                    return;
                }
                object k = key(env);
                // The usual case, an item of a list that is already there.
                if (c is List<object> list && k is double d && node.Operator == "=" && typedItems == null)
                {
                    int i = (int)d;
                    if (i == d && i >= 0 && i < list.Count)
                    {
                        list[i] = v;
                        return;
                    }
                }
                SetIndex(node, (IndexNode)target, c, k, v, env.Scope, ctx, typedItems);
            }
            catch (KScriptException ex) when (ex.Offset == null && !ex.HasLocation)
            {
                // As the interpreter's statement does: an error without a place points at the assignment.
                ex.Offset = ctx.ToSource(Interpreter.PointAt(node, ex, ctx.Origin?.Value));
                ex.OffsetModule = ctx.Module;
                throw;
            }
        }

        // x = v, x += v in a region: the innermost block that has x, else the scope the region started in, else (for a
        // declaring assignment) a new variable in this block, which is where the interpreter's scopes would put it.
        private Action<Env> RegionAssignment(AssignmentNode node, EvalContext ctx, Lex lex, Expr value, bool declare, bool mayDeclare, string binary)
        {
            Interpreter interpreter = it;
            string name = node.Name;
            string op = node.Operator;
            int[] candidates = lex.Candidates(name);
            int own = lex.Slots.TryGetValue(name, out int slot) ? slot : -1;

            if (declare)
            {
                return env => env.Slots[own].O = value(env);
            }

            return env =>
            {
                object v = value(env);
                Cell[] slots = env.Slots;
                foreach (int c in candidates)
                {
                    object current = slots[c].Value;
                    if (current == Unset) continue;
                    slots[c].O = op == "=" ? v : Combined(current, v, binary, node, ctx);
                    return;
                }
                AssignOutside(env, v, node, ctx, lex, mayDeclare, own, binary);
            };
        }

        /// <summary>x op= v once x's current value is known: plain numbers here, anything else as the interpreter does.</summary>
        private object Combined(object current, object v, string binary, AssignmentNode node, EvalContext ctx) =>
            binary != null && current is double x && v is double y && Interpreter.PlainNumbers(binary, x, y) is object plain
                ? plain : it.Combine(current, node.Operator, v, node, ctx);

        /// <summary>x = v in a region when no block of it holds x: a new variable of this block, or the scope's.</summary>
        private void AssignOutside(Env env, object v, AssignmentNode node, EvalContext ctx, Lex lex, bool mayDeclare, int own, string binary)
        {
            string name = node.Name;
            Scope scope = env.Scope;
            if (mayDeclare && own >= 0 && !scope.Has(name))
            {
                env.Slots[own].O = v;
                return;
            }
            if (node.Operator == "=")
            {
                if (!scope.TryAssignPlain(name, v)) it.AssignValue(node, v, Materialize(env, lex), ctx, false);
                return;
            }
            if (scope.TryGet(name, out object outer))
            {
                object combined = Combined(outer, v, binary, node, ctx);
                if (scope.TryAssignPlain(name, combined)) return;
            }
            it.AssignValue(node, v, Materialize(env, lex), ctx, false);
        }

        /// <summary>
        /// x = v when no block of the region holds x. True when x is new and belongs to this block, which the caller
        /// then sets; otherwise the scope's variable is set here.
        /// </summary>
        private bool AssignOutsideOrDeclare(Env env, object v, AssignmentNode node, EvalContext ctx, Lex lex, bool mayDeclare, string binary)
        {
            if (mayDeclare && !env.Scope.Has(node.Name)) return true;
            AssignOutside(env, v, node, ctx, lex, false, -1, binary);
            return false;
        }

        private static ExprNode Root(ExprNode node)
        {
            while (node is MemberNode or IndexNode) node = node is MemberNode m ? m.Target : ((IndexNode)node).Target;
            return node;
        }

        // The list and map cases of Interpreter.AssignValue, with the container and key worked out already.
        private void SetIndex(AssignmentNode node, IndexNode index, object container, object key, object value, Scope scope, EvalContext ctx, string typedItems)
        {
            key = Values.Unwrap(key);
            switch (container)
            {
                case List<object> list:
                {
                    int i = key is double d && d == Math.Floor(d) && d > int.MinValue && d < int.MaxValue ? (int)d : Values.ToInt(key, "A list index");
                    if (i < 0) i += list.Count;
                    if (i == list.Count && node.Operator == "=")
                    {
                        list.Add(typedItems == null ? value : it.KeepItemType(typedItems, value, scope, ctx.Module));
                        return;
                    }
                    if (i < 0 || i >= list.Count)
                        throw it.Fail(index, ctx, $"Index {Values.ToStr(key)} is outside the list (it has {list.Count} items).", ErrorTypes.Index);
                    if (node.Operator != "=")
                    {
                        string op = node.Operator;
                        value = list[i] is double x && value is double y && op.Length == 2 && op[1] == '=' && op[0] != '?'
                            && Interpreter.PlainNumbers(op.Substring(0, 1), x, y) is object plain
                            ? plain : it.Combine(list[i], op, value, node, ctx);
                    }
                    list[i] = typedItems == null ? value : it.KeepItemType(typedItems, value, scope, ctx.Module);
                    return;
                }
                case Dictionary<string, object> map:
                {
                    string k = Values.ToStr(key);
                    it.GuardPrivate(map, k, method: false, scope, index, ctx);
                    if (node.Operator != "=") value = it.Combine(map.TryGetValue(k, out object cur) ? cur : null, node.Operator, value, node, ctx);
                    it.SetKey(map, k, value, index, ctx);
                    return;
                }
            }
            throw it.Fail(index, ctx, $"Only list items and map keys can be set, but {it.ReadSourceOf(index.Target, ctx)} is {Values.Describe(container)}.", ErrorTypes.Type);
        }

        // The member case of Interpreter.AssignValue.
        private void SetMember(AssignmentNode node, MemberNode member, object container, object value, Scope scope, EvalContext ctx)
        {
            if (container is not Dictionary<string, object> map)
                throw it.Fail(member, ctx, $"Only map fields can be set, but {it.ReadSourceOf(member.Target, ctx)} is {Values.Describe(container)}.", ErrorTypes.Type);
            it.GuardPrivate(map, member.Name, method: false, scope, member, ctx);
            if (node.Operator != "=") value = it.Combine(map.TryGetValue(member.Name, out object cur) ? cur : null, node.Operator, value, node, ctx);
            it.SetKey(map, member.Name, value, member, ctx);
        }

        // <let name="x" value="..."/>, <set name="x" op="+=" value="..."/>. A type or const goes to the interpreter.
        private Statement LetOrSet(MarkupElement e, ElementDefinition def, Lex lex, bool declare)
        {
            if (e.GetAttribute("name") == null) return Statements(e, lex, declare, declareNew: false);
            if (e.GetAttribute("type") != null || e.GetAttribute("const") != null) return null;
            string name = new ElementRun(it, module, e, def, null, null).VariableName("name");
            string op = e.GetAttribute("op")?.ValueText?.Trim();
            if (op != null && op.Contains('{')) return null;
            bool hasValue = e.GetAttribute("value") != null;
            Expr value;
            if (hasValue) value = Attribute(e, "value", lex);
            else
            {
                DecodedText content = it.ContentOf(module, e);
                value = content == null || content.Value.Trim().Length == 0 ? _ => null : Text(content, lex);
            }
            bool update = op != null && op != "=";
            string binary = update && op.Length == 2 && op[1] == '=' && op[0] != '?' ? op.Substring(0, 1) : null;
            Interpreter interpreter = it;
            int[] candidates = lex?.Candidates(name) ?? Array.Empty<int>();
            int own = lex != null && lex.Slots.TryGetValue(name, out int slot) ? slot : -1;

            return (env, chain) =>
            {
                object v = value(env);
                if (declare && own >= 0)
                {
                    env.Slots[own].O = v;
                    return null;
                }
                // In a region, a variable of one of its blocks.
                foreach (int c in candidates)
                {
                    object held = env.Slots[c].Value;
                    if (held == Unset) continue;
                    if (update)
                    {
                        v = binary != null && held is double hx && v is double hy && Interpreter.PlainNumbers(binary, hx, hy) is object p
                            ? p : interpreter.Combine(held, op, v);
                    }
                    env.Slots[c].O = v;
                    return null;
                }
                Scope scope = env.Scope;
                if (update)
                {
                    if (!scope.TryGet(name, out object current))
                        throw Run(e, Materialize(env, lex), chain).Error($"${name} is not defined, so op=\"{op}\" can't update it.", "name", ErrorTypes.Name);
                    v = binary != null && current is double x && v is double y && Interpreter.PlainNumbers(binary, x, y) is object plain
                        ? plain : interpreter.Combine(current, op, v);
                }
                if (!declare && scope.TryAssignPlain(name, v)) return null;
                if (!declare)
                {
                    try
                    {
                        v = interpreter.KeepDeclaredType(name, v, scope, module);
                    }
                    catch (KScriptException ex) when (hasValue && !update)
                    {
                        throw Run(e, scope, chain).At(ex, "value");
                    }
                }
                try
                {
                    if (declare) scope.Declare(name, v, false, null);
                    else (lex == null ? scope : Materialize(env, lex)).Assign(name, v);
                }
                catch (KScriptException ex)
                {
                    throw Run(e, scope, chain).At(ex, "name");
                }
                return null;
            };
        }

        private Statement If(MarkupElement e, Lex lex)
        {
            Expr test = Attribute(e, "test", lex);
            if (test == null) return null;
            Func<Env, ControlSignal> body = Body(e, lex);
            return (env, _) =>
            {
                bool ok = Values.Truthy(test(env));
                if (ok && body(env) is ControlSignal signal) Interpreter.Pending = signal;
                return ok;
            };
        }

        private Statement Elif(MarkupElement e, Lex lex)
        {
            Expr test = Attribute(e, "test", lex);
            if (test == null) return null;
            Func<Env, ControlSignal> body = Body(e, lex);
            Statement misplaced = Interpreted(e, lex);
            return (env, chain) =>
            {
                if (chain == null) return misplaced(env, chain);
                if (chain == true) return true;
                bool ok = Values.Truthy(test(env));
                if (ok && body(env) is ControlSignal signal) Interpreter.Pending = signal;
                return ok;
            };
        }

        private Statement Else(MarkupElement e, Lex lex)
        {
            Func<Env, ControlSignal> body = Body(e, lex);
            Statement misplaced = Interpreted(e, lex);
            return (env, chain) =>
            {
                if (chain == null) return misplaced(env, chain);
                if (chain == false && body(env) is ControlSignal signal) Interpreter.Pending = signal;
                return null;
            };
        }

        private Statement While(MarkupElement e, Lex lex)
        {
            Expr test = Attribute(e, "test", lex);
            if (test == null) return null;
            Func<Env, ControlSignal> body = Body(e, lex);
            Interpreter interpreter = it;
            return (env, _) =>
            {
                while (true)
                {
                    interpreter.Step();
                    if (!Values.Truthy(test(env))) break;
                    ControlSignal signal;
                    try
                    {
                        signal = body(env);
                    }
                    catch (BreakSignal) { break; }
                    catch (ContinueSignal) { continue; }
                    if (signal is BreakSignal) break;
                    if (signal is ContinueSignal) continue;
                    if (signal != null)
                    {
                        Interpreter.Pending = signal;
                        break;
                    }
                }
                return null;
            };
        }

        private Statement For(MarkupElement e, ElementDefinition def, Lex lex)
        {
            if (e.GetAttribute("each") == null || e.GetAttribute("in") == null) return null;
            Expr source = LoopSource(e, lex);
            // The names, checked once when they pass: the checks depend on nothing but the element.
            CorePackage.LoopNaming naming;
            try
            {
                naming = CorePackage.ForNames(new ElementRun(it, module, e, def, null, null));
            }
            catch (KScriptException)
            {
                naming = null;
            }
            if (lex == null)
            {
                Func<Scope, ControlSignal> body = ScopeBody(e);
                bool declareLoop = ReadsLoop(e);
                return (env, chain) =>
                {
                    var run = new ElementRun(it, module, e, def, env.Scope, chain);
                    return naming != null
                        ? CorePackage.ForLoop(run, naming, () => source(env), body, declareLoop)
                        : CorePackage.ForLoop(run, () => source(env), body, declareLoop);
                };
            }

            Lex inner = lex.Child(e) ?? throw new InvalidOperationException("A loop the region didn't see.");
            Statement[] statements = e.Children.OfType<MarkupElement>().Select(child => CompileStatement(child, inner)).ToArray();
            int[] own = inner.Own;
            string[] names = e.GetAttribute("each").ValueText.Split(',').Select(n => n.Trim().TrimStart('$')).Where(n => n.Length > 0).ToArray();
            int first = names.Length > 0 ? inner.Slots[names[0]] : -1;
            int second = names.Length > 1 ? inner.Slots[names[1]] : -1;
            string at = e.GetAttribute("at")?.ValueText?.Trim().TrimStart('$');
            int atSlot = !string.IsNullOrEmpty(at) && inner.Slots.TryGetValue(at, out int a) ? a : -1;
            int loopSlot = inner.Slots.TryGetValue("loop", out int l) ? l : -1;
            int itemSlot = inner.Slots.TryGetValue(DotMembers.LoopItemVariable, out int li) ? li : -1;
            int[] outerItems = lex.Candidates(DotMembers.LoopItemVariable);
            Interpreter interpreter = it;
            return (env, chain) =>
            {
                IReadOnlyList<object> items;
                object[] keys = null;
                int count = names.Length;
                object walked = naming != null ? source(env) : null;
                if (walked?.GetType() == typeof(List<object>))
                {
                    // A list is copied here: the loop walks it as it was, whatever the body then does to it.
                    items = ((List<object>)walked).ToArray();
                }
                else
                {
                    // The names, what to loop over and its items, with the interpreter's errors.
                    var run = new ElementRun(interpreter, module, e, def, Materialize(env, lex), chain);
                    (items, keys, count) = CorePackage.ForItems(run, naming != null ? () => walked : () => source(env));
                }
                Cell[] slots = env.Slots;
                for (int i = 0; i < items.Count; i++)
                {
                    Reset(slots, own);
                    if (count == 2)
                    {
                        slots[first].O = keys != null ? keys[i] : Boxes.Of((double)i);
                        slots[second].O = items[i];
                    }
                    else
                    {
                        slots[first].O = items[i];
                    }
                    if (atSlot >= 0) slots[atSlot].O = Boxes.Of((double)i);
                    if (itemSlot >= 0)
                    {
                        object outer = outerItems.Select(c => slots[c].Value).FirstOrDefault(o => o != Unset);
                        if (outer == null) env.Scope.TryGet(DotMembers.LoopItemVariable, out outer);
                        slots[itemSlot].O = new DotMembers.LoopItem(items[i], outer as DotMembers.LoopItem);
                    }
                    if (loopSlot >= 0)
                    {
                        slots[loopSlot].O = new Dictionary<string, object>
                        {
                            ["index"] = (double)i,
                            ["first"] = i == 0,
                            ["last"] = i == items.Count - 1,
                            ["count"] = (double)items.Count,
                        };
                    }
                    ControlSignal signal;
                    try
                    {
                        signal = RunStatements(statements, env);
                    }
                    catch (BreakSignal) { break; }
                    catch (ContinueSignal) { continue; }
                    if (signal is BreakSignal) break;
                    if (signal is ContinueSignal) continue;
                    if (signal != null)
                    {
                        Interpreter.Pending = signal;
                        break;
                    }
                }
                return items.Count > 0;
            };
        }

        /// <summary>What a loop walks. For a range (<c>0..$n</c>) its numbers are made as the loop reaches them.</summary>
        private Expr LoopSource(MarkupElement e, Lex lex)
        {
            MarkupAttribute a = e.GetAttribute("in");
            if (a.Value == null || it.GetParse(module, a.Value, Interpreter.ParseMode.Expression).Root is not RangeNode { Start: not null, End: not null } range)
                return Attribute(e, "in", lex);
            var ctx = new EvalContext(module, a.Value);
            Expr from = Compile(range.Start, ctx, lex), to = Compile(range.End, ctx, lex);
            Expr by = range.Step != null ? Compile(range.Step, ctx, lex) : null;
            Interpreter interpreter = it;
            return env => interpreter.LoopRange(range, from(env), to(env), by?.Invoke(env), ctx);
        }

        private Statement Return(MarkupElement e, Lex lex)
        {
            if (!PlainReturn(e)) return null;
            // So the interpreter takes it as plain too, should it run this return.
            CorePackage.PlainReturns.AddOrUpdate(e, null);
            Expr value = Attribute(e, "value", lex) ?? (_ => null);
            return (env, _) =>
            {
                Interpreter.Pending = new ReturnSignal(value(env));
                return null;
            };
        }

        #endregion

        #region Expressions

        /// <summary>An expression, compiled where its meaning is plain, else evaluated by the interpreter.</summary>
        private Expr Compile(ExprNode node, EvalContext ctx, Lex lex)
        {
            // A lambda keeps the scope it was made in, so a region's variables would have to be in one.
            if (lex != null && node is LambdaNode && !lex.Region.SafeLambdas.Contains(node)) lex.Region.Refused = true;
            Expr core;
            try
            {
                core = CompileCore(node, ctx, lex);
            }
            catch (Exception)
            {
                core = null;
            }
            Interpreter interpreter = it;
            if (core == null)
            {
                if (lex != null && UnsafeLambda(node, lex)) lex.Region.Refused = true;
                if (lex == null) return env => interpreter.Evaluate(node, env.Scope, ctx);
                return env => interpreter.Evaluate(node, Materialize(env, lex), ctx);
            }
            // Each compiled node puts its own errors in place (see Place), around the work that can fail.
            return core;
        }

        // As Interpreter.Evaluate: an error that has no place yet is put at the innermost expression it came from.
        private static bool NeedsPlace(Exception ex) =>
            ex is KScriptException k ? k.Offset == null && !k.HasLocation
            : ex is not ControlSignal && Interpreter.Wrap(ex) != null;

        private static Exception Place(Exception ex, ExprNode node, EvalContext ctx)
        {
            if (ex is KScriptException k)
            {
                k.Offset = ctx.ToSource(Interpreter.PointAt(node, k, ctx.Origin?.Value));
                k.OffsetModule = ctx.Module;
                return k;
            }
            KScriptException wrapped = Interpreter.Wrap(ex);
            wrapped.Offset = ctx.ToSource(Interpreter.PointAt(node, null, ctx.Origin?.Value));
            wrapped.OffsetModule = ctx.Module;
            return wrapped;
        }

        /// <summary>A variable no block of the region holds: the scope's, else the interpreter's answer (a type's name, an error).</summary>
        private Expr OuterVariable(VariableNode v, EvalContext ctx, Lex lex)
        {
            Interpreter interpreter = it;
            // Interned, as a function's parameters are, so the scope finds it by reference.
            string name = string.Intern(v.Name);
            // A number is never a declared type, and is the usual value: asked first, as the interface test is slow for it.
            return env => env.Scope.TryGet(name, out object value) && (value is double || value is not IDeclaredType) ? value : interpreter.Evaluate(v, Materialize(env, lex), ctx);
        }

        private Expr Variable(VariableNode v, EvalContext ctx, Lex lex)
        {
            Interpreter interpreter = it;
            string name = v.Name;
            if (lex == null)
                return env => env.Scope.TryGet(name, out object value) && value is not IDeclaredType ? value : interpreter.Evaluate(v, env.Scope, ctx);
            int[] candidates = lex.Candidates(name);
            Expr outer = OuterVariable(v, ctx, lex);
            switch (candidates.Length)
            {
                case 0:
                    return outer;
                case 1:
                {
                    int c = candidates[0];
                    return env => env.Slots[c].Value is var value && value != Unset ? value : outer(env);
                }
                default:
                    return env =>
                    {
                        foreach (int c in candidates)
                        {
                            object value = env.Slots[c].Value;
                            if (value != Unset) return value;
                        }
                        return outer(env);
                    };
            }
        }

        private Expr CompileCore(ExprNode node, EvalContext ctx, Lex lex)
        {
            Interpreter interpreter = it;
            if (node is BinaryNode or MemberNode && Interpreter.MayBeCompound(node)) return null;
            switch (node)
            {
                case LiteralNode { FenceTag: not null }:
                    return null;

                case LiteralNode lit:
                    switch (lit.Kind)
                    {
                        case LiteralKind.Number:
                        {
                            object n = lit.Memo ??= WholeNumbers.TryParseBig(lit.Value, out object big) ? big
                                : double.Parse(lit.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
                            return _ => n;
                        }
                        case LiteralKind.String when lit.Template == null:
                        {
                            string s = lit.Value;
                            return _ => s;
                        }
                        case LiteralKind.Bool:
                        {
                            object b = Boxes.Of(lit.Value == "true");
                            return _ => b;
                        }
                        case LiteralKind.Null:
                            return _ => null;
                    }
                    return null;

                case VariableNode v:
                    return Variable(v, ctx, lex);

                case ListNode list when list.Items.All(i => i is not IdentifierNode):
                {
                    Expr[] items = list.Items.Select(i => Compile(i, ctx, lex)).ToArray();
                    return env =>
                    {
                        var result = new List<object>(items.Length);
                        foreach (Expr item in items) result.Add(item(env));
                        return result;
                    };
                }

                case MapNode map:
                {
                    string[] keys = map.Entries.Select(entry => entry.Key).ToArray();
                    Expr[] values = map.Entries.Select(entry => Compile(entry.Value, ctx, lex)).ToArray();
                    return env =>
                    {
                        var dict = new Dictionary<string, object>();
                        for (int i = 0; i < keys.Length; i++) dict[keys[i]] = values[i](env);
                        return dict;
                    };
                }

                case MemberNode member:
                {
                    Expr target = Compile(member.Target, ctx, lex);
                    string name = member.Name;
                    return env =>
                    {
                        object t = target(env);
                        if (t != null && t.GetType() == typeof(Dictionary<string, object>))
                            return ((Dictionary<string, object>)t).TryGetValue(name, out object found) ? found : null;
                        return MemberSlow(t, env, member, ctx);
                    };
                }

                case IndexNode index:
                {
                    Expr target = Compile(index.Target, ctx, lex);
                    Expr key = Compile(index.Index, ctx, lex);
                    return env => ReadIndex(target(env), key(env), index, ctx, env);
                }

                case MethodCallNode method:
                {
                    Expr target = Compile(method.Target, ctx, lex);
                    string name = method.Name;
                    Expr[] args = PlainArguments(method.Arguments, name, ctx, lex);
                    if (args == null)
                    {
                        return env =>
                        {
                            object t = target(env);
                            try
                            {
                                Scope scope = Materialize(env, lex);
                                (List<object> a, Dictionary<string, object> named) = interpreter.EvaluateArguments(method.Arguments, scope, ctx, name);
                                return interpreter.InvokeMethod(t, name, a, named, scope, ctx, method);
                            }
                            catch (Exception ex) when (NeedsPlace(ex))
                            {
                                throw Place(ex, method, ctx);
                            }
                        };
                    }
                    int core = Interpreter.CoreMethodCode(name, args.Length);
                    return env =>
                    {
                        object t = target(env);
                        var a = new List<object>(args.Length);
                        foreach (Expr arg in args) a.Add(arg(env));
                        // ->count(), ->has(key), ->to_string() of a plain value, without binding (see CoreMethod).
                        if (core != 0 && interpreter.CoreMethod(t, core, a.Count > 0 ? a[0] : null, ctx.Module) is var found && found != Interpreter.NotCore)
                            return found;
                        try
                        {
                            return interpreter.InvokeMethod(t, name, a, null, env.Scope, ctx, method);
                        }
                        catch (Exception ex) when (NeedsPlace(ex))
                        {
                            throw Place(ex, method, ctx);
                        }
                    };
                }

                case CommandCallNode { ArgumentList: not null } command:
                {
                    string name = command.Name;
                    Expr[] args = PlainArguments(command.Arguments, name, ctx, lex);
                    var site = new CallSite(command, command.Arguments, ctx);
                    // @f(...) where f is one of the region's variables (a function kept in it) is found by name.
                    bool local = lex != null && lex.Region.Names.Contains(name);
                    if (args == null || local)
                    {
                        return env =>
                        {
                            try
                            {
                                Scope scope = Materialize(env, lex);
                                (List<object> a, Dictionary<string, object> named) = interpreter.EvaluateArguments(command.Arguments, scope, ctx, name);
                                return interpreter.CallCommand(name, a, named, scope, ctx, command, site);
                            }
                            catch (Exception ex) when (NeedsPlace(ex))
                            {
                                throw Place(ex, command, ctx);
                            }
                        };
                    }
                    return env =>
                    {
                        var a = new List<object>(args.Length);
                        foreach (Expr arg in args) a.Add(arg(env));
                        try
                        {
                            return interpreter.CallResolvedPlain(interpreter.ResolveCallable(name, env.Scope, ctx, command), name, a, env.Scope, ctx, command, site);
                        }
                        catch (Exception ex) when (NeedsPlace(ex))
                        {
                            throw Place(ex, command, ctx);
                        }
                    };
                }

                case UnaryNode unary:
                {
                    Expr operand = Compile(unary.Operand, ctx, lex);
                    switch (unary.Operator)
                    {
                        case "not":
                            return env => Boxes.Of(!Values.Truthy(Values.Unwrap(operand(env))));
                        case "-":
                            return env =>
                            {
                                object o = Values.Unwrap(operand(env));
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
                            };
                    }
                    return null;
                }

                case BinaryNode binary:
                    return Binary(binary, ctx, lex);

                case ChainNode chain:
                {
                    Expr[] operands = chain.Operands.Select(o => Compile(o, ctx, lex)).ToArray();
                    return env =>
                    {
                        object left = operands[0](env);
                        for (int i = 0; i < chain.Links.Count; i++)
                        {
                            object right = operands[i + 1](env);
                            object holds;
                            try
                            {
                                holds = interpreter.Binary(chain.Links[i].Operator, left, right, chain.Links[i], ctx);
                            }
                            catch (Exception ex) when (NeedsPlace(ex))
                            {
                                throw Place(ex, chain, ctx);
                            }
                            if (!Values.Truthy(holds)) return Boxes.False;
                            left = right;
                        }
                        return Boxes.True;
                    };
                }

                case ConditionalNode conditional:
                {
                    Expr test = Compile(conditional.Condition, ctx, lex);
                    Expr yes = Compile(conditional.WhenTrue, ctx, lex);
                    Expr no = Compile(conditional.WhenFalse, ctx, lex);
                    return env => Values.Truthy(test(env)) ? yes(env) : no(env);
                }
            }
            return null;
        }

        /// <summary>$list[i], $map['key']: an item of a list by number here, anything else as the interpreter reads it.</summary>
        /// <summary>$x.name for anything but a plain map.</summary>
        private object MemberSlow(object t, Env env, MemberNode member, EvalContext ctx)
        {
            string name = member.Name;
            try
            {
                if (t == null)
                {
                    if (member.NullSafe) return null;
                    throw it.Fail(member, ctx, Interpreter.NullFieldMessage(name, Interpreter.SourceOf(member.Target, ctx)), ErrorTypes.Null);
                }
                it.GuardPrivate(t, name, method: false, env.Scope, member, ctx);
                if (t is RefinedValue placed && Neighbours.IsName(name)) it.GuardNeighbour(placed, member, env.Scope, ctx);
                if (t is EnumType words && !words.ContainsKey(name) && name.Length > 0)
                    throw it.Fail(member, ctx, EnumType.NoMember(words.Name, name, words.Keys.ToList()), ErrorTypes.Name);
                return it.GetMember(t, name, member, ctx);
            }
            catch (Exception ex) when (NeedsPlace(ex))
            {
                throw Place(ex, member, ctx);
            }
        }

        private object ReadIndex(object t, object k, IndexNode index, EvalContext ctx, Env env)
        {
            if (t is List<object> list && k is double d)
            {
                int i = (int)d;
                if (i == d)
                {
                    if (i < 0) i += list.Count;
                    return i >= 0 && i < list.Count ? list[i] : null;
                }
            }
            try
            {
                if (k is string field) it.GuardPrivate(t, field, method: false, env.Scope, index, ctx);
                return it.GetIndex(t, k, index, ctx);
            }
            catch (Exception ex) when (NeedsPlace(ex))
            {
                throw Place(ex, index, ctx);
            }
        }

        /// <summary>a op b for anything but two plain numbers, as the interpreter works it out.</summary>
        private object BinarySlow(string op, object a, object b, BinaryNode bin, EvalContext ctx)
        {
            try
            {
                return it.Binary(op, a, b, bin, ctx);
            }
            catch (Exception ex) when (NeedsPlace(ex))
            {
                throw Place(ex, bin, ctx);
            }
        }

        private Expr Binary(BinaryNode bin, EvalContext ctx, Lex lex)
        {
            Interpreter interpreter = it;
            string op = bin.Operator;
            switch (op)
            {
                case "and":
                {
                    Expr l = Compile(bin.Left, ctx, lex), r = Compile(bin.Right, ctx, lex);
                    return env => Boxes.Of(Values.Truthy(l(env)) && Values.Truthy(r(env)));
                }
                case "or":
                {
                    Expr l = Compile(bin.Left, ctx, lex), r = Compile(bin.Right, ctx, lex);
                    return env => Boxes.Of(Values.Truthy(l(env)) || Values.Truthy(r(env)));
                }
                case "??" or ".":
                    return null;
            }
            // $user.handle == @kyle: whether @kyle is a handle depends on the scope, so the interpreter decides.
            if (op is "==" or "!=" or "===" or "!==" && (bin.Left is CommandCallNode { ArgumentList: null } || bin.Right is CommandCallNode { ArgumentList: null }))
                return null;
            Expr left = Compile(bin.Left, ctx, lex), right = Compile(bin.Right, ctx, lex);
            return env =>
            {
                object a = left(env);
                object b = right(env);
                if (a is double x && b is double y && Interpreter.PlainNumbers(op, x, y) is object plain) return plain;
                return BinarySlow(op, a, b, bin, ctx);
            };
        }

        /// <summary>
        /// Arguments that are only positional values with nothing a parameter could read differently (bare words,
        /// .name, @handles, text kept as written); null for any other call, which the interpreter's binder handles.
        /// </summary>
        private Expr[] PlainArguments(IReadOnlyList<ArgumentNode> arguments, string callName, EvalContext ctx, Lex lex)
        {
            if (lex != null && arguments.Any(a => a.Value != null && UnsafeLambda(a.Value, lex))) lex.Region.Refused = true;
            var result = new Expr[arguments.Count];
            for (int i = 0; i < arguments.Count; i++)
            {
                ArgumentNode a = arguments[i];
                if (a.Name != null || a.Flag || a.Value == null) return null;
                if (Interpreter.TextAsWritten(a.Value, callName) != null) return null;
                bool plain = a.Value.DescendantsAndSelf().All(n => n is not (IdentifierNode or LambdaNode or ErrorNode
                    or CommandCallNode { ArgumentList: null } or BinaryNode { Operator: "." } or MemberNode { DottedName: not null }));
                if (!plain) return null;
                result[i] = Compile(a.Value, ctx, lex);
            }
            return result;
        }

        #endregion
    }
}

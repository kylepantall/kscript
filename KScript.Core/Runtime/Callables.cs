using KScript.Metadata;
using KScript.Syntax.Text;
using KScript.Syntax;
using KScript.Syntax.Markup;

namespace KScript.Runtime
{
    /// <summary>A function value: a lambda, a &lt;fn&gt; function, or a command or method passed as a value.</summary>
    public interface ICallable
    {
        string Name { get; }

        object Call(CallContext call);
    }

    /// <summary>One parameter of a &lt;fn&gt;: <c>who</c>, <c>count: int = 1</c>.</summary>
    public sealed class Parameter
    {
        public Parameter(string name, string type, ExprNode defaultValue, string defaultText = null)
        {
            Name = name;
            Type = type;
            Default = defaultValue;
            DefaultText = defaultText;
        }

        public string Name { get; }
        public string Type { get; }
        public ExprNode Default { get; }

        /// <summary>The default as written. A typed parameter's default can be raw text for its type (size: Size = 1920x1080), which needn't parse.</summary>
        public string DefaultText { get; }

        public bool HasDefault => Default != null || DefaultText != null;

        public override string ToString() => Name + (Type != null ? ": " + Type : string.Empty) + (Default != null ? " = …" : string.Empty);

        /// <summary>A list as it is declared, with groups written as groups.</summary>
        public static string Label(IReadOnlyList<Parameter> parameters) =>
            ParameterList.Label(parameters, p => p.Group, p => p.GroupOptional, p => p.Name, p => p.Type, p => p.ToString());

        /// <summary>
        /// Which one-of group the parameter is in, or -1 (<c>add|remove: file</c>: a caller passes exactly one of them,
        /// by name). Members not passed are null.
        /// </summary>
        public int Group { get; init; } = -1;

        /// <summary>True when the group may be left out altogether: <c>at|after?: date</c>.</summary>
        public bool GroupOptional { get; init; }

        public bool InGroup => Group >= 0;

        /// <summary>The type parameter this parameter is declared as, <c>T</c> for <c>item: T</c> in <c>fn keep&lt;T&gt;</c>; null otherwise.</summary>
        public string TypeParameter { get; init; }

        /// <summary>Parses <c>who, greeting = 'Hello'</c>, <c>count: int = 1</c> or a group, <c>add|remove: file</c>.</summary>
        public static List<Parameter> ParseList(string text, out string error, IReadOnlyList<string> generics = null)
        {
            error = null;
            var result = new List<Parameter>();
            if (string.IsNullOrWhiteSpace(text)) return result;

            var problems = new List<ParameterProblem>();
            List<ParameterEntry> entries = ParameterList.Read(text, problems);
            if (problems.Count > 0)
            {
                error = problems[0].Message;
                return result;
            }
            foreach (ParameterEntry entry in entries)
            {
                string written = text.Substring(entry.Start, entry.Length).Trim();
                ExprNode defaultValue = null;
                string defaultText = entry.Default;
                if (defaultText != null)
                {
                    ParseResult parsed = ExpressionParser.ParseExpression(defaultText);
                    // A typed parameter's default that isn't an expression may be raw text for its type, checked when it is used.
                    if (!parsed.Success && entry.Type == null)
                    {
                        error = $"The default value of '{entry.Name}' isn't a valid expression: {parsed.Errors[0].Message}";
                        return result;
                    }
                    defaultValue = parsed.Success ? parsed.Root : null;
                }

                string type = entry.Type;
                // fn first<T>(items: T[]): T: a type parameter is any type when the value is checked; a call keeps it to one.
                string typeParameter = Generics.Bare(type, generics);
                type = Generics.Erase(type, generics);
                // Any other name is an <enum> or a <type>, looked up when the function is called.
                if (type != null && TypeRef.Parse(type) == null)
                {
                    error = $"Unknown type '{type}' for parameter '{entry.Name}'. Use one of: {string.Join(", ", Values.DeclarableTypes)}, or the name of an <enum> or <type> (with [] for a list and ? to allow null).";
                    return result;
                }

                string name = entry.Name.TrimStart('$');
                if (entry.Optional || name.Length == 0 || !Lexer.IsIdentStart(name[0]) || !name.All(Lexer.IsIdentChar))
                {
                    error = $"'{written}' isn't a parameter name. Write names like who, count: int, or greeting = 'Hello'.";
                    return result;
                }
                result.Add(new Parameter(name, type, defaultValue, defaultText) { Group = entry.Group, GroupOptional = entry.GroupOptional, TypeParameter = typeParameter });
            }
            return result;
        }

        /// <summary>The members of each group, in order.</summary>
        public static IEnumerable<List<Parameter>> Groups(IReadOnlyList<Parameter> parameters) =>
            parameters.Where(p => p.InGroup).GroupBy(p => p.Group).Select(g => g.ToList());

        /// <summary>
        /// The error for a call that passed more than one member of a group, or none of a required one; null when the
        /// call is fine. <paramref name="passed"/> says whether a member was given.
        /// </summary>
        public static string GroupProblem(string display, IReadOnlyList<Parameter> parameters, Func<Parameter, bool> passed) =>
            Groups(parameters).Select(g => ParameterList.GroupProblem(display, g.Select(p => p.Name).ToList(), g[0].GroupOptional, g.Count(passed)))
                .FirstOrDefault(problem => problem != null);

        internal static IEnumerable<string> SplitTopLevel(string text, char separator) => KScript.Syntax.Text.TopLevel.Split(text, separator);
    }

    /// <summary><c>fn(x) => expression</c>, closed over the scope it was written in.</summary>
    public sealed class Lambda : ICallable
    {
        internal Lambda(LambdaNode node, Scope closure, EvalContext context, string source)
        {
            Node = node;
            Closure = closure;
            Context = context;
            Source = source;
        }

        public string Name => "fn";
        internal LambdaNode Node { get; }

        /// <summary><c>$f(1, 2)</c> when <c>$f = fn(a) =&gt; $a</c>: the run and the check say this.</summary>
        public static string TooManyArguments(string written, int takes, int given) =>
            $"{written} takes {takes} argument{(takes == 1 ? string.Empty : "s")} but was given {given}.";
        internal Scope Closure { get; }
        internal EvalContext Context { get; }
        public string Source { get; }

        public IReadOnlyList<string> Parameters => Node.Parameters.Select(p => p.Name).ToList();

        public object Call(CallContext call)
        {
            Scope scope = Closure.Child();
            IReadOnlyList<object> args = call.Named.Count == 0 && !call.Args.Any(a => a is BareWord or BareList or LatePositional) ? call.Args : ArgumentBinder.BindByName(call, Parameters, out _, lenient: true);
            for (int i = 0; i < Node.Parameters.Count; i++)
            {
                scope.Declare(Node.Parameters[i].Name, i < args.Count ? args[i] : null);
            }
            if (Node.Body is FunctionBlockNode block)
            {
                return RunBlock(call.Interpreter, block, scope);
            }
            return call.Interpreter.Evaluate(Node.Body, scope, Context);
        }

        /// <summary>
        /// <c>fn(n) { statements }</c>: runs the block's statements in the function's own scope. Its result is what
        /// <c>return</c> gives, or null when it ends without one.
        /// </summary>
        /// <summary>The statements of a block function (<c>fn(n) { ... }</c>), or null for <c>fn(n) =&gt; value</c> or a block it can't find.</summary>
        internal MarkupElement BlockBody =>
            Node.Body is FunctionBlockNode block && Context.ToSource(block.Span.Start) is int at ? Context.Module?.Document?.FunctionBlockAt(at) : null;

        private object RunBlock(Interpreter interpreter, FunctionBlockNode block, Scope scope)
        {
            Module module = Context.Module;
            MarkupElement body = BlockBody;
            if (body == null)
            {
                throw new KScriptException(BlockFunctions.OnlyInCode, ErrorTypes.Syntax);
            }
            try
            {
                interpreter.ExecuteNodes(body.Children, scope.Child(), module);
                return null;
            }
            catch (ReturnSignal r) { return r.Value; }
            // A break or continue acts on a loop in this function, never on the one that called it.
            catch (ControlSignal signal) when (signal is BreakSignal or ContinueSignal) { throw Interpreter.OutsideLoop(signal, module); }
        }

        public override string ToString() => Source ?? "fn(" + string.Join(", ", Parameters) + ") => …";
    }

    /// <summary>A function declared with &lt;fn name params&gt;, called as <c>@name(args)</c>.</summary>
    public sealed class UserFunction : ICallable
    {
        internal UserFunction(string name, List<Parameter> parameters, MarkupElement element, ExprNode value, EvalContext valueContext, Scope closure, Module module, string description)
        {
            Name = name;
            Parameters = parameters;
            Element = element;
            ValueExpression = value;
            ValueContext = valueContext;
            Closure = closure;
            Module = module;
            Description = description;
            catches = element.ChildElements.Where(e => e.Name == "catch").ToArray();
            body = catches.Length == 0 ? element.Children : element.Children.Where(n => n is not MarkupElement { Name: "catch" }).ToArray();
        }

        public string Name { get; }
        public IReadOnlyList<Parameter> Parameters { get; }
        public Signature PositionalSignature => new Signature(Parameters.Select(p => new ParameterInfo(p.Name, optional: p.HasDefault || p.InGroup, type: p.Type) { Group = p.Group, GroupOptional = p.GroupOptional }).ToArray());
        public string Description { get; }
        internal MarkupElement Element { get; }
        internal ExprNode ValueExpression { get; }
        internal EvalContext ValueContext { get; }
        internal Scope Closure { get; }
        public Module Module { get; }
        private readonly MarkupElement[] catches;
        private readonly IReadOnlyList<MarkupNode> body;
        internal IReadOnlyList<TypeCatch> TypeCatches { get; init; }
        internal object Receiver { get; init; }

        /// <summary>A default written as raw text for the parameter's type: who: handle = @guest, size: Size = medium.</summary>
        private string RawDefault(Parameter p)
        {
            string kind = Shapes.RawTextKind(TypeRef.Parse(p.Type), Closure, Module);
            if (kind == null || p.DefaultText == null) return null;
            return p.Default == null || Interpreter.IsRawWord(p.Default, kind, Closure, Module, typed: true) || Interpreter.LooksRaw(p.DefaultText, kind) ? p.DefaultText : null;
        }

        public object Call(CallContext call)
        {
            Dependencies.DependencyTrace.Reached(Module, Element.Span.Start);
            Scope scope = Closure.Child();
            try
            {
                try
                {
                    return CheckReturn(InvokeWithFunctionCatches(call, scope), scope);
                }
                catch (KScriptException error) when (TypeCatches is { Count: > 0 })
                {
                    foreach (var handler in TypeCatches)
                    {
                        Scope receiverScope = CatchClauses.BindReceiver(handler.Closure, Receiver, handler.RecordFields);
                        CatchClauses.HandleDeclaration(call.Interpreter, handler.Clause, receiverScope, handler.Module, error);
                    }
                    throw;
                }
            }
            catch (ReturnSignal r) { return CheckReturn(r.Value, scope); }
            // A break or continue acts on a loop in this function, never on the caller's.
            catch (ControlSignal signal) when (signal is BreakSignal or ContinueSignal) { throw Interpreter.OutsideLoop(signal, Module); }
        }

        private string returns;
        private IReadOnlyList<string> generics;
        private string returnsParameter;
        private bool returnsRead;

        /// <summary>The type a call gave a type parameter: that of the first argument declared with it, and that argument's name.</summary>
        private (string Type, string From)? BoundType(string typeParameter, Scope scope)
        {
            foreach (Parameter p in Parameters)
                if (p.TypeParameter == typeParameter && scope.TryGet(p.Name, out object given) && given != null)
                    return (Values.TypeOf(given), p.Name);
            return null;
        }

        private static string Article(string type) => (type.Length > 0 && "aeiou".Contains(char.ToLowerInvariant(type[0])) ? "an " : "a ") + type;
        private bool plainValue;

        private object CheckReturn(object value, Scope scope)
        {
            if (!returnsRead)
            {
                returns = Element.GetAttributeValue("returns")?.Trim();
                generics = Generics.Names(Element.GetAttributeValue("generics"), out _);
                returnsParameter = Generics.Bare(returns, generics);
                returns = Generics.Erase(returns, generics);
                returnsRead = true;
            }
            string type = returns;
            if (type == null) return value;
            if (returnsParameter != null && value != null && BoundType(returnsParameter, scope) is (string bound, string from) && Values.TypeOf(value) != bound)
                throw new KScriptException($"@{Name}() returns {returnsParameter}, and this call made {returnsParameter} {Article(bound)} ('{from}' is one), but it returned {Values.Describe(value)}.", ErrorTypes.Type);
            if (type == ComponentScript.Contract)
                return value is ComponentTemplate ? value : throw new KScriptException($"{Name} must return a fenced HTML Component.", ErrorTypes.Type);
            if (type == ComponentScript.StyleContract)
                return value is ComponentStyle ? value : throw new KScriptException($"{Name} must return a CSS or KScript CSS fence (css or ks.css).", ErrorTypes.Type);
            Shapes.CheckText(value, type, $"The result of {Name}()");
            return Shapes.Convert(Module.Interpreter, value, type, $"The result of {Name}()", Closure, Module);
        }

        private object InvokeWithFunctionCatches(CallContext call, Scope scope)
        {
            try { return Invoke(call, scope); }
            catch (KScriptException error) when (catches.Length > 0)
            {
                Interpreter.Located(error, Module, Element.NameSpan.Start);
                foreach (var clause in catches)
                    CatchClauses.HandleDeclaration(call.Interpreter, clause, scope, Module, error);
                throw;
            }
        }

        private object Invoke(CallContext call, Scope scope)
        {
            Interpreter interpreter = call.Interpreter;
            ParameterPlan plan = parameterPlan;
            if (plan == null || plan.TypesVersion != KScript.Metadata.NativeTypes.Version) parameterPlan = plan = PlanParameters();
            Dictionary<string, EnumType> enums = plan.Enums, enumLists = plan.EnumLists;
            Dictionary<string, string> rawItems = plan.RawItems;
            object[] args;
            Given given;
            if (IsPlainCall(call, plan, Parameters.Count))
            {
                // Values in their places and nothing else (the usual call): each lands on its parameter as it is.
                args = new object[Parameters.Count];
                for (int i = 0; i < call.Args.Count; i++) args[i] = call.Args[i];
                given = new Given(null, call.Args.Count);
            }
            else
            {
                (args, HashSet<int> named) = BindArguments(call, enums, enumLists, rawItems);
                given = new Given(named, 0);
            }
            return Run(call, scope, interpreter, args, given, enums, plan.Types);
        }

        private sealed record ParameterPlan(Dictionary<string, EnumType> Enums, Dictionary<string, EnumType> EnumLists, Dictionary<string, string> RawItems, bool HasGroups)
        {
            // Each parameter's type, parsed (null when it has none), for the native types registered when the plan was made.
            public TypeRef[] Types { get; init; }
            public int TypesVersion { get; init; }
        }

        // What the parameters' types mean doesn't change between calls (the closure is fixed), so it is worked out once.
        private ParameterPlan parameterPlan;

        private ParameterPlan PlanParameters()
        {
            var enums = new Dictionary<string, EnumType>();
            var enumLists = new Dictionary<string, EnumType>();
            Dictionary<string, string> rawItems = null;
            foreach (Parameter p in Parameters.Where(p => p.Type != null))
            {
                TypeRef t = TypeRef.Parse(p.Type);
                if (t.ListDepth == 1 && Shapes.RawTextKind(t.Item, Closure, Module) is string itemKind)
                    (rawItems ??= new Dictionary<string, string>())[p.Name] = itemKind;
                if (t.ListDepth == 1 && !t.Optional && !t.IsBuiltIn && t.Inline == null)
                {
                    // sizes: Size[] takes [large, small] with bare values.
                    try
                    {
                        if (Shapes.Resolve(t.Item, Closure, Module) is EnumType item) enumLists[p.Name] = item;
                    }
                    catch (KScriptException)
                    {
                        // Reported when the argument is converted below.
                    }
                    continue;
                }
                if (!t.IsSimple || t.IsBuiltIn || t.Args != null && !t.IsDerived) continue;
                // Mask is built in: any type that extends it (ShapeMapper checks the argument).
                if (t.Name == MaskContract.Contract && !Closure.TryGet(t.Name, out _)) continue;
                object declared;
                try
                {
                    declared = Shapes.Resolve(t, Closure, Module);
                }
                catch (KScriptException ex)
                {
                    (string was, string now) = ($"Unknown type '{t.Name}'.", $"Unknown type '{t.Name}' for a parameter of @{Name}().");
                    throw new KScriptException(new Wording(ex.Words.Xml.Replace(was, now), ex.Words.Code.Replace(was, now)), ex.Type);
                }
                if (declared is EnumType e) enums[p.Name] = e;
            }
            return new ParameterPlan(enums, enumLists, rawItems, Parameters.Any(p => p.InGroup))
            {
                Types = Parameters.Select(p => p.Type == null ? null : TypeRef.Parse(p.Type)).ToArray(),
                TypesVersion = KScript.Metadata.NativeTypes.Version,
            };
        }

        private static bool IsPlainCall(CallContext call, ParameterPlan plan, int parameterCount)
        {
            if (plan.HasGroups || plan.Enums.Count > 0 || plan.EnumLists.Count > 0 || plan.RawItems != null || call.Named.Count > 0 || call.Skipped.Count > 0 || call.Args.Count > parameterCount) return false;
            for (int i = 0; i < call.Args.Count; i++)
                if (call.Args[i] is BareWord or BareList or LatePositional or DotMember) return false;
            return true;
        }

        private (object[] Args, HashSet<int> Given) BindArguments(CallContext call, Dictionary<string, EnumType> enums,
            Dictionary<string, EnumType> enumLists, Dictionary<string, string> rawItems)
        {
            // Members of a one-of group are named only: they bind after the others, so a positional argument never lands on one.
            int[] order = Enumerable.Range(0, Parameters.Count).OrderBy(i => Parameters[i].InGroup ? 1 : 0).ToArray();
            IReadOnlyList<object> bound = ArgumentBinder.BindByName(call,
                order.Select(i => Parameters[i]).Select(p => new ArgumentBinder.Slot(p.Name, false, Values: enums.TryGetValue(p.Name, out EnumType e) ? e.Names : null,
                    TypeName: e?.Noun ?? enumLists.GetValueOrDefault(p.Name)?.Noun, ItemValues: enumLists.GetValueOrDefault(p.Name)?.Names,
                    RawText: p.Type == null || e != null ? null : Shapes.RawTextKind(TypeRef.Parse(p.Type), Closure, Module))
                    { RawItemText = rawItems?.GetValueOrDefault(p.Name), NamedOnly = p.InGroup }).ToList(), out HashSet<int> boundGiven);
            var args = new object[Parameters.Count];
            var given = new HashSet<int>();
            for (int k = 0; k < order.Length; k++)
            {
                if (k < bound.Count) args[order[k]] = bound[k];
                if (boundGiven.Contains(k) && !(Parameters[order[k]].InGroup && bound[k] == null)) given.Add(order[k]);
            }
            if (Parameter.GroupProblem($"@{Name}()", Parameters, p => given.Contains(IndexOf(p))) is string problem)
                throw new KScriptException(problem, ErrorTypes.Argument)
                    .AtArgument(Parameters.Where(p => p.InGroup && given.Contains(IndexOf(p))).Skip(1).FirstOrDefault()?.Name, atName: true);
            return (args, given);
        }

        // "The 'n' argument of @f()" for each parameter, for errors: written once rather than on every call.
        private string[] argumentWords;

        /// <summary>Which parameters the call gave: the first <c>Count</c> of a plain call, otherwise those in <c>Set</c>.</summary>
        private readonly record struct Given(HashSet<int> Set, int Count)
        {
            public bool Contains(int i) => Set?.Contains(i) ?? i < Count;
        }

        private object Run(CallContext call, Scope scope, Interpreter interpreter, object[] args, Given given, Dictionary<string, EnumType> enums, TypeRef[] types)
        {
            for (int i = 0; i < Parameters.Count; i++)
            {
                Parameter p = Parameters[i];
                object value;
                if (p.InGroup && !given.Contains(i))
                {
                    // The members of a group the caller didn't pass are null.
                    scope.Declare(p.Name, null);
                    continue;
                }
                if (given.Contains(i)) value = args[i];
                else if (p.HasDefault && p.Type != null && RawDefault(p) is string raw) value = raw;
                else if (p.Default != null) value = interpreter.Evaluate(p.Default, scope, new EvalContext(Module, null));
                else if (p.DefaultText != null) throw new KScriptException($"The default of '{p.Name}' in @{Name}() isn't a value or a {p.Type}: {p.DefaultText}.", ErrorTypes.Syntax);
                else throw new KScriptException($"@{Name}() needs a value for '{p.Name}'.", ErrorTypes.Argument);
                if (value is DotMember && p.Type != null) value = DotMembers.ForType(value, TypeRef.Parse(p.Type), Closure, Module);
                else if (value is DotMember { OnThis: true } own) value = own.Resolve();
                try
                {
                    if (enums.TryGetValue(p.Name, out EnumType type)) value = type.Check(value, $"The '{p.Name}' argument of @{Name}()");
                    else if (p.Type != null)
                    {
                        string what = (argumentWords ??= Parameters.Select(q => $"The '{q.Name}' argument of @{Name}()").ToArray())[i];
                        TypeRef declared = types[i] ?? throw new KScriptException($"'{p.Type}' isn't a type. Write a name such as string, int or Repo, with [] for a list and ? to allow null.", ErrorTypes.Type);
                        Shapes.CheckText(value, declared, what);
                        value = Shapes.Convert(interpreter, value, declared, what, Closure, Module);
                    }
                }
                catch (KScriptException e) when (given.Contains(i))
                {
                    // The error is about the value the caller wrote for p: point there.
                    e.Argument = new ArgumentPlace(p.Name, i, false);
                    throw;
                }
                // fn same<T>(a: T, b: T): one call gives T one type.
                if (p.TypeParameter != null && value != null && BoundType(p.TypeParameter, scope) is (string bound, string from) && Values.TypeOf(value) != bound)
                    throw new KScriptException($"@{Name}() takes one type for {p.TypeParameter}: '{from}' is {Article(bound)}, so '{p.Name}' must be too, but it is {Values.Describe(value)}.", ErrorTypes.Type)
                    { Argument = given.Contains(i) ? new ArgumentPlace(p.Name, i, false) : null };
                scope.Declare(p.Name, value);
            }

            if (ValueExpression != null && plainValue) return interpreter.Evaluate(ValueExpression, scope, ValueContext);
            if (ValueExpression != null)
            {
                var origin = Element.GetAttribute("value").Value;
                if (ComponentScript.HtmlBlock(Element, origin) is { Error: null } html)
                    return new ComponentTemplate(html, scope, Module, origin);
                if (ComponentScript.StyleBlock(Element, origin) is { Error: null } style)
                    return new ComponentStyle(style.Value, style.Language, Module);
                if (ComponentSource.From(Element, origin, scope, Module) is ComponentSource source) return source;
                // An ordinary expression (fn id(v) => $v): later calls skip the questions above.
                plainValue = true;
                return interpreter.Evaluate(ValueExpression, scope, ValueContext);
            }

            ControlSignal signal = interpreter.ExecuteNodesSignalled(body, scope, Module, scratch: true);
            if (signal is ReturnSignal result) return result.Value;
            if (signal != null) throw signal;
            return null;
        }

        private int IndexOf(Parameter p)
        {
            for (int i = 0; i < Parameters.Count; i++)
                if (ReferenceEquals(Parameters[i], p)) return i;
            return -1;
        }

        public override string ToString() => $"fn {Name}({Parameter.Label(Parameters)})";
    }

    /// <summary>A command or method used as a value (<c>$people->map(@greet)</c>), or a function written in C#.</summary>
    public sealed class NativeFunction : ICallable
    {
        private readonly Func<CallContext, object> body;

        public NativeFunction(string name, Func<CallContext, object> body)
        {
            Name = name;
            this.body = body;
        }

        public string Name { get; }

        public object Call(CallContext call) => body(call);

        public override string ToString() => "@" + Name;
    }

    /// <summary>
    /// Everything a command, method or function call sees: the arguments, the interpreter, and helpers that convert
    /// arguments and report errors with the call's name.
    /// </summary>
    public sealed class CallContext
    {
        private static readonly IReadOnlyDictionary<string, object> NoNamed = new Dictionary<string, object>();

        public CallContext(Interpreter interpreter, string name, IReadOnlyList<object> args, IReadOnlyDictionary<string, object> named = null,
            Scope scope = null, Module module = null, bool isMethod = false, IReadOnlyCollection<int> skipped = null)
        {
            Skipped = skipped ?? Array.Empty<int>();
            Interpreter = interpreter;
            Name = name;
            Args = args ?? Array.Empty<object>();
            Named = named ?? NoNamed;
            Scope = scope;
            Module = module;
            IsMethod = isMethod;
        }

        public Interpreter Interpreter { get; }

        /// <summary>For a method, the value it was called on; null for a command.</summary>
        public object Target { get; init; }

        public string Name { get; }
        public IReadOnlyList<object> Args { get; }
        public IReadOnlyDictionary<string, object> Named { get; }

        /// <summary>The scope of the caller, when known.</summary>
        public Scope Scope { get; }

        /// <summary>The script the call is in, when known.</summary>
        public Module Module { get; }

        public bool IsMethod { get; }

        /// <summary>
        /// Optional positions left empty because a later parameter was given by name (<c>@cmd('a', third: 3)</c>
        /// skips the second). They read as null, and <see cref="Has(int)"/> is false for them, so fallbacks apply.
        /// </summary>
        public IReadOnlyCollection<int> Skipped { get; }

        /// <summary>The parameter names of the signature the arguments were bound to, when known (for error messages).</summary>
        public IReadOnlyList<string> ParameterNames { get; init; }

        /// <summary>Where a command was called, as written in the script, or null when that isn't known (a command passed as a value).</summary>
        public CallSite Site { get; internal set; }

        public int Count => Args.Count;
        public KScriptHost Host => Interpreter.Host;

        /// <summary>How the call is shown in errors: @name() or ->name().</summary>
        public string Display => IsMethod ? $"->{Name}()" : $"@{Name}()";

        public object Arg(int i) => i < Args.Count ? Args[i] : null;

        /// <summary>A positional argument, or the named argument of that name.</summary>
        public object Arg(int i, string name) => Has(i) ? Args[i] : Named.TryGetValue(name, out object v) ? v : null;

        public bool Has(int i) => i < Args.Count && !Skipped.Contains(i);

        public bool Has(int i, string name) => Has(i) || Named.ContainsKey(name);

        public string Str(int i) => Values.ToStr(Arg(i));

        public string Str(int i, string fallback) => Has(i) ? Values.ToStr(Arg(i)) : fallback;

        public double Num(int i) => Values.ToNumber(Need(i), $"Argument {i + 1} of {Display}");

        public double Num(int i, double fallback) => Has(i) && Arg(i) != null ? Values.ToNumber(Arg(i), $"Argument {i + 1} of {Display}") : fallback;

        public int Int(int i)
        {
            double number = Math.Truncate(Num(i));
            if (double.IsNaN(number) || number < int.MinValue || number > int.MaxValue)
                throw Error($"Argument {i + 1} of {Display} is too large: it must be a whole number between {int.MinValue} and {int.MaxValue}, but got {Values.FormatNumber(number)}.", ErrorTypes.Argument);
            return (int)number;
        }

        public int Int(int i, int fallback) => Has(i) && Arg(i) != null ? Int(i) : fallback;

        public bool Bool(int i, bool fallback = false) => Has(i) ? Values.Truthy(Arg(i)) : fallback;

        public ICallable Fn(int i) => Values.Unwrap(Need(i)) as ICallable ?? throw Error($"{Display} needs a function like fn(x) => ... as argument {i + 1}, but got {Values.Describe(Arg(i))}.");

        public List<object> List(int i) => Values.Unwrap(Need(i)) as List<object> ?? throw Error($"{Display} needs a list as argument {i + 1}, but got {Values.Describe(Arg(i))}.");

        public Dictionary<string, object> Map(int i) => Values.Unwrap(Need(i)) as Dictionary<string, object> ?? throw Error($"{Display} needs a map as argument {i + 1}, but got {Values.Describe(Arg(i))}.");

        public object Need(int i)
        {
            if (i >= Args.Count) throw Error($"{Display} needs at least {i + 1} argument{(i == 0 ? string.Empty : "s")}.", ErrorTypes.Argument);
            if (Skipped.Contains(i))
                throw Error($"{Display} needs a value for {(ParameterNames != null && i < ParameterNames.Count ? $"'{ParameterNames[i]}'" : $"argument {i + 1}")}.", ErrorTypes.Argument);
            return Args[i];
        }

        /// <summary>Calls a function value with these arguments.</summary>
        public object Call(ICallable fn, params object[] args) => Interpreter.Call(fn, args, null, Scope, Module);

        public KScriptException Error(KScript.Syntax.Wording message, string type = "Error") => new KScriptException(message, type);
    }

    /// <summary>
    /// What <c>as="name"</c> gives an import: a package or script whose commands are called as <c>@name.cmd()</c>
    /// (or <c>name.cmd()</c>, as in <c>$title |&gt; str.slugify()</c>).
    /// </summary>
    public sealed class ImportNamespace
    {
        public ImportNamespace(string alias, KScriptPackage package)
        {
            Alias = alias;
            Package = package;
        }

        public ImportNamespace(string alias, Module module)
        {
            Alias = alias;
            Module = module;
        }

        public string Alias { get; }
        public KScriptPackage Package { get; }
        public Module Module { get; }

        public string Display => Package?.Name ?? Module?.DisplayName;

        public IEnumerable<string> Names => Package != null ? Package.Commands.Keys : Module.Exports.Keys;

        public bool TryGet(string name, out object value)
        {
            if (Package != null)
            {
                if (Package.Commands.TryGetValue(name, out CommandDefinition cmd))
                {
                    value = cmd;
                    return true;
                }
                if (Package.Variables.TryGetValue(name, out VariableDefinition v))
                {
                    value = v;
                    return true;
                }
            }
            else if (Module.Exports.TryGetValue(name, out value))
            {
                return true;
            }
            value = null;
            return false;
        }
    }
}

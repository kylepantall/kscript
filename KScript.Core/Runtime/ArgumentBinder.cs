using KScript.Metadata;
using KScript.Syntax.Text;
using KScript.Syntax.Markup;

namespace KScript.Runtime
{
    /// <summary>
    /// A bare word in an argument list, such as <c>downloads</c> in <c>@known_folder(downloads)</c> or
    /// <c>recursive</c> / <c>not recursive</c> in <c>@files($dir, recursive)</c>. What it means depends on the
    /// parameter it lands on, so the binder resolves it: a value of an enum parameter, or a yes/no flag.
    /// </summary>
    public sealed class BareWord
    {
        public BareWord(string name, bool negated, bool afterNamed)
        {
            Name = name;
            Negated = negated;
            AfterNamed = afterNamed;
        }

        public string Name { get; }

        /// <summary>Written as <c>not name</c>: a flag that is off.</summary>
        public bool Negated { get; }

        /// <summary>Written after a named argument, so it can only be a flag.</summary>
        public bool AfterNamed { get; }

        /// <summary>A plain name, which a pattern type can read (passkey_abc).</summary>
        internal bool IsIdentifier { get; init; }

        /// <summary>An unbound name, such as GBP5, which can be a money value when no parameter claims the word.</summary>
        internal bool IsMoney { get; init; }

        /// <summary>Words joined by - + / or . (my-post, 1.4.2), which a pattern type can read like a name.</summary>
        internal bool IsCompound { get; init; }

        public string Source => (Negated ? "not " : string.Empty) + Name;

        public override string ToString() => Source;
    }

    /// <summary>
    /// An array argument with bare words in it, such as <c>[large, small]</c> in <c>@pack([large, small])</c>. The
    /// words are values of the parameter's enum when it is a list of one (<c>sizes: Size[]</c>), and an error otherwise.
    /// </summary>
    public sealed class BareList
    {
        public BareList(IReadOnlyList<object> items) => Items = items;

        /// <summary>The items: <see cref="BareWord"/>s and the values of the other expressions.</summary>
        public IReadOnlyList<object> Items { get; }

        public BareWord FirstWord => Items.OfType<BareWord>().First();
    }

    /// <summary>
    /// A positional argument written after a named one: <c>@join_path(base: $folder, ['archive', $name])</c>. It
    /// fills the first parameter that is still empty.
    /// </summary>
    public sealed class LatePositional
    {
        public LatePositional(object value) => Value = value;

        public object Value { get; }
    }

    /// <summary>
    /// Matches arguments to parameters. Positional arguments come first and fill parameters in order; each named
    /// argument (<c>name: value</c>) then fills the parameter of that name, and each flag (<c>recursive</c>,
    /// <c>not recursive</c>) sets a parameter to yes or no. A bare word on an enum parameter is one of its values
    /// (<c>@known_folder(downloads)</c>). Commands, methods, &lt;fn&gt; functions and lambdas all bind this way, so a
    /// handler only ever reads positions.
    /// </summary>
    public static class ArgumentBinder
    {
        /// <summary>One parameter, as the binder sees it.</summary>
        /// <remarks><paramref name="RawText"/>: how a bare word for this parameter is read as text: "handle" (<c>@kyle</c> too), "word", or null.</remarks>
        public sealed record Slot(string Name, bool Required, bool Variadic = false, IReadOnlyCollection<string> Values = null, string TypeName = null,
            IReadOnlyCollection<string> ItemValues = null, string RawText = null)
        {
            public bool IsEnum => Values != null && Values.Count > 0;

            internal string RawItemText { get; init; }

            /// <summary>A member of a one-of group (<c>add|remove: file</c>), which a call passes by name only.</summary>
            public bool NamedOnly { get; init; }

            /// <summary>A list of an enum (<c>sizes: Size[]</c>), whose items can be written bare.</summary>
            public bool IsEnumList => ItemValues != null && ItemValues.Count > 0;

            public static Slot From(ParameterInfo p) => new Slot(p.Name, !p.Optional && !p.Variadic && !p.InGroup, p.Variadic, p.Values, RawText: p.RawText)
            {
                IsType = p.Type == KType.Type,
                NamedOnly = p.InGroup, PositionalOnly = p.PositionalOnly, Callback = p.PositionalOnly ? p.FunctionSignature : null,
            };

            /// <summary>The parameter as <see cref="BindingPlan"/> sees it.</summary>
            public BindingSlot Plan => plan ??= new BindingSlot(Name, Required, Variadic, IsEnum ? Values : null, RawText) { NamedOnly = NamedOnly, PositionalOnly = PositionalOnly };

            private BindingSlot plan;

            /// <summary>Takes a type (<c>as: int</c>, <c>as: [int]</c>), so a bare word in it is a type's name.</summary>
            public bool IsType { get; init; }

            /// <summary>A callback passed in its place, never by name.</summary>
            public bool PositionalOnly { get; init; }

            /// <summary>For a callback, the function it is called with: fn(total, item).</summary>
            public Signature Callback { get; init; }
        }

        /// <summary>
        /// Binds a command or method call to its signature. Names a signature doesn't have are an error, unless the
        /// signature ends in a variadic parameter (<c>args...</c>): those calls keep their extra names in
        /// <see cref="CallContext.Named"/>.
        /// </summary>
        public static CallContext Bind(CallableInfo info, CallContext call)
        {
            if (info.Signatures.Count == 0) return Plain(call);
            if (call.Named.Count == 0 && !AnyWords(call.Args) && !AnyWordsOrGroups(info.Signatures))
                return ForNativeParameters(call, info.Signatures[0], info);

            if (info.Signatures.Count == 1 && OnlyValues(call) && !SlotsOf(info.Signatures[0]).Any(s => s.IsEnum || s.IsEnumList || s.NamedOnly) && QuickBind(info, call) is CallContext quick) return quick;

            KScriptException first = null;
            // Give every overload its ordinary flag, enum and field-name meanings before trying inferred literals.
            for (int attempt = info.Signatures.Count == 1 ? 1 : 0; attempt <= 1; attempt++)
            {
                foreach (Signature signature in Ordered(info, call))
                {
                    List<Slot> slots = SlotsOf(signature);
                    if (TryResolve(call, slots, lenient: true, out object[] args, out HashSet<int> skipped, out Dictionary<string, object> rest, out KScriptException error, info.KeepsBareWords, infer: attempt == 1))
                    {
                        if (GroupProblem(call, signature, args, skipped, out string member) is string problem)
                        {
                            first ??= new KScriptException(problem, ErrorTypes.Argument).AtArgument(member, atName: true);
                            continue;
                        }
                        var bound = new CallContext(call.Interpreter, call.Name, args, rest, call.Scope, call.Module, call.IsMethod, skipped)
                        {
                            ParameterNames = signature.ParameterNames,
                        };
                        return ForNativeParameters(bound, signature, info);
                    }
                    first ??= error;
                }
            }
            throw first;
        }

        // Loops rather than Any: these run on every method call.
        private static bool AnyWords(IReadOnlyList<object> args)
        {
            for (int i = 0; i < args.Count; i++)
                if (args[i] is BareWord or LatePositional or BareList) return true;
            return false;
        }

        private static bool AnyWordsOrGroups(IReadOnlyList<Signature> signatures)
        {
            for (int i = 0; i < signatures.Count; i++)
                if (signatures[i].HasWordsOrGroups) return true;
            return false;
        }

        /// <summary>Every argument is a value (no bare words, no .name), in its place or by name: where each goes follows from the names alone.</summary>
        private static bool OnlyValues(CallContext call)
        {
            for (int i = 0; i < call.Args.Count; i++)
                if (call.Args[i] is BareWord or BareList or LatePositional or DotMember) return false;
            foreach (object value in call.Named.Values)
                if (value is BareWord or BareList or LatePositional or DotMember) return false;
            return true;
        }

        /// <summary>Where each argument of a call written one way goes: its place among the parameters.</summary>
        private sealed class QuickPlan
        {
            public static readonly QuickPlan None = new QuickPlan(null, 0, null);

            public QuickPlan(int[] positions, int length, HashSet<int> skipped)
            {
                Positions = positions;
                Length = length;
                Skipped = skipped;
            }

            /// <summary>For each argument (those in their places, then the named ones), the parameter it fills.</summary>
            public int[] Positions { get; }
            public int Length { get; }
            public HashSet<int> Skipped { get; }
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Signature, System.Collections.Concurrent.ConcurrentDictionary<string, QuickPlan>> QuickPlans = new();

        /// <summary>
        /// A call of a one-signature command or method whose arguments are all values, bound the way the full binder
        /// would, from a plan made the first time a call is written that way (->bits(and: $m) in a loop makes it once).
        /// Null when the plan doesn't fit, so the full binder runs and reports the problem.
        /// </summary>
        private static CallContext QuickBind(CallableInfo info, CallContext call)
        {
            Signature signature = info.Signatures[0];
            string key = call.Named.Count == 0 ? call.Args.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : call.Args.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + string.Join(",", call.Named.Keys);
            var plans = QuickPlans.GetValue(signature, static _ => new System.Collections.Concurrent.ConcurrentDictionary<string, QuickPlan>(StringComparer.Ordinal));
            if (!plans.TryGetValue(key, out QuickPlan plan))
            {
                plan = MakeQuickPlan(signature, call);
                if (plans.Count < 64) plans[key] = plan;
            }
            if (plan == QuickPlan.None) return null;

            var bound = new object[plan.Length];
            int a = 0;
            for (int i = 0; i < call.Args.Count; i++) bound[plan.Positions[a++]] = call.Args[i];
            foreach (object value in call.Named.Values) bound[plan.Positions[a++]] = value;
            if (signature.Groups.Any() && GroupProblem(call, signature, bound, plan.Skipped, out _) is not null) return null;
            var result = new CallContext(call.Interpreter, call.Name, bound, null, call.Scope, call.Module, call.IsMethod, plan.Skipped)
            {
                ParameterNames = signature.ParameterNames,
            };
            return ForNativeParameters(result, signature, info);
        }

        private static QuickPlan MakeQuickPlan(Signature signature, CallContext call)
        {
            List<ArgumentShape> shapes = ShapesOf(call, out _);
            BindingPlan plan = BindingPlan.Make(signature.BindingSlots, shapes, new BindingOptions { Lenient = true });
            if (!plan.Fits) return QuickPlan.None;
            var positions = new int[shapes.Count];
            int length = 0;
            foreach (ArgumentBinding b in plan.Bindings)
            {
                // A name the signature doesn't have goes to a variadic's extra names: the full binder keeps those.
                if (b.Position < 0 || b.Role != BindingRole.Value) return QuickPlan.None;
                positions[b.Argument] = b.Position;
                length = Math.Max(length, b.Position + 1);
            }
            var skipped = new HashSet<int>(Enumerable.Range(0, length).Except(positions));
            return new QuickPlan(positions, length, skipped);
        }

        // A native parameter with a concrete type receives its ordinary .NET representation.
        // Untyped and any parameters can store or return the caller's value with its own methods.
        private static CallContext ForNativeParameters(CallContext call, Signature signature, CallableInfo info)
        {
            // Too many arguments: the count is the problem to report ([1]->sum(1, 2, 3)), not the first one's type.
            if (call.Args.Count > info.MaxArgs) return call;
            call = DotArguments(call, signature);
            for (int i = 0; i < Math.Min(signature.Parameters.Count, call.Count); i++)
            {
                ParameterInfo parameter = signature.Parameters[i];
                if (!call.Has(i)) continue;
                try
                {
                    CheckNativeArgument(call, info, parameter, Values.Unwrap(call.Args[i]));
                }
                catch (KScriptException e)
                {
                    throw e.AtArgument(parameter.Name, i);
                }
            }
            object[] raw = null;
            // Declared types the binder converts (numbers, bools, dates, durations, nonempty text): the handler gets the value it declared.
            if (!info.KeepsArgumentsAsGiven)
            {
                for (int i = 0; i < Math.Min(signature.Parameters.Count, call.Count); i++)
                {
                    ParameterInfo parameter = signature.Parameters[i];
                    if (!ArgumentTypes.Converts(parameter) || (!call.Has(i) && !parameter.IsNonEmptyText)) continue;
                    object given = call.Has(i) ? call.Args[i] : null;
                    if (given == null && parameter.Optional) continue;
                    object converted;
                    try
                    {
                        converted = ArgumentTypes.Convert(call, parameter, given);
                    }
                    catch (KScriptException e)
                    {
                        throw e.AtArgument(parameter.Name, i);
                    }
                    if (!ReferenceEquals(converted, given)) (raw ??= call.Args.ToArray())[i] = converted;
                }
                // A required nonempty text parameter that wasn't given at all.
                for (int i = call.Count; i < signature.Parameters.Count; i++)
                    if (signature.Parameters[i] is { IsNonEmptyText: true, Optional: false, InGroup: false } text) ArgumentTypes.Convert(call, text, null);
            }
            for (int i = 0; i < call.Count; i++)
            {
                if ((raw?[i] ?? call.Args[i]) is not RefinedValue refined) continue;
                ParameterInfo parameter = i < signature.Parameters.Count ? signature.Parameters[i] : signature.Parameters.LastOrDefault();
                if (parameter?.Type is null or "any" || (i >= signature.Parameters.Count && !parameter.Variadic)) continue;
                (raw ??= call.Args.ToArray())[i] = refined.Value;
            }
            return raw == null ? call : new CallContext(call.Interpreter, call.Name, raw, call.Named, call.Scope, call.Module, call.IsMethod, call.Skipped)
            {
                ParameterNames = call.ParameterNames,
                Site = call.Site,
            };
        }

        /// <summary>One argument against its native parameter: its type, its kind (a flag, a number), and a callback's shape.</summary>
        private static void CheckNativeArgument(CallContext call, CallableInfo info, ParameterInfo parameter, object value)
        {
            if (parameter.TypeConstraint != TypeArgumentConstraint.None && (value != null || !parameter.Optional))
                Shapes.CheckTypeArgument(call, parameter, value);
            // least: { } for a bool, count: fn() => 1 for a number: the core's one rule, which the editor also reports.
            if (!info.KeepsArgumentsAsGiven && !parameter.Variadic && parameter.Values.Count == 0 && parameter.FunctionSignature == null && value != null
                && ArgumentKinds.Problem(parameter.Type, Values.TypeOf(value), value as string) is string problem)
                throw call.Error(ArgumentKinds.Message(parameter.Name, problem, parameter.Type), ErrorTypes.Type);
            // ->map(fn(n) { }) uses what the block gives, so a block that never returns a value is a mistake; ->each() doesn't.
            if (value is Lambda { BlockBody: MarkupElement body } && info.Kind == CallableKind.Method && !info.IgnoresCallbackResult && !BlockFunctions.GivesValue(body))
                throw call.Error(BlockFunctions.NoValue(parameter.Name, body), ErrorTypes.Type);
            if (parameter.FunctionSignature is Signature contract && (value != null || !parameter.Optional))
            {
                if (value is not ICallable handler)
                    throw call.Error(ArgumentKinds.Message(parameter.Name,
                        ArgumentKinds.Problem(KType.Fn, Values.TypeOf(value), value as string) ?? $"a function, but got {Values.Describe(value)}", KType.Fn), ErrorTypes.Type);
                Signature supplied = handler switch
                {
                    UserFunction user => user.PositionalSignature,
                    Lambda lambda => new Signature(lambda.Parameters.Select(name => new ParameterInfo(name)).ToArray()),
                    _ => null,
                };
                if (supplied != null && !Arrangement.Fills(call.Target, supplied.Parameters.Count)
                    && (contract.IsCallback ? !ParameterInfo.FitsCallback(supplied, contract) : !supplied.AcceptsPositionalCall(contract)))
                    throw call.Error(KScript.Syntax.ParameterList.CallbackDoesNotFit(call.Display, parameter.PositionalOnly ? null : parameter.Name, contract, supplied), ErrorTypes.Type);
            }
        }

        /// <summary>
        /// <c>.name</c> arguments, once bound: a function for a parameter that takes one (<c>->map(.title)</c>), the word
        /// for an enum parameter that has it, and otherwise the record's member or the word (see <see cref="DotMembers"/>).
        /// </summary>
        private static CallContext DotArguments(CallContext call, Signature signature)
        {
            bool any = false;
            for (int i = 0; i < call.Args.Count && !any; i++) any = call.Args[i] is DotMember;
            if (!any) return call;
            object[] args = call.Args.ToArray();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] is not DotMember) continue;
                ParameterInfo p = i < signature.Parameters.Count ? signature.Parameters[i] : signature.Parameters.LastOrDefault(x => x.Variadic);
                // A parameter named fn with no type (->map(fn), ->filter(fn)) takes a function too.
                bool takesFunction = p != null && (p.FunctionSignature != null || p.Type is "fn" || p.Type?.StartsWith("fn", StringComparison.Ordinal) == true
                    || p.Type == null && p.Name == "fn");
                bool mayTakeFunction = p == null || p.Type is null or "any";
                args[i] = DotMembers.ForParameter(args[i], takesFunction, p?.Values, mayTakeFunction);
            }
            return new CallContext(call.Interpreter, call.Name, args, call.Named, call.Scope, call.Module, call.IsMethod, call.Skipped)
            {
                ParameterNames = call.ParameterNames,
                Site = call.Site,
            };
        }

        /// <summary>
        /// Binds a call to a list of parameters, as for a &lt;fn&gt; or a lambda. <paramref name="given"/> holds the
        /// positions that received a value. With <paramref name="lenient"/>, extra positional arguments are kept
        /// (lambdas passed to list methods are often given more arguments than they use).
        /// </summary>
        public static IReadOnlyList<object> BindByName(CallContext call, IReadOnlyList<Slot> parameters, out HashSet<int> given, bool lenient = false)
        {
            if (!TryResolve(call, parameters.ToList(), lenient, out object[] args, out HashSet<int> skipped, out Dictionary<string, object> rest, out KScriptException error))
                throw error;
            if (rest.Count > 0) throw UnknownName(call, rest.Keys.First(), parameters.Select(p => p.Name)).AtArgument(rest.Keys.First(), atName: true);
            given = new HashSet<int>(Enumerable.Range(0, args.Length).Where(i => !skipped.Contains(i)));
            return args;
        }

        /// <summary>Names only (lambdas, user functions without declared types).</summary>
        public static IReadOnlyList<object> BindByName(CallContext call, IReadOnlyList<string> parameters, out HashSet<int> given, bool lenient = false) =>
            BindByName(call, parameters.Select(p => new Slot(p, false)).ToList(), out given, lenient);

        /// <summary>
        /// For calls with no parameter list to bind to, bare words can only be pattern literals.
        /// </summary>
        public static CallContext Plain(CallContext call)
        {
            if (!call.Args.Concat(call.Named.Values).Any(a => a is BareWord or BareList or LatePositional)) return call;
            object Value(object a) => a switch
            {
                BareWord { IsMoney: true } money => MoneyLiterals.Read(money.Name),
                BareWord word => Infer(word, call)?.Convert(call.Interpreter) ?? throw NotAValue(call, word, null),
                BareList list => list.Items.Select(Value).ToList(),
                LatePositional late => Value(late.Value),
                _ => a
            };
            return new CallContext(call.Interpreter, call.Name, call.Args.Select(Value).ToList(),
                call.Named.ToDictionary(p => p.Key, p => Value(p.Value)), call.Scope, call.Module, call.IsMethod, call.Skipped);
        }

        private static PatternLiteral Infer(BareWord word, CallContext call) =>
            word.IsIdentifier || word.IsCompound ? Interpreter.InferredLiteral(word.Name, call.Scope, call.Module) : null;

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Signature, Tuple<int, List<Slot>>> SlotCache = new();

        // A signature's slots never change (TryResolve only reads them), so each signature makes its list once.
        private static List<Slot> SlotsOf(Signature signature)
        {
            int now = NativeTypes.Version;
            if (SlotCache.TryGetValue(signature, out Tuple<int, List<Slot>> cached) && cached.Item1 == now) return cached.Item2;
            List<Slot> slots = signature.Parameters.Select(Slot.From).ToList();
            SlotCache.AddOrUpdate(signature, Tuple.Create(now, slots));
            return slots;
        }

        private static IEnumerable<Signature> Ordered(CallableInfo info, CallContext call)
        {
            if (info.Signatures.Count == 1) return info.Signatures;
            // Signatures that know every name first, then the rest (so the error comes from the closest one).
            List<ArgumentShape> shapes = ShapesOf(call, out _);
            return BindingPlan.Order(info.Signatures.Select(s => s.BindingSlots).ToList(), shapes)
                .Select(i => info.Signatures[i]);
        }

        /// <summary>The call's arguments as written, for <see cref="BindingPlan"/>: those in their places, then the named ones. <paramref name="values"/> holds each one's value.</summary>
        private static List<ArgumentShape> ShapesOf(CallContext call, out List<object> values)
        {
            var shapes = new List<ArgumentShape>();
            values = new List<object>();
            foreach (object a in call.Args)
            {
                switch (a)
                {
                    case LatePositional late:
                        shapes.Add(new ArgumentShape(ArgumentForm.Late));
                        values.Add(late.Value);
                        break;
                    case BareWord word:
                        shapes.Add(new ArgumentShape(ArgumentForm.Bare, Word: word.Name, Negated: word.Negated, AfterNamed: word.AfterNamed));
                        values.Add(word);
                        break;
                    default:
                        shapes.Add(new ArgumentShape(ArgumentForm.Value));
                        values.Add(a);
                        break;
                }
            }
            foreach (KeyValuePair<string, object> pair in call.Named)
            {
                BareWord word = pair.Value as BareWord;
                shapes.Add(new ArgumentShape(ArgumentForm.Named, pair.Key, word?.Name, word?.Negated ?? false));
                values.Add(pair.Value);
            }
            return shapes;
        }

        /// <summary>A call that passed two members of a one-of group, or none of a required one.</summary>
        private static string GroupProblem(CallContext call, Signature signature, object[] args, HashSet<int> skipped, out string member)
        {
            member = null;
            foreach (List<ParameterInfo> group in signature.Groups)
            {
                // Exactly one passed, or none of an optional group: nothing to say, and nothing to build a message from.
                int count = 0;
                foreach (ParameterInfo p in group)
                {
                    int i = IndexOf(signature, p);
                    if (i < args.Length && !skipped.Contains(i) && Values.Unwrap(args[i]) is not (null or false)) count++;
                }
                if (count == 1 || count == 0 && group[0].GroupOptional) continue;
                List<ParameterInfo> passed = group.Where(p =>
                {
                    int i = IndexOf(signature, p);
                    // null, and false for a yes/no member (delete: false), pass nothing.
                    return i < args.Length && !skipped.Contains(i) && Values.Unwrap(args[i]) is not (null or false);
                }).ToList();
                if (KScript.Syntax.ParameterList.GroupProblem(call.Display, group.Select(p => p.Name).ToList(), group[0].GroupOptional, passed.Count) is string problem)
                {
                    // Two of the group: the second is the one too many.
                    member = passed.Count > 1 ? passed[1].Name : null;
                    return problem;
                }
            }
            return null;
        }

        private static int IndexOf(Signature signature, ParameterInfo parameter)
        {
            for (int i = 0; i < signature.Parameters.Count; i++)
                if (ReferenceEquals(signature.Parameters[i], parameter)) return i;
            return -1;
        }

        private static KScriptException NamedOnlyError(CallContext call, Slot slot) =>
            new KScriptException($"{call.Display} takes '{slot.Name}' by name, as one of a group: write {slot.Name}: and the value.", ErrorTypes.Argument);

        private static bool TryResolve(CallContext call, List<Slot> slots, bool lenient, out object[] args, out HashSet<int> skipped,
            out Dictionary<string, object> rest, out KScriptException error, bool keepBare = false, bool infer = true)
        {
            args = null;
            skipped = new HashSet<int>();
            rest = new Dictionary<string, object>(StringComparer.Ordinal);
            error = null;

            bool hasPatterns = false;
            object InferredValue(BareWord word, Slot slot)
            {
                if (word.IsMoney && slot?.IsEnum != true && infer) return MoneyLiterals.Read(word.Name);
                if (!infer || slot?.IsEnum == true || Infer(word, call) is not PatternLiteral match) return null;
                hasPatterns = true;
                return match;
            }

            // Which argument goes where is the plan's (the editor checks calls with the same plan); the values are ours.
            List<ArgumentShape> shapes = ShapesOf(call, out List<object> values);
            var inferred = new Dictionary<int, object>();
            BindingPlan plan = BindingPlan.Make(slots.Select(s => s.Plan).ToList(), shapes, new BindingOptions
            {
                KeepBare = keepBare,
                Lenient = lenient,
                Infers = (i, slot) => InferredValue((BareWord)values[i], slot >= 0 ? slots[slot] : null) is object value && inferred.TryAdd(i, value),
            });
            if (!plan.Fits)
            {
                error = ProblemError(call, plan.Problems[0], slots, shapes, values);
                return false;
            }

            var bound = new List<object>();
            var given = new HashSet<int>();
            foreach (ArgumentBinding b in plan.Bindings)
            {
                object value = b.Role switch
                {
                    BindingRole.Word => b.Text,
                    BindingRole.Flag => !shapes[b.Argument].Negated,
                    BindingRole.Inferred => inferred[b.Argument],
                    _ => values[b.Argument],
                };
                if (b.Position < 0)
                {
                    rest[shapes[b.Argument].Name] = value;
                    continue;
                }
                while (bound.Count <= b.Position) bound.Add(null);
                bound[b.Position] = value;
                given.Add(b.Position);
            }
            for (int i = 0; i < bound.Count; i++)
                if (!given.Contains(i)) skipped.Add(i);

            // A list's declared item type takes priority over pattern inference.
            List<object> BindList(BareList list, Slot slot, out KScriptException problem)
            {
                problem = null;
                if (keepBare && slot?.IsEnumList != true) return list.Items.ToList();
                var items = new List<object>(list.Items.Count);
                foreach (object item in list.Items)
                {
                    if (!(item is BareWord word))
                    {
                        items.Add(item);
                        continue;
                    }
                    object value;
                    if (slot?.IsType == true && !word.Negated)
                        value = word.Name;
                    else if (slot?.IsEnumList == true)
                        value = word.Negated ? null : slot.ItemValues.FirstOrDefault(v => string.Equals(v, word.Name.Trim(), StringComparison.OrdinalIgnoreCase));
                    else if (slot?.RawItemText != null && !word.Negated && (slot.RawItemText == "handle" || !word.Name.StartsWith('@')))
                        value = word.Name;
                    else
                        value = InferredValue(word, null);
                    if (value == null)
                    {
                        problem = slot?.IsEnumList == true
                            ? new KScriptException($"'{word.Name}' isn't {slot.TypeName}." + Hint(word.Name, slot.ItemValues) + $" Use {Or(slot.ItemValues)}.", ErrorTypes.Argument)
                            : NotAValue(call, word, null);
                        return null;
                    }
                    items.Add(value);
                }
                return items;
            }
            for (int i = 0; i < bound.Count; i++)
            {
                if (!(bound[i] is BareList list)) continue;
                Slot slot = i < slots.Count ? slots[i] : slots.LastOrDefault(s => s.Variadic);
                bound[i] = BindList(list, slot, out error);
                if (error != null) return false;
            }
            foreach (string key in rest.Where(r => r.Value is BareList).Select(r => r.Key).ToList())
            {
                rest[key] = BindList((BareList)rest[key], null, out error);
                if (error != null) return false;
            }

            for (int i = 0; i < slots.Count; i++)
            {
                Slot slot = slots[i];
                bool has = i < bound.Count && !skipped.Contains(i);
                if (has && slot.IsEnum && Values.Unwrap(bound[i]) is string text)
                {
                    if (EnumValue(slot, text) is not string canonical)
                    {
                        error = new KScriptException($"'{text}' isn't " + (slot.TypeName != null ? $"{slot.TypeName}." : $"a valid {slot.Name} for {call.Display}.") + Hint(text, slot.Values) + $" Use {Or(slot.Values)}.", ErrorTypes.Argument)
                            .AtArgument(slot.Name, i);
                        return false;
                    }
                    bound[i] = canonical;
                }
            }

            // Conversion may execute user normalization and validation. Run it once, after this signature succeeds.
            object Convert(object value)
            {
                if (value is PatternLiteral word) return word.Convert(call.Interpreter);
                if (value is List<object> list && list.Any(item => item is PatternLiteral))
                    return list.Select(item => item is PatternLiteral w ? w.Convert(call.Interpreter) : item).ToList();
                return value;
            }
            args = hasPatterns ? bound.Select(Convert).ToArray() : bound.ToArray();
            if (hasPatterns)
                foreach (string key in rest.Keys.ToList()) rest[key] = Convert(rest[key]);
            return true;
        }

        /// <summary>The enum value <paramref name="word"/> names (ignoring case and spaces), or null.</summary>
        private static string EnumValue(Slot slot, string word) => slot?.Plan.Match(word);

        /// <summary>The runtime's words for the first problem a plan has.</summary>
        private static KScriptException ProblemError(CallContext call, BindingProblem problem, List<Slot> slots, List<ArgumentShape> shapes, List<object> values)
        {
            KScriptException error = ProblemWords(call, problem, slots, values);
            bool atName = problem.Kind is BindingProblemKind.UnknownName or BindingProblemKind.GivenTwice;
            if (problem.Kind == BindingProblemKind.TooMany) return error.AtArgument(null, slots.Count);
            if (problem.Argument >= 0 && problem.Argument < shapes.Count)
                return shapes[problem.Argument].Form == ArgumentForm.Named
                    ? error.AtArgument(shapes[problem.Argument].Name, atName: atName)
                    : error.AtArgument(null, problem.Argument, atName);
            return problem.Name != null ? error.AtArgument(problem.Name, atName: atName) : error;
        }

        private static KScriptException ProblemWords(CallContext call, BindingProblem problem, List<Slot> slots, List<object> values)
        {
            Slot slot = problem.Slot >= 0 ? slots[problem.Slot] : null;
            string Count(int n) => $"{n} argument{(n == 1 ? string.Empty : "s")}";
            switch (problem.Kind)
            {
                case BindingProblemKind.NotAValue:
                    return NotAValue(call, (BareWord)values[problem.Argument], slot, slots);
                case BindingProblemKind.TooMany:
                    return new KScriptException($"{call.Display} takes {Count(slots.Count)} but was given {problem.Count}.", ErrorTypes.Argument);
                case BindingProblemKind.NamedOnly:
                    return NamedOnlyError(call, slot);
                case BindingProblemKind.PositionalOnly:
                    return new KScriptException(KScript.Syntax.ParameterList.CallbackByName(call.Display, slot?.Callback), ErrorTypes.Argument);
                case BindingProblemKind.UnknownName:
                    return UnknownName(call, problem.Name, slots.Where(s => !s.Variadic).Select(s => s.Name));
                case BindingProblemKind.GivenTwice:
                    return new KScriptException(problem.FirstInPlace
                        ? $"{call.Display} was given '{problem.Name}' twice: as argument {problem.Slot + 1} and {(problem.AsFlag ? "as a flag" : "by name")}."
                        : $"{call.Display} was given '{problem.Name}' twice.", ErrorTypes.Argument);
                case BindingProblemKind.NoSlotLeft:
                    return new KScriptException($"{call.Display} takes {Count(slots.Count)}, and has no parameter left for {Values.Describe(values[problem.Argument])}.", ErrorTypes.Argument);
                default:
                    return new KScriptException($"{call.Display} needs a value for '{slot?.Name}'.", ErrorTypes.Argument);
            }
        }

        private static string Or(IEnumerable<string> values)
        {
            List<string> list = values.ToList();
            return list.Count <= 1 ? string.Concat(list) : string.Join(", ", list.Take(list.Count - 1)) + " or " + list[list.Count - 1];
        }

        private static string Hint(string word, IEnumerable<string> names)
        {
            string close = Spelling.Closest(word, names);
            return close != null ? $" Did you mean {close}?" : string.Empty;
        }

        private static KScriptException NotAValue(CallContext call, BareWord bare, Slot slot, IReadOnlyList<Slot> slots = null)
        {
            string message;
            if (bare.Negated || bare.AfterNamed)
            {
                IEnumerable<string> names = slots?.Where(s => !s.Variadic && !s.PositionalOnly).Select(s => s.Name) ?? Enumerable.Empty<string>();
                message = $"{call.Display} has no flag '{bare.Name}'." + Hint(bare.Name, names)
                    + (slots != null && slots.Count > 0 ? $" Its parameters are: {string.Join(", ", names)}." : string.Empty);
            }
            else if (slot?.IsEnum == true)
            {
                message = $"'{bare.Name}' isn't " + (slot.TypeName != null ? $"{slot.TypeName}." : $"a valid {slot.Name} for {call.Display}.") + Hint(bare.Name, slot.Values) + $" Use {Or(slot.Values)}.";
            }
            else
            {
                string close = slots == null ? null : Spelling.Closest(bare.Name, slots.Where(s => !s.Variadic).Select(s => s.Name));
                if (close != null) return new KScriptException($"{call.Display} has no flag '{bare.Name}'. Did you mean {close}?", ErrorTypes.Name);
                message = $"Unknown name '{bare.Name}' in {call.Display}. Variables start with $ (${bare.Name}), text needs quotes ('{bare.Name}')"
                    + (slots != null && slots.Count > 0 ? $", and a bare word must be one of its parameters ({string.Join(", ", slots.Where(s => !s.Variadic).Select(s => s.Name))}) used as a flag." : ".");
            }
            return new KScriptException(message, slot?.IsEnum == true ? "Argument" : "Name");
        }

        private static KScriptException UnknownName(CallContext call, string name, IEnumerable<string> parameters)
        {
            if (RetiredMembers.Argument(call.Display, name) is string removed) return new KScriptException(removed, ErrorTypes.Retired);
            List<string> names = parameters.ToList();
            string close = Spelling.Closest(name, names);
            string list = names.Count == 0 ? $"{call.Display} takes no named arguments." : $"Its parameters are: {string.Join(", ", names)}.";
            return new KScriptException($"{call.Display} has no parameter named '{name}'." + (close != null ? $" Did you mean {close}?" : string.Empty) + " " + list, ErrorTypes.Argument);
        }
    }
}

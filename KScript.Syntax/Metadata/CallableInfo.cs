namespace KScript.Metadata
{
    /// <summary>A capability an explicitly supplied type must provide.</summary>
    public enum TypeArgumentConstraint { None, DeclaredRecord, Array, Iterable, Mappable }

    public sealed class ParameterInfo
    {
        // A type union: a model, or the name of a table as text. Distinct from a word union such as home|desktop.
        public const string ModelOrString = "model|string";

        public ParameterInfo(string name, bool optional = false, bool variadic = false, string description = null, string type = null, IReadOnlyList<string> values = null)
        {
            Name = name;
            Optional = optional;
            Variadic = variadic;
            Description = description;
            Type = type;
            Values = values ?? Array.Empty<string>();
        }

        public string Name { get; }
        public bool Optional { get; }
        public bool Variadic { get; }
        public string Description { get; }

        /// <summary>The parameter's type when it is declared: bool for a flag (<c>recursive</c> / <c>not recursive</c>), or null.</summary>
        public string Type { get; }

        /// <summary>
        /// The values the parameter allows, when it is an enum (<c>name: home|desktop|downloads</c>). A call may write
        /// them bare: <c>@known_folder(downloads)</c>.
        /// </summary>
        public IReadOnlyList<string> Values { get; }

        /// <summary>Named fields accepted when this parameter is a map. Each field can describe a nested map.</summary>
        public IReadOnlyList<ParameterInfo> Fields { get; init; } = Array.Empty<ParameterInfo>();

        public TypeArgumentConstraint TypeConstraint { get; init; }
        public Signature FunctionSignature { get; init; }

        /// <summary>
        /// A callback written into the parameter list as <c>fn(item, index?)</c>: it is passed in its place, never by name
        /// (<c>->map(fn: ...)</c> is an error), and the hint shows the function it is called with instead of a name.
        /// </summary>
        public bool PositionalOnly { get; init; }

        /// <summary>
        /// For a callback (<c>fn(total, item)</c>): the function a call passes takes every parameter the callback is
        /// always given and needs no more than it can be given. Names don't matter: fn(sum, n) fits fn(total, item).
        /// </summary>
        public static bool FitsCallback(Signature supplied, Signature contract) =>
            supplied.MaxArgs >= contract.MinArgs && supplied.MinArgs <= contract.MaxArgs;

        /// <summary>A field of the result (or its list element) populated by the type argument.</summary>
        public string ResultField { get; init; }

        /// <summary>The default value and an example value, written as KScript expressions for the reference.</summary>
        public string DefaultValue { get; init; }
        public string Example { get; init; }

        /// <summary>Set when the parameter is deprecated; it still works, with a warning.</summary>
        public Deprecation Deprecated { get; internal set; }

        /// <summary>
        /// Which one-of group the parameter is in, or -1. A call passes exactly one member of a group, by name
        /// (<c>post|put|patch|delete: any</c>), or at most one when <see cref="GroupOptional"/>.
        /// </summary>
        public int Group { get; init; } = -1;

        public bool GroupOptional { get; init; }

        public bool InGroup => Group >= 0;

        public bool IsFlag => Type == KType.Bool;

        /// <summary>
        /// How a bare word given for it is read as text: "handle" (<c>@kyle</c> too), "word" or "slash" for a native
        /// type written without quotes, or null when a bare word is a name. A port's values are numbers, so a bare word
        /// there is a name.
        /// A type parameter (<c>as: int</c>) reads a bare word as the type's name.
        /// </summary>
        public string RawText
        {
            get
            {
                // Read on every call that binds by name, so it is worked out once per registry version.
                (int version, string text) cached = rawText;
                if (cached.version == NativeTypes.Version + 1) return cached.text;
                int now = NativeTypes.Version;
                string text = Type is "word" or KType.Type ? "word" : NativeTypes.Get(Type) is { TakesBareWords: true } native ? native.RawKind : null;
                rawText = (now + 1, text);
                return text;
            }
        }

        private (int, string) rawText;

        /// <summary>
        /// Declared <c>string(min: 1)</c>: text with something in it. The binder refuses null, a value that isn't text,
        /// and blank text, with one message, so the handler never checks it again.
        /// </summary>
        public bool IsNonEmptyText => nonEmptyText ??= Type != null && Type.Replace(" ", string.Empty) == "string(min:1)";

        private bool? nonEmptyText;

        public bool AcceptsModel => Type is KType.Model or ModelOrString;

        public string Label => PositionalOnly && FunctionSignature != null ? FunctionSignature.FunctionLabel + (Optional ? "?" : string.Empty)
            : (Variadic ? Name + "..." : Optional ? Name + "?" : Name)
            + (Values.Count > 0 ? ": " + WordUnion.Write(Values) : Type != null ? ": " + (FunctionSignature?.FunctionLabel ?? Type) : string.Empty);
    }

    /// <summary>One way to call a command or method.</summary>
    public sealed class Signature
    {
        public Signature(params ParameterInfo[] parameters) => Parameters = parameters;

        public IReadOnlyList<ParameterInfo> Parameters { get; }

        private Tuple<int, IReadOnlyList<BindingSlot>> bindingSlots;

        /// <summary>The parameters as <see cref="BindingPlan"/> sees them, made once (per native type registry version).</summary>
        public IReadOnlyList<BindingSlot> BindingSlots
        {
            get
            {
                Tuple<int, IReadOnlyList<BindingSlot>> cached = bindingSlots;
                int now = NativeTypes.Version;
                if (cached != null && cached.Item1 == now) return cached.Item2;
                IReadOnlyList<BindingSlot> slots = Parameters.Select(BindingSlot.From).ToList();
                bindingSlots = Tuple.Create(now, slots);
                return slots;
            }
        }

        private IReadOnlyList<string> parameterNames;

        /// <summary>The parameters' names, in order.</summary>
        public IReadOnlyList<string> ParameterNames => parameterNames ??= Parameters.Select(p => p.Name).ToList();

        /// <summary>
        /// A parameter whose bare words are values (home|desktop) or which is in a one-of group. Not kept: an enum
        /// declared later gives a parameter of its type words it didn't have.
        /// </summary>
        public bool HasWordsOrGroups => Parameters.Any(p => p.Values.Count > 0 || p.InGroup);

        public int MinArgs => minArgs >= 0 ? minArgs : minArgs = Parameters.Count(p => !p.Optional && !p.Variadic);

        public int MaxArgs => maxArgs >= 0 ? maxArgs : maxArgs = Parameters.Any(p => p.Variadic) ? int.MaxValue : Parameters.Count;

        private int minArgs = -1, maxArgs = -1;

        /// <summary>Whether this signature can take all arguments supplied by a fixed positional call.</summary>
        public bool AcceptsPositionalCall(Signature call)
        {
            int count = call.Parameters.Count;
            if (count > MaxArgs || Parameters.Skip(count).Any(p => !p.Optional && !p.Variadic)) return false;
            for (int i = 0; i < count; i++)
            {
                ParameterInfo supplied = call.Parameters[i];
                ParameterInfo accepted = Parameters[Math.Min(i, Parameters.Count - 1)];
                string type = accepted.Type is string written ? KScript.Syntax.Text.TypeText.WithoutOptional(written) : null;
                if (accepted.Values.Count != 0 || (type != null && type != "any" && type != supplied.Type)) return false;
            }
            return true;
        }

        public string FunctionLabel => $"fn({Label})";

        /// <summary>A callback's parameters, written without types (fn(total, item)): a function fits it by how many it takes, see <see cref="ParameterInfo.FitsCallback"/>.</summary>
        public bool IsCallback => Parameters.All(p => p.Type == null && !p.InGroup);

        /// <summary>The parameters as written, with each one-of group as one entry: <c>url, post|put?: any</c>.</summary>
        public string Label => KScript.Syntax.ParameterList.Label(Parameters, p => p.Group, p => p.GroupOptional, p => p.Name,
            p => p.Values.Count > 0 ? WordUnion.Write(p.Values) : p.Type, p => p.Label);

        /// <summary>The members of each one-of group, in order.</summary>
        public IEnumerable<List<ParameterInfo>> Groups => groups ??= Parameters.Where(p => p.InGroup).GroupBy(p => p.Group).Select(g => g.ToList()).ToList();

        private List<List<ParameterInfo>> groups;

        /// <summary>
        /// Parses "a, b?, rest..." into a signature. A parameter may give a type, "recursive?: bool", or the values it
        /// allows, "name: home|desktop|downloads".
        /// </summary>
        public static Signature Parse(string parameters)
        {
            if (string.IsNullOrWhiteSpace(parameters))
            {
                return new Signature();
            }
            if (parameters.Contains('|') && KScript.Syntax.ParameterList.Read(parameters) is var entries && entries.Any(e => e.InGroup))
            {
                // One-of groups: "url, post|put|patch|delete?: any", "(delay: duration | at: date)?".
                return new Signature(entries.Select(e => e.InGroup
                    ? new ParameterInfo(e.Name, optional: true, type: e.Type) { Group = e.Group, GroupOptional = e.GroupOptional }
                    : Parse(parameters.Substring(e.Start, e.Length)).Parameters[0]).ToArray());
            }
            return new Signature(KScript.Syntax.Markup.ScriptConverter.SplitTopLevel(parameters).Select(p => p.Trim()).Select(p =>
            {
                // A callback in its place: fn(item, index?), or fn(item)? when it may be left out.
                if (p.StartsWith("fn(", StringComparison.Ordinal))
                {
                    bool optional = p.EndsWith(")?", StringComparison.Ordinal);
                    string inner = p.Substring(3, p.LastIndexOf(')') - 3);
                    return new ParameterInfo("fn", optional: optional, type: KType.Fn) { FunctionSignature = Parse(inner), PositionalOnly = true };
                }
                string type = null;
                string[] values = null;
                int colon = p.IndexOf(':');
                if (colon >= 0)
                {
                    string spec = p.Substring(colon + 1).Trim();
                    p = p.Substring(0, colon).Trim();
                    // A word union (form?: NFC|NFD) lists the words the parameter allows; a union with a type in
                    // it (table: model|string) is a type like any other.
                    if (WordUnion.Words(spec) is IReadOnlyList<string> words)
                    {
                        values = words.ToArray();
                        type = KType.String;
                    }
                    else if (spec.StartsWith("fn(", StringComparison.Ordinal) && spec.EndsWith(')'))
                    {
                        // A named callback: by?: fn(item).
                        Signature callback = Parse(spec.Substring(3, spec.Length - 4));
                        return p.EndsWith("?") ? new ParameterInfo(p.Substring(0, p.Length - 1), optional: true, type: KType.Fn) { FunctionSignature = callback }
                            : new ParameterInfo(p, type: KType.Fn) { FunctionSignature = callback };
                    }
                    else
                    {
                        type = spec;
                    }
                }
                return p.EndsWith("...") ? new ParameterInfo(p.Substring(0, p.Length - 3), variadic: true, type: type, values: values)
                    : p.EndsWith("?") ? new ParameterInfo(p.Substring(0, p.Length - 1), optional: true, type: type, values: values)
                    : new ParameterInfo(p, type: type, values: values);
            }).ToArray());
        }
    }

    public enum CallableKind
    {
        Command,
        Method,
        Function,
    }

    /// <summary>A command (<c>@name()</c>), a method (<c>->name()</c>) or a user function.</summary>
    public sealed class CallableInfo
    {
        public CallableInfo(CallableKind kind, string name, string description, IReadOnlyList<Signature> signatures)
        {
            Kind = kind;
            Name = name;
            Description = description;
            Signatures = signatures;
        }

        public CallableKind Kind { get; }
        public string Name { get; }
        public string Description { get; init; }
        public IReadOnlyList<Signature> Signatures { get; }

        /// <summary>A short usage example, shown in hover.</summary>
        public string Example { get; set; }

        /// <summary>Set when the command or method is deprecated; it still works, with a warning.</summary>
        public Deprecation Deprecated { get; internal set; }

        /// <summary>Notes for coding agents (<c>kscript agents</c>), or null.</summary>
        public AgentNotes Agent { get; set; }

        /// <summary>For methods: the type the method is for.</summary>
        public string ReceiverType { get; init; } = KType.Any;

        /// <summary>The type of the result, when known.</summary>
        public string ReturnType { get; init; } = KType.Any;

        /// <summary>
        /// The result's shape, written like a type, when its fields are known: <c>{ id: string, email: email }</c> or
        /// <c>list&lt;{ id: string, name: string }&gt;</c>. The editor uses it for completion and hover after the call
        /// (<c>@user().</c>, a loop over <c>@api_tokens()</c>). Null when only <see cref="ReturnType"/> is known.
        /// </summary>
        public string ReturnShape { get; set; }

        /// <summary>
        /// True when names the signature doesn't list, and words without quotes, mean something to the call itself, as
        /// columns and values do in <c>User->where(role: admin)</c>: they reach it as they are instead of being an error.
        /// </summary>
        public bool KeepsBareWords { get; set; }

        /// <summary>
        /// The handler reads its arguments as given, in the looser forms it accepts on purpose, so the binder doesn't
        /// convert them by their declared types (see <c>ArgumentTypes</c> in KScript.Core).
        /// </summary>
        public bool KeepsArgumentsAsGiven { get; set; }

        /// <summary>
        /// The call runs its function arguments for what they do and ignores what they give (<c>->each(fn(item) { ... })</c>),
        /// so a block function without a <c>return</c> is fine there. Everywhere else, the call uses the value.
        /// </summary>
        public bool IgnoresCallbackResult { get; set; }

        /// <summary>What the command or method is to the editor (SQL, a policy question), declared where it is registered; see <see cref="CallableRole"/>.</summary>
        public CallableRole Role { get; set; }

        /// <summary>True if the callable is in the KScript 2 design but no package implements it yet.</summary>
        public bool Planned => Package == null && Kind != CallableKind.Function;

        /// <summary>The package that provides the command or method (KScript.Core, KScript.Math...), or null while planned.</summary>
        public string Package { get; internal set; }

        public int MinArgs => minArgs >= 0 ? minArgs : minArgs = Signatures.Count == 0 ? 0 : Signatures.Min(s => s.MinArgs);
        public int MaxArgs => maxArgs >= 0 ? maxArgs : maxArgs = Signatures.Count == 0 ? int.MaxValue : Signatures.Max(s => s.MaxArgs);

        private int minArgs = -1, maxArgs = -1;

        public string Prefix => Kind == CallableKind.Method ? "->" : "@";

        public IEnumerable<string> Labels => Signatures.Select(s => $"{Prefix}{Name}({s.Label})");
    }
}

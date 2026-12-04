using KScript.Metadata;
using System.Globalization;
using System.Text;

using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Runtime
{
    /// <summary>
    /// A type as written where a type goes: <c>string</c>, <c>int</c>, <c>Repo</c>, <c>Repo[]</c>, <c>string?</c> or
    /// <c>Repo[][]?</c>. <c>[]</c> is a list of the type before it, and a trailing <c>?</c> allows null.
    /// </summary>
    public sealed class TypeRef
    {
        private TypeRef(string name, int listDepth, bool optional, IKObject inline, TypeRef argBase = null, IReadOnlyDictionary<string, object> args = null, string argsText = null, TypeRef setItem = null)
        {
            SetItem = setItem;
            Name = name;
            ListDepth = listDepth;
            Optional = optional;
            Inline = inline;
            ArgBase = argBase;
            Args = args;
            ArgsText = argsText;
        }

        /// <summary>The type's name, without <c>[]</c> or <c>?</c>.</summary>
        public string Name { get; }

        /// <summary>How many <c>[]</c> follow the name.</summary>
        public int ListDepth { get; }

        /// <summary>True when the type ends in <c>?</c>: null and missing values are allowed.</summary>
        public bool Optional { get; }

        /// <summary>
        /// The type itself, when it is already known: an object inside a <c>sample</c> file, a field's own rules
        /// (<c>&lt;field min="1"&gt;</c>), or a type given as a value.
        /// </summary>
        internal IKObject Inline { get; }

        /// <summary>
        /// For a type given arguments where it is used, such as <c>uuid(v: 4)</c> or <c>string[](max: 5)</c>: the
        /// type before the brackets. Its items (at <see cref="ListDepth"/> 0) are that type with <see cref="Args"/> as rules.
        /// </summary>
        public TypeRef ArgBase { get; }

        /// <summary>For <c>set(of: string)</c>: the type of each item, which every item is converted to. Null for a plain <c>set</c>.</summary>
        public TypeRef SetItem { get; }

        /// <summary>The arguments: plain values by name, such as v = 4.</summary>
        public IReadOnlyDictionary<string, object> Args { get; }

        private string ArgsText { get; }

        /// <summary>A built-in type such as string or int, rather than an &lt;enum&gt; or a &lt;type&gt;.</summary>
        public bool IsBuiltIn => Inline == null && Args == null && Values.IsDeclarable(Name);

        /// <summary>Just a name: no <c>[]</c> and no <c>?</c>.</summary>
        public bool IsSimple => ListDepth == 0 && !Optional;

        /// <summary>
        /// A type made from other types (see <see cref="DerivedTypes"/>): <c>Post.fields</c>, <c>Post.title</c>,
        /// <c>draft|live</c> or <c>int|uuid</c>, with or without arguments (<c>Post.fields(except: [body])</c>).
        /// </summary>
        public bool IsDerived => Inline == null && (DerivedTypes.IsDerivedName(Name) || ArgBase?.IsDerived == true);

        internal static TypeRef Of(RecordType type, int listDepth = 0, bool optional = false) => new TypeRef(type.Name, listDepth, optional, type);

        internal static TypeRef Of(RefinedType type, int listDepth = 0, bool optional = false) => new TypeRef(type.Name, listDepth, optional, type);

        internal static TypeRef Any(bool optional = false) => new TypeRef("any", 0, optional, null);

        internal TypeRef WithOptional(bool optional) => optional == Optional ? this : new TypeRef(Name, ListDepth, optional, Inline, ArgBase, Args, ArgsText, SetItem);

        internal TypeRef Item => new TypeRef(Name, ListDepth - 1, false, Inline, ArgBase, Args, ArgsText, SetItem);

        /// <summary>The underlying type after following refinements and rules. Lists give "list".</summary>
        internal string Root(Scope scope)
        {
            TypeRef type = this;
            while (type.ListDepth == 0)
            {
                if (type.ArgBase != null) { type = type.ArgBase; continue; }
                if (type.IsBuiltIn) return type.Name;
                object definition = type.Inline ?? (type.IsDerived ? type.TryDerived(scope) : scope != null && scope.TryGet(type.Name, out object value) ? value : null);
                if (definition is not RefinedType refined) return type.Name;
                type = refined.Base;
                scope = refined.Closure;
            }
            return "list";
        }

        internal string RuntimeName(Scope scope)
        {
            var element = new TypeRef(Name, 0, false, Inline, ArgBase, Args, ArgsText, SetItem);
            string name = element.Root(scope) switch
            {
                "int" or "float" or "port" => "number",
                "text" => "string",
                "list" => "any[]",
                string root => root,
            };
            return name + string.Concat(Enumerable.Repeat("[]", ListDepth));
        }

        private TypeRef ListOf() => new TypeRef(Name, ListDepth + 1, false, Inline, ArgBase, Args, ArgsText, SetItem);

        private TypeRef WithArgs(IReadOnlyDictionary<string, object> args, string text) => new TypeRef(Name, 0, false, null, this, args, text.Trim());

        private RefinedType refined;
        private Scope refinedScope;

        /// <summary>The type with its arguments as rules, on top of the project's defaults for a built-in type.</summary>
        internal RefinedType Refined(Scope scope, Module module)
        {
            if (refined != null && refinedScope == scope) return refined;
            TypeRules rules = TypeRules.FromOptions(Args, out string error) ?? throw new KScriptException($"{this}: {error}", ErrorTypes.Type);
            TypeRef baseType = ArgBase;
            if (baseType.IsBuiltIn)
            {
                // The arguments replace the project's defaults for the type rather than adding to them.
                rules = rules.Over(TypeDefaults.For(module, baseType.Name));
                baseType = baseType.WithoutDefaults();
            }
            var type = new RefinedType(ToItemString(), baseType, rules, null, scope, module);
            if (rules.ProblemFor(type.Root(), ToItemString()) is string problem) throw new KScriptException(problem, ErrorTypes.Type);
            refinedScope = scope;
            return refined = type;
        }

        /// <summary>True for a built-in type that ignores the project's defaults (they were merged into its arguments).</summary>
        internal bool NoDefaults { get; private init; }

        internal TypeRef WithoutDefaults() => new TypeRef(Name, ListDepth, Optional, Inline, ArgBase, Args, ArgsText, SetItem) { NoDefaults = true };

        // A type's text means the same until a package registers another native type, and a function call asks for each
        // parameter's type every time, so parsed types are kept (null included) for the registry version they were read under.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Version, TypeRef Type)> parsed =
            new System.Collections.Concurrent.ConcurrentDictionary<string, (int, TypeRef)>(StringComparer.Ordinal);

        /// <summary>Parses a type, or returns null when <paramref name="text"/> isn't one.</summary>
        public static TypeRef Parse(string text)
        {
            string key = text ?? string.Empty;
            int version = KScript.Metadata.NativeTypes.Version;
            if (parsed.TryGetValue(key, out var known) && known.Version == version) return known.Type;
            TypeRef type = ParseText(key);
            if (parsed.Count > 4096) parsed.Clear();
            parsed[key] = (version, type);
            return type;
        }

        private static TypeRef ParseText(string text)
        {
            string t = (text ?? string.Empty).Trim();
            // draft|int[]: each member of a union has its own [] and ?, so (draft|int)[] is a list of the union.
            if (DerivedTypes.IsUnion(t)) return DerivedTypes.Canonical(t) is string union ? new TypeRef(union, 0, false, null) : null;
            // string(min: 1)[] is a list of such strings, string[](max: 5) a short list.
            if (TypeText.Read(t) is not TypeText written) return null;
            string head = written.Head;
            if (written.IsGroup)
            {
                // (int|uuid)[]: brackets around the whole type group it.
                head = head.Substring(1, head.Length - 2).Trim();
                // A group holding a list or optional type keeps it as a whole: (int[]|uuid).
                if (TypeText.Members(head).Count == 1 && Parse(head) is TypeRef inner && !inner.IsSimple && written.Suffixes.Count == 0)
                    return written.Optional ? inner.WithOptional(true) : inner;
            }
            if (DerivedTypes.Canonical(head) is not string name) return null;
            var type = new TypeRef(name, 0, false, null);
            foreach (string suffix in written.Suffixes)
            {
                if (suffix == "[]")
                {
                    type = type.ListOf();
                    continue;
                }
                string inside = suffix.Substring(1, suffix.Length - 2);
                // set(of: string): a set whose items are each converted to the type after of:.
                if (type.Name == KType.Set && type.ListDepth == 0 && type.SetItem == null && type.Args == null)
                {
                    if (SetItemOf(inside) is not TypeRef item) return null;
                    type = new TypeRef(KType.Set, 0, false, null, setItem: item);
                    continue;
                }
                IReadOnlyDictionary<string, object> args = ParseArgs(inside);
                if (args == null) return null;
                type = type.WithArgs(args, inside);
            }
            return written.Optional ? type.WithOptional(true) : type;
        }

        /// <summary>The item type in <c>of: string</c>, the inside of <c>set(of: string)</c>, or null when it isn't written so.</summary>
        internal static TypeRef SetItemOf(string inside) => TypeText.SetItemInside(inside) is string item ? Parse(item) : null;

        /// <summary><c>v: 4, domains: ['example.com']</c> as plain values by name, or null if they aren't plain.</summary>
        internal static IReadOnlyDictionary<string, object> ParseArgs(string text)
        {
            ParseResult parsed = ExpressionParser.ParseExpression("{" + text + "}");
            if (!parsed.Success || parsed.Root is not MapNode map) return null;
            var options = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (MapEntryNode entry in map.Entries)
            {
                if (entry.Key == "rates" && entry.Value is MapNode rates)
                {
                    var table = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (MapEntryNode currency in rates.Entries)
                    {
                        object rate = TypeRules.PlainValue(currency.Value);
                        if (rate is TypeRules.Unplain || !table.TryAdd(currency.Key, rate)) return null;
                    }
                    options[entry.Key] = table;
                    continue;
                }
                object value = TypeRules.PlainValue(entry.Value);
                if (value is TypeRules.Unplain) return null;
                options[entry.Key] = value;
            }
            return options;
        }

        private string ToItemString() => SetItem != null ? $"set(of: {SetItem})" : Args != null ? ArgBase + "(" + ArgsText + ")" : Name;

        /// <summary>What a derived type (<c>Post.title</c>, <c>a|b</c>) is in <paramref name="scope"/>, or null when it can't be found.</summary>
        internal object TryDerived(Scope scope)
        {
            if (scope == null) return null;
            try
            {
                return Shapes.Resolve(this, scope, null);
            }
            catch (KScriptException)
            {
                return null;
            }
        }

        private object derived;
        private Scope derivedScope;

        /// <summary>What a derived type is, worked out once for each scope it is used in.</summary>
        internal object Derived(Scope scope, Module module)
        {
            if (derived != null && derivedScope == scope) return derived;
            object resolved = DerivedTypes.Resolve(this, scope, module);
            derivedScope = scope;
            return derived = resolved;
        }

        public override string ToString() => (ListDepth > 0 && Args == null && DerivedTypes.IsUnion(Name) ? "(" + Name + ")" : ToItemString()) + string.Concat(Enumerable.Repeat("[]", ListDepth)) + (Optional ? "?" : string.Empty);
    }
}

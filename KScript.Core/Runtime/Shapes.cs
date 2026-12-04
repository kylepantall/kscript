using KScript.Metadata;
using System.Globalization;
using System.Text;

using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Runtime
{
    /// <summary>Checks values against types and turns data into <see cref="Record"/>s.</summary>
    public static partial class Shapes
    {
        /// <summary>The most problems one error lists.</summary>
        public const int MaxProblems = 20;

        /// <summary>
        /// Converts a value to a declared type (<c>&lt;let type&gt;</c>, a <c>&lt;fn&gt;</c> parameter, a field), or fails.
        /// Built-in types fail with one message; records list every problem.
        /// </summary>
        public static object Convert(Interpreter interpreter, object value, string type, string what, Scope scope, Module module)
        {
            TypeRef parsed = TypeRef.Parse(type) ?? throw new KScriptException($"'{type}' isn't a type. Write a name such as string, int or Repo, with [] for a list and ? to allow null.", ErrorTypes.Type);
            return Convert(interpreter, value, parsed, what, scope, module);
        }

        /// <summary>
        /// Converts what a request sent (a path parameter, the query, a form, a JSON body) to a declared type. As
        /// <see cref="Convert(Interpreter, object, string, string, Scope, Module)"/>, but a number has to be exactly
        /// what the type says (1.9 or 1e999 is not an int, and is not cut down to one), and one text given to a list
        /// is a list of one, since ?tag=a and ?tag=a&amp;tag=b must both fit string[].
        /// </summary>
        public static object ConvertRequest(Interpreter interpreter, object value, string type, string what, Scope scope, Module module)
        {
            TypeRef parsed = TypeRef.Parse(type) ?? throw new KScriptException($"'{type}' isn't a type. Write a name such as string, int or Repo, with [] for a list and ? to allow null.", ErrorTypes.Type);
            if (parsed.IsSimple && parsed.IsBuiltIn && parsed.SetItem == null && TypeDefaults.For(module, parsed.Name) == null)
            {
                if (RequestNumberProblem(parsed.Name, value) is string problem) throw new KScriptException($"{what} {problem}", ErrorTypes.Type);
                return Values.ConvertTo(value, parsed.Name, what);
            }
            var mapper = new ShapeMapper(interpreter, scope, module) { FromRequest = true };
            object result = mapper.Convert(value, true, parsed, "$", null, 0);
            mapper.ThrowIfAny(what, parsed);
            return result;
        }

        /// <summary>Why a number a request sent can't be the int, float or number asked for, or null when it can.</summary>
        internal static string RequestNumberProblem(string type, object value)
        {
            if (type is not ("int" or "float" or "number") || !Values.TryNumber(Values.Unwrap(value), out double number)) return null;
            if (!double.IsFinite(number)) return $"needs {(type == "int" ? "an int" : "a " + type)}, but got a number too large to hold.";
            if (type == "int" && number != Math.Truncate(number)) return $"needs a whole number, but got {Values.Describe(value)}.";
            return null;
        }

        /// <summary>
        /// For a function's parameters and result: a number or true/false never becomes the text a string asks for
        /// (<c>@count_trees(1)</c> for <c>input: string</c>), matching what the editor reports. Write <c>'1'</c> or
        /// <c>$n->to_string()</c> to pass it as text.
        /// </summary>
        internal static void CheckText(object value, string type, string what) => CheckText(value, TypeRef.Parse(type), what);

        internal static void CheckText(object value, TypeRef type, string what)
        {
            if (type is not { Name: "string", IsSimple: true, IsBuiltIn: true }) return;
            if (Values.Unwrap(value) is double or System.Numerics.BigInteger or bool or int or long)
                throw new KScriptException($"{what} needs text, but got {Values.Describe(value)}. Write it in quotes, or use ->to_string().", ErrorTypes.Type);
        }

        internal static object Convert(Interpreter interpreter, object value, TypeRef type, string what, Scope scope, Module module, bool normalize = true)
        {
            value = DotMembers.ForType(value, type, scope, module);
            if (type.IsSimple && type.IsBuiltIn && type.SetItem == null && TypeDefaults.For(module, type.Name) == null) return Values.ConvertTo(value, type.Name, what);
            var mapper = new ShapeMapper(interpreter, scope, module, normalize);
            object result = mapper.Convert(value, true, type, "$", null, 0);
            mapper.ThrowIfAny(what, type);
            return result;
        }

        /// <summary>
        /// Maps data to a type given as an argument (<c>as: Repo</c>, <c>Repo()</c>): a type value, or a type
        /// written with [] for a list (Repo[]). A list given to a record type is mapped item by item.
        /// </summary>
        public static object MapAs(Interpreter interpreter, object value, object type, string what, Scope scope = null, Module module = null)
        {
            TypeRef t = TypeArgument(type, scope, module, out Scope s, out Module m);
            if (t.IsSimple && !t.IsBuiltIn && Values.Unwrap(value) is List<object> && Resolve(t, s, m) is RecordType) t = TypeRef.Parse(t.Name + "[]");
            return Convert(interpreter, value, t, what, s, m);
        }

        /// <summary>
        /// For commands and methods that read JSON (<c>@json</c>, <c>->convert(from: json)</c>, <c>@read_json</c>): maps the data
        /// when the call has an <c>as</c> argument at <paramref name="index"/>, otherwise returns it as it is.
        /// </summary>
        public static object MapJson(CallContext call, object data, int index)
        {
            object type = call.Arg(index, "as");
            return type == null ? data : MapAsArgument(call, data, index, "The data");
        }

        /// <summary>Maps the data to the type the call's <c>as</c> argument (at <paramref name="index"/>) names.</summary>
        internal static object MapAsArgument(CallContext call, object data, int index, string what)
        {
            try
            {
                return MapAs(call.Interpreter, data, call.Arg(index, "as"), what, call.Scope, call.Module);
            }
            catch (KScriptException e) when (e.Offset == null && !e.HasLocation)
            {
                // as: Rpo, or data that doesn't fit the type: the run points at the as: argument, not at a field of the data.
                e.Argument = new ArgumentPlace("as", index, false);
                throw;
            }
        }

        /// <summary>The problems that stop <paramref name="value"/> fitting the type, as maps.</summary>
        public static List<object> Problems(Interpreter interpreter, object value, RecordType type)
        {
            var mapper = new ShapeMapper(interpreter, type.Closure, type.Module);
            TypeRef t = TypeRef.Of(type, Values.Unwrap(value) is List<object> ? 1 : 0);
            mapper.Convert(value, true, t, "$", null, 0);
            return mapper.Problems.Select(p => (object)p.ToValue()).ToList();
        }

        /// <summary>The problems that stop <paramref name="value"/> fitting <paramref name="type"/>, as maps.</summary>
        internal static List<object> Problems(Interpreter interpreter, object value, TypeRef type, Scope scope, Module module)
        {
            var mapper = new ShapeMapper(interpreter, scope, module);
            mapper.Convert(value, true, type, "$", null, 0);
            return mapper.Problems.Select(p => (object)p.ToValue()).ToList();
        }

        internal static void CheckTypeArgument(CallContext call, ParameterInfo parameter, object value)
        {
            bool accepts;
            if (parameter.TypeConstraint == TypeArgumentConstraint.DeclaredRecord)
            {
                accepts = value is RecordType { Kind: null };
            }
            else
            {
                TypeRef type = TypeArgument(value, call.Scope, call.Module, out Scope scope, out Module module);
                if (!type.IsBuiltIn) _ = Resolve(type, scope, module);
                string root = type.ListDepth > 0 ? KType.List : type.Name;
                accepts = parameter.TypeConstraint switch
                {
                    TypeArgumentConstraint.Array => root == KType.List,
                    TypeArgumentConstraint.Mappable => root is KType.List or KType.Map || value is RecordType,
                    TypeArgumentConstraint.Iterable => root is (KType.List or KType.Map or KType.Number or KType.String or "int" or "float") || value is RecordType
                        || NativeTypes.Get(root)?.Iterates != null,
                    _ => true,
                };
            }
            if (!accepts)
                throw call.Error($"'{parameter.Name}' requires a type with the {parameter.TypeConstraint} constraint.", ErrorTypes.Type);
        }

        /// <summary>An <c>as:</c> argument: a &lt;type&gt; or &lt;enum&gt; value, or a type written as text.</summary>
        internal static TypeRef TypeArgument(object type, Scope scope, Module module, out Scope resolveIn, out Module resolveModule)
        {
            resolveIn = scope;
            resolveModule = module;
            switch (type)
            {
                case RecordType record:
                    resolveIn = record.Closure;
                    resolveModule = record.Module;
                    return TypeRef.Of(record);
                case EnumType e:
                    return TypeRef.Parse(e.Name);
                case RefinedType refined:
                    resolveIn = refined.Closure;
                    resolveModule = refined.Module;
                    return TypeRef.Of(refined);
                case List<object>:
                    throw new KScriptException("A list type is written as a declaration writes it: as: int[] or as: Repo[].", ErrorTypes.Type);
                case string text:
                    return TypeRef.Parse(text) ?? throw new KScriptException($"'{text}' isn't a type. Write a name such as string, int or Repo, with [] for a list and ? to allow null.", ErrorTypes.Type);
                default:
                    throw new KScriptException($"as: needs a type, such as int, Repo or Repo[], but got {Values.Describe(type)}.", ErrorTypes.Type);
            }
        }

        /// <summary>
        /// What text written raw (unquoted) for <paramref name="type"/> means: "handle" for handle types (so <c>@kyle</c> is a handle),
        /// "word" for types read from text (semantic and refined text types, enums, types with a pattern or parse), or null
        /// when raw words keep their usual meaning (plain string, numbers, lists and records).
        /// </summary>
        internal static string RawTextKind(TypeRef type, Scope scope, Module module)
        {
            if (type == null || type.ListDepth > 0) return null;
            if (type.ArgBase != null) return RawTextKind(type.ArgBase, scope, module) ?? (TextRoots.Contains(type.ArgBase.Name) || KScript.Metadata.NativeTypes.IsNative(type.ArgBase.Name) ? "word" : null);
            if (type.Inline == null && Values.IsDeclarable(type.Name))
            {
                string name = KScript.Metadata.NativeTypes.IsNative(type.Name) ? type.Name : type.Name.ToLowerInvariant();
                return KScript.Metadata.NativeTypes.Get(name)?.RawKind;
            }
            object resolved;
            try { resolved = Resolve(type, scope, module); }
            catch (KScriptException) { return null; }
            switch (resolved)
            {
                case EnumType:
                    return "word";
                case UnionType union:
                    return union.Words.Count > 0 || union.Types.Any(t => RawTextKind(t, union.Scope, union.Module) == "word") ? "word" : null;
                case RecordType r:
                    return r.ReadsText ? "word" : null;
                default:
                    string root = ((RefinedType)resolved).Root();
                    return KScript.Metadata.NativeTypes.Get(root)?.RawKind ?? (TextRoots.Contains(root) ? "word" : null);
            }
        }

        private static readonly HashSet<string> TextRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "string", SemanticTypes.Email, SemanticTypes.Handle, SemanticTypes.Uuid, SemanticTypes.Regex, SemanticTypes.Password,
        };

        /// <summary>The &lt;type&gt; or &lt;enum&gt; a name (not a built-in type) refers to. Unknown names fail.</summary>
        internal static object Resolve(TypeRef type, Scope scope, Module module)
        {
            if (type.Inline != null) return type.Inline;
            if (type.IsDerived) return type.Derived(scope, module);
            if (scope.TryGet(type.Name, out object found) && (found is RecordType || found is EnumType || found is RefinedType))
            {
                Dependencies.DependencyTrace.Reached(found);
                return found;
            }
            IEnumerable<string> known = Values.DeclarableTypes.Concat(KnownTypes(scope));
            string close = Spelling.Closest(type.Name, known);
            throw new KScriptException(Wording.Of($"Unknown type '{type.Name}'.") + (close != null ? $" Did you mean {close}?" : string.Empty)
                + Wording.Of($" Declare it with <type name=\"{type.Name}\" fields=\"...\" /> or <enum name=\"{type.Name}\" values=\"...\" />, or use one of: {string.Join(", ", Values.DeclarableTypes)}."), ErrorTypes.Type);
        }

        /// <summary>As <see cref="Resolve"/>, or null when the name isn't a known type.</summary>
        internal static object TryResolve(TypeRef type, Scope scope, Module module)
        {
            try
            {
                return scope == null ? type.Inline : Resolve(type, scope, module);
            }
            catch (KScriptException)
            {
                return null;
            }
        }

        private static IEnumerable<string> KnownTypes(Scope scope)
        {
            for (Scope s = scope; s != null; s = s.Parent)
            {
                foreach (KeyValuePair<string, object> v in s.OwnVariables)
                {
                    if (v.Value is RecordType || v.Value is EnumType || v.Value is RefinedType) yield return v.Key;
                }
            }
        }

        /// <summary>The record-wide rules (<c>validate</c>) that <paramref name="record"/> breaks. Each field is a variable.</summary>
        internal static List<string> Failures(Interpreter interpreter, Record record)
        {
            var failures = new List<string>();
            foreach (Validator v in record.Type.Validators)
            {
                RecordType owner = record.Type.ValidatorOwner(v);
                Scope s = owner.Closure.Child();
                foreach (KeyValuePair<string, object> kv in record) s.Declare(kv.Key, kv.Value);
                if (!Values.Truthy(interpreter.EvaluateText(v.Test, s, owner.Module))) failures.Add(v.Failure);
            }
            return failures;
        }

        /// <summary>JSON text becomes data; anything else is used as it is.</summary>
        internal static object ParseIfText(object value) => value is string s ? Values.ParseJson(s) : value;

        /// <summary>The kind of value, using the record's name where applicable.</summary>
        public static string TypeName(object value) => value is Record r ? r.Type.Name : value is ErrorValue ? "error" : Values.TypeOf(value);

        internal static string RuntimeTypeName(object value) => Values.Unwrap(value) switch
        {
            List<object> list => ListElementType(list) + "[]",
            // A set of one type says so, as set(of: string) is written; an empty or mixed set is just set.
            SetValue set => set.ItemType is string declared ? $"set(of: {declared})"
                : set.Count > 0 && ListElementType(set.ToList()) is string item && item != "any" ? $"set(of: {item})" : KScript.Metadata.KType.Set,
            _ => TypeName(value),
        };

        internal static string ListElementType(List<object> list)
        {
            var elements = new Dictionary<List<object>, string>();
            return Inspect(list, 0);

            string Inspect(List<object> items, int depth)
            {
                if (items.Count == 0) return ListFilters.DeclaredElementType(items) ?? "any";
                if (depth == 64) return "any";
                if (elements.TryGetValue(items, out string known)) return known;
                // A list reached again before inspection finishes has no finite element type.
                elements.Add(items, null);
                string element = ItemType(items[0]);
                for (int i = 1; element != null && i < items.Count; i++)
                    if (ItemType(items[i]) != element) element = null;
                return elements[items] = element ?? "any";

                string ItemType(object item) => Values.Unwrap(item) is List<object> nested
                    ? Inspect(nested, depth + 1) is string type ? type + "[]" : null
                    : TypeName(item);
            }
        }

    }

}

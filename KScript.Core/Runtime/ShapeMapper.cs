using KScript.Metadata;
using System.Globalization;
using System.Text;

using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Runtime
{
    /// <summary>One way some data doesn't fit a type.</summary>
    internal sealed record ShapeProblem(string Path, string Field, string Message)
    {
        public Dictionary<string, object> ToValue() => new Dictionary<string, object> { ["path"] = Path, ["field"] = Field, ["message"] = Message };
    }

    /// <summary>Walks some data and a type together, building records and collecting every problem.</summary>
    internal sealed class ShapeMapper
    {
        private readonly Interpreter interpreter;
        private readonly Scope scope;
        private readonly Module module;
        private readonly bool normalize;

        public ShapeMapper(Interpreter interpreter, Scope scope, Module module, bool normalize = true)
        {
            this.interpreter = interpreter;
            this.scope = scope;
            this.module = module;
            this.normalize = normalize;
        }

        public List<ShapeProblem> Problems { get; } = new List<ShapeProblem>();

        /// <summary>
        /// True for what a request sent: numbers are not cut down or rounded to fit, and one text fits a list as its
        /// only item (see <see cref="Shapes.ConvertRequest"/>).
        /// </summary>
        public bool FromRequest { get; init; }

        /// <summary>
        /// The type a child type is made from, while this mapper checks a value against it on the child's way: its rules
        /// run, but its factory and value: rule don't, as the child is already being made and its own value: rule (or the
        /// one it inherits) works out what the value reads as.
        /// </summary>
        private RefinedType BaseOfChild { get; init; }

        public void ThrowIfAny(string what, TypeRef type)
        {
            if (Problems.Count == 0) return;
            List<ShapeProblem> problems = Problems.GroupBy(p => (p.Path, p.Message)).Select(g => g.First()).ToList();
            Problems.Clear();
            Problems.AddRange(problems);
            var text = new StringBuilder();
            if (Problems.Count == 1 && Problems[0].Path == "$")
            {
                // A value with one problem of its own (not in a field): say it on one line.
                text.Append($"{what} doesn't fit {type}: {Problems[0].Message}");
                var single = new KScriptException(text.ToString(), ErrorTypes.Shape);
                single.Fields["problems"] = Problems.Select(p => (object)p.ToValue()).ToList();
                throw single;
            }
            text.Append($"{what} doesn't fit {type} ({Problems.Count} problem{(Problems.Count == 1 ? string.Empty : "s")}):");
            foreach (ShapeProblem p in Problems.Take(Shapes.MaxProblems)) text.Append($"\n  {p.Path}: {p.Message}");
            if (Problems.Count > Shapes.MaxProblems) text.Append($"\n  ...and {Problems.Count - Shapes.MaxProblems} more.");
            var error = new KScriptException(text.ToString(), ErrorTypes.Shape);
            error.Fields["problems"] = Problems.Select(p => (object)p.ToValue()).ToList();
            // Contact(address: 'not-an-email'): the run points at the field's value, as the check does.
            if (Problems[0].Field is string field && Problems[0].Path == "$." + field) error.AtArgument(field);
            throw error;
        }

        private void Problem(string path, string field, string message) => Problems.Add(new ShapeProblem(path, field, message));

        /// <summary>The value as <paramref name="type"/>, or null with a problem recorded.</summary>
        public object Convert(object value, bool present, TypeRef type, string path, string field, int depth)
        {
            value = DotMembers.ForType(value, type, scope, module);
            if (value == null)
            {
                if (!type.Optional) Problem(path, field, $"needs {Article(type)}, but it is {(present ? "null" : "missing")}.");
                return null;
            }
            if (depth > 64)
            {
                Problem(path, field, "is nested too deeply.");
                return null;
            }
            if (type.ListDepth > 0)
            {
                // A name sent once in a query or form is one text; sent twice it is a list. Both fit a list.
                if (FromRequest && Values.Unwrap(value) is string one) value = new List<object> { one };
                if (Values.Unwrap(value) is not List<object> list)
                {
                    Problem(path, field, $"needs a list of {type.Item}, but got {Values.Describe(value)}.");
                    return null;
                }
                TypeRef item = type.Item;
                var result = new List<object>(list.Count);
                for (int i = 0; i < list.Count; i++) result.Add(Convert(list[i], true, item, $"{path}[{i}]", field, depth + 1));
                // Values whose type reads .ahead or .behind learn where they sit; any other list is left alone.
                Neighbours.Link(result);
                if (result.Count == 0) ListFilters.RememberEmptyType(result, item.RuntimeName(scope));
                return result;
            }
            if (type.Name == KType.Set && type.Inline == null)
            {
                // A set is written as a list (or is a set already): set(of: int) converts each item, then drops repeats.
                if (FromRequest && Values.Unwrap(value) is string single) value = new List<object> { single };
                if (SetValue.ItemsOf(value) is not IEnumerable<object> given)
                {
                    Problem(path, field, $"needs a set or a list, but got {Values.Describe(value)}.");
                    return null;
                }
                if (type.SetItem == null) return Values.Unwrap(value) as SetValue ?? SetValue.Of(given);
                var converted = new List<object>();
                int at = 0;
                foreach (object item in given) converted.Add(Convert(item, true, type.SetItem, $"{path}[{at++}]", field, depth + 1));
                return SetValue.Of(converted, type.SetItem.ToString());
            }
            if (type.Args != null && !type.IsDerived) return MapRefined(value, type.Refined(scope, module), path, field, depth, replaceRates: type.Args.ContainsKey("rates"));
            if (type.IsBuiltIn && !type.NoDefaults && TypeDefaults.For(module, type.Name) is TypeRules defaults)
            {
                // The project's defaults for the type (kscript.json "types") are rules on top of it.
                TypeRef plain = TypeRef.Parse(type.Name).WithoutDefaults();
                return MapRefined(value, new RefinedType(type.Name, plain, defaults, null, scope, module), path, field, depth, replaceRates: false);
            }
            if (type.IsBuiltIn)
            {
                if (type.Name != "any") value = Values.Unwrap(value);
                // Data that should be text may be a number or a bool, but not a map or a list.
                if (type.Name == "string" && (value is Dictionary<string, object> || value is List<object>))
                {
                    Problem(path, field, $"needs a string, but got {Values.Describe(value)}.");
                    return null;
                }
                if (SemanticTypes.IsSemantic(type.Name))
                {
                    if (SemanticTypes.TryConvert(type.Name, value, out object converted, out string reason)) return converted;
                    Problem(path, field, SemanticTypes.Mismatch(type.Name, value, reason) + ".");
                    return null;
                }
                if (FromRequest && Shapes.RequestNumberProblem(type.Name, value) is string wrongNumber)
                {
                    Problem(path, field, wrongNumber);
                    return null;
                }
                // Data for an int is a whole number: 12.9 is reported, not cut down to 12.
                if (string.Equals(type.Name, "int", StringComparison.OrdinalIgnoreCase) && Values.TryNumber(value, out double whole) && whole != Math.Truncate(whole))
                {
                    Problem(path, field, $"needs a whole number, but got {Values.Describe(value)}.");
                    return null;
                }
                try
                {
                    return Values.ConvertTo(value, type.Name, path);
                }
                catch (KScriptException)
                {
                    Problem(path, field, $"needs {Article(type)}, but got {Values.Describe(value)}.");
                    return null;
                }
            }

            if (type.Inline == null && type.Name == MaskContract.Contract && !scope.TryGet(type.Name, out _))
            {
                // Mask takes any type that extends it, as the type itself (Tree) or one made from it (Tree(symbols: ...)).
                object mask = Values.Unwrap(value);
                if (mask is RecordType { IsMask: true } || mask is Record { Type.IsMask: true }) return mask;
                Problem(path, field, $"needs a Mask, a type that extends Mask, but got {Values.Describe(value)}.");
                return null;
            }
            object resolved = type.Inline ?? Shapes.Resolve(type, scope, module);
            if (resolved is RefinedType refined) return MapRefined(value, refined, path, field, depth);
            if (resolved is UnionType union) return MapUnion(value, union, path, field, depth);
            value = Values.Unwrap(value);
            if (resolved is EnumType e)
            {
                string match = value is string s ? e.Names.FirstOrDefault(n => string.Equals(n, s.Trim(), StringComparison.OrdinalIgnoreCase)) : null;
                if (match != null) return match;
                string close = value is string text ? Spelling.Closest(text, e.Names) : null;
                Problem(path, field, $"must be {e.Noun} ({string.Join(", ", e.Names)}), but got {Values.Describe(value)}." + (close != null ? $" Did you mean {close}?" : string.Empty));
                return null;
            }
            return MapRecord(value, (RecordType)resolved, path, depth);
        }

        /// <summary>
        /// A value of a union (<c>draft|int</c>): one of its words, else the first of its types the value fits.
        /// </summary>
        private object MapUnion(object value, UnionType union, string path, string field, int depth)
        {
            object plain = Values.Unwrap(value);
            if (plain is string s && union.Words.FirstOrDefault(w => string.Equals(w, s.Trim(), StringComparison.OrdinalIgnoreCase)) is string word) return word;
            foreach (TypeRef member in union.Types)
            {
                var inner = new ShapeMapper(interpreter, union.Scope, union.Module, normalize) { FromRequest = FromRequest };
                object mapped = inner.Convert(value, true, member, path, field, depth + 1);
                if (inner.Problems.Count == 0) return mapped;
            }
            var members = union.Words.Concat(union.Types.Select(t => t.ToString())).ToList();
            string close = plain is string text && union.Words.Count > 0 ? Spelling.Closest(text, union.Words) : null;
            Problem(path, field, $"needs {DerivedTypes.Or(members)}, but got {Values.Describe(value)}." + (close != null ? $" Did you mean {close}?" : string.Empty));
            return null;
        }

        /// <summary>
        /// Converts to the base type (which checks the base's own rules), then normalises, then checks this type's
        /// rules. A value that doesn't fit the base isn't checked any further, so it gets one problem, not several.
        /// </summary>
        private object MapRefined(object value, RefinedType type, string path, string field, int depth, bool replaceRates = true, bool baseChecked = false, string raw = null)
        {
            bool normalizeValue = normalize;
            // A value read into a typed list keeps its place there when it is passed on as its own type or a parent.
            RefinedValue placed = value is RefinedValue { Row: not null } inList && inList.Type.IsA(type) ? inList : null;
            // A value that already has the type keeps what its value: rule worked out, rather than working it out again.
            RefinedValue kept = null;
            if (value is RefinedValue typed)
            {
                // The text as first given goes with the value, so .group(1, raw) reads it wherever the value has been.
                raw ??= typed.Raw;
                if (typed.Type.IsA(type))
                {
                    // The existing value is canonical. Recheck its rules and retain its method overrides.
                    type = typed.Type;
                    value = typed.Checked;
                    normalizeValue = false;
                    kept = typed;
                }
                // Given to a type it has nothing to do with, a value is what it reads as.
                else if (!type.IsA(typed.Type)) value = typed.Value;
            }
            // A child's base is its parent: the parent's rules run, but not the parent's factory, which would make another child.
            var inner = new ShapeMapper(interpreter, type.Closure, type.Module, normalizeValue)
            {
                FromRequest = FromRequest,
                BaseOfChild = type.BaseRefinement,
            };
            // A child its parent's factory makes is given the value the parent has already checked, so the parent's rules run once.
            baseChecked = baseChecked || interpreter.FactoryChecked(type.BaseRefinement, value);
            object mapped = baseChecked ? value : inner.Convert(value, true, type.Base, path, field, depth + 1);
            raw ??= mapped is RefinedValue made ? made.Raw : TypeRules.TextOf(CheckedOf(mapped));
            if (normalizeValue && inner.Problems.Count == 0 && type.Rules.Normalize != null)
            {
                object input = CheckedOf(mapped);
                var s = new Scope(type.Closure) { Normalizing = type.HasMethods ? (type, input) : null };
                s.Declare("value", input);
                object normalized = interpreter.EvaluateText(type.Rules.Normalize, s, type.Module);
                // A rule that returns its input unchanged also works when the input itself is a function.
                if (!ReferenceEquals(normalized, input) && Values.Unwrap(normalized) is ICallable callback)
                    normalized = interpreter.Call(callback, new[] { input }, scope: s, module: type.Module);
                mapped = inner.Convert(normalized, true, type.Base, path, field, depth + 1);
            }
            if (inner.Problems.Count > 0)
            {
                Problems.AddRange(inner.Problems);
                return null;
            }
            // A type made from one with a value: rule checks the text its base checked, not what the base reads as.
            object result = CheckedOf(mapped);
            int before = Problems.Count;
            // A validate rule sees the value as the type, so .group(1) and the type's methods read the checked value.
            foreach (string problem in type.Rules.Check(interpreter, result, type.Closure, type.Module, item => BaseItem(item, type, path, field, depth), new RefinedValue(type, result, raw)))
                Problem(path, field, problem + ".");
            if (result is PasswordValue password && type.Rules.Options.TryGetValue("algorithm", out object algorithm)) result = password.WithAlgorithm(Values.ToStr(algorithm));
            if (Problems.Count != before) return null;
            if (result is NativeText { TypeName: "money" } money && type.Rules.Options.TryGetValue("rates", out object rates)
                && (replaceRates || !MoneyType.HasRates(money)))
                result = MoneyType.WithRates(money, rates);
            if (type.Factory != null && type != BaseOfChild) return Placed(MapFactory(result, type, path, field), placed);
            // The type a value is being made as works out what it reads as, once; a base checked on its way doesn't.
            if (type.Computing != null && type != BaseOfChild)
                return Placed(kept != null && kept.Type == type ? kept : new RefinedValue(type, result, raw, Compute(type, result, raw), isComputed: true), placed);
            if (type.KeepsType) return Placed(new RefinedValue(type, result, raw), placed);
            // A field may reference a type declared later in the same module.
            return mapped is RefinedValue inherited ? Placed(new RefinedValue(inherited.Type, result, raw), placed) : result;
        }

        /// <summary>The value made again from <paramref name="placed"/>, in its place in the typed list it was read into.</summary>
        private static object Placed(object made, RefinedValue placed) =>
            placed != null && made is RefinedValue again && again.Type == placed.Type ? again.InRow(placed.Row, placed.Index) : made;

        /// <summary>The value a type's rules check: a <see cref="RefinedValue"/>'s checked value, else the value itself.</summary>
        private static object CheckedOf(object value) => value is RefinedValue refined ? refined.Checked : value;

        /// <summary>
        /// What a value of <paramref name="type"/> reads as: its <c>value:</c> rule (or the nearest base's) run on the checked
        /// value, with <c>$value</c> the checked value and its methods and <c>.group()</c> on hand, as in a method.
        /// </summary>
        private object Compute(RefinedType type, object checkedValue, string raw)
        {
            RefinedType owner = type.Computing;
            var self = new RefinedValue(type, checkedValue, raw);
            Scope scope = CatchClauses.BindReceiver(owner.Closure, self, recordFields: false);
            object computed = interpreter.EvaluateText(owner.Rules.Computed, scope, owner.Module);
            // value: fn(text) => ... (or @read_it) is called with the checked value, as normalize: fn(text) => ... is.
            if (!ReferenceEquals(computed, checkedValue) && Values.Unwrap(computed) is ICallable callback)
                computed = interpreter.Call(callback, new[] { checkedValue }, scope: scope, module: owner.Module);
            return computed is RefinedValue same && ReferenceEquals(same, self) ? checkedValue : computed;
        }

        /// <summary>
        /// A value that has passed <paramref name="type"/>'s own rules, as its factory makes it: the factory runs with the
        /// value, and must give back a value of the type or of a type made from it. A value the factory finds no type for
        /// (a Shape or Validation error) gets that error's words as its problem; any other error goes on up.
        /// </summary>
        private object MapFactory(object value, RefinedType type, string path, string field)
        {
            object made;
            try
            {
                made = interpreter.RunFactory(type, value);
            }
            catch (KScriptException error) when (ErrorTypes.Matches(error, ErrorTypes.Shape) || ErrorTypes.Matches(error, ErrorTypes.Validation))
            {
                Problem(path, field, error.Message.TrimEnd('.') + ".");
                return null;
            }
            if (made is RefinedValue typed && typed.Type.IsA(type)) return typed;
            throw new KScriptException(KScript.Metadata.TypeFactory.NotItsType(type.Name, Values.Describe(made)), ErrorTypes.Type);
        }

        /// <summary>An item of one_of or not, converted to the base type so it compares like the value.</summary>
        private object BaseItem(object item, RefinedType type, string path, string field, int depth)
        {
            // As for the value itself, the base's rules apply to the item but not its factory, which would try this type again.
            var mapper = new ShapeMapper(interpreter, type.Closure, type.Module) { BaseOfChild = type.BaseRefinement };
            object converted = mapper.Convert(item, true, type.Base, path, field, depth + 1);
            return mapper.Problems.Count == 0 ? converted : item;
        }

        /// <summary>
        /// What makes the value a field starts with when nothing gives it one (0, '', false, an empty list or map, or
        /// null for an optional field), or null when its type has no such value. Each call of the result makes a new
        /// value, so two records never share a list. The one rule for a type's own state and a component's fields.
        /// </summary>
        internal static Func<object> Initializer(TypeRef type)
        {
            if (type == null) return null;
            if (type.Optional) return () => null;
            if (type.ListDepth > 0) return () => new List<object>();
            return (type.IsBuiltIn ? type.Name : null) switch
            {
                "int" or "float" or "number" => () => 0d,
                "string" or "text" => () => string.Empty,
                "bool" => () => false,
                "list" => () => new List<object>(),
                "map" => () => new Dictionary<string, object>(StringComparer.Ordinal),
                _ => null,
            };
        }

        /// <summary>Runs the type's construct blocks, its bases' first, with the fields as variables that can be set.</summary>
        private void Construct(Record record)
        {
            foreach ((RecordType owner, MarkupElement element) in record.Type.Constructors)
            {
                Scope scope = owner.Closure.Child();
                foreach (string field in record.Keys.ToList()) scope.BindField(record, field, interpreter);
                scope.Declare("this", record);
                interpreter.ExecuteNodes(element.Children.Where(c => c is not MarkupElement { Name: "field" }).ToList(), scope.Child(), owner.Module);
            }
        }

        internal Record MapRecord(object value, RecordType type, string path, int depth,
            Func<FieldDefinition, object> missingField = null)
        {
            if (value is Record existing && existing.Type.IsA(type)) return existing;
            (type.Tag as IRecordKind)?.Ready();
            if (type.ReadsText && (value is string || value is ISemanticText))
            {
                value = ReadText(Values.ToStr(value), type, path);
                if (value == null) return null;
            }
            if (value is not Dictionary<string, object> source)
            {
                Problem(path, null, $"needs a {type.Name} (a map), but got {Values.Describe(value)}.");
                return null;
            }

            var record = new Record(type);
            var used = new HashSet<string>(StringComparer.Ordinal);
            var mapper = new ShapeMapper(interpreter, type.Closure, type.Module, normalize) { FromRequest = FromRequest };
            object ConvertField(FieldDefinition field, object raw, bool found, TypeRef target, string fieldPath)
            {
                RecordType owner = field.Owner ?? type;
                if (owner == type) return mapper.Convert(raw, found, target, fieldPath, field.Name, depth + 1);
                var inherited = new ShapeMapper(interpreter, owner.Closure, owner.Module, normalize) { FromRequest = FromRequest };
                object result = inherited.Convert(raw, found, target, fieldPath, field.Name, depth + 1);
                mapper.Problems.AddRange(inherited.Problems);
                return result;
            }

            foreach (FieldDefinition f in type.Fields.Where(f => !f.Computed))
            {
                bool found = TryRead(source, f.Path, out object raw, out string at, out string key);
                if (key != null) used.Add(key);
                string fieldPath = path + at;
                if (f.Private && found)
                {
                    Problem(fieldPath, f.Name, $"is private to {type.Name} and can't be passed in.");
                    continue;
                }
                bool own = f.Private || (type.HasConstructor && !f.Input);
                if (own && found)
                {
                    // construct lists what may be passed; every other field is the value's own state.
                    Problem(fieldPath, f.Name, $"is {type.Name}'s own state and can't be passed in. construct takes: {string.Join(", ", type.Fields.Where(i => i.Input).Select(i => i.Name))}.");
                    continue;
                }
                if (own && !found && !f.HasDefault)
                {
                    // Until construct sets it, a field of the value's own starts empty: 0, '', false, [] or null.
                    record[f.Name] = f.Optional ? null : Initializer(f.Type)?.Invoke();
                    continue;
                }
                if (raw == null && f.HasDefault)
                {
                    RecordType owner = f.Owner ?? type;
                    // @inject() as the default reads the input it is filling from here.
                    raw = f.EvaluateDefault(interpreter, type, s => s.Declare(Injection.InputVariable, new Injection.Input(owner, f)));
                }
                else if (!found && !f.Optional && missingField != null)
                    raw = missingField(f);
                record[f.Name] = ConvertField(f, raw, found, f.Type.WithOptional(f.Optional), fieldPath);
            }
            Problems.AddRange(mapper.Problems);
            mapper.Problems.Clear();
            if (type.HasConstructor && !Problems.Any(p => p.Path.StartsWith(path, StringComparison.Ordinal)))
                Construct(record);

            foreach (KeyValuePair<string, object> kv in source)
            {
                if (used.Contains(kv.Key)) continue;
                if (type.Extra == ExtraKeys.Keep && !record.ContainsKey(kv.Key)) record[kv.Key] = kv.Value;
                else if (type.Extra == ExtraKeys.Error) Problem(path + Key(kv.Key), null, $"{type.Name} has no field '{kv.Key}'.");
            }

            foreach (FieldDefinition f in type.Fields.Where(f => f.Computed))
            {
                RecordType owner = f.Owner ?? type;
                Scope s = owner.Closure.Child();
                foreach (KeyValuePair<string, object> kv in record) s.Declare(kv.Key, kv.Value);
                object computed = interpreter.EvaluateText(f.ValueText, s, owner.Module);
                record[f.Name] = ConvertField(f, computed, true, f.Type.WithOptional(true), path + Key(f.Name));
            }
            // Rules on the whole record only run once its fields fit, so they can rely on them.
            if (mapper.Problems.Count == 0 && !Problems.Any(p => p.Path.StartsWith(path, StringComparison.Ordinal)))
            {
                foreach (string failure in Shapes.Failures(interpreter, record)) Problem(path, null, failure + ".");
            }
            Problems.AddRange(mapper.Problems);
            return record;
        }

        /// <summary>
        /// Text such as H4cmW12in as a map of fields: the pattern's named groups, or what parse makes of it. Null, with
        /// a problem, when the text doesn't match.
        /// </summary>
        private Dictionary<string, object> ReadText(string text, RecordType type, string path)
        {
            Dictionary<string, object> match = null;
            if (type.Pattern != null)
            {
                System.Text.RegularExpressions.Match m;
                try
                {
                    m = type.Pattern.Regex.Match(text);
                }
                catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
                {
                    m = System.Text.RegularExpressions.Match.Empty;
                }
                if (!m.Success)
                {
                    Problem(path, null, $"needs text matching {type.Pattern.Text} to make a {type.Name}, but got {Values.Describe(text)}.");
                    return null;
                }
                match = RegexValue.MatchMap(type.Pattern.Regex, m);
                if (type.Parse == null)
                {
                    return ((Dictionary<string, object>)match["groups"]).Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value);
                }
            }
            Scope s = type.Closure.Child();
            s.Declare("value", text);
            if (match != null) s.Declare("match", match);
            object parsed = interpreter.EvaluateText(type.Parse, s, type.Module);
            if (parsed is Dictionary<string, object> map) return map;
            Problem(path, null, $"parse on {type.Name} must make a map of its fields, but made {Values.Describe(parsed)}.");
            return null;
        }

        /// <summary>Follows a field's path into the data. <paramref name="at"/> is the path as written in problems.</summary>
        private static bool TryRead(Dictionary<string, object> source, IReadOnlyList<object> path, out object value, out string at, out string firstKey)
        {
            object current = source;
            bool found = true;
            var written = new StringBuilder();
            firstKey = null;
            foreach (object part in path)
            {
                if (part is string key)
                {
                    var map = found ? current as Dictionary<string, object> : null;
                    string actual = map == null || map.ContainsKey(key) ? key : map.Keys.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) ?? key;
                    written.Append(Key(actual));
                    if (map == null || !map.TryGetValue(actual, out current))
                    {
                        found = false;
                        continue;
                    }
                    firstKey ??= actual;
                }
                else
                {
                    int index = (int)part;
                    written.Append($"[{index}]");
                    if (!found || current is not List<object> list || index >= list.Count)
                    {
                        found = false;
                        continue;
                    }
                    current = list[index];
                }
            }
            value = found ? current : null;
            at = written.ToString();
            return found;
        }

        private static string Key(string key) => key.Length > 0 && Lexer.IsIdentStart(key[0]) && key.All(Lexer.IsIdentChar) ? "." + key : $"['{key.Replace("'", "\\'")}']";

        private static string Article(TypeRef type)
        {
            string name = type.WithOptional(false).ToString();
            if (type.ListDepth > 0) return "a list of " + type.Item;
            if (name == "any") return "a value";
            return ("aeiou".IndexOf(char.ToLowerInvariant(name[0])) >= 0 ? "an " : "a ") + name;
        }
    }
}

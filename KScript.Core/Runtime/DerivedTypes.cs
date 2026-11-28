using KScript.Syntax;

namespace KScript.Runtime
{
    /// <summary>
    /// The one reader of types made from other types, for the interpreter (the editor has its own view of the same
    /// rules in KScript.Language's DerivedTypeSymbols):
    /// <list type="bullet">
    /// <item><c>Post.fields</c>: one of Post's field names, written bare. Arguments narrow it:
    /// <c>Post.fields(except: [body])</c>, <c>(only: [...])</c>, <c>(relations: false)</c> or <c>(relations: only)</c>.</item>
    /// <item><c>Post.title</c>: the type of Post's title field, with its rules. <c>Order.address.postcode</c> goes
    /// further in, and <c>Order.lines.item</c> is one item of a list field.</item>
    /// <item><c>draft|live</c>: one of these words. <c>int|uuid</c>: a value of either type. A word that names a
    /// type is the type; a quoted word (<c>'email'</c>) is always the word.</item>
    /// <item><c>Self</c> at the start of a path is the type being declared, inside a model or type.</item>
    /// </list>
    /// </summary>
    public static class DerivedTypes
    {
        /// <summary>True for a name with a path (<c>Post.fields</c>) or a union (<c>a|b</c>) in it.</summary>
        public static bool IsDerivedName(string name) => name != null && (name.Contains('|') || name.Contains('.'));

        /// <summary>True for a union: <c>draft|live</c>, <c>int|uuid</c>.</summary>
        public static bool IsUnion(string name) => name != null && TopLevel(name, '|').Count > 1;

        /// <summary>
        /// The type's name in its one written form, or null when <paramref name="text"/> isn't a type name: a word
        /// (<c>string</c>, <c>Repo</c>), a path (<c>Post.fields</c>), or a union with its members written as
        /// <see cref="TypeRef.Parse"/> writes them (<c>draft|'email'|int[]</c>).
        /// </summary>
        public static string Canonical(string text)
        {
            string t = (text ?? string.Empty).Trim();
            if (t.Length == 0) return null;
            List<string> members = TopLevel(t, '|');
            if (members.Count > 1)
            {
                var parts = new List<string>();
                foreach (string member in members)
                {
                    string m = member.Trim();
                    if (QuotedWord(m) is string word)
                    {
                        parts.Add("'" + word + "'");
                        continue;
                    }
                    if (TypeRef.Parse(m) is not TypeRef type) return null;
                    string written = type.ToString();
                    // A member that is itself a list of a union keeps its brackets: (a|b)[]|c.
                    parts.Add(written);
                }
                return string.Join("|", parts);
            }
            string[] segments = t.Split('.');
            foreach (string segment in segments)
            {
                if (segment.Length == 0 || !Lexer.IsIdentStart(segment[0]) || !segment.All(Lexer.IsIdentChar)) return null;
            }
            if (segments.Length == 1 && Values.IsDeclarable(t) && !KScript.Metadata.NativeTypes.IsNative(t)) return t.ToLowerInvariant();
            return t;
        }

        /// <summary>The text of a quoted word (<c>'email'</c>), or null.</summary>
        public static string QuotedWord(string text)
        {
            string t = text.Trim();
            if (t.Length < 3 || t[0] is not ('\'' or '"') || t[t.Length - 1] != t[0]) return null;
            string inner = t.Substring(1, t.Length - 2);
            return inner.Length > 0 && inner.All(c => Lexer.IsIdentChar(c) || c == '-') ? inner : null;
        }

        /// <summary>The top-level pieces of <paramref name="text"/> between <paramref name="separator"/>s, outside brackets and quotes.</summary>
        public static List<string> TopLevel(string text, char separator)
        {
            var parts = new List<string>();
            int depth = 0, from = 0;
            char quote = '\0';
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                    continue;
                }
                if (c is '\'' or '"') quote = c;
                else if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}') depth--;
                else if (c == separator && depth == 0)
                {
                    parts.Add(text.Substring(from, i - from));
                    from = i + 1;
                }
            }
            parts.Add(text.Substring(from));
            return parts;
        }

        /// <summary>
        /// What a derived type is: an <see cref="EnumType"/> for field names and word unions, a <see cref="RefinedType"/>
        /// over the field's own type for <c>Post.title</c>, or a <see cref="UnionType"/>. Unknown names fail.
        /// </summary>
        internal static object Resolve(TypeRef type, Scope scope, Module module)
        {
            if (type.ArgBase is { IsDerived: true } fieldsOf)
            {
                if (!fieldsOf.Name.EndsWith(".fields", StringComparison.Ordinal) && !IsUnion(fieldsOf.Name))
                {
                    // Post.title(max: 80): the field's type with more rules on top of its own.
                    object field = FieldType(fieldsOf.Name.Split('.'), scope, module, fieldsOf.Name);
                    TypeRules rules = TypeRules.FromOptions(type.Args, out string error) ?? throw new KScriptException($"{type}: {error}", "Type");
                    TypeRef over = field is RefinedType r ? TypeRef.Of(r) : TypeRef.Parse(((EnumType)field).Name);
                    var refined = new RefinedType(type.ToString(), over, rules, null, scope, module);
                    if (rules.ProblemFor(refined.Root(), type.ToString()) is string problem) throw new KScriptException(problem, "Type");
                    return refined;
                }
                if (IsUnion(fieldsOf.Name)) throw new KScriptException($"{type}: a union takes no arguments. Put them on its members: int(min: 1)|uuid.", "Type");
                return FieldNames(fieldsOf.Name, scope, module, type.Args, type.ToString());
            }
            if (IsUnion(type.Name)) return Union(type.Name, scope, module);
            string[] path = type.Name.Split('.');
            if (path[path.Length - 1] == "fields") return FieldNames(type.Name, scope, module, null, type.Name);
            return FieldType(path, scope, module, type.Name);
        }

        private static readonly TypeRules NoRules = TypeRules.FromOptions(Array.Empty<KeyValuePair<string, object>>(), out _);

        /// <summary>The record type a path starts at: a declared type or model, or Self.</summary>
        private static RecordType Head(string name, Scope scope, Module module)
        {
            if (name == "Self")
            {
                if (scope.TryGet("this", out object self) && Values.Unwrap(self) is Record record) return record.Type;
                if (scope.TryGet("Self", out object declared) && declared is RecordType type) return type;
                throw new KScriptException("Self is only inside a model or type. Name the type instead: Post.fields.", "Type");
            }
            object resolved = Shapes.Resolve(TypeRef.Parse(name), scope, module);
            return resolved as RecordType
                ?? throw new KScriptException($"{name} has no fields: .fields and .name work on a model or a type with fields.", "Type");
        }

        /// <summary>The record a path such as <c>Order.address</c> reaches, with the scope its fields' types resolve in.</summary>
        private static (RecordType Record, TypeRef Last) Walk(string[] path, int count, Scope scope, Module module, string whole)
        {
            RecordType record = Head(path[0], scope, module);
            TypeRef current = null;
            Scope s = record.Closure;
            Module m = record.Module;
            for (int i = 1; i < count; i++)
            {
                string segment = path[i];
                if (segment == "item")
                {
                    if (current == null || current.ListDepth == 0)
                        throw new KScriptException($"{whole}: .item is one item of a list field, and {string.Join(".", path.Take(i))} isn't a list.", "Type");
                    current = current.Item;
                    continue;
                }
                if (current != null)
                {
                    object next = current.ListDepth == 0 && !current.IsBuiltIn ? Shapes.Resolve(current, s, m) : null;
                    if (next is RefinedType refined && refined.Base.ListDepth == 0 && !refined.Base.IsBuiltIn) next = Shapes.Resolve(refined.Base, refined.Closure, refined.Module);
                    record = next as RecordType
                        ?? throw new KScriptException($"{whole}: {string.Join(".", path.Take(i))} is {current}, which has no fields.", "Type");
                    current = null;
                }
                (record.Tag as IRecordKind)?.Ready();
                FieldDefinition field = record.Field(segment) ?? throw NoField(record, segment);
                current = field.Type;
                RecordType owner = field.Owner ?? record;
                s = owner.Closure;
                m = owner.Module;
            }
            if (current != null)
            {
                object next = current.ListDepth == 0 && !current.IsBuiltIn ? SafeResolve(current, s, m) : null;
                if (next is RefinedType refined && refined.Base.ListDepth == 0 && !refined.Base.IsBuiltIn) next = SafeResolve(refined.Base, refined.Closure, refined.Module);
                record = next as RecordType
                    ?? throw new KScriptException($"{whole}: {string.Join(".", path.Take(count))} is {current}, which has no fields.", "Type");
            }
            return (record, current);
        }

        private static object SafeResolve(TypeRef type, Scope scope, Module module)
        {
            try
            {
                return Shapes.Resolve(type, scope, module);
            }
            catch (KScriptException)
            {
                return null;
            }
        }

        /// <summary><c>Post.title</c>: a type with no rules of its own over the field's type, so the field's rules apply.</summary>
        private static object FieldType(string[] path, Scope scope, Module module, string whole)
        {
            if (path[path.Length - 1] == "item")
            {
                (RecordType _, TypeRef list) = WalkTo(path, path.Length - 1, scope, module, whole, out Scope ls, out Module lm);
                if (list == null || list.ListDepth == 0)
                    throw new KScriptException($"{whole}: .item is one item of a list field, and {string.Join(".", path.Take(path.Length - 1))} isn't a list.", "Type");
                return new RefinedType(whole, list.Item, NoRules, null, ls, lm);
            }
            (RecordType owner, TypeRef _) = path.Length > 2 ? Walk(path, path.Length - 1, scope, module, whole) : (Head(path[0], scope, module), null);
            (owner.Tag as IRecordKind)?.Ready();
            string name = path[path.Length - 1];
            FieldDefinition field = owner.Field(name) ?? throw NoField(owner, name);
            RecordType declaredIn = field.Owner ?? owner;
            // status: Status is the enum itself, so its values are written bare.
            if (field.Type.IsSimple && !field.Type.IsBuiltIn && field.Type.Args == null && SafeResolve(field.Type, declaredIn.Closure, declaredIn.Module) is EnumType values) return values;
            return new RefinedType(whole, field.Type, NoRules, field.Description, declaredIn.Closure, declaredIn.Module);
        }

        /// <summary>Walks to the type of the last field named before <paramref name="count"/>, with the scope it resolves in.</summary>
        private static (RecordType, TypeRef) WalkTo(string[] path, int count, Scope scope, Module module, string whole, out Scope s, out Module m)
        {
            RecordType owner = count > 2 ? Walk(path, count - 1, scope, module, whole).Record : Head(path[0], scope, module);
            (owner.Tag as IRecordKind)?.Ready();
            string name = path[count - 1];
            FieldDefinition field = owner.Field(name) ?? throw NoField(owner, name);
            RecordType declaredIn = field.Owner ?? owner;
            s = declaredIn.Closure;
            m = declaredIn.Module;
            return (owner, field.Type);
        }

        private static KScriptException NoField(RecordType type, string name)
        {
            IEnumerable<string> names = type.Fields.Select(f => f.Name);
            string close = Values.Closest(name, names);
            return new KScriptException($"{type.Name} has no field '{name}'." + (close != null ? $" Did you mean {close}?" : $" Its fields are: {string.Join(", ", names)}."), "Type");
        }

        /// <summary>
        /// <c>Post.fields</c>: Post's field names (with the ones a model adds itself, such as id and created_at), less
        /// those <c>except:</c> names, or only those <c>only:</c> names, with relations kept, dropped or alone (<c>relations:</c>).
        /// </summary>
        private static EnumType FieldNames(string name, Scope scope, Module module, IReadOnlyDictionary<string, object> options, string display)
        {
            string[] path = name.Split('.');
            RecordType record = path.Length > 2 ? Walk(path, path.Length - 1, scope, module, name).Record : Head(path[0], scope, module);
            (record.Tag as IRecordKind)?.Ready();
            List<FieldDefinition> fields = record.Fields.ToList();
            if (options != null)
            {
                foreach (string key in options.Keys)
                {
                    if (key is not ("only" or "except" or "relations"))
                        throw new KScriptException($"{display}: .fields takes only:, except: or relations:, not {key}:.", "Type");
                }
                List<string> Names(string key)
                {
                    if (!options.TryGetValue(key, out object value)) return null;
                    List<string> names = value is List<object> list ? list.Select(Values.ToStr).ToList() : new List<string> { Values.ToStr(value) };
                    foreach (string n in names.Where(n => record.Field(n) == null)) throw NoField(record, n);
                    return names;
                }
                if (Names("only") is List<string> only) fields = fields.Where(f => only.Contains(f.Name)).ToList();
                if (Names("except") is List<string> except) fields = fields.Where(f => !except.Contains(f.Name)).ToList();
                if (options.TryGetValue("relations", out object relations))
                {
                    string mode = Values.ToStr(relations);
                    if (mode is not ("true" or "True" or "false" or "False" or "only"))
                        throw new KScriptException($"{display}: relations: is true, false or only, not {mode}.", "Type");
                    if (mode is "false" or "False") fields = fields.Where(f => !IsRelation(f, record)).ToList();
                    else if (mode == "only") fields = fields.Where(f => IsRelation(f, record)).ToList();
                }
            }
            string owner = path.Length > 2 ? string.Join(".", path.Take(path.Length - 1)) : record.Name;
            return new EnumType(display, fields.Select(f => f.Name)) { Noun = $"one of {owner}'s fields" };
        }

        /// <summary>A relation is a field whose type (or its items') is a model or other record kind.</summary>
        private static bool IsRelation(FieldDefinition field, RecordType record)
        {
            if (field.Type == null) return false;
            RecordType owner = field.Owner ?? record;
            TypeRef item = field.Type;
            while (item.ListDepth > 0) item = item.Item;
            return !item.IsBuiltIn && SafeResolve(item, owner.Closure, owner.Module) is RecordType { Tag: IRecordKind };
        }

        /// <summary><c>draft|live</c> is an enum of the words; with a type in it (<c>int|uuid</c>, <c>draft|int</c>) it is a <see cref="UnionType"/>.</summary>
        private static object Union(string name, Scope scope, Module module)
        {
            var words = new List<string>();
            var types = new List<TypeRef>();
            foreach (string member in TopLevel(name, '|'))
            {
                if (QuotedWord(member) is string quoted)
                {
                    words.Add(quoted);
                    continue;
                }
                TypeRef type = TypeRef.Parse(member);
                if (type.IsSimple && !type.IsBuiltIn && !type.IsDerived && !IsTypeName(type.Name, scope)) words.Add(type.Name);
                else types.Add(type);
            }
            if (types.Count == 0) return new EnumType(name, words) { Noun = "one of these words" };
            return new UnionType(name, types, words, scope, module);
        }

        private static bool IsTypeName(string name, Scope scope) =>
            scope != null && scope.TryGet(name, out object value) && value is RecordType or EnumType or RefinedType;

        /// <summary><c>a, b or c</c>.</summary>
        internal static string Or(IReadOnlyList<string> items) =>
            items.Count <= 1 ? string.Concat(items) : string.Join(", ", items.Take(items.Count - 1)) + " or " + items[items.Count - 1];
    }

    /// <summary>
    /// A value of any one of several types, with words of its own: <c>int|uuid</c>, <c>draft|int</c>. A value is the
    /// first member it fits, in order; words are matched first.
    /// </summary>
    public sealed class UnionType : IDeclaredType
    {
        internal UnionType(string name, IReadOnlyList<TypeRef> types, IReadOnlyList<string> words, Scope scope, Module module)
        {
            Name = name;
            Types = types;
            Words = words;
            Scope = scope;
            Module = module;
        }

        public string Name { get; }
        public IReadOnlyList<TypeRef> Types { get; }
        public IReadOnlyList<string> Words { get; }
        internal Scope Scope { get; }
        internal Module Module { get; }
    }
}

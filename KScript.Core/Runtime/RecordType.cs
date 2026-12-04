using KScript.Metadata;
using System.Globalization;
using System.Text;

using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Runtime
{
    /// <summary>One field of a &lt;type&gt;.</summary>
    public sealed class FieldDefinition
    {
        internal FieldDefinition(string name, TypeRef type, string from, IReadOnlyList<object> path, ExprNode defaultValue, DecodedText defaultText,
            DecodedText value, string description, bool optional)
        {
            Name = name;
            Type = type;
            From = from;
            Path = path;
            DefaultNode = defaultValue;
            DefaultText = defaultText;
            ValueText = value;
            Description = description;
            Optional = optional || type.Optional || defaultValue != null || defaultText != null;
        }

        public string Name { get; }
        public TypeRef Type { get; }

        /// <summary>Where the value is read from, when it isn't the field's own name: <c>owner.login</c>.</summary>
        public string From { get; }

        public string Description { get; }

        /// <summary>Missing and null values are allowed (they become the default, or null).</summary>
        public bool Optional { get; }

        /// <summary>Worked out from the other fields (<c>value="..."</c>) rather than read from the data.</summary>
        public bool Computed => ValueText != null;

        internal IReadOnlyList<object> Path { get; }
        internal ExprNode DefaultNode { get; }
        internal DecodedText DefaultText { get; }
        internal DecodedText ValueText { get; }

        internal RecordType Owner { get; set; }

        /// <summary>Listed in the type's <c>construct({ ... })</c>: a caller may pass it.</summary>
        public bool Input { get; internal set; }

        /// <summary>Only the type's own methods can use it: <c>private count: int</c>.</summary>
        public bool Private { get; internal set; }

        internal bool HasDefault => DefaultNode != null || DefaultText != null;

        /// <summary>
        /// The field's declared default, evaluated in its owner's scope: the one place a default becomes a value, for new
        /// records, <c>reset:</c> and the database column alike. <paramref name="declare"/> adds names the caller provides.
        /// </summary>
        internal object EvaluateDefault(Interpreter interpreter, RecordType type, Action<Scope> declare = null)
        {
            RecordType owner = Owner ?? type;
            Scope s = owner.Closure.Child();
            declare?.Invoke(s);
            // Read as a value written for the field's type, so role: Role = member is the word, as the checker reads it.
            return DefaultNode != null ? interpreter.EvaluateTyped(DefaultNode, s, new EvalContext(owner.Module, null), Type) : interpreter.EvaluateTyped(DefaultText, s, owner.Module, Type);
        }

        /// <summary>
        /// True when the default is a value written out rather than worked out: a literal, a word, an enum member in any
        /// spelling (<c>yellow</c>, <c>.yellow</c>, <c>NoteColor.yellow</c>, <c>colors.NoteColor.yellow</c>), a signed
        /// number, or a list or map of those. A call such as <c>now()</c> or a variable gives a different value each time.
        /// </summary>
        internal bool DefaultIsWrittenOut =>
            (DefaultNode ?? (DefaultText is DecodedText text && ExpressionParser.ParseExpression(text.Value) is { Success: true } parsed ? parsed.Root : null)) is ExprNode node
            && WrittenOut(node);

        private static bool WrittenOut(ExprNode node) => node switch
        {
            LiteralNode literal => literal.Template == null,
            IdentifierNode => true,
            MemberNode { NullSafe: false } member => member.DottedName != null,
            LambdaNode lambda => lambda.IsBareDot,
            UnaryNode { Operator: "-" or "+", Operand: LiteralNode { Kind: LiteralKind.Number } } => true,
            ListNode list => list.Children.All(WrittenOut),
            MapNode map => map.Children.All(WrittenOut),
            MapEntryNode entry => entry.Children.All(WrittenOut),
            _ => false,
        };

        internal FieldDefinition WithType(TypeRef type, bool optional) =>
            new FieldDefinition(Name, type, From, Path, DefaultNode, DefaultText, ValueText, Description, optional) { Owner = Owner, Input = Input, Private = Private };

        /// <summary>Parses a path such as <c>owner.login</c> or <c>items[0].name</c> into keys and indexes, or null.</summary>
        internal static List<object> ParsePath(string text)
        {
            var parts = new List<object>();
            if (string.IsNullOrWhiteSpace(text)) return null;
            int i = 0;
            string s = text.Trim();
            while (i < s.Length)
            {
                if (s[i] == '[')
                {
                    int close = s.IndexOf(']', i);
                    if (close < 0 || !int.TryParse(s.AsSpan(i + 1, close - i - 1), out int index) || index < 0) return null;
                    parts.Add(index);
                    i = close + 1;
                    if (i < s.Length && s[i] == '.') i++;
                    else if (i < s.Length && s[i] != '[') return null;
                    continue;
                }
                int end = i;
                while (end < s.Length && s[end] != '.' && s[end] != '[') end++;
                string key = s.Substring(i, end - i).Trim();
                if (key.Length == 0) return null;
                parts.Add(key);
                i = end;
                if (i < s.Length && s[i] == '.')
                {
                    i++;
                    if (i == s.Length) return null;
                }
            }
            return parts[0] is string ? parts : null;
        }
    }

    /// <summary>What a &lt;type&gt; does with keys in the data that it has no field for.</summary>
    public enum ExtraKeys
    {
        Drop,
        Keep,
        Error,
    }

    /// <summary>
    /// A value that is a declared type: a type, model, enum, error type or job. Scripts name it bare (<c>Repo</c>,
    /// never <c>Repo</c>), and calling it makes a value of it: <c>Repo($data)</c>, <c>OutOfStock(item: 'tea')</c>.
    /// </summary>
    public interface IDeclaredType
    {
        string Name { get; }
    }

    /// <summary>
    /// The value of <c>&lt;type name="Repo"&gt;</c>: the shape some data must have. <c>Repo($data)</c> checks the
    /// data and makes a <see cref="Record"/> of it; <c>Repo->check($data)</c> lists the problems instead; and
    /// <c>Repo->schema()</c> describes it as JSON Schema.
    /// </summary>
    public sealed class RecordType : IKObject, IDeclaredType, Dependencies.IDeclaredSource
    {
        internal RecordType(string name, string description, ExtraKeys extra, Scope closure, Module module)
        {
            Name = name;
            Description = description;
            Extra = extra;
            Closure = closure;
            Module = module;
        }

        public string Name { get; }
        public string Description { get; }
        public ExtraKeys Extra { get; }
        public IReadOnlyList<FieldDefinition> Fields => fields;
        internal int? DeclarationOffset { get; init; }

        /// <summary>Where it was declared, so reaching it can be recorded (see <see cref="Dependencies.DependencyTrace"/>).</summary>
        Module Dependencies.IDeclaredSource.DeclaredIn => DeclarationOffset == null ? null : Module;
        int Dependencies.IDeclaredSource.DeclaredAt => DeclarationOffset ?? 0;
        internal IReadOnlyList<TypeCatch> Catches { get; set; } = Array.Empty<TypeCatch>();

        internal Scope Closure { get; }
        internal Module Module { get; }

        private readonly List<FieldDefinition> fields = new List<FieldDefinition>();

        internal void SetField(FieldDefinition field)
        {
            field.Owner ??= this;
            int at = fields.FindIndex(f => f.Name == field.Name);
            if (at >= 0) fields[at] = field;
            else fields.Add(field);
        }

        public FieldDefinition Field(string name) => fields.FirstOrDefault(f => f.Name == name);

        /// <summary>
        /// The value a field starts with: its declared default (<c>draft: string = ''</c>), else what its type starts
        /// as (0, '', false, []). False when the type has no such field. Used by the reset: handler shorthand.
        /// </summary>
        public bool TryDefault(Interpreter interpreter, string name, out object value)
        {
            value = null;
            if (Field(name) is not FieldDefinition f || f.Computed) return false;
            if (f.HasDefault)
            {
                value = f.EvaluateDefault(interpreter, this);
                return true;
            }
            value = f.Optional ? null : ShapeMapper.Initializer(f.Type)?.Invoke();
            return true;
        }

        /// <summary>
        /// A field's default as the value records are given, converted to the field's type, when it is written out
        /// (see <see cref="FieldDefinition.DefaultIsWrittenOut"/>) so it is the same every time: what a database column can
        /// hold as its DEFAULT. However the default is spelled, this reads it the way the language does. False otherwise.
        /// </summary>
        public bool TryStoredDefault(Interpreter interpreter, string name, out object value)
        {
            value = null;
            if (Field(name) is not FieldDefinition f || f.Computed || !f.HasDefault || !f.DefaultIsWrittenOut) return false;
            RecordType owner = f.Owner ?? this;
            var mapper = new ShapeMapper(interpreter, owner.Closure, owner.Module);
            try
            {
                value = mapper.Convert(f.EvaluateDefault(interpreter, this), true, f.Type, f.Name, f.Name, 0);
            }
            catch (KScriptException)
            {
                value = null;
                return false;
            }
            if (mapper.Problems.Count == 0) return true;
            value = null;
            return false;
        }

        /// <summary>Adds a field at a place in the list, such as a model's key first.</summary>
        internal void InsertField(int index, FieldDefinition field)
        {
            field.Owner ??= this;
            fields.Insert(index, field);
        }

        /// <summary>The types this one joins: <c>type Admin with [User, Auditable]</c>.</summary>
        public IReadOnlyList<RecordType> Bases => bases;

        private readonly List<RecordType> bases = new List<RecordType>();

        /// <summary>Rules on the whole record (<c>validate: $end > $start, '...'</c>), its bases' first.</summary>
        internal List<Validator> Validators { get; } = new List<Validator>();

        internal void AddBase(RecordType type) => bases.Add(type);

        /// <summary>
        /// How text becomes a record: <c>pattern</c>'s named groups give the fields
        /// (<c>/^(?&lt;w&gt;\d+)x(?&lt;h&gt;\d+)$/</c> turns 1920x1080 into { w: 1920, h: 1080 }), and <c>parse</c>, when
        /// there is one, works the fields out instead (from $value, and $match when there is a pattern).
        /// </summary>
        internal RegexValue Pattern { get; set; }

        internal DecodedText Parse { get; set; }

        /// <summary>The type's own methods (<c>fn</c> inside the type), by name, with its bases' after its own.</summary>
        internal Dictionary<string, MethodSignature> Signatures { get; } = new(StringComparer.Ordinal);

        internal Dictionary<string, MarkupElement> OwnMethods { get; } = new Dictionary<string, MarkupElement>(StringComparer.Ordinal);

        /// <summary>
        /// The type's <c>construct({ ... }) { ... }</c> blocks, its bases' first. With one, a caller may pass only the
        /// fields it lists, the other fields are the value's own state, and each block runs once when a value is made.
        /// </summary>
        internal List<(RecordType Owner, MarkupElement Element)> Constructors { get; } = new();

        public bool HasConstructor => Constructors.Count > 0;

        /// <summary>True for a type that extends Component, or joins one that does.</summary>
        public bool IsComponent { get; internal set; }

        /// <summary>True for a type that extends Mask: a shape ->shapes(like:) can look for.</summary>
        public bool IsMask { get; internal set; }

        /// <summary>Inherited record methods evaluate their bodies, defaults and catches in the defining module.</summary>
        /// <summary>
        /// The type that declares a private field or method called <paramref name="name"/>, or null when this type
        /// has no such private member.
        /// </summary>
        internal RecordType PrivateOwner(string name, bool method)
        {
            if (method) return OwnMethods.TryGetValue(name, out MarkupElement fn) && TypeBody.IsPrivate(fn) ? MethodOwner(name, fn) : null;
            return Field(name) is { Private: true } field ? field.Owner ?? this : null;
        }

        internal RecordType MethodOwner(string name, MarkupElement declaration)
        {
            foreach (RecordType parent in Bases)
                if (parent.OwnMethods.TryGetValue(name, out var inherited) && inherited == declaration)
                    return parent.MethodOwner(name, declaration);
            return this;
        }

        internal RecordType ValidatorOwner(Validator validator)
        {
            foreach (RecordType parent in Bases)
                if (parent.Validators.Contains(validator)) return parent.ValidatorOwner(validator);
            return this;
        }

        /// <summary>True when text (a literal such as H4cmW12in) can become a record of this type.</summary>
        internal bool ReadsText => Pattern != null || Parse != null;

        /// <summary>True if a record of this type can be used where <paramref name="other"/> is expected: it is that type, or joins it.</summary>
        /// <summary>Recognizes the same declaration in separately loaded instances of a script.</summary>
        public bool SameDeclaration(RecordType other) =>
            ReferenceEquals(this, other) || (other != null && Name == other.Name && Module.Path != null && Module.Path == other.Module.Path
                && DeclarationOffset != null && DeclarationOffset == other.DeclarationOffset);

        public bool IsA(RecordType other) => this == other || bases.Any(b => b.IsA(other));

        /// <summary>"type", or the kind of type a package declares with it, such as "model": package methods for that kind work on it.</summary>
        public string TypeName => Kind ?? "type";

        /// <summary>The kind of type a package made this for (<c>model</c> for KScript.Data), or null for a plain &lt;type&gt;.</summary>
        internal string Kind { get; set; }

        /// <summary>The receiver that package methods for this type's records are registered for (<c>record</c>), or null for none.</summary>
        internal string RecordKind { get; set; }

        /// <summary>What the package that made the type keeps with it, such as a model's table.</summary>
        internal object Tag { get; set; }

        /// <summary>Fields left out when a record is turned into JSON, such as a password hash.</summary>
        internal HashSet<string> Hidden { get; set; }

        /// <summary>
        /// The fields left out when a record is written as JSON or shown: the ones a package hides (a model's
        /// <c>hidden:</c>) and the private ones. Null when there are none.
        /// </summary>
        internal HashSet<string> Unlisted
        {
            get
            {
                if (!fields.Any(f => f.Private)) return Hidden;
                var unlisted = new HashSet<string>(Hidden ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
                unlisted.UnionWith(fields.Where(f => f.Private).Select(f => f.Name));
                return unlisted;
            }
        }

        public string ToText() => Name;

        /// <summary>
        /// <c>Repo($data)</c> or <c>Repo(name: 'x', stars: 2)</c>: checks the data (a map, a list of maps, or JSON text)
        /// or the fields given by name, and returns it as this type. Fails with every problem it finds.
        /// </summary>
        internal object Construct(Interpreter interpreter, IReadOnlyList<object> args, IReadOnlyDictionary<string, object> named)
        {
            if (args.Count > 1 || (args.Count == 1 && named.Count > 0))
            {
                throw new KScriptException($"{Name}() takes the data to check ({Name}($data)) or its fields by name ({Name}({Example()})).", ErrorTypes.Argument);
            }
            object data = args.Count == 1 ? (ReadsText ? args[0] : Shapes.ParseIfText(args[0])) : NamedFields(named);
            return Shapes.MapAs(interpreter, data, this, "The data");
        }

        /// <summary>
        /// <c>Repo(name: 'x', stars: 2)</c>: the fields given by name, as the data that holds them. A field read
        /// <c>from</c> another key (<c>stars: int from stargazers_count</c>) is given by its own name and put where it is read from.
        /// </summary>
        private Dictionary<string, object> NamedFields(IReadOnlyDictionary<string, object> named)
        {
            var data = new Dictionary<string, object>(named, StringComparer.Ordinal);
            foreach (FieldDefinition field in Fields)
            {
                if (field.Path is not { Count: > 0 } path || !named.TryGetValue(field.Name, out object value) || path.Any(p => p is not string)) continue;
                if (path.Count == 1 && (string)path[0] == field.Name) continue;
                if (!Fields.Any(f => f != field && f.Path is { Count: 1 } && (string)f.Path[0] == field.Name)) data.Remove(field.Name);
                Dictionary<string, object> at = data;
                for (int i = 0; i < path.Count - 1; i++)
                {
                    string key = (string)path[i];
                    if (!at.TryGetValue(key, out object inner) || inner is not Dictionary<string, object> nested)
                        at[key] = nested = new Dictionary<string, object>(StringComparer.Ordinal);
                    at = nested;
                }
                at[(string)path[^1]] = value;
            }
            return data;
        }

        private string Example() => fields.Count == 0 ? "..." : string.Join(", ", fields.Take(2).Select(f => f.Name + ": ..."));

        public bool TryGetMember(string name, out object value)
        {
            value = name switch
            {
                "name" => Name,
                "description" => Description,
                "fields" => FieldList(),
                _ => null,
            };
            return value != null || name == "description";
        }

        public bool TryCallMethod(CallContext call, string name, out object result)
        {
            switch (name)
            {
                case "from":
                    throw new KScriptException($"->from() is gone: call the type to make a value of it, {Name}($data) or {Name}(field: value).", ErrorTypes.Retired);
                case "new":
                    throw new KScriptException($"->new() is gone: call the type to make a value of it, {Name}(...).", ErrorTypes.Retired);
                case "check":
                    result = Shapes.Problems(call.Interpreter, ReadsText ? call.Arg(0) : Shapes.ParseIfText(call.Arg(0)), this);
                    return true;
                case "is":
                    result = call.Arg(0) is Record r ? r.Type.IsA(this) : call.Arg(0) is RecordType t && t.IsA(this);
                    return true;
                case "schema":
                    result = Shapes.Schema(this);
                    return true;
                default:
                    result = null;
                    return Tag is IRecordKind kind && kind.TryCallTypeMethod(call, this, name, out result);
            }
        }

        private List<object> FieldList() => fields.Select(f => (object)new Dictionary<string, object>
        {
            ["name"] = f.Name,
            ["type"] = f.Type.ToString(),
            ["optional"] = f.Optional,
            ["from"] = f.From,
            ["computed"] = f.Computed,
            ["description"] = f.Description,
        }).ToList();

        internal static readonly (string Name, string Params, string Description, string Returns)[] Methods =
        {
            ("check", "data", "The problems that stop the data fitting this type, as { path, field, message } maps. Empty when it fits.", "list"),
            ("is", "value", "True when the value is a record of this type, or of a type built on it with with [...]. Given a type, true when that type is this one or is built on it.", "bool"),
            ("schema", "", "The type as a JSON Schema map.", "map"),
        };

        internal static readonly (string Name, string Type, string Description)[] ValueFields =
        {
            ("name", "string", "The type's name."),
            ("description", "string", "What the type is for, or null."),
            ("fields", "list", "The type's fields: name, type, optional, from, computed and description."),
        };
    }

    /// <summary>
    /// What a package does with the records of a kind of type it declares, beyond what a plain record does: KScript.Data
    /// loads a model's relations when they are first read, gives records a method for each relation, and gives the
    /// model its scopes. Kept as the type's <see cref="RecordType.Tag"/>.
    /// </summary>
    internal interface IRecordKind
    {
        /// <summary>
        /// Finishes the type before a value is mapped onto it: a model works out its relations, which makes them
        /// optional (a relation that hasn't been loaded isn't missing).
        /// </summary>
        void Ready();

        /// <summary>A member the record doesn't hold, such as a relation that hasn't been loaded yet. False to read the field as usual.</summary>
        bool TryGetMember(Interpreter interpreter, Record record, string name, out object value);

        /// <summary>True when the kind adds a method by this name to its records, such as <c>->posts()</c>.</summary>
        bool HasMethod(Record record, string name);

        /// <summary>A method of the record that the kind adds, such as <c>$user->posts()</c>.</summary>
        bool TryCallMethod(CallContext call, Record record, string name, out object result);

        /// <summary>A method of the type that the kind adds, such as a scope: <c>User->admins()</c>.</summary>
        bool TryCallTypeMethod(CallContext call, RecordType type, string name, out object result);

        /// <summary>Called after a field of a record is set, with its converted value.</summary>
        void FieldSet(Record record, string name, object value);

        /// <summary>
        /// The record a key names, for a route's path parameter typed with the type (<c>fn show(post: Post)</c> on
        /// <c>/posts/{post}</c>). False when the kind has no such lookup; otherwise it returns the record or throws
        /// the kind's not found error.
        /// </summary>
        bool TryFind(CallContext call, RecordType type, object key, out object record);

        /// <summary>
        /// Adjusts the OpenAPI schema of the type's records (hidden fields are already left out): a model marks the
        /// fields the database fills in as read-only, and its relations as there only when loaded.
        /// </summary>
        void DescribeSchema(RecordType type, Dictionary<string, object> schema);

        /// <summary>
        /// The fields an OpenAPI schema of the type lists, each with the record type it links to when that type can't be
        /// found by name where the field is declared (a model in the models folder), or null.
        /// </summary>
        IEnumerable<(FieldDefinition Field, RecordType Links)> SchemaFields(RecordType type);

        /// <summary>The OpenAPI schema of a key that names one of the type's records in a path, or null when it has none.</summary>
        Dictionary<string, object> KeySchema(RecordType type);
    }

    /// <summary>
    /// A map made by a &lt;type&gt;. It is still a map, so map methods, loops and JSON work, but reading a field the
    /// type doesn't have is an error, and setting a field converts the value to the field's type.
    /// </summary>
    public sealed class Record : Dictionary<string, object>
    {
        internal Record(RecordType type) : base(StringComparer.Ordinal)
        {
            Type = type;
            Dependencies.DependencyTrace.Reached(type);
        }

        /// <summary>What a package keeps with one record, such as the values a model record was loaded with.</summary>
        internal object Tag { get; set; }

        public RecordType Type { get; }

        /// <summary>A copy of the stored data. Maps, lists, and records retain their shapes without sharing mutable containers.</summary>
        public Record Copy()
        {
            var copies = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);
            return (Record)Clone(this);

            object Clone(object value)
            {
                if (value == null) return null;
                if (copies.TryGetValue(value, out object existing)) return existing;
                if (value is Dictionary<string, object> map)
                {
                    Dictionary<string, object> result = value is Record record
                        ? new Record(record.Type) : new Dictionary<string, object>(map.Comparer);
                    copies[value] = result;
                    foreach (var entry in map) result[entry.Key] = Clone(entry.Value);
                    return result;
                }
                if (value is List<object> list)
                {
                    var result = new List<object>(list.Count);
                    copies[value] = result;
                    foreach (object member in list) result.Add(Clone(member));
                    if (result.Count == 0) ListFilters.RememberEmptyType(result, ListFilters.DeclaredElementType(list));
                    return result;
                }
                return value;
            }
        }

        /// <summary>Reads a field, or fails with the type's fields as suggestions.</summary>
        internal object Get(string name)
        {
            if (TryGetValue(name, out object v)) return v;
            throw new KScriptException($"{Type.Name} has no field '{name}'." + Suggest(name), ErrorTypes.Name);
        }

        /// <summary>Sets a field, converting the value to the field's type.</summary>
        internal void Set(Interpreter interpreter, string name, object value)
        {
            FieldDefinition field = Type.Field(name);
            if (field == null)
            {
                if (Type.Extra != ExtraKeys.Keep)
                    throw new KScriptException($"{Type.Name} has no field '{name}'." + Suggest(name), ErrorTypes.Name);
                this[name] = value;
                return;
            }
            RecordType owner = field.Owner ?? Type;
            object converted = Shapes.Convert(interpreter, value, field.Type.WithOptional(field.Optional), $"{Type.Name}.{name}", owner.Closure, owner.Module);
            // Every field is set when a record is made, so there is always an old value to put back.
            TryGetValue(name, out object old);
            this[name] = converted;
            (Type.Tag as IRecordKind)?.FieldSet(this, name, converted);
            if (Type.Validators.Count == 0) return;
            List<string> failures = Shapes.Failures(interpreter, this);
            if (failures.Count == 0) return;
            this[name] = old;
            var error = new KScriptException($"{Type.Name}.{name} can't be set to that: the {Type.Name} {failures[0]}.", ErrorTypes.Shape);
            error.Fields["problems"] = failures.Select(f => (object)new Dictionary<string, object> { ["path"] = "$", ["field"] = null, ["message"] = f + "." }).ToList();
            throw error;
        }

        private string Suggest(string name)
        {
            string close = Spelling.Closest(name, Keys);
            return close != null ? $" Did you mean {close}?" : $" Its fields are: {string.Join(", ", Keys)}.";
        }
    }
}

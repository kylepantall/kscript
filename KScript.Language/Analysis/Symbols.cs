using KScript.Metadata;
using KScript.Language.Catalog;
using KScript.Syntax.Markup;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public enum SymbolKind
    {
        Variable,
        Constant,
        LoopVariable,
        Parameter,
        Function,
        Import,
        BuiltIn,
        FrontMatter,

        /// <summary>A field of a declared type or model (<c>title</c> in <c>model Post { title: string }</c>).</summary>
        Field,
    }

    /// <summary>What the analyzer knows about a value: its type, and for maps and lists of maps, their fields.</summary>
    public sealed class TypeShape
    {
        /// <summary>The shared "could be anything" shape. It is frozen: give a symbol its own shape before adding fields.</summary>
        public static readonly TypeShape Unknown = new TypeShape(KType.Any, frozen: true);

        // A written "any" opts into runtime dispatch even if a built-in happens to have the same method name.
        internal static readonly TypeShape ExplicitAny = new TypeShape(KType.Any, frozen: true);

        public TypeShape(string type) => Type = type;

        private TypeShape(string type, bool frozen)
        {
            Type = type;
            if (frozen)
            {
                Fields = new System.Collections.ObjectModel.ReadOnlyDictionary<string, FieldInfo>(new Dictionary<string, FieldInfo>());
            }
        }

        public bool IsFrozen => Fields.IsReadOnly;

        public string Type { get; private set; }

        /// <summary>For records made by a &lt;type&gt;, and for the type itself: the type's name, shown instead of its fields.</summary>
        public string Name { get; init; }

        /// <summary>A model's table, as KScript.Data reads it (<c>table: 'people'</c>, else posts for Post); null for other shapes.</summary>
        public string Table { get; set; }

        /// <summary>
        /// The type as the source writes it when that says more than <see cref="Type"/>: <c>int</c> or <c>float</c> for
        /// a number, an enum's name (<c>Status</c>) for its text. Shown by <see cref="Display"/> in place of the type.
        /// </summary>
        public string Spelling { get => spelling; init => spelling = value; }

        private string spelling;

        /// <summary>The enum this text is a member of (<c>status: Status</c>), or null.</summary>
        public Symbol Enum { get; init; }

        /// <summary>
        /// True when the type was written (<c>person: int</c>, <c>type="string"</c>), so the value is held to it: a
        /// declared number has no string methods, though a number that merely came from somewhere may be text.
        /// </summary>
        public bool Declared { get => declared; init => declared = value; }

        private bool declared;

        /// <summary>Text known not to hold a number (<c>'abc'</c>), so it has no number methods, as at run time.</summary>
        public bool NotNumber { get; init; }

        /// <summary>
        /// What decides where the value's methods are looked up besides its type, as the runtime sees it (see
        /// <see cref="MethodReceivers"/>): a record's kind, and whether text may hold a number. A declared string is
        /// held to its type, so it has no number methods.
        /// </summary>
        public ReceiverFacts Facts => new ReceiverFacts
        {
            RecordKind = Kind == KType.Record ? Kind : null,
            MayBeNumber = !Declared && !NotNumber,
        };

        /// <summary>True for records of a &lt;type&gt; without extra="keep": reading a field it doesn't list is a mistake.</summary>
        public bool Closed { get; init; }

        /// <summary>
        /// A more exact kind whose methods come first: "model" for a KScript.Data model (<c>User->where()</c>), "record"
        /// for its records (<c>$user->save()</c>), and for queries on a model. Null for everything else.
        /// </summary>
        public string Kind { get; init; }

        /// <summary>
        /// For the lists ->combinations() and ->permutations() give: each item is a pick of this many items (-1 when the
        /// size isn't known, 0 for any other list), and a function with one parameter per picked item gets them one by one:
        /// <c>-&gt;combinations(2)-&gt;count_of(fn(left, right) =&gt; ...)</c>.
        /// </summary>
        public int Picks { get; init; }

        /// <summary>How many parameters a fn written in place takes (<c>fn(a) =&gt; $a</c> takes 1), or -1 when it isn't known.</summary>
        public int Arity { get; init; } = -1;

        /// <summary>For a &lt;type&gt; value (<c>Repo</c>): the shape of the records it makes.</summary>
        public TypeShape Instance { get; init; }

        /// <summary>The raw value exposed as $value when a refinement method runs.</summary>
        internal TypeShape RefinementBase { get; init; }

        /// <summary>
        /// For a value of a type made from one other type with a <c>value:</c> rule (its own or a base's): what its rules
        /// check, the base type's value (text, say), while the shape itself is what the value reads as (a number). Null
        /// for values that read as themselves.
        /// </summary>
        internal TypeShape CheckedShape { get; private set; }

        /// <summary>
        /// Makes this refined value's shape read as <paramref name="computed"/>, what its type's <c>value:</c> rule gives:
        /// its type, items and spelling become the result's, and its rules go on checking <see cref="CheckedShape"/>.
        /// </summary>
        internal void ReadAs(TypeShape computed, TypeShape checkedShape)
        {
            if (IsFrozen) throw new InvalidOperationException("TypeShape.Unknown is shared and can't be changed.");
            CheckedShape = checkedShape;
            Type = computed?.Type ?? KType.Any;
            spelling = computed?.Spelling;
            declared = computed?.Type is not (null or KType.Any);
            element = computed?.Element;
        }

        /// <summary>The type's directly declared pattern when a bare word can denote an instance.</summary>
        internal KScript.Runtime.RegexValue LiteralPattern { get; init; }

        /// <summary>The statically checkable rules in this literal type's declaring module.</summary>
        internal IReadOnlyList<KScript.Runtime.TypeRules> LiteralRules { get; init; }

        /// <summary>Finite scalar values declared by one_of on this refinement or its bases.</summary>
        internal IReadOnlyList<string> ValueChoices { get; init; }

        /// <summary>For records of a &lt;type&gt;: the methods its &lt;fn&gt; children declare (<c>$size->width_in(cm)</c>).</summary>
        internal Dictionary<string, KScript.Runtime.MethodSignature> Signatures { get; } = new(StringComparer.Ordinal);

        public IDictionary<string, Symbol> Methods { get; } = new Dictionary<string, Symbol>(StringComparer.Ordinal);

        /// <summary>A KScript.Data model's scopes (<c>fn admins(query) => ...</c>), called on the model and its queries: <c>User->admins()</c>.</summary>
        public IDictionary<string, Symbol> Scopes { get; } = new Dictionary<string, Symbol>(StringComparer.Ordinal);

        /// <summary>Known fields of a map (from a literal, or of a built-in type such as $request).</summary>
        public IDictionary<string, FieldInfo> Fields { get; } = new Dictionary<string, FieldInfo>(StringComparer.Ordinal);

        /// <summary>For lists: the shape of the items.</summary>
        public TypeShape Element
        {
            get => element;
            set => element = IsFrozen ? throw new InvalidOperationException("TypeShape.Unknown is shared and can't be changed.") : value;
        }

        private TypeShape element;

        /// <summary>
        /// The shape written like a type, as the source would: <c>string</c>, <c>number[]</c>,
        /// <c>{ name: string, age: number }</c> or <c>{ name: string }[]</c>. Deep or wide maps are cut short with <c>…</c>.
        /// </summary>
        public string Display(int depth = 0)
        {
            if (Name != null)
            {
                return Type == KType.Type ? (Kind == KType.Model ? "model " : "type ") + Name : Type == KType.Query ? "query of " + Name : Name;
            }
            if (Spelling != null)
            {
                return Spelling;
            }
            if (Type == KType.List)
            {
                return Element == null || Element.Type == KType.Any ? "list" : ListOf(Element.Display(depth + 1));
            }
            if (Type == KType.Set)
            {
                return Element == null || Element.Type == KType.Any ? KType.Set : $"set(of: {Element.Display(depth + 1)})";
            }
            if (Type == KType.Map && Fields.Count > 0)
            {
                if (depth >= 2)
                {
                    return "{ … }";
                }
                const int shown = 6;
                IEnumerable<string> parts = Fields.Values.Take(shown).Select(f => KeyText(f.Name) + ": " + f.Shape.Display(depth + 1));
                return "{ " + string.Join(", ", parts) + (Fields.Count > shown ? ", …" : string.Empty) + " }";
            }
            return Type;
        }

        /// <summary>A map key as source writes it: a name stays bare (<c>name</c>), anything else is quoted (<c>'#'</c>).</summary>
        public static string KeyText(string key) =>
            key.Length > 0 && KScript.Syntax.Lexer.IsIdentStart(key[0]) && key.All(KScript.Syntax.Lexer.IsIdentChar) ? key : "'" + key.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

        /// <summary>A list of <paramref name="item"/> as source writes it: <c>TodoItem[]</c>, <c>(model User)[]</c>.</summary>
        private static string ListOf(string item) =>
            item.Contains(' ') && !item.StartsWith('{') ? "(" + item + ")[]" : item + "[]";

        /// <summary>
        /// Like <see cref="Display"/>, but a map with several fields is spread over lines, for hovers:
        /// <code>{
        ///   name: string,
        ///   address: { city: string }
        /// }</code>
        /// </summary>
        public string Pretty(string indent = "", int depth = 0)
        {
            string flat = Display();
            if (Type == KType.List && Element != null && Name == null && depth < 3)
            {
                // Spread as its items are: a list of wide maps is a wide map followed by [].
                string item = Element.Pretty(indent, depth + 1);
                return item.Contains('\n') ? ListOf(item) : flat;
            }
            if (flat.Length <= 48 || depth >= 3 || Name != null)
            {
                return flat;
            }
            if (Type == KType.Map && Fields.Count > 0)
            {
                string inner = indent + "  ";
                const int shown = 24;
                IEnumerable<string> lines = Fields.Values.Take(shown).Select(f => inner + KeyText(f.Name) + ": " + f.Shape.Pretty(inner, depth + 1));
                return "{\n" + string.Join(",\n", lines) + (Fields.Count > shown ? ",\n" + inner + "…" : string.Empty) + "\n" + indent + "}";
            }
            return flat;
        }

        /// <summary>
        /// A short form for inline labels (inlay hints): <see cref="Display"/> when it fits, otherwise a map shows only
        /// its first field names: <c>{ grid, generation, history, … }</c>.
        /// </summary>
        public string Brief(int width = 40)
        {
            string full = Display();
            if (full.Length <= width)
            {
                return full;
            }
            if (Type == KType.List && Element != null)
            {
                return ListOf(Element.Brief(width - 2));
            }
            if (Type == KType.Map && Fields.Count > 0)
            {
                List<string> names = new List<string>();
                int length = 4;
                foreach (string name in Fields.Keys)
                {
                    if (names.Count > 0 && length + name.Length + 2 > width)
                    {
                        break;
                    }
                    names.Add(KeyText(name));
                    length += KeyText(name).Length + 2;
                }
                return "{ " + string.Join(", ", names) + (names.Count < Fields.Count ? ", …" : string.Empty) + " }";
            }
            return full;
        }

        /// <summary>True if nothing useful is known (any or null).</summary>
        public bool IsVague => Type == KType.Any || Type == KType.Null;

        public override string ToString() => Display();
    }

    public sealed class FieldInfo
    {
        public FieldInfo(string name, TypeShape shape, TextSpan? declaration, string description = null, string declaredType = null, bool optional = false)
        {
            Name = name;
            Shape = shape;
            Declaration = declaration;
            Description = description;
            DeclaredType = declaredType;
            Optional = optional;
        }

        public string Name { get; }
        public TypeShape Shape { get; }

        /// <summary>Where the key is written in a map literal, if it came from one.</summary>
        public TextSpan? Declaration { get; }

        public string Description { get; }
        internal string DeclaredType { get; }
        private bool Optional { get; }

        /// <summary>A field of a declared type with no default, no <c>?</c> and no <c>=&gt;</c>: making a record by name must give it.</summary>
        internal bool Required { get; init; }

        /// <summary>A field of a declared type that is null when it isn't given: <c>license?: string</c> with no default.</summary>
        internal bool MayBeNull { get; init; }

        /// <summary>The type has a construct block that doesn't list this field: a caller can't pass it.</summary>
        public bool OwnState { get; init; }

        /// <summary>A field the database or KScript.Data fills in (the key, a relation's _count), never set by ->create or ->update.</summary>
        internal bool Generated { get; init; }

        /// <summary>
        /// The field as a symbol, for a field the source declares: uses of it ($post.title, where(title: ...), Post.title)
        /// are references to it, so hover, go to definition, find references and rename work on fields as on variables.
        /// </summary>
        internal Symbol Symbol { get; set; }

        /// <summary>The type a private field belongs to (<c>private count: int</c>), or null when any code can use the field.</summary>
        public string PrivateTo { get; init; }

        internal string ValueType
        {
            get
            {
                string type = DeclaredType ?? InferredType(Shape);
                return Optional && type != null && !type.EndsWith('?') ? type + "?" : type;
            }
        }

        private static string InferredType(TypeShape shape) => shape == null || shape.IsVague ? null
            : shape.Type == KType.List && InferredType(shape.Element) is string item ? item + "[]"
            : shape.Name ?? shape.Type;
    }

    /// <summary>A declared name: a variable, parameter, function or import.</summary>
    public sealed class Symbol
    {
        public string Name { get; internal set; }
        public SymbolKind Kind { get; internal set; }

        /// <summary>The span of the name where it is declared (empty for built-ins).</summary>
        public TextSpan DeclarationSpan { get; internal set; }

        /// <summary>The element that declares it, if any.</summary>
        public MarkupElement DeclaringElement { get; internal set; }

        /// <summary>A type method's original declaration, retained when its type is imported or inherited.</summary>
        internal ExternalLocation MethodLocation { get; init; }

        /// <summary>The name used to count calls across files. Two types can declare the same method.</summary>
        internal string ProjectUseName => Kind == SymbolKind.Field ? FieldOf + "." + Name
            : MethodLocation != null
            ? DeclaringElement.Parent.GetAttributeValue("name") + "->" + Name
            : Name;

        public TypeShape Shape { get; internal set; } = TypeShape.Unknown;

        /// <summary>For a field: the type or model that declares it (<c>Post</c>).</summary>
        internal string FieldOf { get; init; }

        /// <summary>For a field's type used as a type (<c>Post.title</c>): the field's type as written, such as <c>string(min: 3)</c>.</summary>
        internal string FieldTypeText { get; init; }

        /// <summary>For a derived type: what a value of it is, to finish "isn't ...": <c>one of Post's fields</c>.</summary>
        internal string Noun { get; init; }

        /// <summary>For a derived type: how a bare word for it reads ("word", "handle"), or null.</summary>
        internal string RawText { get; init; }

        /// <summary>
        /// True for a field of a type, model or job brought into scope by name inside its methods; its declaration is
        /// the field's own line, which already says its type.
        /// </summary>
        public bool IsField { get; init; }

        /// <summary>For a parameter with no type of its own: true when its type comes from what every call in the file passes.</summary>
        public bool TypeFromCalls { get; internal set; }

        /// <summary>True once the variable has been given values of different types, so its type is no longer claimed.</summary>
        public bool HoldsSeveralTypes { get; internal set; }

        /// <summary>For functions: the shape of what they return, worked out from <c>value</c> or their <c>&lt;return&gt;</c>s.</summary>
        public TypeShape ReturnShape { get; internal set; } = TypeShape.Unknown;

        internal IReadOnlyList<string> EscapingErrors { get; set; } = Array.Empty<string>();
        internal string DocumentationWithErrors(bool includeParams = true, DocLinker link = null)
        {
            if (Doc is DocComment doc) return doc.ToMarkdown(includeParams, EscapingErrors, link);
            string errors = DocComment.ThrowsMarkdown(null, EscapingErrors, link);
            return errors.Length == 0 ? Description : string.IsNullOrEmpty(Description) ? errors : Description + "\n\n" + errors;
        }

        public string Description { get; internal set; }

        /// <summary>
        /// A declared type's description: its doc text, then its body as a kscript code block, one field per line, so
        /// hovers and suggestions show it formatted. Models, types, jobs and errors all describe themselves this way.
        /// </summary>
        internal static string DeclarationDescription(string description, string code) =>
            (description != null ? description + "\n\n" : string.Empty) + KScript.Syntax.Text.MarkdownFence.Wrap("kscript", code);

        /// <summary>The description read as a doc comment (summary, @param, @returns, @example, @deprecated), or null.</summary>
        public DocComment Doc => DocComment.Parse(Description);

        /// <summary>For functions: their parameters, in order, and how many are required.</summary>
        public List<FunctionParameter> Parameters { get; } = new List<FunctionParameter>();

        public int RequiredParameterCount => Parameters.Count(p => !p.HasDefault && !p.InGroup);

        internal Signature PositionalSignature => new Signature(Parameters.Select(p => new ParameterInfo(p.Name, optional: p.HasDefault || p.InGroup, type: p.Type) { Group = p.Group, GroupOptional = p.GroupOptional }).ToArray());

        /// <summary>For &lt;enum&gt; types: their values, in order. A parameter typed with the enum takes them bare.</summary>
        public List<string> EnumValues { get; internal set; }

        /// <summary>For a constant another script declares: its value as written there (<c>5000000</c>), shown on hover.</summary>
        public string ConstantText { get; internal set; }

        /// <summary>For imports: the file they come from (absolute, when the document has a path).</summary>
        public string SourcePath { get; internal set; }

        /// <summary>
        /// For an import with an alias: what is reached through it (<c>@accounts.show_login</c>, <c>lib.limit</c>), by
        /// name: the functions and constants of the script it imports, declared in that file. A package alias has none
        /// (its commands are in the catalog; see <see cref="Package"/>).
        /// </summary>
        public IDictionary<string, Symbol> Members { get; } = new Dictionary<string, Symbol>(StringComparer.Ordinal);

        /// <summary>For a member of an import alias: the alias it is reached through.</summary>
        public Symbol Alias { get; internal set; }

        /// <summary>For an import alias of a package (<c>import KScript.Math as math</c>): the package.</summary>
        public string Package { get; internal set; }

        public bool IsConst => Kind == SymbolKind.Constant;

        /// <summary>A type, model, enum, error or job declaration, as distinct from a variable holding that type.</summary>
        internal bool IsTypeDeclaration { get; set; }

        /// <summary>True if the user can rename it (not a built-in or front matter key).</summary>
        public bool CanRename => Kind != SymbolKind.BuiltIn && Alias == null;

        /// <summary>For a method an extend block adds: the type it extends, such as date.</summary>
        public string ExtensionOf { get; internal set; }

        /// <summary>The type a variable was declared with (<c>$count: int = 1</c>), which every later assignment must fit; null without one.</summary>
        public string DeclaredType { get; internal set; }

        /// <summary>A parameter's declared type as written (<c>Repo?</c>), or null when it has none.</summary>
        internal string ParameterType { get; set; }

        private string MethodOwner => ExtensionOf ?? (DeclaringElement?.Parent?.Name is "type" or "model" ? DeclaringElement.Parent.GetAttributeValue("name") : null);

        public string Signature => Kind == SymbolKind.Function
            ? $"{(MethodOwner != null ? MethodOwner + "->" : Alias != null ? "@" + Alias.Name + "." : "@")}{Name}({FunctionParameter.Labels(Parameters)})"
            : Alias != null ? Alias.Name + "." + Name : "$" + Name;

        /// <summary>The signature with the return type when it is known: <c>@double(x: int): number</c>.</summary>
        public string TypedSignature => Kind == SymbolKind.Function && ReturnShape.Type != KType.Any ? Signature + ": " + ReturnShape.Display() : Signature;

        public override string ToString() => $"{Kind} {Name}";
    }

    public sealed class FunctionParameter
    {
        public string Name { get; internal set; }
        public string Type { get; internal set; }
        public string Default { get; internal set; }
        public bool HasDefault => Default != null;
        public TextSpan Span { get; internal set; }

        /// <summary>
        /// For a function another file declares: the type, enum or model its type (or its list's item type) names,
        /// read in that file, so a caller that doesn't import Status still knows status: Status takes its values.
        /// </summary>
        internal Symbol TypeSymbol { get; set; }

        public string Label => Name + (Type != null ? ": " + Type : string.Empty) + (HasDefault ? " = " + Default : string.Empty);

        /// <summary>Which one-of group the parameter is in (<c>add|remove: file</c>), or -1. Members are passed by name.</summary>
        public int Group { get; internal set; } = -1;

        /// <summary>True when the group may be left out: <c>at|after?: date</c>.</summary>
        public bool GroupOptional { get; internal set; }

        public bool InGroup => Group >= 0;

        /// <summary>The list as declared, with each group as one entry: <c>note_id: int, add|remove: file</c>.</summary>
        public static string Labels(IReadOnlyList<FunctionParameter> parameters) =>
            KScript.Syntax.ParameterList.Label(parameters, p => p.Group, p => p.GroupOptional, p => p.Name, p => p.Type, p => p.Label);
    }

    /// <summary>A use of a symbol in the document.</summary>
    public sealed class SymbolReference
    {
        public SymbolReference(Symbol symbol, TextSpan span, bool isDeclaration, bool isWrite)
        {
            Symbol = symbol;
            Span = span;
            IsDeclaration = isDeclaration;
            IsWrite = isWrite;
        }

        public Symbol Symbol { get; }

        /// <summary>The name only (for variables, without the '$'; for commands, without the '@').</summary>
        public TextSpan Span { get; }

        public bool IsDeclaration { get; }
        public bool IsWrite { get; }

        /// <summary>The value depends on this type, but the use contains the literal's spelling, not the type's name.</summary>
        public bool IsPatternLiteral { get; init; }

        /// <summary>
        /// A name a doc comment points at (<c>@see @welcome</c>, an example's <c>@greet('Kyle')</c>): a link to the
        /// symbol for go to definition, references and rename, but not a use, so it doesn't stop KS6002.
        /// </summary>
        public bool InDocComment { get; init; }
    }

    /// <summary>A region of a scope in which some names are visible.</summary>
    public sealed class Scope
    {
        public Scope(Scope parent, TextSpan span)
        {
            Parent = parent;
            Span = span;
            parent?.Children.Add(this);
        }

        public Scope Parent { get; }
        public TextSpan Span { get; }
        public List<Scope> Children { get; } = new List<Scope>();
        internal TypeShape Normalizing { get; init; }

        /// <summary>Symbols declared directly in this scope, with the offset from which each is visible.</summary>
        public List<(Symbol Symbol, int VisibleFrom)> Symbols { get; } = new List<(Symbol, int)>();

        public void Declare(Symbol symbol, int visibleFrom) => Symbols.Add((symbol, visibleFrom));

        public Symbol Lookup(string name, int offset, bool includeMethods = false)
        {
            for (Scope s = this; s != null; s = s.Parent)
            {
                if (includeMethods && s.Normalizing != null && s.Normalizing.Methods.TryGetValue(name, out Symbol method))
                    return method;
                for (int i = s.Symbols.Count - 1; i >= 0; i--)
                {
                    (Symbol sym, int from) = s.Symbols[i];
                    if (sym.Name == name && from <= offset)
                    {
                        return sym;
                    }
                }
            }
            // Post.fields, Post.title, draft|live: types made from other types.
            if (name != null && KScript.Runtime.DerivedTypes.IsDerivedName(name))
            {
                Scope root = this;
                while (root.Parent != null) root = root.Parent;
                return root.Derived?.Lookup(name, offset);
            }
            return null;
        }

        /// <summary>
        /// The variable <c>$name</c> visible at the offset, past any function or import of the same name: a function
        /// size() and a variable $size are two different things.
        /// </summary>
        public Symbol LookupVariable(string name, int offset)
        {
            for (Scope s = this; s != null; s = s.Parent)
            {
                for (int i = s.Symbols.Count - 1; i >= 0; i--)
                {
                    (Symbol sym, int from) = s.Symbols[i];
                    if (sym.Name == name && from <= offset && sym.Kind != SymbolKind.Function && sym.Kind != SymbolKind.Import)
                    {
                        return sym;
                    }
                }
            }
            return null;
        }

        /// <summary>On the root scope: the types made from other types (see <see cref="DerivedTypeSymbols"/>).</summary>
        internal DerivedTypeSymbols Derived { get; set; }

        /// <summary>Every symbol visible at the offset, innermost first, without shadowed duplicates.</summary>
        public IEnumerable<Symbol> VisibleAt(int offset, bool includeMethods = false)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (Scope s = this; s != null; s = s.Parent)
            {
                if (includeMethods && s.Normalizing != null)
                {
                    foreach (Symbol method in s.Normalizing.Methods.Values)
                        if (seen.Add(method.Kind + ":" + method.Name)) yield return method;
                }
                for (int i = s.Symbols.Count - 1; i >= 0; i--)
                {
                    (Symbol sym, int from) = s.Symbols[i];
                    if (from <= offset && seen.Add(sym.Kind + ":" + sym.Name))
                    {
                        yield return sym;
                    }
                }
            }
        }

        /// <summary>The innermost scope containing the offset.</summary>
        public Scope Innermost(int offset)
        {
            // Sibling scopes can overlap (a statement's own scope beside a lambda's, both under the function body), so
            // the innermost is the smallest one found down any child that holds the offset.
            Scope best = this;
            foreach (Scope child in Children)
            {
                if (child.Span.Contains(offset))
                {
                    Scope found = child.Innermost(offset);
                    if (best == this || found.Span.Length < best.Span.Length)
                    {
                        best = found;
                    }
                }
            }
            return best;
        }
    }

    public enum RegionKind
    {
        Expression,
        ExpressionList,
        Statements,
        Template,
    }

    /// <summary>
    /// A piece of the document that holds KScript expressions (an attribute value, element text, a front matter
    /// value), kept so editor features can work inside it.
    /// </summary>
    public sealed class ExpressionRegion
    {
        public RegionKind Kind { get; internal set; }
        public DecodedText Source { get; internal set; }

        /// <summary>For expression, list and statement regions.</summary>
        public ParseResult Parse { get; internal set; }

        /// <summary>For template regions.</summary>
        public Template Template { get; internal set; }

        public MarkupElement Element { get; internal set; }

        /// <summary>The attribute, when the region is an attribute value.</summary>
        public MarkupAttribute Attribute { get; internal set; }

        /// <summary>The scope that names inside the region resolve in.</summary>
        public Scope Scope { get; internal set; }

        public TextSpan SourceSpan => Source.SourceSpan;

        /// <summary>Local spans (in <see cref="Source"/>) that hold expression code, as opposed to literal text.</summary>
        public IEnumerable<TextSpan> CodeSpans
        {
            get
            {
                if (Kind != RegionKind.Template)
                {
                    yield return new TextSpan(0, Source.Value.Length);
                    yield break;
                }
                foreach (TemplateSegment segment in Template.Expressions)
                {
                    yield return segment.Kind == TemplateSegmentKind.Reference
                        ? segment.Span
                        : TextSpan.FromBounds(segment.Span.Start + (segment.Kind == TemplateSegmentKind.RawInterpolation ? 2 : 1),
                            Math.Max(segment.Span.Start + 1, segment.Span.End - (segment.Span.End <= Source.Value.Length && segment.Span.End > 0 && Source.Value[segment.Span.End - 1] == '}' ? 1 : 0)));
                }
            }
        }

        /// <summary>All top-level expression nodes in the region.</summary>
        public IEnumerable<ExprNode> Nodes => Kind == RegionKind.Template
            ? Template.Expressions.Select(s => s.Node).Where(n => n != null)
            : Parse.Nodes;
    }
}

namespace KScript.Metadata
{
    public sealed class AttributeInfo
    {
        public AttributeInfo(string name, AttributeKind kind, string description, bool required = false, params string[] options)
        {
            Name = name;
            Kind = kind;
            Description = description;
            Required = required;
            options ??= Array.Empty<string>();
            if (kind == AttributeKind.Enum && options.Length > 0)
                throw new ArgumentException($"{name}: an Enum attribute takes its words from its type, written as a word union (Type = \"{WordUnion.Write(options)}\"), not from a list of options.", nameof(options));
            listedOptions = options;
        }

        private readonly IReadOnlyList<string> listedOptions;

        public string Name { get; }
        public AttributeKind Kind { get; }
        public string Description { get; }
        public bool Required { get; }
        /// <summary>
        /// The words the attribute allows. For an <see cref="AttributeKind.Enum"/> they are the words of its
        /// <see cref="Type"/>, a word union (<c>serif|sans|mono</c>); other kinds list built-ins they offer, such as the
        /// type names a <c>type</c> attribute completes.
        /// </summary>
        public IReadOnlyList<string> Options => Kind == AttributeKind.Enum ? WordUnion.Words(Type) ?? (IReadOnlyList<string>)Array.Empty<string>()
            : NameList && WordUnion.ListWords(Type) is IReadOnlyList<string> words ? words : listedOptions;

        /// <summary>The words each name in a list may be, when its type is a list of a word union: <c>only: (index|show)[]</c>.</summary>
        public IReadOnlyList<string> ListWords => NameList ? WordUnion.ListWords(Type) : null;

        /// <summary>
        /// The type of value an expression attribute takes, when it has one: <c>duration</c> for a length of time
        /// (<c>timeout: 30s</c>), or <c>slash_path</c> for a text argument that is a path (<c>path: /people/{id}</c>),
        /// which may be written with or without quotes. Field names are types too (see <see cref="FieldNameType"/>):
        /// <c>Self.fields[]</c> for a model option such as <c>hidden: [password]</c>, <c>table.fields[]</c> for the
        /// columns of the table the <c>table</c> attribute names. Null when any value fits.
        /// </summary>
        public string Type { get; init; }

        /// <summary>
        /// What the value is, in words for the docs (markdown), when the attribute's kind alone would only say "a string":
        /// "a number, a date or a length".
        /// </summary>
        public string ValueHint { get; init; }

        /// <summary>For an option of <c>type</c>: the kinds of type it goes on (see <see cref="TypeOptions"/>).</summary>
        public TypeKinds For { get; init; }

        /// <summary>The fixed arguments passed to a function reference, or null for an unrestricted reference.</summary>
        public Signature FunctionSignature { get; init; }
        public bool RequiresDeclaredRecord { get; init; }

        /// <summary>Another attribute that can stand in for this one when it is required (<c>value</c> or element text).</summary>
        public bool SatisfiedByContent { get; init; }

        /// <summary>True for text that is used as written, without <c>{ }</c> interpolation, such as a route path <c>/people/{id}</c>.</summary>
        public bool Literal { get; init; }

        /// <summary>True for a bare word that names something in the project (a controller, a queue), so it is written without quotes like any other name.</summary>
        public bool IsName { get; init; }

        /// <summary>Set when the attribute is deprecated; it still works, with a warning.</summary>
        public Deprecation Deprecated { get; internal set; }

        /// <summary>True for a list of names, written <c>[index, show]</c> in .kscript and <c>"index, show"</c> in XML (see <see cref="NameList"/>).</summary>
        public bool NameList { get; init; }

        /// <summary>A list of names: <see cref="NameList"/>, or any list of function names.</summary>
        public bool IsNameList => NameList || Kind == AttributeKind.FunctionReferences;
    }

    public sealed class ElementInfo
    {
        public ElementInfo(string name, string description, ContentKind content, params AttributeInfo[] attributes)
        {
            Name = name;
            Description = description;
            Content = content;
            Attributes = attributes;
        }

        public string Name { get; }
        public string Description { get; }
        public ContentKind Content { get; }
        public IReadOnlyList<AttributeInfo> Attributes { get; internal set; }

        public ElementContext Context { get; init; } = ElementContext.Everywhere;

        /// <summary>An example shown in hover.</summary>
        public string Example { get; init; }

        /// <summary>Set when the element is deprecated; it still works, with a warning.</summary>
        public Deprecation Deprecated { get; internal set; }

        /// <summary>Notes for coding agents (<c>kscript agents</c>), or null.</summary>
        public AgentNotes Agent { get; set; }

        /// <summary>Elements this one must directly follow (for <c>elif</c>/<c>else</c>), or be inside (for <c>case</c>).</summary>
        public IReadOnlyList<string> MustFollow { get; init; }

        public IReadOnlyList<string> MustBeInside { get; init; }

        /// <summary>
        /// True if only its steps go directly inside it: the elements that name it in <see cref="MustBeInside"/>. A
        /// Migration holds CreateTable, AddField and the other steps; a CreateTable holds Field, Index and Key. Other
        /// statements, variables and commands are an error there (<see cref="ContentRules.OnlySteps"/>), and the
        /// editor suggests only the steps.
        /// </summary>
        public bool StepsOnly { get; init; }

        /// <summary>
        /// The step of a <see cref="StepsOnly"/> element that holds ordinary code (Run in a migration), which the error
        /// for code written beside the steps points to. Null when it has none.
        /// </summary>
        public string CodeStep { get; init; }

        /// <summary>True if <see cref="MustBeInside"/> may be any ancestor (a route inside an &lt;if&gt;), not only the parent.</summary>
        public bool InsideAnyAncestor { get; init; }

        /// <summary>
        /// True if the element's content runs like a function body, so &lt;return&gt; works inside it (a route
        /// answered by the statements inside it).
        /// </summary>
        public bool IsFunctionBody { get; init; }

        /// <summary>An element name without the KScript. prefix: KScript.Routes is Routes.</summary>
        public static string BareName(string name) =>
            name != null && name.StartsWith("KScript.", StringComparison.Ordinal) ? name.Substring(8) : name;

        /// <summary>True for loops, which make <c>&lt;break/&gt;</c> and <c>&lt;continue/&gt;</c> valid inside.</summary>
        public bool IsLoop { get; init; }

        /// <summary>For text content: which parts are used as written, such as LaTeX maths whose braces aren't <c>{ }</c> values.</summary>
        public TextLiterals LiteralText { get; init; }

        /// <summary>True if attributes other than the listed ones are allowed (they become variables, as in <c>&lt;layout&gt;</c>).</summary>
        public bool AllowsExtraAttributes { get; init; }

        /// <summary>What those other attributes do, to finish "Other attributes ...": most become variables, a source's are its fields.</summary>
        public string ExtraAttributesDo { get; init; } = "become variables";

        /// <summary>The type of the variable its declare-variable attribute (into:) makes, when not text.</summary>
        public string DeclaresType { get; init; }

        /// <summary>True if the element is in the KScript 2 design but no package implements it yet.</summary>
        public bool Planned => Package == null;

        /// <summary>
        /// True if, in an HTML page, an HTML element with this name takes precedence (input, menu, select...).
        /// </summary>
        public bool HtmlWins { get; init; }

        /// <summary>The package that provides the element (KScript.Core, KScript.Terminal...), or null while it is only planned.</summary>
        public string Package { get; internal set; }

        /// <summary>What the element is to the editor (a model, a job, a route), declared where it is registered; see <see cref="ElementRole"/>.</summary>
        public ElementRole Role { get; init; }

        /// <summary>True for the parts of a route file: its routes, resources, groups and middleware.</summary>
        public bool IsRouting => Role is ElementRole.Route or ElementRole.Resource or ElementRole.Routing;

        public AttributeInfo GetAttribute(string name) =>
            Attributes.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A v1 element or attribute that KScript 2 removed, with what to use instead.</summary>
    public sealed class RetiredInfo
    {
        public RetiredInfo(string name, string replacement, string rename = null)
        {
            Name = name;
            Replacement = replacement;
            Rename = rename;
        }

        public string Name { get; }

        /// <summary>A sentence saying what to write instead.</summary>
        public string Replacement { get; }

        /// <summary>If the fix is a plain rename, the new name (offered as a quick fix).</summary>
        public string Rename { get; }

        /// <summary>
        /// True for a name KScript 2 itself changed (<c>before-each</c> is now <c>before_each</c>), rather than
        /// KScript 1 syntax that was removed. <see cref="Replacement"/> then finishes the sentence: "is now before_each."
        /// </summary>
        public bool Renamed { get; init; }

        /// <summary>The whole message for something written the old way: what it was, and what to write instead.</summary>
        public string Message(string written) =>
            Renamed ? $"{written} {Replacement}" : $"{written} was removed in KScript 2. {Replacement}";
    }
}

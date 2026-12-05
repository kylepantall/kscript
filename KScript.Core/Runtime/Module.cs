using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Runtime
{
    /// <summary>Limits and defaults for a run.</summary>
    public sealed class InterpreterOptions
    {
        /// <summary>Parsed scripts shared with other interpreters (a server's), so unchanged scripts aren't parsed again. Null: none.</summary>
        public Dependencies.ScriptCache Scripts { get; set; }

        /// <summary>Stop with an error after this many evaluation steps (null: no limit). Servers set one so a bad loop can't hang them.</summary>
        public long? MaxSteps { get; set; }

        /// <summary>Stop with an error after this long (null: no limit).</summary>
        public TimeSpan? Timeout { get; set; }

        /// <summary>How deeply functions may call each other.</summary>
        public int MaxCallDepth { get; set; } = 1000;

        /// <summary>Packages every script gets without importing them, for example from kscript.json.</summary>
        public List<string> DefaultPackages { get; } = new List<string>();

        /// <summary>
        /// Whether scripts in a project get the methods from its extension files (the extensions folder, or
        /// kscript.json's "extensions"). On by default.
        /// </summary>
        public bool ProjectExtensions { get; set; } = true;

        public CancellationToken Cancellation { get; set; }

        /// <summary>
        /// A step debugger told about each statement before it runs (kscript debug sets one). Null: none, and the run
        /// keeps no call stack for it.
        /// </summary>
        public Debugging.ScriptDebugger Debugger { get; set; }

        /// <summary>
        /// True for an interpreter that answers one request and is then dropped, as a server's are. Its loops stay in
        /// the first compiled tier: turning a loop into a .NET method takes milliseconds, which a long script earns
        /// back, but a request would pay it again every time and throw the method away with the interpreter.
        /// </summary>
        public bool ShortLived
        {
            get => shortLived;
            set
            {
                shortLived = value;
                if (value && Compile == Compilation.Full) Compile = Compilation.Regions;
            }
        }

        private bool shortLived;

        /// <summary>How blocks run: compiled (the default), compiled with every variable in a scope, or interpreted. For tests that compare the three.</summary>
        internal Compilation Compile { get; set; } = FastBlocks.Enabled ? (FastBlocks.Regions ? (FastBlocks.Trees ? Compilation.Full : Compilation.Regions) : Compilation.Scopes) : Compilation.Off;
    }

    /// <summary>
    /// Where an expression came from: its script, and the attribute or text it was written in, so errors point
    /// at the exact line and column.
    /// </summary>
    public readonly struct EvalContext
    {
        public EvalContext(Module module, DecodedText origin)
        {
            Module = module;
            Origin = origin;
        }

        public Module Module { get; }
        public DecodedText Origin { get; }

        /// <summary>The document offset of a position inside the parsed text, or null when the origin is unknown.</summary>
        public int? ToSource(int index) => Origin?.ToSource(index);
    }

    /// <summary>A loaded script: its parsed document, the packages it imports, and (once run) its variables and exports.</summary>
    public sealed class Module
    {
        internal Module(Interpreter interpreter, string path, SourceText source, MarkupDocument document)
        {
            Interpreter = interpreter;
            Path = path == null ? null : System.IO.Path.GetFullPath(path);
            Source = source;
            Document = document;
            Tables = interpreter?.Packages.Tables ?? new PackageTables();
        }

        public Interpreter Interpreter { get; }

        /// <summary>The script's full path, or null for a script loaded from text.</summary>
        public string Path { get; }

        /// <summary>The folder relative paths in the script are resolved against.</summary>
        public string Directory => Path != null ? directory ??= System.IO.Path.GetDirectoryName(Path) : Interpreter.Host.WorkingDirectory;
        private string directory;

        /// <summary>The project's type defaults this module last used (see TypeDefaults).</summary>
        internal object TypeDefaults { get; set; }

        public string DisplayName => Path != null ? System.IO.Path.GetFileName(Path) : "script";

        public SourceText Source { get; }
        public MarkupDocument Document { get; }

        /// <summary>True for a .kscript file, so messages show code in that format.</summary>
        public bool IsCode => Document?.Syntax == SourceSyntax.Code;

        /// <summary>How this file imports a package: <c>import KScript.UI</c> or <c>&lt;import package="KScript.UI" /&gt;</c>.</summary>
        public string ImportHint(string package) => IsCode ? $"import {package}" : $"<import package=\"{package}\" />";

        /// <summary>An element as this file writes it: <c>Row</c> in .kscript, <c>&lt;Row&gt;</c> in XML.</summary>
        public string ElementHint(string name) => IsCode ? name : $"<{name}>";

        /// <summary>An element's argument as this file names it in a message: <c>llm tools:</c> in .kscript, <c>&lt;llm tools&gt;</c> in XML.</summary>
        public string ArgumentHint(string element, string argument) => IsCode ? $"{element} {argument}:" : $"<{element} {argument}>";

        /// <summary>The root element: &lt;kscript&gt;, or a package element such as &lt;KScript.Window&gt;.</summary>
        public MarkupElement Root { get; internal set; }

        private List<(int Start, int End, string Key)> declarationSpans;

        /// <summary>The key of the top-level declaration holding <paramref name="offset"/> (<c>fn:greet</c>, <c>model:User</c>), or null.</summary>
        internal string DeclarationAt(int offset)
        {
            List<(int Start, int End, string Key)> spans = declarationSpans;
            if (spans == null)
            {
                spans = new List<(int, int, string)>();
                foreach (var d in Dependencies.SourceFingerprint.DeclarationsOf(Root)) spans.Add((d.Element.Span.Start, d.Element.Span.End, d.Key));
                declarationSpans = spans;
            }
            // The innermost: a method rather than the type around it.
            string found = null;
            int width = int.MaxValue;
            foreach ((int start, int end, string key) in spans)
            {
                if (offset >= start && offset < end && end - start < width)
                {
                    found = key;
                    width = end - start;
                }
            }
            return found;
        }

        /// <summary>
        /// The package script this module is, or the project's copy of (kscript publish), such as KScript.Auth's
        /// ownable.kscript. Null for every other script.
        /// </summary>
        public PackageSource PackageOrigin { get; internal set; }

        /// <summary>True when the root is a package element (&lt;KScript.Window&gt;) rather than &lt;kscript&gt;.</summary>
        public bool IsPackageRoot { get; internal set; }

        /// <summary>
        /// The thing a file describes, when it describes one: the root of an XML file (<c>&lt;KScript.Routes&gt;</c>), or
        /// the one PascalCase statement at the top level of a script (<c>Routes { }</c> after its imports). Null for a
        /// plain script.
        /// </summary>
        public MarkupElement MainElement { get; internal set; }

        /// <summary>The name of <see cref="MainElement"/> without a package prefix (<c>Routes</c>, <c>Window</c>), or null.</summary>
        public string MainElementName => MainElement == null ? null : Metadata.ElementInfo.BareName(MainElement.Name);

        /// <summary>The packages this script can use, KScript.Core first.</summary>
        public IReadOnlyList<KScriptPackage> Packages => packages;

        /// <summary>The script's top-level variables, once it has started running.</summary>
        public Scope Globals { get; internal set; }

        /// <summary>What other scripts get when they import this one: top-level &lt;fn&gt; functions and &lt;let const&gt; values.</summary>
        public Dictionary<string, object> Exports { get; } = new Dictionary<string, object>(StringComparer.Ordinal);

        internal readonly List<KScriptPackage> packages = new List<KScriptPackage>();
        internal readonly HashSet<KScriptPackage> UnqualifiedCommandPackages = new HashSet<KScriptPackage>();

        /// <summary>
        /// The names the imported packages give the script. Shared with every module that imported the same packages
        /// in the same order, so only read through the tables below; <see cref="OwnTables"/> comes before a change
        /// that isn't an import.
        /// </summary>
        internal PackageTables Tables;

        /// <summary>Makes <see cref="Tables"/> this module's own copy, so a name no package gave can be added to it.</summary>
        internal void OwnTables()
        {
            if (Tables.Shared) Tables = Tables.Own();
        }

        internal Dictionary<string, ElementDefinition> Elements => Tables.Elements;
        internal Dictionary<string, CommandDefinition> Commands => Tables.Commands;
        internal Dictionary<string, MethodDefinition> Methods => Tables.Methods;

        /// <summary>Which method a plain value of a type finds for a name, as <see cref="Methods"/> stood when it was found (see Interpreter.TryFindMethod).</summary>
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<(string Type, string Name), MethodDefinition> MethodLookup = new(MethodKeys.Instance);

        /// <summary>For each list of statements run so far, whether it declares a function, type or extension (see Interpreter.ExecuteNodes).</summary>
        internal readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyList<KScript.Syntax.Markup.MarkupNode>, System.Runtime.CompilerServices.StrongBox<bool>> DeclaringBodies = new();

        /// <summary>This module's blocks, compiled as they first run.</summary>
        internal FastBlocks Fast;
        internal int MethodLookupBasis = -1;

        /// <summary>Which of a few core methods plain values find here, as MethodLookup stood (see Interpreter.CoreMethod).</summary>
        internal CoreMethodsFound CoreMethods;
        /// <summary>Fields the imported packages add to values, by "receiver:name".</summary>
        internal Dictionary<string, ValueFieldDefinition> Fields => Tables.Fields;
        /// <summary>Methods this script's extend blocks add, and those of the scripts it imports, by "receiver:name".</summary>
        internal readonly Dictionary<string, ExtensionMethod> Extensions = new Dictionary<string, ExtensionMethod>(StringComparer.Ordinal);

        /// <summary>The methods the project's extension files add, shared by every script in the project (null outside one).</summary>
        internal ProjectExtensionSet ProjectExtensions;
        internal Dictionary<string, VariableDefinition> Variables => Tables.Variables;

        /// <summary>The names of the variables the script's packages give it, such as <c>args</c> and <c>env</c>.</summary>
        public IEnumerable<string> PackageVariableNames => Variables.Keys;
        internal Dictionary<string, EchoFormatter> EchoFormats => Tables.EchoFormats;
        internal readonly Dictionary<string, ImportNamespace> Aliases = new Dictionary<string, ImportNamespace>(StringComparer.Ordinal);

        /// <summary>Each element's definition, found when the script was checked.</summary>
        internal readonly Dictionary<MarkupElement, ElementDefinition> Resolved = new Dictionary<MarkupElement, ElementDefinition>(ReferenceEqualityComparer.Instance);

        /// <summary>Scripts imported with &lt;import path&gt;, by their import element.</summary>
        internal readonly Dictionary<MarkupElement, Module> ScriptImports = new Dictionary<MarkupElement, Module>(ReferenceEqualityComparer.Instance);

        // Shared with the other modules made from the same parse when the interpreter has a ScriptCache.
        internal Dictionary<object, ParseResult> ParseCache = new Dictionary<object, ParseResult>(ReferenceEqualityComparer.Instance);
        internal Dictionary<object, Template> TemplateCache = new Dictionary<object, Template>(ReferenceEqualityComparer.Instance);

        /// <summary>The old spelling found in a piece of code of a .kscript file (see <see cref="KScript.Syntax.Markup.OldSpellings"/>), by the text it is in.</summary>
        internal Dictionary<object, KScript.Syntax.Markup.OldSpelling> OldSpellingCache = new Dictionary<object, KScript.Syntax.Markup.OldSpelling>(ReferenceEqualityComparer.Instance);
        internal Dictionary<MarkupElement, DecodedText> ContentCache = new Dictionary<MarkupElement, DecodedText>(ReferenceEqualityComparer.Instance);

        internal bool HasRun;
        internal bool Running;

        /// <summary>The package or script imported with <c>as="alias"</c>, if there is one.</summary>
        public bool TryGetAlias(string alias, out ImportNamespace import) => Aliases.TryGetValue(alias, out import);

        /// <summary>The names imported with <c>as="..."</c>.</summary>
        public IEnumerable<string> AliasNames => Aliases.Keys;

        public bool Imports(string packageName)
        {
            string name = PackageRegistry.Normalise(packageName);
            return packages.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The definition behind an element of this script, as resolved when it was loaded.</summary>
        public ElementDefinition DefinitionOf(MarkupElement element) => Resolved.TryGetValue(element, out ElementDefinition d) ? d : null;

        /// <summary>The line and column (1-based) of a document offset.</summary>
        public (int Line, int Column) PositionOf(int offset)
        {
            LinePosition p = Source.GetPosition(offset);
            return (p.Line + 1, p.Character + 1);
        }

        public override string ToString() => DisplayName;
    }

    /// <summary>Type and method names compared as text, hashed without the randomised string hash, which costs more than the lookup.</summary>
    internal sealed class MethodKeys : IEqualityComparer<(string Type, string Name)>
    {
        public static readonly MethodKeys Instance = new MethodKeys();

        public bool Equals((string Type, string Name) a, (string Type, string Name) b) =>
            string.Equals(a.Type, b.Type, StringComparison.Ordinal) && string.Equals(a.Name, b.Name, StringComparison.Ordinal);

        public int GetHashCode((string Type, string Name) key) => Fold(key.Type) * 31 + Fold(key.Name);

        private static int Fold(string text)
        {
            if (text == null) return 0;
            int hash = text.Length;
            foreach (char c in text) hash = hash * 31 + c;
            return hash;
        }
    }

    internal sealed class CoreMethodsFound
    {
        public int Basis;
        public bool ListCount, MapCount, MapHas, NumberToString;
    }
}

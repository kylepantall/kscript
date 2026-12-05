using KScript.Syntax.Markup;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>A link from the document to another file: a component, layout or import.</summary>
    public sealed class DocumentLink
    {
        public DocumentLink(TextSpan span, string targetPath, string kind)
        {
            Span = span;
            TargetPath = targetPath;
            Kind = kind;
        }

        public TextSpan Span { get; }
        public string TargetPath { get; }

        /// <summary>component, layout or import.</summary>
        public string Kind { get; }
    }

    /// <summary>A declaration in another file (an imported function).</summary>
    public sealed class ExternalLocation
    {
        public ExternalLocation(string path, LinePosition start, LinePosition end)
        {
            Path = path;
            Start = start;
            End = end;
        }

        public string Path { get; }
        public LinePosition Start { get; }
        public LinePosition End { get; }
    }

    /// <summary>A value and the type declared where it is written; Values are the enum's (or finite type's) values, when the file may not see the type itself.</summary>
    internal sealed record ExpectedType(TextSpan Span, string Type, IReadOnlyList<string> Values = null, TypeShape Shape = null);

    /// <summary>Everything the analyzer learned about one document.</summary>
    public sealed class DocumentAnalysis
    {
        internal DocumentAnalysis(SourceText source, string path, DocumentKind kind, MarkupDocument markup)
        {
            Source = source;
            Path = path;
            Kind = kind;
            Markup = markup;
        }

        public SourceText Source { get; }

        /// <summary>Reads a JSON file named in the document (e.g. by @read_json) and returns its shape, or null.</summary>
        internal Func<string, TypeShape> JsonFileShape { get; set; }

        /// <summary>The file path, or null for unsaved text.</summary>
        public string Path { get; }

        public DocumentKind Kind { get; }

        /// <summary>True when the project's saved files (migrations, models) may be read for this document.</summary>
        internal bool ReadsDisk { get; set; }

        /// <summary>
        /// What completion found by reading the project's other files (the declarations in types/, models/ and
        /// errors/, the constants scripts declare), by scan and project folder. Completion asks for them on most
        /// requests, and reading every file again each time was most of its work. An edit gives a new analysis, so a
        /// scan never outlives the text it was made for, as with everything else here.
        /// </summary>
        internal System.Collections.Concurrent.ConcurrentDictionary<string, object> ProjectScans { get; } = new(StringComparer.Ordinal);

        public MarkupDocument Markup { get; }
        internal List<(TextSpan Span, MarkupDocument Markup)> ComponentMarkup { get; } = new();
        internal MarkupDocument MarkupAt(int offset) => ComponentMarkup.FirstOrDefault(m => m.Span.Contains(offset)).Markup ?? Markup;
        public List<Diagnostic> Diagnostics { get; } = new List<Diagnostic>();

        /// <summary>True for a strict file (it starts with strict, or its project's kscript.json says "strict": true).</summary>
        public bool IsStrict { get; internal set; }

        /// <summary>
        /// Code actions that fix no problem but help write the code, offered when the cursor is on their span: adding
        /// a job's <c>fn failed(err)</c>, or overriding a method a joined type gets from its bases.
        /// </summary>
        public List<CodeAction> Actions { get; } = new List<CodeAction>();
        public List<Symbol> Symbols { get; } = new List<Symbol>();
        public List<SymbolReference> References { get; } = new List<SymbolReference>();
        public List<ExpressionRegion> Regions { get; } = new List<ExpressionRegion>();
        internal HashSet<TextSpan> BareQuotedReferences { get; } = new HashSet<TextSpan>();

        /// <summary>
        /// The parts of one-of groups (<c>add|remove: file</c>): member names where they are declared, the bars between
        /// them, and the names a call passes. Semantic tokens give them one colour, so a group reads as one.
        /// </summary>
        internal HashSet<TextSpan> OneOfSpans { get; } = new HashSet<TextSpan>();
        public List<DocumentLink> Links { get; } = new List<DocumentLink>();

        /// <summary>Field and column names in attributes (<c>hidden: [data]</c>, <c>Index(columns: [note_id])</c>), for hover, definition and colour.</summary>
        internal List<NamedColumn> NamedColumns { get; } = new List<NamedColumn>();

        /// <summary>
        /// The expected-type map: each value the analyzer found written where a type is declared (an argument for a
        /// typed parameter, a field set by ->where/->update, a typed let or default, a return value), with that type.
        /// Completion reads it, so what it offers is what the checks accept.
        /// </summary>
        internal List<ExpectedType> ExpectedTypes { get; } = new List<ExpectedType>();

        /// <summary>What each <c>.name</c> turned out to be: an enum's value (its shape), or null for the record's own member.</summary>
        internal Dictionary<LambdaNode, TypeShape> DotShapes { get; } = new Dictionary<LambdaNode, TypeShape>();

        /// <summary>What each leading dot was read as, by where the dot is: the words, the record or the item it picks a member of. Completion offers what fits.</summary>
        internal Dictionary<int, DotSlot> DotSlots { get; } = new Dictionary<int, DotSlot>();

        /// <summary>Each <c>.red</c> that is an enum's value, with what it stands for (<c>NoteColor.red</c>), for hover.</summary>
        internal List<(TextSpan Span, string Shown, Symbol Enum)> DotTargets { get; } = new List<(TextSpan, string, Symbol)>();

        /// <summary>Statements written as calls in a &lt;do&gt; (locale(set: 'fr')), read as the elements they name.</summary>
        internal List<MarkupElement> StatementElements { get; } = new List<MarkupElement>();

        /// <summary>The innermost value at the offset that has an expected type (its start or end counts), or null.</summary>
        internal ExpectedType ExpectedTypeAt(int offset) => ExpectedTypes.Where(e => e.Span.Start <= offset && offset <= e.Span.End)
            .OrderBy(e => e.Span.Length).FirstOrDefault();

        internal NamedColumn NamedColumnAt(int offset) => NamedColumns.FirstOrDefault(c => c.Span.Start <= offset && offset <= c.Span.End);

        /// <summary>Each built-in error type named in the code (<c>catch Shape</c>, <c>throw Validation(...)</c>), for hover and the docs popup.</summary>
        internal List<(string Name, TextSpan Span)> BuiltInErrors { get; } = new List<(string, TextSpan)>();

        internal (string Name, TextSpan Span)? BuiltInErrorAt(int offset) =>
            BuiltInErrors.FirstOrDefault(e => e.Span.Start <= offset && offset <= e.Span.End) is { Name: not null } found ? found : null;
        public Dictionary<Symbol, ExternalLocation> ExternalDeclarations { get; } = new Dictionary<Symbol, ExternalLocation>();

        // Model options are checked before relation foreign keys and count fields are added.
        internal Dictionary<MarkupElement, FieldInfo[]> ModelFieldsAtDeclaration { get; } = new();

        /// <summary>The type blocks imported scripts declare, by file and name: what this script's checks ask of them (is it a mask?).</summary>
        internal Dictionary<(string Path, string Name), MarkupElement> ImportedTypeElements { get; } = new();

        /// <summary>The type block a symbol names, in this file or an imported one, or null when it isn't a type.</summary>
        internal MarkupElement TypeElement(Symbol symbol) =>
            symbol?.DeclaringElement is { Name: "type" } own ? own
            : symbol?.SourcePath != null && ImportedTypeElements.TryGetValue((symbol.SourcePath, symbol.Name), out MarkupElement imported) ? imported
            : null;

        /// <summary>The record each row of a table is (<c>columns: rows.item.fields[]</c>), by element, when its rows' fields are known.</summary>
        internal Dictionary<MarkupElement, TypeShape> RowRecords { get; } = new();

        /// <summary>The fields of the users model (http.auth.users), once a call that sets them has looked them up.</summary>
        internal TypeShape UsersRecord { get; set; }

        /// <summary>The instance shape made by each declared type and model.</summary>
        internal Dictionary<MarkupElement, TypeShape> DeclaredTypes { get; } = new();

        /// <summary>The variants each type of this file lists (<c>variants: [NumberEntry, MultiplierEntry]</c>), in order, by type name.</summary>
        internal Dictionary<string, List<string>> TypeVariantNames { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// The types made directly from a type (<c>type X with [Parent]</c>) in this file, its imports and the project's
        /// native type files: what <c>variants: [‸]</c> offers.
        /// </summary>
        internal Func<string, IEnumerable<string>> VariantCandidates { get; set; } = _ => Enumerable.Empty<string>();

        /// <summary>The fields an option can name, with explicitly declared fields first.</summary>
        internal IEnumerable<FieldInfo> ModelOptionFields(MarkupElement model, string option)
        {
            if (model == null || !ModelFieldsAtDeclaration.TryGetValue(model, out FieldInfo[] fields))
            {
                return Array.Empty<FieldInfo>();
            }
            // An explicit key must be declared, even when the model would otherwise get an automatic id.
            return option == "key" ? fields.Where(f => f.Declaration.HasValue) : fields;
        }

        /// <summary>Where the members of an <c>&lt;import as="..."&gt;</c> alias are declared in the imported file: lib.slugify.</summary>
        public Dictionary<(Symbol Alias, string Member), ExternalLocation> ExternalMembers { get; } = new Dictionary<(Symbol, string), ExternalLocation>();
        public Scope RootScope { get; internal set; }

        /// <summary>The inferred type for each bare pattern literal, by source offset.</summary>
        internal Dictionary<int, Symbol> PatternLiteralTypes { get; } = new Dictionary<int, Symbol>();

        /// <summary>A compact money literal's expression span and its source text excluding parentheses.</summary>
        internal Dictionary<TextSpan, TextSpan> MoneyLiterals { get; } = new();

        /// <summary>Words joined by - + / or . that a pattern type reads (my-post, 1.4.2), by the word's span.</summary>
        internal Dictionary<TextSpan, Symbol> PatternLiteralWords { get; } = new Dictionary<TextSpan, Symbol>();

        /// <summary>
        /// The methods extend blocks add, by receiver type then name: this file's, its imports' and the project's
        /// extension files'. External ones have a <see cref="Symbol.SourcePath"/> and an entry in ExternalDeclarations.
        /// </summary>
        public Dictionary<string, Dictionary<string, Symbol>> ExtensionMethods { get; } = new Dictionary<string, Dictionary<string, Symbol>>(StringComparer.Ordinal);

        /// <summary>The receivers whose extension methods a value of this shape has, most specific first.</summary>
        private static IEnumerable<string> ExtensionReceivers(TypeShape receiver)
        {
            if (receiver == null)
            {
                yield break;
            }
            if (receiver.Name != null && receiver.Type == KType.Map)
            {
                yield return receiver.Name;
            }
            yield return receiver.Type;
        }

        /// <summary>The extension method <c>value->name()</c> calls, or null.</summary>
        public Symbol ExtensionMethod(TypeShape receiver, string name)
        {
            foreach (string r in ExtensionReceivers(receiver))
            {
                if (ExtensionMethods.TryGetValue(r, out Dictionary<string, Symbol> methods) && methods.TryGetValue(name, out Symbol method))
                {
                    return method;
                }
            }
            return null;
        }

        /// <summary>Refinement methods precede base extensions. On records, extensions precede declared methods.</summary>
        internal Symbol DeclaredMethod(TypeShape receiver, string name)
        {
            receiver.Methods.TryGetValue(name, out Symbol method);
            if (method != null && receiver.RefinementBase != null) return method;
            return ExtensionMethod(receiver, name) ?? method ?? TypeInference.ScopeOf(receiver, name);
        }

        /// <summary>Every extension method a value of this shape has.</summary>
        public IEnumerable<Symbol> ExtensionMethodsFor(TypeShape receiver) =>
            ExtensionReceivers(receiver).SelectMany(r => ExtensionMethods.TryGetValue(r, out Dictionary<string, Symbol> m) ? m.Values : Enumerable.Empty<Symbol>())
                .GroupBy(m => m.Name, StringComparer.Ordinal).Select(g => g.First());

        /// <summary>
        /// The names this document uses from the scripts it imports, as (full path of the script, name): a call to an
        /// imported function, or <c>lib.slugify</c> through an alias. It is how a script's functions count as used
        /// when only another file calls them.
        /// </summary>
        public HashSet<(string Path, string Name)> ExternalUses { get; } = new HashSet<(string, string)>();

        /// <summary>The packages a script imports (always KScript.Core). Empty for pages.</summary>
        public IReadOnlyList<string> ImportedPackages { get; internal set; } = new[] { "KScript.Core" };

        /// <summary>Packages whose commands this document can call without an alias.</summary>
        internal IReadOnlyCollection<string> UnqualifiedCommandPackages { get; set; } = new[] { "KScript.Core" };

        /// <summary>True for layouts and components, whose variables are supplied by the page that uses them.</summary>
        public bool IsPartial { get; internal set; }

        /// <summary>
        /// For a layout or component: the variables it uses without declaring, so the page must pass them
        /// (a component's props), with where each is first used. In order of first use.
        /// </summary>
        public Dictionary<string, TextSpan> Inputs { get; } = new Dictionary<string, TextSpan>(StringComparer.Ordinal);

        /// <summary>The innermost expression region containing the offset.</summary>
        public ExpressionRegion RegionAt(int offset) => InnermostRegion(r => r.SourceSpan.Contains(offset), offset);

        /// <summary>
        /// The smallest region that <paramref name="holds"/> the offset. Inside a block function's <c>{ }</c> the
        /// region is one of its statements', never the expression the block is written in.
        /// </summary>
        public ExpressionRegion InnermostRegion(Func<ExpressionRegion, bool> holds, int offset) =>
            Regions.Where(r => holds(r) && !InFunctionBlock(r, offset)).OrderBy(r => r.SourceSpan.Length).FirstOrDefault();

        /// <summary>True when the offset is inside the { } of a block function written in the region's expression.</summary>
        private static bool InFunctionBlock(ExpressionRegion region, int offset) =>
            region.Element?.FunctionBlocks.Any(b => b.ContentSpan.Start <= offset && offset <= b.ContentSpan.End) == true;

        /// <summary>The symbol reference (or declaration) under the offset.</summary>
        public SymbolReference ReferenceAt(int offset)
        {
            // The editable name excludes its sigil. Clicking the sigil ($name, @name) should still navigate to that name.
            if (offset >= 0 && offset < Source.Length)
            {
                string text = Source.Text;
                int nameStart = text[offset] is '$' or '@' ? offset + 1 : offset;
                if (nameStart < text.Length && text[nameStart] == '.' && nameStart > 0 && text[nameStart - 1] == '$') nameStart++;
                if (nameStart != offset && References.FirstOrDefault(r => r.Span.Start == nameStart) is SymbolReference variable)
                    return variable;
            }
            return References.Where(r => r.Span.Contains(offset)).OrderBy(r => r.Span.Length).FirstOrDefault();
        }

        public IEnumerable<SymbolReference> ReferencesTo(Symbol symbol) => References.Where(r => r.Symbol == symbol);

        /// <summary>The scope at an offset.</summary>
        public Scope ScopeAt(int offset) => RootScope.Innermost(offset);

        internal IEnumerable<Symbol> VisibleFunctions(int offset) =>
            ScopeAt(offset).VisibleAt(offset, includeMethods: true).Where(s => s.Kind == SymbolKind.Function);

        public DocumentLink LinkAt(int offset) => Links.FirstOrDefault(l => l.Span.Contains(offset));

        public IEnumerable<Diagnostic> Errors => Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>A fix offered on a span without a diagnostic, like "Override fn hi() from User".</summary>
    public sealed class CodeAction
    {
        public CodeAction(TextSpan span, QuickFix fix)
        {
            Span = span;
            Fix = fix;
        }

        public TextSpan Span { get; }
        public QuickFix Fix { get; }
    }

    /// <summary>
    /// What a leading dot picks from: an enum's <see cref="Words"/>, or the members of <see cref="Owner"/> (the record in
    /// its own method, or each item in a function slot). Neither when nothing gives it a type.
    /// </summary>
    internal sealed record DotSlot(IReadOnlyList<string> Words, Symbol Enum, TypeShape Owner, bool Item = false, IReadOnlyList<TypeShape> Others = null);
}

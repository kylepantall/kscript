using System.Globalization;
using KScript.Runtime;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// Types built on other types: refinement types (<c>type Age with [int] { min: 0 }</c>), joined types
    /// (<c>type Admin with [User, Auditable]</c>), and values written for a declared type: a bare <c>@kyle</c> for a
    /// handle, <c>red</c> for an enum, <c>H4cmW12in</c> for a type with a pattern. Literals are checked against the
    /// type's rules where they are written.
    /// </summary>
    public sealed partial class Analyzer
    {
        /// <summary>The built-in types, the semantic ones included: a &lt;type&gt; can't take these names.</summary>
        private static IEnumerable<string> SemanticTypeNames => KScript.Metadata.NativeTypes.Names;

        /// <summary>Text types: a refinement of one reads raw words. port is a number, so it isn't one.</summary>
        private static bool IsTextRoot(string root) => root == "string" || (KScript.Metadata.NativeTypes.IsNative(root) && root != "port");

        /// <summary>The types named in with="..." (<c>with [User, Auditable]</c>), without brackets.</summary>
        internal static List<string> WithNames(MarkupElement type)
        {
            string text = type.GetAttributeValue("with");
            if (type.Name is "model" or "KScript.model")
                return KScript.Data.ModelComposition.TryReadBases(text, out var bases, out _)
                    ? bases.Select(b => b.Name).ToList() : new List<string>();
            return Shapes.TypeNames(text);
        }

        private void CheckMoneyRates(string text, TextSpan span)
        {
            if (!text.Contains('(') || !text.Contains("rates", StringComparison.Ordinal)) return;
            string name = TypeBase(text);
            if (name != "money" && (TypeElementNamed(name) is not MarkupElement definition || RefinedRoot(definition) != "money")) return;
            TypeRef type = TypeRef.Parse(text);
            string problem = type == null ? "money rates need a literal map of currency codes to positive numbers, such as rates: { EUR: 0.8 }." : null;
            for (; type != null && problem == null; type = type.ArgBase)
            {
                if (type.Args != null && type.Args.TryGetValue("rates", out object rates))
                    problem = type.ArgBase.ListDepth > 0 ? "Give rates to the money item type before [], as in money(rates: { EUR: 0.8 })[]." : MoneyType.RatesProblem(rates);
            }
            if (problem != null) Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, problem);
        }

        private MarkupElement TypeElementNamed(string name) =>
            name == null ? null : TypeElementIn(result.Markup, name) ?? ImportedTypeElement(name);

        private MarkupElement TypeElementIn(MarkupDocument doc, string name) =>
            doc.DescendantElements().FirstOrDefault(e => IsTypeElement(e) && e.GetAttributeValue("name")?.Trim().TrimStart('$') == name);

        /// <summary>The parsed files this one imports, by path, for the types declared in them.</summary>
        private Dictionary<string, MarkupDocument> importedMarkup;

        /// <summary>
        /// A &lt;type&gt; declared in an imported file, so a type made with kscript make native (<c>type Sku with [string]</c>
        /// in types/sku.kscript) reads raw values and checks literals in the files that import it, as it does in its own file.
        /// The bases it is built on are found in the imported files too.
        /// </summary>
        private MarkupElement ImportedTypeElement(string name) =>
            ImportedDocuments().Select(doc => TypeElementIn(doc, name)).FirstOrDefault(found => found != null);

        private IEnumerable<MarkupDocument> ImportedDocuments()
        {
            importedMarkup ??= new Dictionary<string, MarkupDocument>(StringComparer.Ordinal);
            foreach (string path in result.Symbols.Where(s => s.SourcePath != null).Select(s => s.SourcePath).Distinct().ToList())
            {
                if (!importedMarkup.TryGetValue(path, out MarkupDocument doc))
                {
                    string text = files.ReadText(path);
                    doc = text == null ? null : MarkupParser.Parse(new SourceText(text), MarkupParser.KindFromPath(path), path);
                    importedMarkup[path] = doc;
                }
                if (doc != null) yield return doc;
            }
        }

        /// <summary>
        /// Why a name is unknown here when an imported component declares it inside its own block: such a
        /// declaration belongs to the component's file. Empty when no imported component holds the name.
        /// </summary>
        private string NestedElsewhere(string name)
        {
            MarkupElement nested = ImportedDocuments().SelectMany(doc => doc.DescendantElements())
                .FirstOrDefault(e => ComponentScript.IsNestedDeclaration(e) && e.GetAttributeValue("name")?.Trim() == name);
            return nested == null ? string.Empty
                : $" {name} is declared inside the component {nested.Parent.GetAttributeValue("name")?.Trim()}, so only that file can use it. To share it, move it to its own file and import that.";
        }

        /// <summary>
        /// The fix for a name an imported component declares inside its block: move the declaration to its own file,
        /// import that in the component, and here. Null when no imported component holds the name.
        /// </summary>
        private QuickFix[] NestedElsewhereFix(string name)
        {
            if (result.Path == null || !IsCode || importedMarkup == null) return null;
            foreach ((string path, MarkupDocument doc) in importedMarkup)
            {
                MarkupElement nested = doc?.DescendantElements().FirstOrDefault(e => ComponentScript.IsNestedDeclaration(e) && e.GetAttributeValue("name")?.Trim() == name);
                if (nested == null || files.ReadText(path) is not string text) continue;
                string target = MoveTarget(nested, path);
                if (target == null || files.FileExists(target)) return null;
                TextChange import = DeclarationMove.ImportChange(result.Markup, DeclarationMove.Relative(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(result.Path)), target));
                QuickFix fix = DeclarationMove.Fix($"Move {name} to {ProjectRelative(target)}", path, new SourceText(text), doc, nested, target, sourceIsCurrent: false, new[] { import });
                return fix == null ? null : new[] { fix };
            }
            return null;
        }

        /// <summary>
        /// Where a declaration moves to have a file of its own: types/, models/ or errors/ of the project (by
        /// kscript.json's paths), named after it. Null outside a project.
        /// </summary>
        private string MoveTarget(MarkupElement declaration, string from)
        {
            string name = declaration.GetAttributeValue("name")?.Trim().TrimStart('$');
            KScript.Projects.ProjectConfig config = ProjectFor(out string projectDir);
            if (projectDir == null || string.IsNullOrEmpty(name)) return null;
            string folder = DeclarationMove.Folder(declaration);
            string ext = from.EndsWith(".ks.xml", StringComparison.OrdinalIgnoreCase) ? ".ks.xml" : System.IO.Path.GetExtension(from);
            return System.IO.Path.GetFullPath(System.IO.Path.Combine(projectDir, (config?.PathFor(folder) ?? folder).Trim('/', '\\'), KebabName(name) + ext));
        }

        /// <summary>
        /// A type named where a value is declared (<c>sku: Sku</c>, <c>fn f(p: Percent)</c>) uses the import that brought it
        /// in, so the import isn't reported as unused and go to definition works on the name.
        /// </summary>
        private void ReferenceImportedType(string text, TextSpan span)
        {
            string name = TypeText.Bare(TypeInference.WithoutTypeArguments(text ?? string.Empty));
            Symbol symbol = result.Symbols.FirstOrDefault(s => s.SourcePath != null && s.Kind == SymbolKind.Constant && s.Name == name);
            if (symbol != null)
            {
                result.References.Add(new SymbolReference(symbol, span, false, false));
            }
        }

        /// <summary>A &lt;type&gt;, or a KScript.Data &lt;model&gt; (a type whose records are kept in a table).</summary>
        private bool IsTypeElement(MarkupElement e) =>
            (IsKScriptElementName(e, "type") && catalog.GetElement("type")?.Role == ElementRole.Type)
            || IsModelElement(e)
            || IsEventElement(e);

        private bool IsEventElement(MarkupElement e) =>
            IsKScriptElementName(e, "event") && catalog.GetElement("event")?.Role == ElementRole.Event;

        private sealed class LiteralVocabulary
        {
            public LiteralVocabulary((Symbol Type, string Name, RegexValue Pattern)[] candidates) => Candidates = candidates;
            public (Symbol Type, string Name, RegexValue Pattern)[] Candidates { get; }
            public Dictionary<string, (Symbol Type, string Error)> Words { get; } = new Dictionary<string, (Symbol, string)>(StringComparer.Ordinal);
        }

        private LiteralVocabulary moduleLiteralPatterns;
        private readonly Dictionary<string, LiteralVocabulary> shadowedLiteralPatterns = new Dictionary<string, LiteralVocabulary>(StringComparer.Ordinal);

        private IEnumerable<(Symbol Type, string Name, RegexValue Pattern)> VisibleLiteralPatterns(Scope scope, int offset) =>
            LiteralPatternsAt(scope, offset).Candidates;

        private LiteralVocabulary LiteralPatternsAt(Scope scope, int offset)
        {
            // Type declarations are hoisted. Only names of those declarations can be shadowed as a scope is walked.
            moduleLiteralPatterns ??= new LiteralVocabulary(result.RootScope.VisibleAt(0)
                .Where(s => s.Shape.LiteralPattern != null && s.Name == s.Shape.Name && result.RootScope.Lookup(s.Name, 0) == s)
                .Select(s => (s, s.Name, s.Shape.LiteralPattern)).ToArray());
            var candidates = moduleLiteralPatterns.Candidates;
            if (candidates.All(c => scope.Lookup(c.Name, offset) == c.Type)) return moduleLiteralPatterns;

            var visible = candidates.Where(c => scope.Lookup(c.Name, offset) == c.Type).ToArray();
            string names = string.Join(" ", visible.Select(c => c.Name));
            if (!shadowedLiteralPatterns.TryGetValue(names, out LiteralVocabulary vocabulary))
            {
                shadowedLiteralPatterns[names] = vocabulary = new LiteralVocabulary(visible);
            }
            return vocabulary;
        }

        private bool IsUnboundLiteralWord(string word, Scope scope, int offset) =>
            word != "_" && !Lexer.Keywords.Contains(word) && scope.Lookup(word, offset) == null
            && !(catalog.GetCommand(word) is { } command && importedPackages.Contains(command.Package))
            && !importedErrors.ContainsKey(word) && !(ErrorTypes.BuiltIn.TryGetValue(word, out var error) && error.Name == word);

        /// <summary>Consider the spelling only when the normal name and argument rules have given it no meaning.</summary>
        private bool TryPatternLiteral(IdentifierNode id, ExpressionRegion region, Scope scope = null, bool record = true) =>
            CheckMoneyLiteral(id, region, scope, record) || (!partsOfUnfitWords.Contains(id) && TryPatternLiteral(id, id.Name, region, scope, record));

        /// <summary>The names in a word no pattern type fits (api in api.corp.com): not read as a type on their own, as at run time.</summary>
        private readonly HashSet<IdentifierNode> partsOfUnfitWords = new HashSet<IdentifierNode>();

        /// <summary>
        /// Words joined by - + / or . (<c>my-post</c>, <c>api.corp.com</c>, <c>1.4.2</c>; see
        /// <see cref="PatternLiterals.WordOf"/>): true when a pattern type reads the whole word. When none does, its names
        /// aren't read as types on their own either, and the word is reported as it always was.
        /// </summary>
        private bool TryCompoundPatternLiteral(ExprNode node, ExpressionRegion region, Scope scope)
        {
            TextSpan span = region.Source.ToSource(node.Span);
            if (LiteralPatternsAt(scope, span.Start).Candidates.Length == 0)
            {
                return false;
            }
            string word = PatternLiterals.WordOf(node, region.Source.Value, name => IsUnboundLiteralWord(name, scope, span.Start));
            if (word == null)
            {
                return false;
            }
            if (TryPatternLiteral(node, word, region, scope, record: true))
            {
                return true;
            }
            partsOfUnfitWords.UnionWith(node.DescendantsAndSelf().OfType<IdentifierNode>());
            return false;
        }

        private bool TryPatternLiteral(ExprNode node, string word, ExpressionRegion region, Scope scope, bool record)
        {
            TextSpan span = region.Source.ToSource(node.Span);
            scope ??= result.ScopeAt(span.Start);
            if (!IsUnboundLiteralWord(word, scope, span.Start))
            {
                return false;
            }
            LiteralVocabulary vocabulary = LiteralPatternsAt(scope, span.Start);
            if (vocabulary.Candidates.Length == 0) return false;
            if (!vocabulary.Words.TryGetValue(word, out var match))
            {
                try
                {
                    Symbol type = PatternLiterals.Resolve(word, vocabulary.Candidates);
                    match = (type, type == null ? null : PatternLiteralProblem(type, word, scope, span.Start));
                }
                catch (KScriptException error)
                {
                    match = (null, error.Message);
                }
                vocabulary.Words.Add(word, match);
            }
            if (match.Error != null && record)
            {
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidTypedValue, match.Error, match.Type != null ? null :
                    new[] { new QuickFix($"Quote as '{word}'", new TextChange(span, "'" + word + "'")) });
            }
            if (match.Type == null) return match.Error != null;
            if (record)
            {
                if (node is IdentifierNode)
                {
                    result.PatternLiteralTypes[span.Start] = match.Type;
                }
                else
                {
                    result.PatternLiteralWords[span] = match.Type;
                }
                result.References.Add(new SymbolReference(match.Type, span, false, false) { IsPatternLiteral = true });
            }
            return true;
        }

        /// <summary>A rule of the pattern type <paramref name="type"/> that <paramref name="word"/> breaks, read as its root (string, domain, ...).</summary>
        private string PatternLiteralProblem(Symbol type, string word, Scope scope, int offset) =>
            type.Shape.Instance?.Type is string root && root != KType.String
                ? LiteralProblem(word, type.Name, scope, offset)
                : RefinementProblem(type.Name, word, "string", type.Shape.LiteralRules.Select(rule => (rule, (object)word)));

        private bool IsModelElement(MarkupElement e) =>
            IsKScriptElementName(e, "model") && catalog.GetElement("model")?.Role == ElementRole.Model;

        private static bool IsBuiltInTypeName(string name) => KType.IsBuiltInName(name);

        /// <summary>The built-in type a name means, in its own case: Handle is handle, but Color is a script's own type.</summary>
        private static string BuiltInTypeName(string name) => KScript.Metadata.NativeTypes.IsNative(name) ? name : name.ToLowerInvariant();

        /// <summary>
        /// The built-in type a refinement type comes down to (<c>Username with [Handle]</c>, <c>Handle with [handle]</c>: handle),
        /// or null for a record type. A refinement type has one base, which is a built-in type or another refinement type.
        /// </summary>
        private string RefinedRoot(MarkupElement type, int depth = 0)
        {
            List<string> bases = WithNames(type);
            if (bases.Count != 1 || depth > 32)
            {
                return null;
            }
            string name = TypeInference.WithoutTypeArguments(bases[0]);
            if (TypeText.IsList(name))
            {
                return "list";
            }
            if (IsBuiltInTypeName(name))
            {
                return BuiltInTypeName(name);
            }
            if (IsEnumName(name)) return KType.String;
            MarkupElement inner = TypeElementNamed(name);
            return inner != null && inner != type ? RefinedRoot(inner, depth + 1) : null;
        }

        private bool IsEnumName(string name) => result.RootScope.Lookup(name, int.MaxValue)?.EnumValues != null ||
            result.Markup.DescendantElements().Any(e => IsKScriptElementName(e, "enum") && e.GetAttributeValue("name")?.Trim() == name);

        /// <summary>The refinement types from <paramref name="type"/> down to its root, outermost first.</summary>
        private List<MarkupElement> RefinementChain(MarkupElement type)
        {
            var chain = new List<MarkupElement>();
            MarkupElement t = type;
            while (t != null && chain.Count < 32 && !chain.Contains(t))
            {
                chain.Add(t);
                List<string> bases = WithNames(t);
                t = bases.Count == 1 ? TypeElementNamed(TypeInference.WithoutTypeArguments(bases[0])) : null;
            }
            return chain;
        }

        /// <summary>
        /// How text written raw (unquoted) for <paramref name="type"/> is read: "handle" (<c>@kyle</c>), "word" (<c>red</c>,
        /// <c>H4cmW12in</c>, <c>my-post</c>) or null, where a bare word keeps its usual meaning. Matches the runtime.
        /// </summary>
        private string RawTextKindOf(string type, Scope scope, int offset)
        {
            if (string.IsNullOrWhiteSpace(type))
            {
                return null;
            }
            string t = TypeText.WithoutOptional(type);
            bool hasArgs = t.Contains('(');
            t = TypeInference.WithoutTypeArguments(t);
            if (TypeText.IsList(t))
            {
                return null;
            }
            if (IsBuiltInTypeName(t))
            {
                string lower = BuiltInTypeName(t);
                return KScript.Metadata.NativeTypes.Get(lower) is { } native ? (lower == "port" ? null : native.RawKind) : hasArgs && lower == "string" ? "word" : null;
            }
            Symbol symbol = scope?.Lookup(t, offset) ?? result.RootScope.Lookup(t, offset);
            if (symbol?.RawText != null) return symbol.RawText;
            if (symbol?.EnumValues != null || result.Markup.DescendantElements().Any(e => IsKScriptElementName(e, "enum") && e.GetAttributeValue("name")?.Trim() == t))
            {
                return "word";
            }
            MarkupElement element = TypeElementNamed(t);
            if (element == null)
            {
                return null;
            }
            string root = RefinedRoot(element);
            if (root != null)
            {
                return root == "handle" ? "handle" : IsTextRoot(root) ? "word" : null;
            }
            return RefinementChain(element).Any(e => e.GetAttribute("pattern") != null || e.GetAttribute("parse") != null) ? "word" : null;
        }

        /// <summary>
        /// A value written for a declared type (a let, a field default, an argument). Returns true when it is raw text for the
        /// type (so it isn't analyzed as an expression); either way a literal is checked against the type's rules.
        /// </summary>
        private bool CheckTypedValue(DecodedText value, string type, Scope scope, int offset)
        {
            if (value == null || type == null)
            {
                return false;
            }
            string kind = RawTextKindOf(type, scope, offset);
            if (kind == null && CheckRawListItems(value, type, scope, offset))
            {
                return true;
            }
            ParseResult parsed = ExpressionParser.ParseExpression(value.Value);
            TextSpan span = TrimmedSpan(value);
            if (kind != null && (!parsed.Success || Interpreter.IsRawWord(parsed.Root, kind, null, null, typed: true)) && !NamesDeclaredMember(parsed, scope, offset))
            {
                CheckLiteralFits(value.Value.Trim(), type, span, scope, offset, raw: true);
                return true;
            }
            if (parsed.Success)
            {
                CheckTypedLiteral(parsed.Root, type, value, scope, offset);
                CheckTypedContainer(parsed.Root, type, value, scope, offset);
            }
            return false;
        }

        /// <summary>
        /// <c>files: NoteFile[] = [{ name: 'a', size: 2 }]</c>: each map written for a record type has only that type's
        /// fields, and each literal in it fits its field's type; list items are checked against the item type.
        /// </summary>
        private void CheckTypedContainer(ExprNode node, string type, DecodedText sourceText, Scope scope, int offset)
        {
            string t = TypeText.WithoutOptional(type ?? string.Empty).Trim();
            if (node is ListNode list && TypeText.IsList(t) && TypeText.ItemOf(t) is string itemType)
            {
                foreach (ExprNode item in list.Items)
                {
                    CheckTypedLiteral(item, itemType, sourceText, scope, offset);
                    CheckTypedContainer(item, itemType, sourceText, scope, offset);
                }
                return;
            }
            if (node is not MapNode map || TypeText.IsList(t))
            {
                return;
            }
            string name = TypeInference.WithoutTypeArguments(t);
            Symbol symbol = scope?.Lookup(name, offset) ?? result.RootScope.Lookup(name, int.MaxValue);
            IDictionary<string, FieldInfo> fields = symbol?.Shape.Instance?.Fields;
            if (fields == null || fields.Count == 0 || symbol.Shape.Instance.RefinementBase != null)
            {
                return;
            }
            foreach (MapEntryNode entry in map.Entries)
            {
                if (string.IsNullOrEmpty(entry.Key) || entry.KeySpan.Length == 0)
                {
                    continue;
                }
                if (!fields.TryGetValue(entry.Key, out FieldInfo field))
                {
                    TextSpan keySpan = sourceText.ToSource(entry.KeySpan);
                    string close = Spelling.Closest(entry.Key, fields.Keys);
                    Report(keySpan, DiagnosticSeverity.Error, DiagnosticCodes.UnknownField,
                        $"{name} has no field '{entry.Key}'." + (close != null ? $" Did you mean {close}?" : $" Its fields are: {string.Join(", ", fields.Keys)}."),
                        close == null ? null : new[] { new QuickFix($"Change to {close}", new TextChange(keySpan, close)) });
                    continue;
                }
                if (field.DeclaredType is string fieldType && entry.Value != null)
                {
                    CheckTypedLiteral(entry.Value, fieldType, sourceText, scope, offset, $"{name}.{entry.Key} is {fieldType}.");
                    CheckTypedContainer(entry.Value, fieldType, sourceText, scope, offset);
                }
            }
        }

        /// <summary><c>NoteColor.yellow</c>: a member of a declared type (an enum's word), which is evaluated, not raw text.</summary>
        private bool NamesDeclaredMember(ParseResult parsed, Scope scope, int offset) =>
            parsed.Success && parsed.Root is MemberNode { NullSafe: false, Target: IdentifierNode owner }
            && ((scope?.Lookup(owner.Name, offset) ?? result.RootScope.Lookup(owner.Name, int.MaxValue))?.EnumValues != null || TypeElementNamed(owner.Name) != null);

        /// <summary>
        /// <c>v: semver[] = [1.0.0, 1.0.1-rc]</c>, <c>names: domain[] = [example.com]</c>: in a list of a type read from
        /// text, each item may be written raw, as at run time. True when at least one item is raw: then the list
        /// isn't analyzed as one expression (it isn't one): each raw item is checked against the type and each other
        /// item is analyzed on its own. A list with no raw items ([$a, '2.0.0']) is analyzed as usual.
        /// </summary>
        private bool CheckRawListItems(DecodedText value, string type, Scope scope, int offset)
        {
            string itemType = type.TrimEnd().EndsWith('?') ? null : TypeText.ItemOf(type);
            if (itemType == null || TypeText.IsList(itemType)
                || RawTextKindOf(itemType, scope, offset) is not string itemKind || Interpreter.RawListItems(value.Value) is not List<string> items)
            {
                return false;
            }
            var raw = new List<(string Text, TextSpan Span)>();
            var evaluated = new List<DecodedText>();
            int at = value.Value.IndexOf('[') + 1;
            foreach (string item in items)
            {
                int start = value.Value.IndexOf(item, at, StringComparison.Ordinal);
                at = start + item.Length;
                string trimmed = item.Trim();
                ParseResult parsed = ExpressionParser.ParseExpression(item);
                if (!parsed.Success || Interpreter.IsRawWord(parsed.Root, itemKind, null, null, typed: true) || Interpreter.LooksRaw(item, itemKind))
                {
                    int lead = start + (item.Length - item.TrimStart().Length);
                    raw.Add((trimmed, value.ToSource(new TextSpan(lead, trimmed.Length))));
                }
                else
                {
                    // An item the runtime evaluates ($a): analyzed on its own, at its place in the document.
                    int from = start;
                    evaluated.Add(new DecodedText(item, Enumerable.Range(0, item.Length + 1).Select(i => value.ToSource(from + i)).ToArray()));
                }
            }
            if (raw.Count == 0)
            {
                return false;
            }
            foreach ((string text, TextSpan span) in raw)
            {
                CheckLiteralFits(text, itemType, span, scope, offset, raw: true);
            }
            foreach (DecodedText item in evaluated)
            {
                AnalyzeExpressionRegion(item, RegionKind.Expression, scope, null, null);
            }
            return true;
        }

        private void CheckTypedLiteral(ExprNode node, string type, DecodedText sourceText, Scope scope, int offset, string context = null)
        {
            if (ClaimDot(node, type, sourceText, scope, offset, context)) return;
            if (CheckCsvBlock(node, type, sourceText)) return;
            if (node is LiteralNode { Template: null, Kind: LiteralKind.String or LiteralKind.Email or LiteralKind.Uuid or LiteralKind.Url or LiteralKind.SlashPath or LiteralKind.FilePath or LiteralKind.Duration or LiteralKind.Regex or LiteralKind.Number } literal)
            {
                object value = literal.Kind == LiteralKind.Number ? double.Parse(literal.Value, CultureInfo.InvariantCulture) : literal.Value;
                CheckLiteralFits(value, type, sourceText.ToSource(literal.Span), scope, offset, context: context);
            }
            else if (node is UnaryNode { Operator: "-", Operand: LiteralNode { Kind: LiteralKind.Number } negated })
            {
                // rank: int(min: 0) = -5: a negative number is written with a minus, but it is still a literal.
                CheckLiteralFits(-double.Parse(negated.Value, CultureInfo.InvariantCulture), type, sourceText.ToSource(node.Span), scope, offset, context: context);
            }
        }

        /// <summary>Reports, at the literal, a value that can't be <paramref name="type"/>: a bad email, an out of range Age, a word not in an enum.</summary>
        private void CheckLiteralFits(object literal, string type, TextSpan span, Scope scope, int offset, bool raw = false, string context = null)
        {
            string problem = LiteralProblem(literal, type, scope, offset);
            if (problem != null)
            {
                if (context != null) problem += " " + context;
                if (raw && literal is string text && text.Contains("{$", StringComparison.Ordinal))
                    problem += " Unquoted text keeps {$...} literally. Use double quotes to interpolate a variable.";
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidTypedValue, problem);
            }
        }

        private string LiteralProblem(object literal, string type, Scope scope, int offset)
        {
            string t = TypeText.WithoutOptional(type);
            if (TypeText.IsUnion(t) && TypeText.Members(t) is var members && members.All(m => IsBuiltInTypeName(TypeInference.WithoutTypeArguments(m.Trim()))))
            {
                // id: int|uuid takes the literal when either type does; 'nope' fits neither, which the run reports too.
                if (members.Any(m => LiteralProblem(literal, m.Trim(), scope, offset) == null)) return null;
                string written = literal is string quoted ? $"the string '{quoted}'" : $"the number {Convert.ToString(literal, CultureInfo.InvariantCulture)}";
                return $"This doesn't fit {t}: needs {string.Join(" or ", members.Select(m => m.Trim()))}, but got {written}.";
            }
            string name = TypeInference.WithoutTypeArguments(t);
            if (TypeText.IsList(name))
            {
                // data: LineValues[] = ```csv ... ```: a text block is one piece of text, not a list.
                return literal is string block && TextBlockLines(block) is int count
                    ? $"This text block is one piece of text ({count} lines), not a list of {TypeText.ItemOf(name)}. Read its rows into a list first."
                    : null;
            }
            string shown = literal is string s ? s : Convert.ToString(literal, CultureInfo.InvariantCulture);
            if (IsBuiltInTypeName(name))
            {
                string lower = BuiltInTypeName(name);
                if (SemanticTypeNames.Contains(lower))
                {
                    if (!(literal is string) && lower != "password" && !(literal is double && NativeTypeRegistry.Get(lower)?.TakesNumbers == true))
                    {
                        return null;
                    }
                    if (!SemanticTypes.TryConvert(lower, literal, out object converted, out string reason))
                    {
                        return lower == "password" ? $"This can't be a password: {(string.IsNullOrEmpty(reason) ? "a password is text, in quotes" : reason)}." : $"'{shown}' isn't {Article(lower)}: {reason}.";
                    }
                    return TypeArgumentProblem(t, lower, converted);
                }
                if (lower is "int" or "float" or "number" or "bool")
                {
                    try
                    {
                        return TypeArgumentProblem(t, lower, Values.ConvertTo(literal, lower, "This value"));
                    }
                    catch (KScriptException error)
                    {
                        return error.Message;
                    }
                }
                return lower == "string" && literal is string ? TypeArgumentProblem(t, lower, literal) : null;
            }

            Symbol symbol = scope?.Lookup(name, offset) ?? result.RootScope.Lookup(name, int.MaxValue);
            if (symbol?.EnumValues is List<string> values && literal is string word)
            {
                if (values.Any(v => string.Equals(v, word.Trim(), StringComparison.OrdinalIgnoreCase)))
                {
                    return null;
                }
                string close = Spelling.Closest(word, values);
                return $"'{word}' isn't {symbol.Noun ?? Article(name)}." + (close != null ? $" Did you mean {close}?" : string.Empty) + $" Use one of: {string.Join(", ", values)}.";
            }

            MarkupElement element = TypeElementNamed(name);
            if (element == null)
            {
                return null;
            }
            string root = RefinedRoot(element);
            if (root == null)
            {
                // A record read from text: its pattern must match.
                MarkupElement withPattern = RefinementChain(element).FirstOrDefault(e => e.GetAttribute("pattern") != null);
                if (withPattern != null && literal is string text && withPattern.GetAttribute("parse") == null
                    && RegexValue.TryParse(withPattern.GetAttributeValue("pattern"), out RegexValue regex, out _) && !SafeMatch(regex, text))
                {
                    return $"'{text}' doesn't fit {name}: it must match {withPattern.GetAttributeValue("pattern").Trim()}.";
                }
                if (withPattern == null && literal is double && element.Name == "type" && !RefinementChain(element).Any(e => e.GetAttribute("parse") != null))
                {
                    // first: Tag = 5: a record is made from its fields, never from a number.
                    return $"{shown} isn't {Article(name)}: {Article(name)} is a record, made from its fields ({name}(...) or {{ ... }}).";
                }
                return null;
            }

            object value = literal;
            if (SemanticTypeNames.Contains(root))
            {
                if (!(literal is string))
                {
                    return null;
                }
                if (!SemanticTypes.TryConvert(root, literal, out value, out string reason))
                {
                    return $"'{shown}' doesn't fit {name}: {reason}.";
                }
            }
            else if (root is "int" or "float" or "number")
            {
                if (literal is string text)
                {
                    // Quoted text that reads as a number is one ('12'), as the runtime converts it; other text isn't.
                    if (TextBlockLines(text) is int lines)
                        return $"This text block has {lines} lines, so it isn't one {name} (made from {root}). For a list of {name} values, declare it as {name}[] and read the block's rows into it.";
                    try
                    {
                        value = Values.ConvertTo(literal, root, "This value");
                    }
                    catch (KScriptException)
                    {
                        return $"'{shown}' isn't {Article(root)}, so it doesn't fit {name}, which is made from {root}.";
                    }
                }
                else if (!(literal is double))
                {
                    return null;
                }
            }
            else if (root == "string" && literal is double)
            {
                // A number given to a type made from text is checked as its text ('11'), as the run converts it.
                value = Values.ToStr(literal);
            }
            else if (root == "string" && !(literal is string))
            {
                return null;
            }

            return RefinementProblem(name, shown, root, StaticRefinementRules(element, value));
        }

        /// <summary>The number of lines in text that spans more than one (a ``` text block), or null.</summary>
        private static int? TextBlockLines(string text)
        {
            string trimmed = text.Trim();
            int lines = trimmed.Length == 0 ? 0 : trimmed.Count(c => c == '\n') + 1;
            return lines > 1 ? lines : null;
        }

        private IReadOnlyList<string> RefinementChoices(MarkupElement type, string root)
        {
            List<MarkupElement> chain = RefinementChain(type);
            MarkupElement finite = chain.FirstOrDefault(level => level.GetAttribute("one_of") != null);
            TypeRules declared = finite == null ? null : RulesOf(finite);
            return ChoicesFromRules(declared, chain.Select(RulesOf), root);
        }

        internal static IReadOnlyList<string> ChoicesFromRules(TypeRules declared, IEnumerable<TypeRules> levels, string root)
        {
            if (declared?.OneOf is not List<object> choices) return null;
            if (root == "password") return Array.Empty<string>(); // Passwords do not support membership rules.

            // Scalar suggestions use strict equality after conversion to their common root. Normalize the
            // finite sets once, retaining the nearest declaration's order and original spelling for display.
            object ConvertChoice(object item) => PlainAs(root, item);
            IEnumerable<object> Scalars(IEnumerable<object> items) => items.Where(v => v is string or bool or double);

            var filters = new List<TypeRules>();
            HashSet<object> allowed = null;
            var excluded = new HashSet<object>();
            foreach (TypeRules rule in levels)
            {
                if (rule == null) continue;
                if (rule != declared && rule.OneOf is List<object> parentChoices)
                {
                    var converted = Scalars(parentChoices).Select(ConvertChoice);
                    if (allowed == null) allowed = converted.ToHashSet();
                    else allowed.IntersectWith(converted);
                }
                if (rule.Not != null) excluded.UnionWith(Scalars(rule.Not).Select(ConvertChoice));
                if (rule.Options.Keys.Any(key => key is not ("one_of" or "not"))) filters.Add(rule);
            }
            return Scalars(choices).Where(item =>
            {
                object value = ConvertChoice(item);
                return (allowed == null || allowed.Contains(value)) && !excluded.Contains(value) && filters.All(rule => rule.AcceptsKnownChoice(value));
            }).Select(Values.ToStr).Distinct(StringComparer.Ordinal).ToArray();
        }

        private IEnumerable<(TypeRules Rules, object Value)> StaticRefinementRules(MarkupElement element, object value)
        {
            var chain = RefinementChain(element);
            chain.Reverse();
            foreach (MarkupElement level in chain)
            {
                if (level.ChildElements.FirstOrDefault(c => IsKScriptElementName(c, "normalize")) is MarkupElement normalize)
                {
                    // A normalizer can run user code. Fold only a known call to the built-in string trim.
                    if (value is not string text || !IsPlainStringTrim(level, normalize)) yield break;
                    value = text.Trim();
                }
                if (RulesOf(level) is not TypeRules rules) yield break;
                yield return (rules, value);
            }
        }

        private bool IsPlainStringTrim(MarkupElement level, MarkupElement normalize)
        {
            if (WithNames(level) is not [KType.String] || result.ExtensionMethods.TryGetValue(KType.String, out var methods) && methods.ContainsKey("trim"))
                return false;
            // An implicitly loaded native type can have imports private to its own module.
            if (level.Parent != result.Markup.RootElements.FirstOrDefault() && level.Parent?.ChildElements.Any(e => e.Name == "extend" || e.Name == "import" && e.GetAttribute("path") != null) == true)
                return false;
            return normalize.GetAttributeValue("value") is string expression && ExpressionParser.ParseExpression(expression) is
                { Success: true, Root: MethodCallNode { Name: "trim", Target: VariableNode { Name: "value" }, ArgumentList: { Closed: true, Arguments.Count: 0 } } };
        }

        private static string RefinementProblem(string name, string shown, string root, IEnumerable<(TypeRules Rules, object Value)> levels)
        {
            foreach (var (rules, value) in levels)
            {
                string problem = rules.CheckPlain(value, item => PlainAs(root, item)).FirstOrDefault();
                if (problem != null)
                {
                    return $"'{shown}' doesn't fit {name}: it {problem}.";
                }
            }
            return null;
        }

        /// <summary>
        /// <c>string(min: 1, maxx: 40)</c>, <c>string(min: 'a')</c>: arguments a built-in type doesn't take, or of the
        /// wrong kind, reported as the runtime would stop with them.
        /// </summary>
        private void CheckTypeArguments(string text, TextSpan span)
        {
            string t = TypeText.WithoutOptional(text?.Trim() ?? string.Empty);
            // set(of: string) names its items' type: of: isn't a rule.
            if (TypeText.SetItem(t) is string setItem)
            {
                CheckTypeArguments(setItem, span);
                return;
            }
            int open = t.IndexOf('(');
            if (open <= 0 || !t.EndsWith(")", StringComparison.Ordinal)) return;
            string name = t.Substring(0, open).Trim();
            if (!IsBuiltInTypeName(name) || TypeRef.ParseArgs(t.Substring(open + 1, t.Length - open - 2)) is not { } options) return;
            TypeRules rules = TypeRules.FromOptions(options, out string error);
            string problem = error ?? rules?.ProblemFor(BuiltInTypeName(name), t);
            if (problem != null) Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, problem);
        }

        /// <summary>A uuid(v: 4), email(domains: [...]) or password(min: 12) literal that breaks the arguments given where it is used.</summary>
        private static string TypeArgumentProblem(string type, string root, object value)
        {
            int open = type.IndexOf('(');
            if (open < 0 || !type.EndsWith(")", StringComparison.Ordinal))
            {
                return null;
            }
            var options = TypeRef.ParseArgs(type.Substring(open + 1, type.Length - open - 2));
            if (options == null) return null;
            TypeRules rules = TypeRules.FromOptions(options, out _);
            string problem = rules?.CheckPlain(value, item => PlainAs(root, item)).FirstOrDefault();
            return problem != null ? $"This doesn't fit {type}: it {problem}." : null;
        }

        /// <summary>The plain rules (min, max, pattern, one_of, not) written on a &lt;type&gt;, or null if they can't be read.</summary>
        private TypeRules RulesOf(MarkupElement type)
        {
            if (!staticTypeRules.TryGetValue(type, out TypeRules rules))
            {
                staticTypeRules[type] = rules = ReadRules(type);
            }
            return rules;
        }

        private readonly Dictionary<MarkupElement, TypeRules> staticTypeRules = new Dictionary<MarkupElement, TypeRules>();

        private static TypeRules ReadRules(MarkupElement type)
        {
            var options = new List<KeyValuePair<string, object>>();
            foreach (string name in TypeRules.Attributes)
            {
                MarkupAttribute attr = type.GetAttribute(name);
                if (attr?.Value == null)
                {
                    continue;
                }
                object value = attr.ValueText;
                if (name is "one_of" or "not")
                {
                    value = TypeRules.PlainItems(attr.ValueText);
                    if (value == null)
                    {
                        return null;
                    }
                }
                options.Add(new KeyValuePair<string, object>(name, value));
            }
            return TypeRules.FromOptions(options, out _);
        }

        private static object PlainAs(string root, object item)
        {
            if (item is string text && KScript.Metadata.NativeTypes.IsNative(root) && SemanticTypes.TryConvert(root, text, out object converted, out _))
            {
                return converted;
            }
            return item;
        }

        private static bool SafeMatch(RegexValue regex, string text)
        {
            try
            {
                return regex.Regex.IsMatch(text);
            }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                return true;
            }
        }
    }
}

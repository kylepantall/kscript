using KScript.Language.Catalog;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// Types that flow between declarations: what functions return (their own and imported ones), assignments that
    /// fill in a variable declared as null, and parameter types taken from their defaults.
    /// </summary>
    public sealed partial class Analyzer
    {
        /// <summary>The most passes <see cref="Analyze"/> makes to settle function return types.</summary>
        private const int MaxPasses = 5;

        /// <summary>Return types from the previous pass, by the offset of the &lt;fn&gt; element.</summary>
        private IReadOnlyDictionary<int, TypeShape> knownReturns = new Dictionary<int, TypeShape>();

        /// <summary>Files being analysed for their exports on this thread, so import cycles stop.</summary>
        [ThreadStatic]
        private static HashSet<string> analysingImports;

        /// <summary>
        /// The exports worked out while one import is being analysed, shared by the nested analyses it starts, so a file
        /// that many others reach (a project's native types, which every file sees) is analysed once, not once per path.
        /// </summary>
        [ThreadStatic]
        private static Dictionary<string, Dictionary<string, ImportedName>> nestedImportCache;

        /// <summary>
        /// The exports of project native type files, by path, with the texts of all of the project's native files they
        /// were worked out from: every file of the project hoists them, and the editor analyses many files for one.
        /// </summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Fingerprint, LanguageCatalog Catalog, Dictionary<string, ImportedName> Exports)> NativeExports =
            new System.Collections.Concurrent.ConcurrentDictionary<string, (string, LanguageCatalog, Dictionary<string, ImportedName>)>(StringComparer.Ordinal);

        /// <summary>
        /// For a project native type file: the paths and texts of every native file of its project, which is all its
        /// exports depend on besides what it imports. Null for any other file.
        /// </summary>
        private string NativesFingerprint(string path)
        {
            List<string> natives = ProjectNativeFiles();
            if (!natives.Contains(path, StringComparer.Ordinal) || ImportsAnything(path))
            {
                return null;
            }
            var key = new System.Text.StringBuilder();
            foreach (string native in natives)
            {
                key.Append(native).Append('\0').Append(files.ReadText(native)).Append('\0');
            }
            return key.ToString();
        }

        /// <summary>True when the file at <paramref name="path"/> imports another script, whose changes its exports would follow.</summary>
        private bool ImportsAnything(string path) =>
            files.ReadText(path) is string text && System.Text.RegularExpressions.Regex.IsMatch(text, @"(^|\n)\s*(import\b|<import\b)");

        /// <summary>The exports of imported files, by path, shared by the passes of one analysis.</summary>
        private Dictionary<string, Dictionary<string, ImportedName>> importCache =
            new Dictionary<string, Dictionary<string, ImportedName>>(StringComparer.Ordinal);

        /// <summary>
        /// Runs the analysis until function return types, and the parameter types calls give, stop changing. A function can be called above the line that
        /// declares it, so the first pass may not know what it returns yet; the next pass does.
        /// </summary>
        private static Analyzer RunToFixedPoint(Func<Analyzer> create)
        {
            Analyzer analyzer = create();
            analyzer.Run();
            for (int pass = 1; pass < MaxPasses; pass++)
            {
                Dictionary<int, TypeShape> returns = analyzer.CollectReturnShapes();
                Dictionary<(int, string), TypeShape> parameters = analyzer.CollectParameterShapes();
                if ((returns.Count == 0 || SameReturns(returns, analyzer.knownReturns)) && SameParameters(parameters, analyzer.knownParameters)
                    && SameErrorFields(analyzer.builtInErrorFields, analyzer.knownBuiltInErrorFields))
                {
                    break;
                }
                Analyzer next = create();
                next.knownReturns = returns;
                next.knownParameters = parameters;
                next.knownBuiltInErrorFields = analyzer.builtInErrorFields;
                next.importCache = analyzer.importCache;
                next.Run();
                analyzer = next;
            }
            return analyzer;
        }

        private static bool SameReturns(IReadOnlyDictionary<int, TypeShape> a, IReadOnlyDictionary<int, TypeShape> b) =>
            a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out TypeShape other) && other.Display() == kv.Value.Display());

        private Dictionary<int, TypeShape> CollectReturnShapes() =>
            result.Symbols.Where(s => s.Kind == SymbolKind.Function && s.SourcePath == null && s.DeclaringElement != null && s.ReturnShape.Type != KType.Any)
                  .GroupBy(s => s.DeclaringElement.Span.Start)
                  .ToDictionary(g => g.Key, g => g.First().ReturnShape);

        /// <summary>Gives hoisted functions the return types found by the last pass, and imported names their types.</summary>
        private void ApplyKnownTypes(Scope root)
        {
            IEnumerable<Symbol> members = root.Symbols.Select(r => r.Symbol).Where(s => s.Kind == SymbolKind.Import).SelectMany(s => s.Members.Values);
            foreach (Symbol symbol in root.Symbols.Select(r => r.Symbol).Concat(members).ToList())
            {
                if (symbol.SourcePath == null)
                {
                    if (symbol.Kind == SymbolKind.Function && symbol.DeclaringElement != null && knownReturns.TryGetValue(symbol.DeclaringElement.Span.Start, out TypeShape shape))
                    {
                        symbol.ReturnShape = shape;
                    }
                    continue;
                }

                Dictionary<string, ImportedName> exports = ImportedTypes(symbol.SourcePath);
                if (exports == null || !exports.TryGetValue(symbol.Name, out var export))
                {
                    continue;
                }
                if (symbol.Kind == SymbolKind.Function && export.Kind == SymbolKind.Function)
                {
                    symbol.ReturnShape = export.Shape;
                    symbol.EscapingErrors = export.Errors;
                    foreach (FunctionParameter parameter in symbol.Parameters)
                    {
                        if (export.ParameterTypes?.TryGetValue(parameter.Name, out Symbol type) == true) parameter.TypeSymbol = type;
                    }
                }
                else if (symbol.Kind != SymbolKind.Function && export.Kind != SymbolKind.Function && symbol.Shape.Type == KType.Any)
                {
                    symbol.Shape = export.Shape;
                }
            }
        }

        /// <summary>A name an imported file declares: its kind, its type (a function's return type), and for a function the errors it can throw and its parameters' declared types, read in that file.</summary>
        private sealed record ImportedName(SymbolKind Kind, TypeShape Shape, IReadOnlyList<string> Errors, IReadOnlyDictionary<string, Symbol> ParameterTypes = null);

        /// <summary>The return types of an imported file's functions and the types of its top-level variables.</summary>
        private Dictionary<string, ImportedName> ImportedTypes(string path)
        {
            if (importCache.TryGetValue(path, out var cached))
            {
                return cached;
            }
            string text = files.ReadText(path);
            if (text == null)
            {
                return null;
            }
            // A project's native type files are seen by every file, so their exports are kept until one of them changes.
            string natives = NativesFingerprint(path);
            if (natives != null && NativeExports.TryGetValue(path, out var kept) && kept.Fingerprint == natives && kept.Catalog == catalog)
            {
                importCache[path] = kept.Exports;
                return kept.Exports;
            }

            analysingImports ??= new HashSet<string>(StringComparer.Ordinal);
            bool outermost = analysingImports.Count == 0;
            if (outermost)
            {
                nestedImportCache = new Dictionary<string, Dictionary<string, ImportedName>>(StringComparer.Ordinal);
            }
            else if (nestedImportCache != null && nestedImportCache.TryGetValue(path, out var shared))
            {
                importCache[path] = shared;
                return shared;
            }
            if (!analysingImports.Add(path))
            {
                return null;
            }
            try
            {
                // Scanning callers while their own imports are being resolved can cache incomplete method uses.
                DocumentAnalysis other = AnalyzeFile(text, path, files, catalog);
                Dictionary<string, ImportedName> exports = new Dictionary<string, ImportedName>(StringComparer.Ordinal);
                // Top-level names live in the scope of the <kscript> element's content.
                HashSet<Scope> topLevel = new HashSet<Scope>(other.RootScope.Children.Where(c => other.Markup.RootElements.Any(r => r.ContentSpan.Equals(c.Span)))) { other.RootScope };
                foreach (Symbol s in other.Symbols.Where(s => s.SourcePath == null && s.DeclaringElement != null))
                {
                    if (s.Kind == SymbolKind.Function && topLevel.Any(scope => scope.Symbols.Any(r => r.Symbol == s)))
                    {
                        // A parameter's type is named in that file: Status there, which the importing file may not import.
                        var parameterTypes = s.Parameters.Where(p => p.Type != null)
                            .Select(p => (p.Name, Type: other.RootScope.Lookup(TypeText.ItemOf(p.Type) ?? TypeText.WithoutOptional(p.Type).Trim(), int.MaxValue)))
                            .Where(p => p.Type != null && TypeInference.IsTypeSymbol(p.Type))
                            .GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.First().Type, StringComparer.Ordinal);
                        exports.TryAdd(s.Name, new ImportedName(SymbolKind.Function, s.ReturnShape, s.EscapingErrors, parameterTypes));
                    }
                    else if ((s.Kind == SymbolKind.Constant || s.Kind == SymbolKind.Variable) && topLevel.Any(scope => scope.Symbols.Any(r => r.Symbol == s)))
                    {
                        exports.TryAdd(s.Name, new ImportedName(s.Kind, s.Shape, Array.Empty<string>()));
                    }
                }
                importCache[path] = exports;
                if (natives != null && outermost)
                {
                    // Only a native file analysed first is whole: one reached through another may miss names a cycle cut.
                    NativeExports[path] = (natives, catalog, exports);
                }
                if (nestedImportCache != null)
                {
                    nestedImportCache[path] = exports;
                }
                return exports;
            }
            finally
            {
                analysingImports.Remove(path);
                if (outermost)
                {
                    nestedImportCache = null;
                }
            }
        }

        /// <summary>After a &lt;fn&gt; is walked: works out what it returns from value="..." or its &lt;return&gt; elements.</summary>
        private void RecordReturnShape(MarkupElement fn, IReadOnlyList<TypeShape> typeFallbacks = null)
        {
            Symbol symbol = result.Symbols.FirstOrDefault(s => s.Kind == SymbolKind.Function && s.DeclaringElement == fn && s.SourcePath == null);
            if (symbol == null)
            {
                return;
            }

            string declared = fn.GetAttributeValue("returns")?.Trim();
            List<TypeShape> shapes = typeFallbacks?.ToList() ?? new List<TypeShape>();
            foreach (ExpressionRegion region in result.Regions)
            {
                if (region.Attribute?.Name != "value" || region.Parse?.Root == null)
                {
                    continue;
                }
                bool own = region.Element == fn
                    || (region.Element.Name == "return" && region.Element.Ancestors().FirstOrDefault(a => IsKScriptElementName(a, "fn")) == fn);
                if (own)
                {
                    TypeShape shape = Infer(region.Parse.Root, region);
                    if (declared == ComponentScript.Contract && shape.Type != KType.Any && shape.Type != ComponentScript.Contract)
                        Report(region.SourceSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                            "Returning a Component requires a fenced HTML block or a function that returns one.");
                    if (declared == ComponentScript.StyleContract && shape.Type != KType.Any && shape.Type != ComponentScript.StyleContract)
                        Report(region.SourceSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                            "Returning a ComponentStyle requires a CSS or KScript CSS fence (css or ks.css).");
                    if (declared is not (null or ComponentScript.Contract or ComponentScript.StyleContract) && typeFallbacks == null)
                    {
                        // fn score(): Status => 'nope': what a function returns must be what it says it returns.
                        string context = $"(the function returns {declared})";
                        if ((AssignProblem(shape, declared) ?? RecordProblem(shape, declared, region.SourceSpan.Start)) is string problem)
                            Report(region.SourceSpan, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, $"This function returns {declared}, but {problem}.",
                                TextFixes(region.Parse.Root, shape, declared, region));
                        else
                            CheckTypedLiteral(region.Parse.Root, declared, region.Source, null, 0, context);
                        // return '‸': completion offers what the function returns.
                        if (region.Parse.Root is LiteralNode { Kind: LiteralKind.String, Template: null } returnedText)
                            result.ExpectedTypes.Add(new ExpectedType(region.Source.ToSource(returnedText.Span), declared));
                    }
                    shapes.Add(shape);
                }
            }

            if (typeFallbacks == null && declared is { Length: > 0 } && !declared.EndsWith("?", StringComparison.Ordinal)
                && declared is not ("any" or KType.Null or ComponentScript.Contract or ComponentScript.StyleContract)
                && fn.GetAttributeValue("value") == null && fn.GetAttributeValue("signature") == null
                && !BlockFunctions.GivesValue(fn))
            {
                // fn label(): string { echo 'x' }: the call gets null, which isn't the string it was promised.
                Report(symbol.DeclarationSpan, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    $"{symbol.Name}() says it returns {declared}, but it never returns a value, so every call gets null. Return one: return ..., or write {declared}? if it may give nothing.");
            }

            TypeShape returned = declared is ComponentScript.Contract or ComponentScript.StyleContract ? new TypeShape(declared)
                : (declared != null ? TypeNamed(declared, fn.Span.Start) : null) ?? Unify(shapes);
            // A recursive function's own call gives nothing; keep what the last pass found rather than forgetting it.
            if (typeFallbacks != null || returned.Type != KType.Any || symbol.ReturnShape.Type == KType.Any)
            {
                symbol.ReturnShape = returned;
            }
        }

        /// <summary>One shape for several values: null and unknown values don't change it; different types give any.</summary>
        internal static TypeShape Unify(IEnumerable<TypeShape> shapes)
        {
            List<TypeShape> known = shapes.Where(s => s != null && !s.IsVague).ToList();
            if (known.Count == 0)
            {
                return shapes.Any(s => s?.Type == KType.Null) ? new TypeShape(KType.Null) : TypeShape.Unknown;
            }
            TypeShape first = known[0];
            if (known.Any(s => s.Type != first.Type))
            {
                return TypeShape.Unknown;
            }
            if (first.RefinementBase != null)
            {
                return known.All(s => s.Name == first.Name) ? first : CommonRefinement(known);
            }
            if (first.Type != KType.Map || known.Count == 1)
            {
                return first;
            }
            TypeShape merged = new TypeShape(KType.Map);
            foreach (TypeShape s in known)
            {
                foreach (KeyValuePair<string, FieldInfo> f in s.Fields)
                {
                    merged.Fields.TryAdd(f.Key, f.Value);
                }
            }
            return merged;
        }

        /// <summary>
        /// One shape for values of different refinement types (the arms of a match giving a NumberEntry or a
        /// MultiplierEntry): the nearest type they are all made from, as a variant's value is its parent's too, with the
        /// methods every one of them declares, since the call runs whichever the value's own type has.
        /// </summary>
        private static TypeShape CommonRefinement(List<TypeShape> known)
        {
            TypeShape common = known[0].RefinementBase;
            while (common?.RefinementBase != null && !known.All(s => Ancestors(s).Any(a => a.Name == common.Name)))
            {
                common = common.RefinementBase;
            }
            List<string> shared = known.Select(s => (IEnumerable<string>)Ancestors(s).SelectMany(a => a.Methods.Keys).ToList())
                .Aggregate((a, b) => a.Intersect(b, StringComparer.Ordinal).ToList()).Distinct(StringComparer.Ordinal).ToList();
            if (common == null || shared.All(n => Ancestors(common).Any(a => a.Methods.ContainsKey(n))))
            {
                return common ?? TypeShape.Unknown;
            }
            var merged = new TypeShape(known[0].Type) { Declared = known[0].Declared, Element = known[0].Element, RefinementBase = common };
            foreach (string name in shared)
            {
                merged.Methods[name] = Ancestors(known[0]).Select(a => a.Methods.TryGetValue(name, out Symbol m) ? m : null).First(m => m != null);
            }
            return merged;
        }

        /// <summary>A shape and every refinement it is made from, nearest first.</summary>
        private static IEnumerable<TypeShape> Ancestors(TypeShape shape)
        {
            for (TypeShape s = shape; s != null; s = s.RefinementBase) yield return s;
        }

        /// <summary>
        /// <c>&lt;let name="x" value="null" /&gt;</c> then <c>&lt;set name="x" value="'a'" /&gt;</c>: $x holds text, so it
        /// gets string's methods. Only variables whose type isn't known yet are filled in.
        /// </summary>
        private static void Widen(Symbol symbol, TypeShape assigned)
        {
            if (symbol == null || assigned == null || assigned.IsVague || symbol.Kind == SymbolKind.Function || symbol.Kind == SymbolKind.Import || symbol.Kind == SymbolKind.BuiltIn)
            {
                return;
            }
            if (symbol.HoldsSeveralTypes)
            {
                return;
            }
            if (symbol.Shape.IsVague)
            {
                symbol.Shape = assigned;
            }
            else if (symbol.Shape.Type != assigned.Type && symbol.Kind == SymbolKind.Variable)
            {
                // x = 5 and later x = 'text': from here on it could be either, so nothing is claimed about it.
                symbol.HoldsSeveralTypes = true;
                symbol.Shape = TypeShape.Unknown;
            }
        }

        /// <summary>True for the text of an element with format="json" that is already JSON (the runtime uses it as written).</summary>
        private static bool IsLiteralJson(MarkupElement e, MarkupText text)
        {
            if (e.GetAttributeValue("format")?.Trim() != "json")
            {
                return false;
            }
            string value = text.Value.Trim();
            if (value.Length == 0 || (value[0] != '{' && value[0] != '['))
            {
                return false;
            }
            try
            {
                using System.Text.Json.JsonDocument _ = System.Text.Json.JsonDocument.Parse(value);
                return true;
            }
            catch (System.Text.Json.JsonException)
            {
                return false;
            }
        }

        /// <summary>The type of a parameter: its declared type, or the type of a literal default (<c>count = 0</c>).</summary>
        private TypeShape ParameterShape(FunctionParameter p, int offset)
        {
            if (p.Type != null)
            {
                return TypeNamed(p.Type, offset) ?? TypeShape.Unknown;
            }
            if (p.Default == null)
            {
                return TypeShape.Unknown;
            }
            ExprNode value = ExpressionParser.ParseExpression(p.Default).Root;
            return value switch
            {
                LiteralNode { Kind: LiteralKind.Number } => new TypeShape(KType.Number),
                LiteralNode { Kind: LiteralKind.String } literal => new TypeShape(StringBlock.ValueType(literal.FenceTag)),
                LiteralNode { Kind: LiteralKind.Bool } => new TypeShape(KType.Bool),
                ListNode => new TypeShape(KType.List),
                MapNode => new TypeShape(KType.Map),
                LambdaNode => new TypeShape(KType.Fn),
                _ => TypeShape.Unknown,
            };
        }
    }
}

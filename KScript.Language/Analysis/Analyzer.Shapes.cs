using KScript.Language.Catalog;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// &lt;type&gt; declarations: the shape of some data, such as an API response. Each one is a constant (<c>Repo</c>)
    /// whose records have the fields it lists, so <c>->convert(from: json, as: Repo)</c>, <c>&lt;let type="Repo"&gt;</c> and
    /// <c>repo: Repo</c> parameters complete <c>$repo.</c> with them.
    /// </summary>
    public sealed partial class Analyzer
    {
        /// <summary>The plain built-in types, listed first where a message suggests type names.</summary>
        private static IEnumerable<string> BuiltInTypes => BasicTypes.Names(t => t.Plain);

        /// <summary>
        /// Declares every &lt;type&gt; in the root scope before the walk (the runtime hoists them, and types refer to each
        /// other in any order), then fills in their fields.
        /// </summary>
        private void HoistTypes(Scope root)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            List<MarkupElement> elements = result.Markup.DescendantElements().Where(IsTypeElement).ToList();
            foreach (MarkupElement e in elements)
            {
                MarkupAttribute nameAttr = e.GetAttribute("name");
                if (nameAttr?.Value == null || !CheckIdentifier(nameAttr.Value))
                {
                    continue;
                }
                string name = nameAttr.ValueText.Trim().TrimStart('$');
                TextSpan span = TrimmedSpan(nameAttr.Value);
                if (IsBuiltInTypeName(name))
                {
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"'{name}' is a built-in type, so a <type> can't use it as its name.");
                    continue;
                }
                if (!seen.Add(name))
                {
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.DuplicateDeclaration, $"A type named '{name}' is already declared.");
                    continue;
                }
                // A refinement type's values are its root's: an Age is a number, a Username a handle.
                string refinedRoot = RefinedRoot(e);
                TypeShape rootShape = refinedRoot != null ? TypeNamed(refinedRoot, 0) : null;
                bool model = IsModelElement(e) && !IsModelMixin(e);
                TypeShape instance = rootShape != null && !model
                    ? new TypeShape(rootShape.Type) { Name = name, Declared = rootShape.Declared, Element = rootShape.Element, RefinementBase = rootShape }
                    : new TypeShape(KType.Map) { Name = name, Closed = e.GetAttributeValue("extra")?.Trim() != "keep", Kind = model ? KType.Record : null };
                var literalPattern = !model && KScript.Runtime.PatternLiterals.ReadsWords(refinedRoot) && e.GetAttribute("pattern") != null ? RulesOf(e)?.Pattern : null;
                var declaredType = new TypeShape(KType.Type)
                {
                    Name = name,
                    Instance = instance,
                    Kind = model ? KType.Model : null,
                    LiteralPattern = literalPattern,
                    LiteralRules = literalPattern == null ? null : StaticRefinementRules(e, null).Select(level => level.Rules).ToArray(),
                    ValueChoices = refinedRoot == null ? null : RefinementChoices(e, refinedRoot),
                };
                Symbol symbol = NewVariable(name, span, e, SymbolKind.Constant, declaredType);
                root.Declare(symbol, 0);
                result.DeclaredTypes[e] = instance;
            }

            var filled = new HashSet<MarkupElement>();
            foreach (KeyValuePair<MarkupElement, TypeShape> type in result.DeclaredTypes)
            {
                FillType(type.Key, type.Value, filled);
            }
            // What value: makes each value read as, once every type's methods (and .group) are known.
            var computed = new HashSet<MarkupElement>();
            foreach (KeyValuePair<MarkupElement, TypeShape> type in result.DeclaredTypes.ToList())
            {
                ApplyComputedValue(type.Key, type.Value, computed);
            }
            DeclareFieldSymbols();
            foreach (KeyValuePair<MarkupElement, TypeShape> type in result.DeclaredTypes)
            {
                Symbol symbol = result.Symbols.First(s => s.DeclaringElement == type.Key && s.Shape.Instance == type.Value);
                string description = type.Key.GetAttributeValue("description");
                symbol.Description = Symbol.DeclarationDescription(description,
                    (IsModelElement(type.Key) ? "model " : "type ") + type.Value.Name + " {\n" + string.Concat(type.Value.Fields.Values.Select(f => "  " + f.Name + ": " + f.Shape.Display() + "\n")) + "}");
            }
        }

        private void CheckDuplicateLiteralPatterns()
        {
            var groups = VisibleLiteralPatterns(result.RootScope, 0)
                .GroupBy(candidate => (candidate.Pattern.Pattern, candidate.Pattern.Regex.Options));
            foreach (var group in groups)
            {
                if (!group.Skip(1).Any()) continue;

                // Prefer the pattern in this document. If two explicit imports bring the types
                // together, mark the later import. Auto-loaded natives are checked in their own files.
                var site = group.Select(candidate => candidate.Type)
                    .Where(symbol => symbol.SourcePath == null || symbol.DeclaringElement?.Name == "import")
                    .OrderBy(symbol => symbol.SourcePath == null)
                    .ThenBy(symbol => symbol.DeclarationSpan.Start)
                    .LastOrDefault();
                if (site == null) continue;

                var pattern = site.SourcePath == null ? site.DeclaringElement?.GetAttribute("pattern") : null;
                var names = group.Select(candidate => candidate.Name).OrderBy(name => name, StringComparer.Ordinal);
                Report(pattern?.Value.SourceSpan ?? site.DeclarationSpan, DiagnosticSeverity.Warning, DiagnosticCodes.DuplicateLiteralPattern,
                    $"The literal types {string.Join(", ", names)} declare the same pattern. Name the intended type when using a matching word.");
            }
        }

        /// <summary>
        /// Fills a type's fields and methods: first those of the types it joins (<c>with [User, Auditable]</c>, left to right),
        /// then its own, which win.
        /// </summary>
        private void FillType(MarkupElement e, TypeShape shape, HashSet<MarkupElement> filled)
        {
            if (!filled.Add(e))
            {
                return;
            }
            bool refined = shape.RefinementBase != null;
            foreach (string baseName in WithNames(e))
            {
                string bare = TypeInference.WithoutTypeArguments(baseName);
                TypeShape baseShape;
                if (TypeElementNamed(bare) is MarkupElement baseElement && result.DeclaredTypes.TryGetValue(baseElement, out baseShape))
                {
                    FillType(baseElement, baseShape, filled);
                }
                else
                {
                    baseShape = result.RootScope.Lookup(bare, e.Span.Start)?.Shape.Instance;
                }
                if (refined && shape.Type == KType.List)
                {
                    // The declaration pass has now registered every type a list item can name.
                    var element = (baseShape ?? TypeNamed(baseName, e.Span.Start))?.Element;
                    shape.Element = element;
                    shape.RefinementBase.Element = element;
                }
                if (baseShape == null) continue;
                if (refined) CopyNeighbours(baseShape, shape);
                if (!refined)
                {
                    foreach (KeyValuePair<string, FieldInfo> f in baseShape.Fields)
                    {
                        if (!IsModelElement(e) || baseShape.Kind != KType.Record || f.Value.Declaration.HasValue)
                            shape.Fields[f.Key] = f.Value;
                    }
                }
                foreach (KeyValuePair<string, Symbol> method in baseShape.Methods) shape.Methods[method.Key] = method.Value;
                foreach (KeyValuePair<string, Symbol> inherited in baseShape.Scopes)
                {
                    // A base's or mixin's scope runs on a query of this model: Item->owned_by() where Item extends Owned.
                    shape.Scopes[inherited.Key] = InheritedScope(inherited.Value, shape);
                }
            }
            if (!refined && shape.Type == KType.Map)
            {
                FillFields(e, shape);
                // A mask's symbols can be left out and still given where it's used: Block(symbols: { ... }), as at run time.
                if (MaskContract.IsMaskType(e) && !shape.Fields.ContainsKey(MaskContract.Symbols))
                    shape.Fields[MaskContract.Symbols] = new FieldInfo(MaskContract.Symbols, new TypeShape(KType.Map), null, MaskContract.SymbolsHelp, "map", optional: true) { Generated = true };
                if (IsModelElement(e) && !IsModelMixin(e))
                {
                    FillModelFields(e, shape);
                    result.ModelFieldsAtDeclaration[e] = shape.Fields.Values.OrderBy(f => !f.Declaration.HasValue).ToArray();
                    FillRelations(e, shape);
                }
            }
            foreach (MarkupElement signature in e.ChildElements.Where(c => c.Name == "fn" && c.GetAttribute("signature") != null))
            {
                var method = KScript.Runtime.MethodSignature.From(signature);
                if (!string.IsNullOrEmpty(method.Name)) shape.Signatures.TryAdd(method.Name, method);
            }
            foreach (MarkupElement fn in e.ChildElements.Where(c => IsKScriptElementName(c, "fn") && c.GetAttribute("signature") == null))
            {
                MarkupAttribute nameAttr = fn.GetAttribute("name");
                string fnName = nameAttr?.ValueText?.Trim();
                if (string.IsNullOrEmpty(fnName))
                {
                    continue;
                }
                TextSpan span = TrimmedSpan(nameAttr.Value);
                Symbol method = new Symbol
                {
                    Name = fnName,
                    Kind = SymbolKind.Function,
                    DeclarationSpan = span,
                    DeclaringElement = fn,
                    Description = fn.Documentation,
                    ReturnShape = knownReturns.GetValueOrDefault(fn.Span.Start, TypeShape.Unknown),
                    MethodLocation = result.Path == null ? null : new ExternalLocation(result.Path, source.GetPosition(span.Start), source.GetPosition(span.End)),
                };
                if (fn.GetAttribute("params")?.Value is DecodedText ps)
                {
                    method.Parameters.AddRange(ParseParameters(ps, report: false));
                }
                result.Symbols.Add(method);
                result.References.Add(new SymbolReference(method, span, true, true));
                if (IsModelElement(e) && method.Parameters.Count > 0 && method.Parameters[0].Name == "query")
                {
                    // A scope: User->admins() runs it on a query of the model, which it is given as query.
                    var scope = new Symbol { Name = fnName, Kind = SymbolKind.Function, DeclarationSpan = span, DeclaringElement = fn, Description = fn.Documentation,
                        MethodLocation = method.MethodLocation, ReturnShape = new TypeShape(KType.Query) { Name = shape.Name, Instance = shape } };
                    scope.Parameters.AddRange(method.Parameters.Skip(1));
                    shape.Scopes[fnName] = scope;
                    scopeDeclarations[scope] = method;
                    continue;
                }
                shape.Methods[fnName] = method;
            }
            if (refined) AddPatternGroups(e, shape);
            if (refined) AddNeighbours(e, shape);
        }

        /// <summary>A validate:, normalize: or value: rule of a type made from one other type.</summary>
        private static bool RefinementRule(MarkupNode node, bool refined) =>
            refined && node is MarkupElement { Name: "validate" or "normalize" or KScript.Metadata.ComputedValues.Rule };

        /// <summary>A value's shape as it reads, for hovers of <c>$value</c> in a method: the type's shape without its name.</summary>
        private static TypeShape ReadShape(TypeShape instance) =>
            new TypeShape(instance.Type) { Spelling = instance.Spelling, Declared = instance.Declared, Element = instance.Element };

        /// <summary>A type's <c>value:</c> rule, or null when it has none of its own.</summary>
        private static MarkupElement ComputedRule(MarkupElement e) =>
            e.ChildElements.FirstOrDefault(c => c.Name == KScript.Metadata.ComputedValues.Rule);

        /// <summary>
        /// A type made from one other type reads as what its <c>value:</c> rule gives (<c>value: .group(1)->to_int()</c>
        /// makes it a number), or as what the nearest type it is made from reads as, as at run time. Its rules go on
        /// checking the base type's value.
        /// </summary>
        private void ApplyComputedValue(MarkupElement e, TypeShape shape, HashSet<MarkupElement> done)
        {
            if (!done.Add(e) || shape.RefinementBase == null) return;
            TypeShape text = shape.RefinementBase;
            if (ComputedRule(e) is MarkupElement rule)
            {
                if (rule.GetAttribute("value")?.Value is not DecodedText source) return;
                ExprNode root = ExpressionParser.ParseExpression(source.Value).Root;
                var region = new ExpressionRegion { Kind = RegionKind.Expression, Source = source, Element = rule, Attribute = rule.GetAttribute("value") };
                shape.ReadAs(root == null ? null : (types ??= new TypeInference(catalog, result)).ComputedResult(root, text, shape, region), text);
                return;
            }
            foreach (string baseName in WithNames(e))
            {
                string bare = TypeInference.WithoutTypeArguments(baseName);
                TypeShape baseShape;
                if (TypeElementNamed(bare) is MarkupElement baseElement && result.DeclaredTypes.TryGetValue(baseElement, out baseShape))
                    ApplyComputedValue(baseElement, baseShape, done);
                else
                    baseShape = result.RootScope.Lookup(bare, e.Span.Start)?.Shape.Instance;
                if (baseShape?.CheckedShape != null)
                {
                    shape.ReadAs(baseShape, text);
                    return;
                }
            }
        }

        /// <summary>The pattern each type's <c>.group()</c> reads, by the method's symbol, for checking the groups asked for.</summary>
        private readonly Dictionary<Symbol, KScript.Runtime.RegexValue> patternGroupMethods = new Dictionary<Symbol, KScript.Runtime.RegexValue>();

        /// <summary>
        /// <c>.group(‸)</c>: the groups the type's pattern has are offered (0, 1 up, then names quoted), with or without
        /// spaces inside the brackets. <c>.group(3)</c> or <c>.group('amount')</c> written as a literal is an error at the
        /// argument when the pattern has no such group, in the runtime's words. The range isn't checked on a type with
        /// variants, as each variant's own pattern is the one its values read.
        /// </summary>
        private void CheckPatternGroup(Symbol method, IReadOnlyList<ArgumentNode> args, ExpressionRegion region, TextSpan nameSpan)
        {
            if (!patternGroupMethods.TryGetValue(method, out KScript.Runtime.RegexValue pattern)) return;
            IReadOnlyList<string> keys = KScript.Runtime.PatternGroups.Keys(pattern);
            List<string> choices = Enumerable.Range(0, keys.Count + 1).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Concat(keys.Where(k => !k.All(char.IsAsciiDigit)).Select(k => "'" + k + "'")).ToList();
            ArgumentNode which = args.FirstOrDefault(a => a.Name == "which") ?? args.FirstOrDefault(a => a.Name == null);
            string text = result.Source.Text;
            int open = nameSpan.End;
            while (open < text.Length && text[open] is ' ' or '\t') open++;
            if (which == null && open < text.Length && text[open] == '(')
            {
                // Each place in the gap, so .group( ‸ ) offers them as .group(‸) does.
                for (int at = open + 1; at <= text.Length; at++)
                {
                    result.ExpectedTypes.Add(new ExpectedType(new TextSpan(at, 0), "group", choices));
                    if (at == text.Length || text[at] is not (' ' or '\t')) break;
                }
                return;
            }
            if (which?.Value == null) return;
            TextSpan span = region.Source.ToSource(which.Value.Span);
            result.ExpectedTypes.Add(new ExpectedType(span, "group", choices));
            if (method.DeclaringElement?.GetAttribute(KScript.Metadata.TypeFactory.Rule) != null) return;
            object value = which.Value switch
            {
                LiteralNode { Kind: LiteralKind.Number } n when double.TryParse(n.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) => d,
                UnaryNode { Operator: "-", Operand: LiteralNode { Kind: LiteralKind.Number } n } when double.TryParse(n.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) => -d,
                LiteralNode { Kind: LiteralKind.String, Template: null } s => s.Value,
                _ => null,
            };
            if (value == null) return;
            string type = method.DeclaringElement.GetAttributeValue("name")?.Trim();
            if (KScript.Runtime.PatternGroups.Problem(pattern, type, value) is not string problem) return;
            string close = value is string name ? KScript.Runtime.PatternGroups.Closest(pattern, name) : null;
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidArgumentValue, problem,
                close == null ? null : new[] { new QuickFix($"Change to '{close}'", new TextChange(span, "'" + close + "'")) });
        }

        /// <summary>
        /// <c>.group(1)</c> on a type with a pattern and methods, whose values keep their type (see
        /// <see cref="KScript.Runtime.PatternGroups"/>). Its own pattern wins over the one it is made from; a method the
        /// type declares by that name wins over both.
        /// </summary>
        private void AddPatternGroups(MarkupElement e, TypeShape shape)
        {
            // Values keep their type when it has methods or a value: rule (its own or a base's, so a with [...] chain is followed).
            if (shape.Methods.Count == 0 && !ComputesValue(e)) return;
            if (shape.Methods.TryGetValue(KScript.Runtime.PatternGroups.Method, out Symbol existing) && !patternGroupMethods.ContainsKey(existing)) return;
            if (e.GetAttribute("pattern") is not { Value: not null } attr || RulesOf(e)?.Pattern is not KScript.Runtime.RegexValue pattern) return;
            var method = new Symbol
            {
                Name = KScript.Runtime.PatternGroups.Method,
                Kind = SymbolKind.Function,
                DeclarationSpan = TrimmedSpan(attr.Value),
                DeclaringElement = e,
                Description = KScript.Runtime.PatternGroups.Description,
                ReturnShape = new TypeShape(KType.String) { Declared = true },
            };
            method.Parameters.Add(new FunctionParameter { Name = "which", Type = "int|string" });
            method.Parameters.Add(new FunctionParameter { Name = "raw", Type = "bool", Default = "false" });
            patternGroupMethods[method] = pattern;
            shape.Methods[method.Name] = method;
        }

        /// <summary>True when the type, or a type it is made from in this file, has a <c>value:</c> rule.</summary>
        private bool ComputesValue(MarkupElement e, int depth = 0) =>
            depth < 32 && (ComputedRule(e) != null || WithNames(e).Any(n => TypeElementNamed(TypeInference.WithoutTypeArguments(n)) is MarkupElement b && b != e && ComputesValue(b, depth + 1)
                || result.RootScope.Lookup(TypeInference.WithoutTypeArguments(n), e.Span.Start)?.Shape.Instance?.CheckedShape != null));

        /// <summary>A scope a model takes from a base or mixin: the same fn, returning a query of the model that inherits it.</summary>
        private Symbol InheritedScope(Symbol scope, TypeShape shape)
        {
            var copy = new Symbol { Name = scope.Name, Kind = SymbolKind.Function, DeclarationSpan = scope.DeclarationSpan, DeclaringElement = scope.DeclaringElement,
                Description = scope.Description, MethodLocation = scope.MethodLocation, SourcePath = scope.SourcePath,
                ReturnShape = new TypeShape(KType.Query) { Name = shape.Name, Instance = shape } };
            copy.Parameters.AddRange(scope.Parameters);
            if (scopeDeclarations.TryGetValue(scope, out Symbol fn)) scopeDeclarations[copy] = fn;
            return copy;
        }

        /// <summary>A model field's type as written, and whether it may be left out.</summary>
        private IEnumerable<(string Name, string Type, bool Optional)> ModelFieldTypes(MarkupElement e)
        {
            if (e.GetAttribute("fields")?.Value is DecodedText inline)
            {
                foreach ((string part, int _) in SplitTopLevel(inline.Value))
                {
                    int eq = part.IndexOf('=');
                    string head = eq >= 0 ? part.Substring(0, eq) : part;
                    int colon = head.IndexOf(':');
                    if (colon < 0)
                    {
                        continue;
                    }
                    string name = head.Substring(0, colon).Trim();
                    string type = head.Substring(colon + 1).Trim();
                    yield return (name.TrimEnd('?').TrimEnd(), type, eq >= 0 || name.EndsWith("?", StringComparison.Ordinal) || type.EndsWith("?", StringComparison.Ordinal));
                }
            }
            foreach (MarkupElement field in TypeBody.Inputs(e))
            {
                string name = field.GetAttributeValue("name")?.Trim();
                string type = field.GetAttributeValue("type")?.Trim();
                if (string.IsNullOrEmpty(name) || type == null || field.GetAttribute("value") != null)
                {
                    continue;
                }
                yield return (name.TrimEnd('?').TrimEnd(), type, field.GetAttribute("default") != null || name.EndsWith("?", StringComparison.Ordinal) || type.EndsWith("?", StringComparison.Ordinal));
            }
        }

        /// <summary>
        /// The relations of a model, as KScript.Data works them out: each field whose type is a model, with that
        /// model's element and whether this model holds the link column (belongs-to).
        /// </summary>
        private IEnumerable<(string Name, MarkupElement Target, bool List, bool BelongsTo)> ModelRelations(MarkupElement e) => ModelRelations(e, new HashSet<MarkupElement>());

        /// <summary>A model's relations, then those of the mixins it extends (Ownable's user and guest), each once.</summary>
        private IEnumerable<(string Name, MarkupElement Target, bool List, bool BelongsTo)> ModelRelations(MarkupElement e, HashSet<MarkupElement> seen)
        {
            if (!seen.Add(e)) yield break;
            var own = new HashSet<string>(StringComparer.Ordinal);
            foreach (var relation in OwnModelRelations(e))
            {
                own.Add(relation.Name);
                yield return relation;
            }
            foreach (MarkupElement mixin in WithNames(e).Select(TypeElementNamed).Where(b => b != null && IsModelElement(b) && IsModelMixin(b)))
            {
                foreach (var relation in ModelRelations(mixin, seen).Where(r => own.Add(r.Name)))
                    yield return relation;
            }
        }

        private IEnumerable<(string Name, MarkupElement Target, bool List, bool BelongsTo)> OwnModelRelations(MarkupElement e)
        {
            foreach ((string name, string type, bool optional) in ModelFieldTypes(e))
            {
                string bare = TypeText.WithoutOptional(TypeInference.WithoutTypeArguments(type));
                bool list = TypeText.IsList(bare);
                MarkupElement target = TypeElementNamed(TypeText.ItemOf(bare) ?? bare);
                if (target == null || !IsModelElement(target) || IsModelMixin(target))
                {
                    continue;
                }
                bool belongsTo = false;
                if (!list && !type.Contains("by:", StringComparison.Ordinal))
                {
                    string self = e.GetAttributeValue("name")?.Trim();
                    var backs = ModelFieldTypes(target).Where(f => !(target == e && f.Name == name)
                        && TypeText.WithoutOptional(TypeInference.WithoutTypeArguments(f.Type)) == self).ToList();
                    var kind = KScript.Data.Relation.KindOf(list, !optional, by: false, through: type.Contains("through:", StringComparison.Ordinal), backs.Select(b => !b.Optional).ToList(), out _);
                    belongsTo = kind == KScript.Data.RelationKind.BelongsTo;
                }
                yield return (name, target, list, belongsTo);
            }
        }

        /// <summary>
        /// The fields KScript.Data adds to a model: its key (id, unless it declares its own), created_at and updated_at with
        /// timestamps, and deleted_at with soft_deletes.
        /// </summary>
        private void FillModelFields(MarkupElement e, TypeShape shape)
        {
            var modelOptions = ModelOptions(e);
            shape.Table = KScript.Data.ModelInfo.TableOf(e.GetAttributeValue("table"), e.GetAttributeValue("name")?.Trim() ?? string.Empty);
            string key = KScript.Data.ModelInfo.KeyOf(modelOptions.GetValueOrDefault("key"));
            // As KScript.Data does: without a key of its own, a model has id, an int the database numbers.
            if (!shape.Fields.ContainsKey(key) && !modelOptions.ContainsKey("key"))
            {
                var fields = shape.Fields.ToList();
                shape.Fields.Clear();
                shape.Fields[key] = new FieldInfo(key, new TypeShape(KType.Number) { Declared = true }, null, "The record's key, numbered by the database.", "int") { Generated = true };
                foreach (KeyValuePair<string, FieldInfo> f in fields)
                {
                    shape.Fields[f.Key] = f.Value;
                }
            }
            if (IsYes(modelOptions.GetValueOrDefault("timestamps")))
            {
                shape.Fields["created_at"] = new FieldInfo("created_at", new TypeShape(KType.Date) { Declared = true }, null, "When the record was added.", "date");
                shape.Fields["updated_at"] = new FieldInfo("updated_at", new TypeShape(KType.Date) { Declared = true }, null, "When the record was last saved.", "date");
            }
            if (IsYes(modelOptions.GetValueOrDefault("soft_deletes")))
            {
                shape.Fields["deleted_at"] = new FieldInfo("deleted_at", new TypeShape(KType.Date) { Declared = true }, null, "When the record was deleted, or null.", "date?");
            }
        }

        /// <summary>
        /// What a model's relations add: a belongs-to relation's column (author_id), a list relation's count field
        /// for ->with_count() (posts_count), and a method for each relation that is a query of it (->posts()).
        /// </summary>
        private void FillRelations(MarkupElement e, TypeShape shape)
        {
            foreach ((string name, MarkupElement target, bool list, bool belongsTo) in ModelRelations(e).ToList())
            {
                // A model from another file has no shape here, so its queries' records aren't known.
                result.DeclaredTypes.TryGetValue(target, out TypeShape targetShape);
                string targetName = target.GetAttributeValue("name")?.Trim();
                if (belongsTo)
                {
                    string key = KScript.Data.ModelInfo.KeyOf(ModelOptions(target).GetValueOrDefault("key"));
                    string column = KScript.Data.Relation.ForeignKeyName(name, key);
                    if (!shape.Fields.ContainsKey(column))
                    {
                        // The key's type: the field the target declares for it (Guest's id: uuid), else a numbered id.
                        TypeShape keyShape = ModelFieldTypes(target).Where(f => f.Name == key).Select(f => TypeNamed(f.Type, 0)).FirstOrDefault()
                            ?? (key == "id" ? new TypeShape(KType.Number) { Declared = true } : TypeShape.Unknown);
                        shape.Fields[column] = new FieldInfo(column, keyShape, null, $"The {key} of the {name} (a {targetName}).");
                    }
                }
                if (list && !shape.Fields.ContainsKey(name + "_count"))
                {
                    shape.Fields[name + "_count"] = new FieldInfo(name + "_count", new TypeShape(KType.Number) { Declared = true }, null, $"How many {name} there are, on records read with ->with_count({name}).") { Generated = true };
                }
                shape.Methods[name] = new Symbol
                {
                    Name = name,
                    Kind = SymbolKind.Function,
                    DeclaringElement = e,
                    Description = $"The {name} relation as a query of {targetName} records, to filter, count or add to: ->{name}()->where(...), ->{name}()->create(...)"
                        + (list ? $", ->{name}()->attach(...) for a many to many relation." : "."),
                    ReturnShape = new TypeShape(KType.Query) { Name = targetName, Instance = targetShape },
                };
            }
        }

        /// <summary>The fields of a type: from its sample file, then its fields attribute, then its &lt;field&gt; elements.</summary>
        private void FillFields(MarkupElement e, TypeShape shape)
        {
            string sample = e.GetAttributeValue("path")?.Trim();
            if (!string.IsNullOrEmpty(sample) && result.JsonFileShape(sample) is TypeShape json)
            {
                TypeShape map = json.Type == KType.List ? json.Element : json;
                foreach (FieldInfo f in map?.Fields.Values ?? Enumerable.Empty<FieldInfo>())
                {
                    shape.Fields[FieldName(f.Name)] = new FieldInfo(FieldName(f.Name), f.Shape, null, "From the sample file.");
                }
            }

            MarkupAttribute fields = e.GetAttribute("fields");
            if (fields?.Value != null)
            {
                foreach ((string name, string type, TextSpan span, bool optional) in InlineFields(fields.Value))
                {
                    shape.Fields[name] = new FieldInfo(name, TypeNamed(type, span.Start) ?? TypeShape.Unknown, span, optional ? "Optional." : null, type, optional) { Required = !optional, MayBeNull = optional };
                }
            }

            foreach (MarkupElement field in TypeBody.Fields(e))
            {
                MarkupAttribute nameAttr = field.GetAttribute("name");
                string name = nameAttr?.ValueText?.Trim().TrimEnd('?').TrimEnd();
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }
                string type = field.GetAttributeValue("type");
                string from = field.GetAttributeValue("from")?.Trim();
                string description = field.GetAttributeValue("description");
                string detail = from != null ? $"Read from {from}." : field.GetAttribute("value") != null ? "Worked out from the other fields." : null;
                description = description != null && detail != null ? description + " " + detail : description ?? detail;
                bool optional = nameAttr.ValueText.TrimEnd().EndsWith('?') || IsYes(field.GetAttributeValue("optional")) || field.GetAttribute("default") != null;
                bool own = field.GetAttribute("value") == null && !TypeBody.IsInput(field);
                TypeShape fieldShape = type != null ? TypeNamed(type, field.Span.Start) ?? TypeShape.Unknown
                    : field.GetAttribute("default") is { Value: not null } written ? ValueShape(written.ValueText) : TypeShape.Unknown;
                shape.Fields[name] = new FieldInfo(name, fieldShape, TrimmedSpan(nameAttr.Value), description, type, optional)
                {
                    OwnState = own,
                    PrivateTo = TypeBody.IsPrivate(field) ? field.Parent?.GetAttributeValue("name")?.Trim() : null,
                    Required = !optional && field.GetAttribute("value") == null && (type == null || !type.TrimEnd().EndsWith('?')),
                    MayBeNull = field.GetAttribute("default") == null && field.GetAttribute("value") == null
                        && (nameAttr.ValueText.TrimEnd().EndsWith('?') || IsYes(field.GetAttributeValue("optional")) || type?.TrimEnd().EndsWith('?') == true),
                };
            }
        }

        /// <summary>
        /// The type of a field written with a value and no type (<c>layout: ```text ... ```</c>, <c>symbols: { '#': '#' }</c>):
        /// the value's own, read from how it's written.
        /// </summary>
        private static TypeShape ValueShape(string value) => ExpressionParser.ParseExpression(value) is { Success: true, Root: ExprNode root } ? LiteralShape(root) : TypeShape.Unknown;

        private static TypeShape LiteralShape(ExprNode node)
        {
            switch (node)
            {
                case LiteralNode lit:
                    return new TypeShape(lit.Kind == LiteralKind.String ? StringBlock.ValueType(lit.FenceTag) : LiteralKinds.TypeName(lit.Kind));
                case ListNode list:
                    return new TypeShape(KType.List) { Element = list.Items.Count > 0 ? LiteralShape(list.Items[0]) : null };
                case MapNode map:
                {
                    var shape = new TypeShape(KType.Map);
                    foreach (MapEntryNode entry in map.Entries) shape.Fields.TryAdd(entry.Key, new FieldInfo(entry.Key, LiteralShape(entry.Value), default));
                    return shape;
                }
                default:
                    return TypeShape.Unknown;
            }
        }

        /// <summary>A JSON key as the field name the runtime gives it: 'avatar-url' is avatar_url.</summary>
        private static string FieldName(string key)
        {
            string name = new string(key.Select(c => Lexer.IsIdentChar(c) ? c : '_').ToArray());
            return name.Length > 0 && !Lexer.IsIdentStart(name[0]) ? "_" + name : name;
        }

        /// <summary>The name, type, source span and optionality of each field in <c>fields="login: string, id?: int = 0"</c>.</summary>
        private static IEnumerable<(string Name, string Type, TextSpan Span, bool Optional)> InlineFields(DecodedText value)
        {
            foreach ((string part, int start) in SplitTopLevel(value.Value))
            {
                string head = part;
                int eq = part.IndexOf('=');
                if (eq >= 0)
                {
                    head = part.Substring(0, eq);
                }
                int colon = head.IndexOf(':');
                string namePart = colon >= 0 ? head.Substring(0, colon) : head;
                string type = colon >= 0 ? head.Substring(colon + 1).Trim() : null;
                string name = namePart.Trim();
                bool optional = name.EndsWith("?", StringComparison.Ordinal);
                name = name.TrimEnd('?').TrimEnd();
                int at = start + (namePart.Length - namePart.TrimStart().Length);
                if (name.Length == 0)
                {
                    continue;
                }
                yield return (name, type, value.ToSource(new TextSpan(at, name.Length)), optional || eq >= 0);
            }
        }

        /// <summary>Splits on commas outside brackets and quotes, with each part's start; blank parts are left out.</summary>
        private static IEnumerable<(string Part, int Start)> SplitTopLevel(string text) =>
            TopLevel.Parts(text, ',').Where(p => p.Text.Trim().Length > 0);

        /// <summary>Walks a &lt;type&gt;: checks its fields attribute and its children (which must be &lt;field&gt;s).</summary>
        private void AnalyzeType(MarkupElement e, ElementInfo info, Scope scope, Scope inner, bool markupMode)
        {
            // parse="..." sees the text being read, so it is analyzed below with $value and $match.
            AnalyzeAttributes(e, info, scope, skip: "parse", skipToo: KScript.Metadata.TypeFactory.Rule, skipAlso: KScript.Metadata.TypeFactory.RetiredRule);
            CheckOptionsAreInBrackets(e);
            CheckRetiredModelOptions(e);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            MarkupAttribute fields = e.GetAttribute("fields");
            if (fields?.Value != null)
            {
                foreach ((string part, int start) in SplitTopLevel(fields.Value.Value))
                {
                    CheckInlineField(part, start, fields.Value, seen);
                }
            }
            TypeShape instance = result.DeclaredTypes.TryGetValue(e, out TypeShape declared) ? declared : null;
            if (IsKScriptElementName(e, "model"))
            {
                if (instance != null)
                {
                    CheckModelOptions(e, info, instance.Name);
                }
                if (!IsModelMixin(e)) CheckDrift(e);
            }
            bool refined = instance?.RefinementBase != null;
            bool constructed = false;
            bool computedRule = false;
            foreach (MarkupElement child in e.ChildElements.SelectMany(c => c.Name == CodeParser.ConstructWord ? c.ChildElements.Where(f => f.Name == "field").Prepend(c) : new[] { c }))
            {
                if (IsKScriptElementName(child, "validate") || IsKScriptElementName(child, "normalize") || IsKScriptElementName(child, "fn") || IsKScriptElementName(child, "catch"))
                {
                    continue;
                }
                if (child.Name == KScript.Metadata.ComputedValues.Rule && child.Parent == e)
                {
                    if (!refined)
                        Report(child.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MisplacedElement, KScript.Metadata.ComputedValues.OnlyOnRefinement);
                    else if (computedRule)
                        Report(child.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.DuplicateDeclaration, KScript.Metadata.ComputedValues.OnlyOne);
                    computedRule = true;
                    continue;
                }
                if (child.Name == CodeParser.ConstructWord && IsKScriptElementName(e, "type") && !refined)
                {
                    if (constructed)
                        Report(child.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.DuplicateDeclaration, $"{e.GetAttributeValue("name")?.Trim()} has two construct blocks. Keep one.");
                    constructed = true;
                    continue;
                }
                // A component may keep the types only it uses beside its fields.
                if (ComponentScript.IsNestedDeclaration(child)) continue;
                if (ComponentScript.NestedDeclarations.Contains(child.Name) && child.Parent == e)
                {
                    Report(child.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MisplacedElement, ComponentScript.NestedOnlyInComponent(child));
                    continue;
                }
                if (!IsKScriptElementName(child, "field"))
                {
                    Report(child.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MisplacedElement, $"<type> can only hold <field>, <construct>, <validate>, <normalize>, <value>, <fn> and <catch> elements, not <{child.Name}>.");
                    continue;
                }
                if (child.Parent != e && child.GetAttribute("value") != null)
                {
                    Report(child.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MisplacedElement,
                        $"construct lists what a caller may pass, so '{child.GetAttributeValue("name")?.Trim()}' can't be worked out with =>. Declare it below construct.");
                    continue;
                }
                if (OptionWrittenAsField(e, child, instance, refined))
                {
                    continue;
                }
                if (refined)
                {
                    Report(child.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MisplacedElement,
                        $"{instance.Name} refines {RefinedRoot(e)}, so it has no fields. Use with [...] with record types to add fields.");
                    continue;
                }
                MarkupAttribute nameAttr = child.GetAttribute("name");
                string name = nameAttr?.ValueText?.Trim().TrimEnd('?').TrimEnd();
                if (!string.IsNullOrEmpty(name) && !seen.Add(name))
                {
                    Report(TrimmedSpan(nameAttr.Value), DiagnosticSeverity.Error, DiagnosticCodes.DuplicateDeclaration, $"The field '{name}' is listed twice.");
                }
            }
            bool hasMembers = seen.Count > 0 || e.GetAttribute("path") != null || e.GetAttribute("with") != null || e.GetAttribute("extends") != null
                || (IsModelElement(e) && IsModelMixin(e))
                || ((IsKScriptElementName(e, "type") || IsModelElement(e)) && e.ChildElements.Any(c => IsKScriptElementName(c, "fn")));
            if (!hasMembers)
            {
                Report(e.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MissingAttribute, CodeArguments.TypeNeedsFields(e.GetAttributeValue("name")?.Trim()));
            }
            string sample = e.GetAttributeValue("path")?.Trim();
            if (!string.IsNullOrEmpty(sample) && ResolvePath(sample) is string full && files.FileExists(full) && result.JsonFileShape(sample) == null)
            {
                Report(TrimmedSpan(e.GetAttribute("path").Value), DiagnosticSeverity.Warning, DiagnosticCodes.InvalidAttributeValue, $"'{sample}' isn't a JSON file the editor can read, so the type's fields from it aren't known.");
            }
            CheckWithNames(e);
            CheckTypeOptionKinds(e, instance);
            CheckInheritedMembers(e);
            if (IsModelElement(e)) CheckModelHooks(e);
            CheckMaskLayout(e);
            CheckMethodContract(e, instance);
            // Rules and methods see the value: $value in a refinement type, the fields (and $this) in a record type.
            // A field's default is worked out before the record exists, so the fields aren't variables there. Its scope is
            // made first, so the editor finds it (not the type's) at a default.
            foreach (MarkupElement field in e.ChildElements.SelectMany(c => c.Name == CodeParser.ConstructWord ? c.ChildElements : new[] { c }))
            {
                if (IsKScriptElementName(field, "field") && field.GetAttribute("default")?.Value is DecodedText fieldDefault)
                    fieldDefaultScopes[field] = new Scope(inner, fieldDefault.SourceSpan);
            }
            Scope typeScope = new Scope(inner, e.Span);
            if (instance != null)
            {
                if (refined && instance.CheckedShape != null)
                {
                    // A method sees the value as it reads, what value: gave; the rules (below) see the value they check.
                    DeclareImplicit(typeScope, "value", ReadShape(instance), KScript.Metadata.ComputedValues.ReadValue(ReadShape(instance).Display()), e);
                }
                else if (refined)
                {
                    DeclareImplicit(typeScope, "value", instance.RefinementBase, $"The underlying {instance.RefinementBase.Display()} value.", e);
                }
                else
                {
                    foreach (FieldInfo f in instance.Fields.Values)
                    {
                        DeclareImplicit(typeScope, f.Name, f.Shape, f.Description ?? $"The {f.Name} field.", e, f.Declaration);
                    }
                    DeclareImplicit(typeScope, "this", instance, $"The {instance.Name} itself.", e);
                }
            }
            if (refined && e.GetAttribute(KScript.Metadata.TypeFactory.Rule) is { Value: not null } factory)
            {
                // factory: ... reads the value as $value; factory(label) => ... as its parameter (see NormalizerInput).
                var factoryScope = new Scope(inner, TrimmedSpan(factory.Value));
                DeclareImplicit(factoryScope, "value", instance.RefinementBase, $"The {instance.RefinementBase.Display()} value, which has passed {instance.Name}'s rules.", e);
                AnalyzeExpressionRegion(factory.Value, RegionKind.Expression, factoryScope, e, factory);
            }
            CheckFactory(e, instance);
            if (e.GetAttribute("parse") is { Value: not null } parse)
            {
                var parseScope = new Scope(inner, TrimmedSpan(parse.Value));
                DeclareImplicit(parseScope, "value", new TypeShape(KType.String), "The text being read.", e);
                DeclareImplicit(parseScope, "match", new TypeShape(KType.Map), "The pattern's match: { text, index, groups, captures }.", e);
                AnalyzeExpressionRegion(parse.Value, RegionKind.Expression, parseScope, e, parse);
            }
            // Nested declarations stand beside the component, so they don't see its fields. Each can move to its own file.
            foreach (MarkupElement nested in e.ChildElements.Where(ComponentScript.IsNestedDeclaration))
            {
                if (result.Path == null || !IsCode || nested.GetAttribute("name")?.Value == null || MoveTarget(nested, result.Path) is not string target || files.FileExists(target)) continue;
                string name = nested.GetAttributeValue("name").Trim();
                QuickFix move = DeclarationMove.Fix($"Move {name} to {ProjectRelative(target)}", result.Path, result.Source, result.Markup, nested, target, sourceIsCurrent: true);
                if (move != null) result.Actions.Add(new CodeAction(TrimmedSpan(nested.GetAttribute("name").Value), move));
            }
            WalkChildren(e.Children.Where(c => c is MarkupElement m && ComponentScript.IsNestedDeclaration(m)).ToList(), inner, markupMode);
            WalkChildren(e.Children.Where(c => !(c is MarkupElement m && (ComponentScript.IsNestedDeclaration(m) || RefinementRule(m, refined)))).ToList(), typeScope, markupMode);
            // validate:, normalize: and value: check the base type's value, $value; validate: and value: also see the value
            // as the type ($this, so .group(1) and the type's methods work), as they run.
            foreach (MarkupElement rule in e.ChildElements.Where(c => RefinementRule(c, refined)))
            {
                Scope ruleScope = new Scope(typeScope, rule.Span);
                TypeShape checkedShape = instance.CheckedShape ?? instance.RefinementBase;
                DeclareImplicit(ruleScope, "value", checkedShape, rule.Name == KScript.Metadata.ComputedValues.Rule || instance.CheckedShape != null
                    ? KScript.Metadata.ComputedValues.CheckedValue(checkedShape.Display()) : $"The underlying {checkedShape.Display()} value.", e);
                // normalize: runs before the pattern has matched, so it has no value of the type yet.
                if (rule.Name != "normalize") DeclareImplicit(ruleScope, "this", instance, $"The {instance.Name} being checked.", e);
                WalkChildren(new List<MarkupNode> { rule }, ruleScope, markupMode);
            }
            if (e.ChildElements.Any(c => c.Name == "catch"))
            {
                // A type handler can supply the result of any call to one of these methods.
                // Infer its return expressions in their own scope after the handler has been walked.
                var fallbacks = result.Regions.Where(r => r.Element?.Name == "return" && r.Attribute?.Name == "value"
                    && r.Parse?.Root != null && r.Element.Ancestors().FirstOrDefault(a => a.Name is "fn" or "type" or "model") == e)
                    .Select(r => Infer(r.Parse.Root, r)).ToList();
                if (fallbacks.Count > 0)
                    foreach (var method in e.ChildElements.Where(c => c.Name == "fn")) RecordReturnShape(method, fallbacks);
            }
        }

        /// <summary>
        /// The options of a type that don't suit its kind, from the one table the runtime reads (<see cref="TypeOptions"/>):
        /// extra or path on a type made from int, min or one_of on a type with fields. On a type made from one built-in
        /// type, its rules are checked against that base with the runtime's own checker: one_of values an int can't be,
        /// a pattern no number's text matches, a min that isn't a number.
        /// </summary>
        private void CheckTypeOptionKinds(MarkupElement e, TypeShape instance)
        {
            if (instance == null || !IsKScriptElementName(e, "type")) return;
            string name = instance.Name;
            if (instance.RefinementBase != null)
            {
                string made = WithNames(e).FirstOrDefault() ?? RefinedRoot(e);
                foreach (string option in TypeOptions.RecordOnly)
                {
                    if (e.GetAttribute(option) is MarkupAttribute attr)
                        Report(OptionSpan(attr), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, TypeOptions.NotOnRefinement(option, name, made));
                }
                string root = RefinedRoot(e);
                if (root == null) return;
                foreach (KScript.Runtime.RuleProblem problem in KScript.Runtime.TypeRules.DeclarationProblems(rule => e.GetAttribute(rule)?.ValueText, root, name))
                {
                    MarkupAttribute attr = e.GetAttribute(problem.Rule);
                    Report(attr != null ? OptionSpan(attr) : e.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, problem.Message);
                }
                return;
            }
            foreach (string rule in TypeOptions.RefinementOnly)
            {
                if (e.GetAttribute(rule) is MarkupAttribute attr)
                    Report(OptionSpan(attr), DiagnosticSeverity.Error, DiagnosticCodes.MisplacedElement, TypeOptions.NotOnRecord(rule, name));
            }
        }

        /// <summary>Where to mark an option: its value, or its name when it has none.</summary>
        private TextSpan OptionSpan(MarkupAttribute attr) =>
            attr.Value != null && attr.Value.Value.Trim().Length > 0 ? TrimmedSpan(attr.Value) : attr.NameSpan;

        /// <summary>
        /// <c>extra: error</c> as a line of a type's block, where it reads as a field named extra of a type 'error'. It
        /// is the type's option, written in brackets after the name; a type made from int has no keys for it at all.
        /// </summary>
        private bool OptionWrittenAsField(MarkupElement type, MarkupElement field, TypeShape instance, bool refined)
        {
            if (instance == null || field.Parent != type || !IsKScriptElementName(field, "field") || !IsKScriptElementName(type, "type")) return false;
            string option = field.GetAttributeValue("name")?.Trim();
            if (option is not ("extra" or "path")) return false;
            // extra: error reads as a field of type error; extra: 'error' as a field whose value is 'error'.
            string written = (field.GetAttributeValue("type") ?? field.GetAttributeValue("default"))?.Trim();
            if (string.IsNullOrEmpty(written)) return false;
            bool quoted = written.Length >= 2 && written[0] is '\'' or '"' && written[^1] == written[0];
            string value = quoted ? written.Substring(1, written.Length - 2) : written;
            bool optionValue = quoted || option == "extra" && value is "drop" or "keep" or "error";
            if (!optionValue) return false;
            optionWrittenAsField.Add(field);
            if (refined)
            {
                Report(field.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MisplacedElement,
                    TypeOptions.NotOnRefinement(option, instance.Name, WithNames(type).FirstOrDefault() ?? RefinedRoot(type)));
                return true;
            }
            string shown = option == "path" ? "\"" + value + "\"" : value;
            QuickFix fix = null;
            if (type.GetAttribute("name")?.Value is DecodedText typeName && !type.Attributes.Any(a => a.Name != "name" && a.Name != "description" && a.Span.Start < type.ContentSpan.Start && a.NameSpan.Length > 0))
            {
                string text = result.Source.Text;
                int lineStart = field.Span.Start;
                while (lineStart > 0 && text[lineStart - 1] is ' ' or '\t') lineStart--;
                int lineEnd = field.Span.End;
                while (lineEnd < text.Length && text[lineEnd] is ' ' or '\t' or ';') lineEnd++;
                if (lineEnd < text.Length && text[lineEnd] == '\n') lineEnd++;
                fix = new QuickFix($"Move to type {instance.Name}({option}: {shown})",
                    new TextChange(new TextSpan(TrimmedSpan(typeName).End, 0), $"({option}: {shown})"),
                    new TextChange(TextSpan.FromBounds(lineStart, lineEnd), string.Empty));
            }
            Report(field.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MisplacedElement, TypeOptions.WrittenAsField(option, instance.Name, shown),
                fix != null ? new[] { fix } : null);
            return true;
        }

        /// <summary>Lines such as <c>extra: error</c> already reported as a type option: not checked again as fields.</summary>
        private readonly HashSet<MarkupElement> optionWrittenAsField = new HashSet<MarkupElement>();

        private void CheckMethodContract(MarkupElement type, TypeShape shape)
        {
            if (type.GetAttribute("extends") is not { Value: not null } attr || shape == null) return;
            string contract = attr.ValueText.Trim();
            if (contract.Length == 0) return;
            TextSpan span = TrimmedSpan(attr.Value);
            if (shape.RefinementBase != null)
            {
                // CheckTypeOptionKinds says extends is for types with fields.
                return;
            }
            if (contract == MaskContract.Contract)
            {
                // A mask needs its picture; CheckMaskLayout checks what's in it.
                if (!shape.Fields.ContainsKey(MaskContract.Layout))
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.MissingAttribute, MaskContract.Needs(shape.Name));
                return;
            }
            IEnumerable<KScript.Runtime.MethodSignature> signatures;
            if (contract == ComponentScript.Contract)
                signatures = KScript.Runtime.MethodSignature.Component;
            else if (result.RootScope.Lookup(contract, type.Span.Start) is Symbol symbol && symbol.Shape.Instance?.Signatures is { Count: > 0 } declared)
            {
                result.References.Add(new SymbolReference(symbol, span, false, false));
                if (symbol.SourcePath == null && symbol.DeclarationSpan.Start > type.Span.Start)
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"Declare {contract} before {shape.Name}.");
                signatures = declared.Values;
            }
            else if (result.RootScope.Lookup(contract, type.Span.Start) == null)
            {
                // extends Mas: a name nothing declares, most often a contract half typed.
                IEnumerable<string> contracts = new[] { MaskContract.Contract, ComponentScript.Contract }
                    .Concat(result.RootScope.VisibleAt(type.Span.Start).Where(s => s.Shape.Instance?.Signatures.Count > 0).Select(s => s.Name));
                string close = Spelling.Closest(contract, contracts);
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"Unknown type '{contract}'." + (close != null ? $" Did you mean {close}?" : $" Declare it before {shape.Name} or import its file."),
                    close == null ? null : new[] { new QuickFix($"Change to {close}", new TextChange(span, close)) });
                return;
            }
            else
            {
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"'{contract}' does not declare method signatures.");
                return;
            }
            foreach (var signature in signatures)
            {
                shape.Methods.TryGetValue(signature.Name, out Symbol method);
                MarkupElement implementation = method?.DeclaringElement;
                if (contract == ComponentScript.Contract && signature == KScript.Runtime.MethodSignature.Render)
                {
                    // A component has one render for each place it is drawn; any of them makes it a component.
                    if (!CheckRenders(type, shape.Name, out implementation)) continue;
                }
                if (signature.Problem(implementation) is string problem)
                    Report(implementation?.NameSpan ?? span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                        $"{shape.Name} must {problem} to extend {contract}.");
            }
        }

        /// <summary>
        /// Checks a component's render methods: each shows or names where it draws, and no two draw the same place.
        /// Gives the page's render, and false when the component only draws elsewhere, so it needs none for a page.
        /// </summary>
        private bool CheckRenders(MarkupElement type, string name, out MarkupElement page)
        {
            page = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (MarkupElement render in type.ChildElements.Where(ComponentScript.IsRender))
            {
                string surface = ComponentScript.SurfaceOf(render, element => catalog.GetElement(element)?.Package);
                if (surface == null)
                    Report(render.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, ComponentScript.NameTheSurface(name));
                else if (!seen.Add(surface))
                    Report(render.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.DuplicateDeclaration, ComponentScript.TwoRenders(name, surface));
                else if (surface == ComponentScript.Page)
                    page = render;
            }
            return page != null || !type.ChildElements.Any(ComponentScript.IsRender);
        }

        private void DeclareImplicit(Scope scope, string name, TypeShape shape, string description, MarkupElement e, TextSpan? declaration = null)
        {
            // Only fields pass a declaration: the line in the type that names them.
            Symbol symbol = new Symbol { Name = name, Kind = SymbolKind.Parameter, Shape = shape, Description = description, DeclaringElement = e, DeclarationSpan = declaration ?? default, IsField = declaration != null };
            result.Symbols.Add(symbol);
            scope.Declare(symbol, e.Span.Start);
        }

        /// <summary>with="User, Auditable": each name a type; one built-in type at most, and then alone.</summary>
        private void CheckWithNames(MarkupElement e)
        {
            MarkupAttribute with = e.GetAttribute("with");
            if (with?.Value == null)
            {
                return;
            }
            if (IsModelElement(e))
            {
                CheckModelBases(e, with);
                return;
            }
            List<string> names = WithNames(e);
            TextSpan span = TrimmedSpan(with.Value);
            if (names.Count == 0)
            {
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, "Name the types to build on: with [User, Auditable], or with [int] for a refinement type.");
                return;
            }
            foreach (string n in names)
            {
                CheckMoneyRates(n, span);
                string baseType = TypeText.WithoutOptional(TypeInference.WithoutTypeArguments(n));
                bool list = TypeText.IsList(baseType);
                string bare = list ? TypeText.Bare(baseType) : baseType;
                if ((list || IsBuiltInTypeName(bare) || IsEnumName(bare)) && names.Count > 1)
                {
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"A type built on {baseType} refines it, so {baseType} must be the only type in with [...].");
                }
                if (IsBuiltInTypeName(bare)) continue;
                if (TypeElementNamed(bare) == null && !IsEnumName(bare))
                {
                    int at = with.Value.Value.IndexOf(n, StringComparison.Ordinal);
                    TextSpan nameSpan = at >= 0 ? with.Value.ToSource(new TextSpan(at, n.Length)) : span;
                    Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                        $"Unknown type '{bare}'. Build on a <type> declared in this file or a built-in type such as string, int or email.",
                        SuggestFix(nameSpan, bare, TypeNames().Concat(BuiltInTypes).Concat(SemanticTypeNames), x => x));
                    continue;
                }
                Symbol symbol = result.Symbols.FirstOrDefault(s => s.Shape?.Type == KType.Type && s.Name == bare);
                if (symbol != null)
                {
                    int at = with.Value.Value.IndexOf(n, StringComparison.Ordinal);
                    if (at >= 0)
                    {
                        result.References.Add(new SymbolReference(symbol, with.Value.ToSource(new TextSpan(at, bare.Length)), false, false));
                    }
                }
            }
        }

        private void CheckInlineField(string part, int start, DecodedText value, HashSet<string> seen)
        {
            string head = part;
            int eq = part.IndexOf('=');
            if (eq >= 0)
            {
                head = part.Substring(0, eq);
                ParseResult parsed = ExpressionParser.ParseExpression(part.Substring(eq + 1));
                if (!parsed.Success)
                {
                    Report(value.ToSource(new TextSpan(start, part.Length)), DiagnosticSeverity.Error, DiagnosticCodes.ExpressionSyntax,
                        $"The default of '{head.Trim()}' isn't a valid expression: {parsed.Errors[0].Words}");
                }
            }
            int colon = head.IndexOf(':');
            string namePart = colon >= 0 ? head.Substring(0, colon) : head;
            string name = namePart.Trim().TrimEnd('?').TrimEnd();
            int at = start + (namePart.Length - namePart.TrimStart().Length);
            TextSpan nameSpan = value.ToSource(new TextSpan(at, Math.Max(name.Length, 1)));
            if (name.Length == 0 || !Lexer.IsIdentStart(name[0]) || !name.All(Lexer.IsIdentChar))
            {
                Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"'{part.Trim()}' isn't a field. Write name, name: type or name?: type.");
                return;
            }
            if (!seen.Add(name))
            {
                Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.DuplicateDeclaration, $"The field '{name}' is listed twice.");
            }
            if (colon >= 0)
            {
                string type = head.Substring(colon + 1);
                int typeStart = start + colon + 1 + (type.Length - type.TrimStart().Length);
                CheckTypeText(type.Trim(), value.ToSource(new TextSpan(typeStart, Math.Max(type.Trim().Length, 1))), value.ToSource(typeStart));
                string written = namePart.Trim();
                CheckOptionalIsOnName(written, value.ToSource(new TextSpan(at, written.Length)), type.Trim(), value.ToSource(new TextSpan(typeStart, type.Trim().Length)));
            }
        }

        /// <summary>
        /// A &lt;field&gt; inside a &lt;type&gt;. Its value="..." is worked out from the other fields, so they are in scope
        /// there as variables; default="..." is not.
        /// </summary>
        /// <summary>The scope of each field default, beside (not inside) its type's, so the fields aren't seen there.</summary>
        private readonly Dictionary<MarkupElement, Scope> fieldDefaultScopes = new Dictionary<MarkupElement, Scope>();

        private void AnalyzeField(MarkupElement e, ElementInfo info, Scope scope)
        {
            if (optionWrittenAsField.Contains(e)) return;
            // default="..." is a value of the field's type: raw words (yellow for an enum) are read as the type, and a
            // literal that can't be the type (an enum word it doesn't have) is an error at the default.
            MarkupAttribute fieldDefault = e.GetAttribute("default");
            if (fieldDefault?.Value != null)
            {
                Scope defaultScope = fieldDefaultScopes.TryGetValue(e, out Scope own) ? own : scope;
                if (!CheckTypedValue(fieldDefault.Value, e.GetAttributeValue("type")?.Trim(), defaultScope, e.Span.Start) && info.GetAttribute("default") is AttributeInfo defaultInfo)
                    AnalyzeAttribute(e, fieldDefault, defaultInfo, defaultScope);
            }
            AnalyzeAttributes(e, info, scope, skip: "value", skipToo: "default");
            MarkupAttribute name = e.GetAttribute("name");
            if (name?.Value != null)
            {
                string n = name.ValueText.Trim().TrimEnd('?').TrimEnd();
                if (n.Length == 0 || !Lexer.IsIdentStart(n[0]) || !n.All(Lexer.IsIdentChar))
                {
                    Report(TrimmedSpan(name.Value), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                        $"'{n}' can't be a field name: use letters, digits and _, starting with a letter. To read a key like '{n}', use from=\"{n}\".");
                }
                else if (e.GetAttribute("type")?.Value is DecodedText fieldType && fieldType.Value.Trim().Length > 0)
                {
                    CheckOptionalIsOnName(name.ValueText.Trim(), TrimmedSpan(name.Value), fieldType.Value.Trim(), TrimmedSpan(fieldType));
                }
            }
            MarkupAttribute from = e.GetAttribute("from");
            if (from?.Value != null && !IsFieldPath(from.ValueText))
            {
                Report(TrimmedSpan(from.Value), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                    $"'{from.ValueText.Trim()}' isn't a path. Write keys joined by dots, with [0] for a list item: owner.login, items[0].name.");
            }
            MarkupAttribute value = e.GetAttribute("value");
            if (value?.Value == null)
            {
                return;
            }
            if (from != null || e.GetAttribute("default") != null)
            {
                Report(value.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttribute, "A field with a value is worked out from the others, so it can't also have from or default.");
            }

            Scope fieldScope = new Scope(scope, e.Span);
            TypeShape record = result.DeclaredTypes.TryGetValue(e.Parent as MarkupElement ?? e, out TypeShape t) ? t : null;
            foreach (FieldInfo f in record?.Fields.Values ?? Enumerable.Empty<FieldInfo>())
            {
                Symbol symbol = new Symbol { Name = f.Name, Kind = SymbolKind.Parameter, Shape = f.Shape, Description = f.Description ?? $"The {f.Name} field.", DeclaringElement = e, DeclarationSpan = f.Declaration ?? default, IsField = true };
                result.Symbols.Add(symbol);
                fieldScope.Declare(symbol, e.Span.Start);
            }
            ExpressionRegion region = AnalyzeExpressionRegion(value.Value, RegionKind.Expression, fieldScope, e, value);
            string n2 = name?.ValueText?.Trim().TrimEnd('?').TrimEnd();
            if (record != null && n2 != null && record.Fields.TryGetValue(n2, out FieldInfo computed) && computed.Shape.IsVague && region?.Parse?.Root != null)
            {
                record.Fields[n2] = new FieldInfo(computed.Name, Infer(region.Parse.Root, region), computed.Declaration, computed.Description);
            }
        }

        private static bool IsFieldPath(string text)
        {
            string s = text.Trim();
            if (s.Length == 0 || s[0] == '.' || s[0] == '[' || s.EndsWith(".", StringComparison.Ordinal) || s.Contains("..", StringComparison.Ordinal))
            {
                return false;
            }
            int i = 0;
            while (i < s.Length)
            {
                int open = s.IndexOf('[', i);
                if (open < 0)
                {
                    return s.IndexOf(']', i) < 0;
                }
                int close = s.IndexOf(']', open);
                if (close < 0 || !int.TryParse(s.AsSpan(open + 1, close - open - 1), out int index) || index < 0)
                {
                    return false;
                }
                i = close + 1;
                if (i < s.Length && s[i] != '.' && s[i] != '[')
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>A type="..." attribute (on let, const, set, field): the type must be one KScript knows.</summary>
        private void CheckTypeAttribute(MarkupAttribute attr)
        {
            string text = attr.ValueText.Trim();
            CheckTypeText(text, TrimmedSpan(attr.Value), attr.Value.ToSource(0));
        }

        private bool CheckTypeText(string text, TextSpan span, int offset, Scope scope = null)
        {
            // set(of: string) is checked by its item type: set(of: Strnig) names the typo.
            if (TypeText.SetItem(text) is string setItem) return CheckTypeText(setItem, span, offset, scope);
            CheckMoneyRates(text, span);
            CheckTypeArguments(text, span);
            string name = TypeBase(text);
            if (KScript.Runtime.DerivedTypes.IsDerivedName(name))
            {
                ReferenceDerivedType(text, span);
                return CheckDerivedType(text, span);
            }
            if (name.Length == 0 || !Lexer.IsIdentStart(name[0]) || !name.All(Lexer.IsIdentChar))
            {
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"'{text}' isn't a type. Write a name such as string, int or Repo, with [] for a list and ? to allow null.");
                return false;
            }
            if (scope == null)
            {
                ReferenceTypeName(text, span);
            }
            else if (scope.Lookup(name, offset) is Symbol symbol && IsTypeSymbol(symbol))
            {
                result.References.Add(new SymbolReference(symbol, text.StartsWith(name, StringComparison.Ordinal) ? new TextSpan(span.Start, name.Length) : span, false, false));
            }
            if (TypeNamed(text, offset) == null)
            {
                IEnumerable<string> known = BuiltInTypes.Concat(SemanticTypeNames).Concat(TypeNames());
                if (NestedElsewhere(name) is { Length: > 0 } nested)
                {
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"Unknown type '{name}'.{nested}", NestedElsewhereFix(name));
                    return false;
                }
                // A near miss names the type it meant; otherwise say how to declare or import one, not every type there is.
                string close = Spelling.Closest(name, known);
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                    Wording.Of($"Unknown type '{name}'.") + (DeclaredElsewhere(name) ?? (close != null ? $" Did you mean {close}?"
                        : Wording.Of($" Declare it with <type name=\"{name}\" fields=\"...\" /> or <enum name=\"{name}\" values=\"...\" />, or import the file that declares it."))),
                    ImportTypeFixes(name, span).Concat(SuggestFix(span, name, known, n => n) ?? Array.Empty<QuickFix>()).ToList());
                return false;
            }
            return true;
        }

        /// <summary>The names of the &lt;type&gt;s and &lt;enum&gt;s visible from the root of the document.</summary>
        private IEnumerable<string> TypeNames() =>
            result.Symbols.Where(s => s.EnumValues != null || s.Shape.Type == KType.Type).Select(s => s.Name).Concat(DeclaredEnums()).Distinct();

        private TypeShape TypeNamed(string text, int offset) => (types ??= new TypeInference(catalog, result)).TypeNamed(text, offset);

        /// <summary>
        /// Gives each field this file declares a symbol, with its declaration as the first reference, so that uses of
        /// the field (here and in files that import the type) can refer to it.
        /// </summary>
        private void DeclareFieldSymbols()
        {
            foreach (KeyValuePair<MarkupElement, TypeShape> type in result.DeclaredTypes)
            {
                foreach (FieldInfo field in type.Value.Fields.Values)
                {
                    // An inherited field keeps its own symbol; one declared in this type's block gets one here.
                    if (field.Symbol != null || field.Declaration is not TextSpan declared || !type.Key.Span.Contains(declared.Start)) continue;
                    field.Symbol = new Symbol
                    {
                        Name = field.Name,
                        Kind = SymbolKind.Field,
                        DeclarationSpan = declared,
                        DeclaringElement = type.Key,
                        Description = field.Description,
                        Shape = field.Shape,
                        FieldOf = type.Value.Name,
                        MethodLocation = result.Path == null ? null : new ExternalLocation(result.Path, source.GetPosition(declared.Start), source.GetPosition(declared.End)),
                    };
                    result.References.Add(new SymbolReference(field.Symbol, declared, true, true));
                }
            }
        }

        /// <summary>A use of a field: <c>$post.title</c>, <c>where(title: ...)</c>, <c>order_by(title)</c>.</summary>
        private void ReferenceField(FieldInfo field, TextSpan span, bool write = false)
        {
            if (field?.Symbol != null && span.Length > 0) result.References.Add(new SymbolReference(field.Symbol, span, false, write));
        }

        /// <summary>A field a record's type doesn't have: <c>$repo.stras</c>.</summary>
        private void CheckRecordField(TypeShape target, MemberNode member, ExpressionRegion region)
        {
            if (target.Type != KType.Map || target.Name == null || !target.Closed || member.Name.Length == 0 || target.Fields.ContainsKey(member.Name))
            {
                return;
            }
            TextSpan span = region.Source.ToSource(member.NameSpan);
            string close = Spelling.Closest(member.Name, target.Fields.Keys);
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UnknownField,
                $"{target.Name} has no field '{member.Name}'." + (close != null ? $" Did you mean {close}?" : $" Its fields are: {string.Join(", ", target.Fields.Keys)}."),
                SuggestFix(span, member.Name, target.Fields.Keys, n => n));
        }
    }
}

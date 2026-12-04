using KScript.Language.Catalog;
using KScript.Syntax.Markup;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        private void AnalyzeFor(MarkupElement e, Scope outer, Scope body)
        {
            ElementInfo info = catalog.GetElement("for");
            TypeShape itemShape = TypeShape.Unknown;
            TypeShape collection = TypeShape.Unknown;

            MarkupAttribute inAttr = e.GetAttribute("in");
            if (inAttr?.Value != null)
            {
                ExpressionRegion region = AnalyzeExpressionRegion(inAttr.Value, RegionKind.Expression, outer, e, inAttr);
                if (region.Parse.Root != null)
                {
                    collection = Infer(region.Parse.Root, region);
                    itemShape = collection.Type is KType.List or KType.Set ? collection.Element ?? TypeShape.Unknown : TypeInference.NativeItems(collection) ?? TypeShape.Unknown;
                    // A native type that can't be walked stops the loop when it runs, so say so first.
                    if (KScript.Metadata.NativeTypes.Get(collection.Type) is { Iterates: null } native)
                    {
                        Report(region.Source.ToSource(region.Parse.Root.Span), DiagnosticSeverity.Warning, DiagnosticCodes.TypeMismatch,
                            $"<for> can't loop over {native.WithArticle}: {native.Name} values can't be walked.");
                    }
                }
            }

            MarkupAttribute each = e.GetAttribute("each");
            if (each?.Value != null)
            {
                List<(string Name, TextSpan Span)> names = SplitNames(each.Value).ToList();
                if (names.Count > 2)
                {
                    Report(TrimmedSpan(each.Value), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, "each takes one name, or two (key, value) for maps.");
                }
                for (int i = 0; i < names.Count; i++)
                {
                    TypeShape shape = names.Count == 2 ? (i == 0 ? new TypeShape(collection.Type is KType.List or KType.Set ? KType.Number : KType.String) : TypeShape.Unknown) : itemShape;
                    Symbol symbol = NewVariable(names[i].Name, names[i].Span, e, SymbolKind.LoopVariable, shape);
                    body.Declare(symbol, e.ContentSpan.Start);
                    // .name in a script loop's body reads the item (the value, in each="key, value").
                    if (i == names.Count - 1 && names.Count <= 2 && Kind == DocumentKind.Script) loopItems[e] = (e.ContentSpan, symbol);
                }
            }

            DeclareFromAttribute(e, "at", body, e.ContentSpan.Start, SymbolKind.LoopVariable, new TypeShape(KType.Number));
            if (body == outer) return;

            var loop = new TypeShape(KType.Map);
            loop.Fields["index"] = new FieldInfo("index", new TypeShape(KType.Number), null, "The zero-based index of this iteration.");
            loop.Fields["first"] = new FieldInfo("first", new TypeShape(KType.Bool), null, "Whether this is the first iteration.");
            // Script loops know the sequence length. PageRenderer walks the sequence as it renders.
            if (Kind == DocumentKind.Script)
            {
                loop.Fields["last"] = new FieldInfo("last", new TypeShape(KType.Bool), null, "Whether this is the last iteration.");
                loop.Fields["count"] = new FieldInfo("count", new TypeShape(KType.Number), null, "The number of items in the loop.");
            }
            var position = new Symbol { Name = "loop", Kind = SymbolKind.LoopVariable, Shape = loop, Description = "The current loop iteration.", DeclaringElement = e };
            result.Symbols.Add(position);
            body.Declare(position, e.ContentSpan.Start);
        }

        private void AnalyzeComponentHtml(StringBlock block, DecodedText value, Scope outer)
        {
            TextSpan span = TextSpan.FromBounds(value.ToSource(block.ContentStart), value.ToSource(block.ContentEnd));
            var fragment = MarkupParser.ParsePageFragment(source, value, TextSpan.FromBounds(block.ContentStart, block.ContentEnd));
            result.ComponentMarkup.Add((span, fragment));
            result.Diagnostics.AddRange(fragment.Diagnostics);
            var scope = new Scope(outer, span);
            if (outer.Lookup("request", span.Start) == null)
                scope.Declare(BuiltIn("request", RequestContextFields()), span.Start);
            inComponentHtml = true;
            try { WalkChildren(fragment.Children, scope, markupMode: true); }
            finally { inComponentHtml = false; }
        }

        /// <summary>Checks the values in the Markdown or LaTeX a component's render returns for a document.</summary>
        private void AnalyzeComponentSource(StringBlock block, MarkupAttribute attribute, Scope scope)
        {
            DecodedText text = ComponentScript.BlockText(block, attribute.Value);
            if (StringBlock.ValueType(block.Tag) != KType.Latex)
            {
                AnalyzeTemplate(text, scope, attribute.Owner, attribute, allowBare: false, TextLiterals.Maths);
                return;
            }
            char[] latex = text.Value.ToCharArray();
            foreach ((int open, int close, DecodedText value) in ComponentScript.LatexValues(text))
            {
                AnalyzeExpressionRegion(value, RegionKind.Expression, scope, attribute.Owner, attribute);
                // The value is filled in before the LaTeX is read, so its $ and braces aren't LaTeX's.
                for (int i = open + 1; i < close; i++) latex[i] = 'x';
            }
            foreach ((int start, int length, string message) in KScript.Documents.Text.LatexBlocks.Problems(new string(latex)))
                Report(TextSpan.FromBounds(text.ToSource(start), text.ToSource(start + length - 1) + 1), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, message);
        }

        private void AnalyzeFn(MarkupElement e, Scope outer, bool markupMode)
        {
            ElementInfo info = catalog.GetElement("fn");
            Scope body = new Scope(outer, e.Span);

            if (e.Parent != null && result.DeclaredTypes.TryGetValue(e.Parent, out TypeShape refined) && refined.RefinementBase != null)
                DeclareImplicit(body, "this", refined, $"The {refined.Name} this method was called on.", e);

            bool routeHandler = IsRouteHandler(e);
            if (routeHandler && outer.Lookup("request", e.Span.Start)?.Kind == SymbolKind.BuiltIn)
                body.Declare(BuiltIn("request", KScript.Http.RouteRequestFields.Matched), e.Span.Start);

            MarkupAttribute paramsAttr = e.GetAttribute("params");
            if (paramsAttr?.Value != null)
            {
                List<Symbol> declared = new List<Symbol>();
                List<FunctionParameter> parameters = ParseParameters(paramsAttr.Value, report: true);
                foreach (FunctionParameter p in parameters)
                {
                    TypeShape inferred = InferredParameterShape(p, e.Span.Start);
                    TypeShape shape = inferred ?? (routeHandler && p.Name == "request" && p.Type is null or KType.Map && !p.HasDefault
                        ? MatchedRequestParameter(p.Type != null)
                        : ParameterShape(p, e.Span.Start));
                    Symbol symbol = NewVariable(p.Name, p.Span, e, SymbolKind.Parameter, shape);
                    symbol.TypeFromCalls = inferred != null;
                    symbol.ParameterType = p.Type;
                    body.Declare(symbol, e.Span.Start);
                    declared.Add(symbol);
                }
                functionParameters[e] = declared;
                CheckParameterTypes(e, parameters, declared);
            }

            foreach (MarkupAttribute attr in e.Attributes.Where(a => a.Name != "params" && a.Name != "name"))
            {
                if (attr.Value != null && info.GetAttribute(attr.Name) is AttributeInfo ai)
                {
                    AnalyzeAttribute(e, attr, ai, body);
                }
            }

            CheckIdentifier(e.GetAttribute("name")?.Value);
            if (e.GetAttribute("optional") is { Value: not null } optional && e.GetAttribute("signature") == null)
                Report(optional.Value.SourceSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, "Only a method signature can be optional.");
            if (e.GetAttribute("returns") is { Value: not null } returns && returns.ValueText.Trim() is not (ComponentScript.Contract or ComponentScript.StyleContract))
                CheckTypeText(returns.ValueText.Trim(), TrimmedSpan(returns.Value), returns.Value.SourceSpan.Start, scope: body);

            bool hasBody = e.Children.Any(c => c is MarkupElement { Name: not "catch" } || (c is MarkupText t && !t.IsWhitespace));
            if (e.GetAttribute("value") != null && hasBody)
            {
                Report(e.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttribute, $"<fn> has both a value and a body. Use one.");
            }

            WalkChildren(e.ChildElements.Where(c => c.Name == "catch"), body, markupMode);
            WalkChildren(e.Children.Where(c => c is not MarkupElement { Name: "catch" }), new Scope(body, e.ContentSpan), markupMode);
            RecordReturnShape(e);
        }

        private void CheckCallArguments(MarkupElement e)
        {
            string name = e.GetAttributeValue("fn")?.Trim();
            Symbol fn = name != null ? result.RootScope.Lookup(name, int.MaxValue) : null;
            if (fn?.Kind != SymbolKind.Function || fn.SourcePath != null && fn.Parameters.Count == 0)
            {
                return;
            }

            MarkupAttribute args = e.GetAttribute("args");
            int count = 0;
            if (args?.Value != null && !string.IsNullOrWhiteSpace(args.ValueText))
            {
                count = ExpressionParser.ParseExpressionList(args.ValueText).Nodes.Count;
            }
            CheckFunctionArgumentCount(fn, count, args != null ? TrimmedSpan(args.Value) : TrimmedSpan(e.GetAttribute("fn").Value));
        }

        private static TypeShape ErrorShape()
        {
            TypeShape shape = BaseErrorShape();
            TypeShape problem = new TypeShape(KType.Map);
            foreach (string f in new[] { "path", "field", "message" })
            {
                problem.Fields[f] = new FieldInfo(f, new TypeShape(KType.String), null);
            }
            shape.Fields["problems"] = new FieldInfo("problems", new TypeShape(KType.List) { Element = problem }, null,
                "For a Shape error (data that doesn't fit a <type>): each problem's JSON path, field and message.");
            return shape;
        }

        private TypeShape CollectionShape(MarkupElement e)
        {
            List<MarkupElement> items = e.ChildElements.Where(c => c.Name == "item").ToList();
            bool keyed = items.Count > 0 && items.All(i => i.GetAttribute("key") != null);
            if (keyed)
            {
                TypeShape map = new TypeShape(KType.Map);
                foreach (MarkupElement item in items)
                {
                    MarkupAttribute key = item.GetAttribute("key");
                    map.Fields.TryAdd(key.ValueText, new FieldInfo(key.ValueText, TypeShape.Unknown, key.Value.SourceSpan));
                }
                return map;
            }
            return new TypeShape(KType.List);
        }
    }
}

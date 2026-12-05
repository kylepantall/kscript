using KScript.Language.Catalog;
using KScript.Syntax.Markup;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        private void AnalyzeAttributes(MarkupElement e, ElementInfo info, Scope scope, string skip = null, string skipToo = null, string skipAlso = null)
        {
            foreach (MarkupAttribute attr in e.Attributes)
            {
                if (attr.Value == null || attr.Name == skip || attr.Name == skipToo || attr.Name == skipAlso)
                {
                    continue;
                }

                AttributeInfo a = info.GetAttribute(attr.Name);
                if (a == null)
                {
                    if (info.AllowsExtraAttributes)
                    {
                        AnalyzeTemplate(attr.Value, scope, e, attr, allowBare: false);
                    }
                    continue;
                }

                AnalyzeAttribute(e, attr, a, scope);
            }
        }

        private void AnalyzeAttribute(MarkupElement e, MarkupAttribute attr, AttributeInfo a, Scope scope)
        {
            CheckArgumentForm(e, attr, a);
            // A declaration's attached doc comment is prose.
            if (attr.Name == "description" && attr.NameSpan.IsEmpty) return;
            if (attr.Name == "value" && e.Name is "fn" or "return")
            {
                var fn = e.Name == "fn" ? e : e.Ancestors().FirstOrDefault(parent => parent.Name == "fn");
                if (ComponentScript.HtmlBlock(fn, attr.Value) is { Error: null } block)
                {
                    componentHtmlOwner = fn.Parent;
                    try { AnalyzeComponentHtml(block, attr.Value, scope); }
                    finally { componentHtmlOwner = null; }
                    return;
                }
                if (ComponentScript.StyleBlock(fn, attr.Value) is { Error: null }) return;
                if (ComponentScript.SourceBlock(fn, attr.Value) is { Error: null } part)
                {
                    AnalyzeComponentSource(part, attr, scope);
                    return;
                }
            }
            switch (a.Kind)
            {
                case AttributeKind.Expression:
                    var expression = AnalyzeExpressionRegion(attr.Value, RegionKind.Expression, scope, e, attr);
                    if (a.RequiresDeclaredRecord && expression.Parse?.Root is ExprNode value)
                    {
                        TypeShape shape = Infer(value, expression);
                        if (value is MapNode || (shape.Type != KType.Any && (shape.Type != KType.Map || shape.Kind != null)))
                            Report(TrimmedSpan(attr.Value), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                                $"'{attr.Name}' requires a value of a declared record type.");
                    }
                    break;
                case AttributeKind.ExpressionList:
                    AnalyzeExpressionRegion(attr.Value, RegionKind.ExpressionList, scope, e, attr);
                    break;
                case AttributeKind.Template:
                    AnalyzeTemplate(attr.Value, scope, e, attr, allowBare: true);
                    break;
                case AttributeKind.Text when attr.ValueText.Contains('{') && !a.Literal:
                    AnalyzeTemplate(attr.Value, scope, e, attr, allowBare: false);
                    break;
                case AttributeKind.VariableReference:
                    Symbol target = ReferenceVariableByName(attr.Name == "bind" ? Slice(attr.Value, BindDirective.Read(attr.Value.Value).PathSpan) : attr.Value, scope, isWrite: true, mustBeMutable: true);
                    if (target != null && attr.Name == "bind")
                    {
                        // A bound control shows the value as well as changing it.
                        boundVariables.Add(target);
                    }
                    break;
                case AttributeKind.FunctionReference:
                    ReferenceFunctionByName(attr.Value, scope);
                    break;
                case AttributeKind.FunctionReferences:
                    if (e.Name != "import")
                    {
                        foreach ((string name, TextSpan span) in SplitNames(attr.Value))
                        {
                            // Middleware lists (KScript.Http) also take built-ins and groups, with an argument: throttle:30.
                            int colon = a.Options.Count > 0 ? name.IndexOf(':') : -1;
                            string bare = colon > 0 ? name.Substring(0, colon).TrimEnd() : name;
                            if (a.Options.Contains(bare) || (a.Options.Count > 0 && MiddlewareGroups().Contains(bare)))
                            {
                                continue;
                            }
                            TextSpan at = new TextSpan(span.Start, bare.Length);
                            if (a.Options.Count > 0 && !bare.Contains('.') && catalog.GetCommand(bare) == null
                                && scope.Lookup(bare, int.MaxValue, includeMethods: true)?.Kind != SymbolKind.Function)
                            {
                                // A middleware name that is neither a built-in, a group nor a function: most often a typo of a built-in.
                                List<string> known = a.Options.Concat(MiddlewareGroups()).Concat(result.VisibleFunctions(at.Start).Select(s => s.Name)).Distinct().ToList();
                                string close = Spelling.Closest(bare, known);
                                Report(at, DiagnosticSeverity.Error, DiagnosticCodes.UndefinedFunction,
                                    $"No middleware named '{bare}'.{(close != null ? $" Did you mean {close}?" : $" Use a built-in ({string.Join(", ", a.Options)}), a group, or a function taking ($request, $next).")}",
                                    SuggestFix(at, bare, known, n => n));
                                continue;
                            }
                            ReferenceFunction(bare, at, scope, a.FunctionSignature);
                        }
                    }
                    break;
                case AttributeKind.Path:
                    CheckPath(attr.ValueText.Trim(), TrimmedSpan(attr.Value), e.Name);
                    break;
                case AttributeKind.DeclareVariable:
                    CheckIdentifier(attr.Value);
                    break;
                case AttributeKind.TypeName:
                    CheckTypeAttribute(attr);
                    break;
                case AttributeKind.ErrorType:
                    CheckErrorTypeAttribute(e, attr, scope);
                    break;
                case AttributeKind.Statements:
                {
                    // Scoped to the attribute, so each handler on a tag has its own $event (#205).
                    Scope handlerScope = new Scope(scope, attr.Span);
                    handlerScope.Declare(EventSymbol(e, attr.Name), attr.Span.Start);
                    AnalyzeStatements(attr.Value, e, attr, handlerScope, declare: false, requireEffect: true);
                    break;
                }
            }
        }
    }
}

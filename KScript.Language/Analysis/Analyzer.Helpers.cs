using KScript.Metadata;
using KScript.Language.Catalog;
using KScript.Syntax.Markup;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        #region Regions

        private ExpressionRegion NewRegion(RegionKind kind, DecodedText text, MarkupElement element, MarkupAttribute attribute, Scope scope, ParseResult parse = null, Template template = null)
        {
            ExpressionRegion region = new ExpressionRegion
            {
                Kind = kind,
                Source = text,
                Element = element,
                Attribute = attribute,
                Scope = scope,
                Parse = parse,
                Template = template,
            };
            result.Regions.Add(region);
            return region;
        }

        private ExpressionRegion AnalyzeExpressionRegion(DecodedText text, RegionKind kind, Scope scope, MarkupElement element, MarkupAttribute attribute)
        {
            ParseResult parse;
            if (string.IsNullOrWhiteSpace(text.Value))
            {
                parse = new ParseResult(text.Value, new List<ExprNode>(), new List<SyntaxError>());
                if (kind == RegionKind.Expression)
                {
                    Report(attribute != null ? attribute.Span : element.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.ExpressionSyntax,
                        attribute != null ? $"'{attribute.Name}' needs an expression." : Wording.Of($"<{element.Name}> needs a value."));
                }
            }
            else
            {
                parse = kind == RegionKind.ExpressionList ? ExpressionParser.ParseExpressionList(text.Value) : ExpressionParser.ParseExpression(text.Value);
            }

            ExpressionRegion region = NewRegion(kind, text, element, attribute, scope, parse);
            ReportSyntaxErrors(region, parse.Errors);
            foreach (ExprNode node in parse.Nodes)
            {
                AnalyzeExpr(node, region, scope, ExprContext.Value);
                if (element?.Name == "echo" && attribute?.Name == "value") CheckFunctionIsCalled(node, region);
            }
            return region;
        }

        private void AnalyzeTemplate(DecodedText text, Scope scope, MarkupElement element, MarkupAttribute attribute, bool allowBare, TextLiterals literals = TextLiterals.None)
        {
            if (literals == TextLiterals.All) return;
            // echo 'Bye!' is text too: with nothing to fill in, it is written 'Bye!' like any other string.
            if (attribute == null && element?.Name == "echo" && IsCodeFile) CheckPlainTextQuotes(element.ContentSpan);
            if (text.Value.IndexOf('{') < 0 && (!allowBare || (text.Value.IndexOf('$') < 0 && text.Value.IndexOf('@') < 0)))
            {
                return;
            }

            Template template = TemplateParser.Parse(text.Value, allowBare, literals);
            if (!template.Expressions.Any())
            {
                return;
            }

            ExpressionRegion region = NewRegion(RegionKind.Template, text, element, attribute, scope, template: template);
            bool doubleQuoted = attribute != null ? attribute.Quote == '"'
                : element?.ContentSpan.Start is int start && start < source.Length && source.Text[start] == '"';
            foreach (TemplateSegment segment in template.Expressions)
            {
                if (doubleQuoted) CheckQuotedInterpolation(region, segment, report: true);
                ReportSyntaxErrors(region, segment.Expression.Errors);
                if (segment.Node != null)
                {
                    AnalyzeExpr(segment.Node, region, scope, ExprContext.Value);
                    if (attribute == null) CheckFunctionIsCalled(segment.Node, region);
                }
            }
        }

        private void CheckQuotedInterpolation(ExpressionRegion region, TemplateSegment segment, bool report = false)
        {
            if (result.Markup.Syntax != SourceSyntax.Code || segment.Kind != TemplateSegmentKind.Reference
                || !segment.Expression.Success) return;
            TextSpan span = region.Source.ToSource(segment.Span);
            if (!result.BareQuotedReferences.Add(span) || !report) return;
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.BareStringInterpolation,
                "Wrap an interpolated value in { } inside a double-quoted string.",
                new[] { new QuickFix("Wrap in interpolation braces", new TextChange(span, "{ " + source[span] + " }")) });
        }

        private void ReportSyntaxErrors(ExpressionRegion region, IEnumerable<SyntaxError> errors)
        {
            foreach (SyntaxError error in errors)
            {
                TextSpan span = region.Source.ToSource(error.Span);
                if (span.Length == 0)
                {
                    // Point at something visible: the character before an "expected more" error.
                    span = span.Start > region.SourceSpan.Start ? new TextSpan(span.Start - 1, 1) : new TextSpan(span.Start, Math.Min(1, source.Length - span.Start));
                }
                QuickFix[] fixes = error.RemovesText ? new[] { new QuickFix(Commas.RemoveFix, new TextChange(span, string.Empty)) }
                    // In an XML attribute the source may spell the text differently (&lt;), so the fix is only offered where it is written as parsed.
                    : error.Fix != null && span.End <= source.Length && region.Source.Value.Length >= error.Span.End
                        && source[span] == region.Source.Value.Substring(error.Span.Start, error.Span.Length)
                        ? new[] { new QuickFix(error.Fix.Title, new TextChange(span, error.Fix.Text)) } : null;
                Report(span, DiagnosticSeverity.Error, error.Code, error.Words, fixes);
            }
        }

        #endregion

        #region Names

        private Symbol NewVariable(string name, TextSpan span, MarkupElement element, SymbolKind kind, TypeShape shape)
        {
            Symbol symbol = new Symbol { Name = name, Kind = kind, DeclarationSpan = span, DeclaringElement = element, Shape = shape ?? TypeShape.Unknown };
            symbol.IsTypeDeclaration = kind == SymbolKind.Constant && element?.Name is "type" or "model" or "enum" or "error" or "job" or "event";
            result.Symbols.Add(symbol);
            result.References.Add(new SymbolReference(symbol, span, true, true));
            return symbol;
        }

        private Symbol DeclareFromAttribute(MarkupElement e, string attribute, Scope scope, int visibleFrom, SymbolKind kind, TypeShape shape)
        {
            MarkupAttribute attr = e.GetAttribute(attribute);
            if (attr?.Value == null || string.IsNullOrWhiteSpace(attr.ValueText))
            {
                return null;
            }

            if (!CheckIdentifier(attr.Value))
            {
                return null;
            }

            string name = attr.ValueText.Trim().TrimStart('$');
            TextSpan span = TrimmedSpan(attr.Value);
            if (attr.ValueText.Trim().StartsWith("$", StringComparison.Ordinal))
            {
                span = TextSpan.FromBounds(span.Start + 1, span.End);
            }

            // Re-declaring in the same scope is fine at the top of a script (<let> twice), but it is usually a mistake.
            Symbol existing = scope.Symbols.Select(s => s.Symbol).LastOrDefault(s => s.Name == name && s.Kind != SymbolKind.Function && s.Kind != SymbolKind.BuiltIn);
            if (existing != null && existing.Kind == SymbolKind.Constant)
            {
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.AssignConst, $"${name} is a constant and is already declared.");
            }

            Symbol symbol = NewVariable(name, span, e, kind, shape);
            scope.Declare(symbol, visibleFrom);
            return symbol;
        }

        private bool CheckIdentifier(DecodedText value)
        {
            if (value == null)
            {
                return false;
            }
            string name = value.Value.Trim().TrimStart('$');
            if (name.Length == 0)
            {
                Report(TrimmedSpan(value), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, "A name is needed here.");
                return false;
            }
            if (!Lexer.IsIdentStart(name[0]) || !name.All(Lexer.IsIdentChar))
            {
                Report(TrimmedSpan(value), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                    $"'{name}' isn't a valid name. Use letters, digits and _, starting with a letter.");
                return false;
            }
            if (Lexer.Keywords.Contains(name))
            {
                Report(TrimmedSpan(value), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"'{name}' is a keyword and can't be used as a name.");
                return false;
            }
            return true;
        }

        private Symbol ReferenceVariableByName(DecodedText value, Scope scope, bool isWrite, bool mustBeMutable)
        {
            if (value == null || !CheckIdentifier(value))
            {
                return null;
            }
            TextSpan span = TrimmedSpan(value);
            string name = value.Value.Trim();
            if (name.StartsWith("$", StringComparison.Ordinal))
            {
                name = name.Substring(1);
                span = TextSpan.FromBounds(span.Start + 1, span.End);
            }
            return ReferenceVariable(name, span, scope, isWrite, mustBeMutable, span.Start);
        }

        private Symbol ReferenceVariable(string name, TextSpan span, Scope scope, bool isWrite, bool mustBeMutable, int offset)
        {
            Symbol symbol = scope.Lookup(name, offset);
            if (symbol != null && symbol.Kind != SymbolKind.Function && symbol.Kind != SymbolKind.Import)
            {
                result.References.Add(new SymbolReference(symbol, span, false, isWrite));
                if (mustBeMutable && symbol.IsConst)
                {
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.AssignConst, $"${name} is const, so it can't be changed.");
                }
                else if (mustBeMutable && (symbol.Kind == SymbolKind.BuiltIn || symbol.Kind == SymbolKind.FrontMatter))
                {
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.AssignConst, $"${name} is provided by KScript and can't be changed. Declare your own with <let>.");
                }
                return symbol;
            }

            if (result.IsPartial && result.Kind != DocumentKind.Script && !isWrite)
            {
                // Layouts and components get their variables from the page that uses them: these are its props.
                if (!result.Inputs.ContainsKey(name))
                {
                    result.Inputs[name] = span;
                }
                if (!IsComponentPage) return null;

                var input = new Symbol
                {
                    Name = name, Kind = SymbolKind.Parameter, Shape = TypeShape.Unknown,
                    Description = $"Passed to this component as the {name.Replace('_', '-')} attribute.",
                };
                result.RootScope.Declare(input, 0);
                result.References.Add(new SymbolReference(input, span, false, false));
                return input;
            }

            string package = catalog.PackageOfVariable(name);
            if (!isWrite && ChecksImports && package != null && !importedPackages.Contains(package))
            {
                RequirePackage(package, span, $"${name}");
                return null;
            }

            IEnumerable<string> candidates = scope.Innermost(offset).VisibleAt(offset)
                .Where(s => s.Kind != SymbolKind.Function && s.Kind != SymbolKind.Import).Select(s => s.Name);
            string suggestion = Spelling.Closest(name, candidates);
            if (!isWrite && ImportConstantFixes(name, span) is { Count: > 0 } imports)
            {
                // Another script in the project declares it: say where, and offer the import.
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UndefinedVariable, $"${name} is not defined here." + ConstantDeclaredElsewhere(name), imports);
                return null;
            }
            string message = isWrite
                ? (IsCode
                    ? $"${name} is not defined, so it can't be updated. Give it a starting value first: ${name} = ..."
                    : $"${name} is not defined. Declare it first with <let name=\"{name}\" ... />.")
                : $"${name} is not defined." + (suggestion != null ? $" Did you mean ${suggestion}?" : string.Empty);
            Report(span, DiagnosticSeverity.Error, isWrite ? DiagnosticCodes.SetUndeclared : DiagnosticCodes.UndefinedVariable, message,
                suggestion != null ? new[] { new QuickFix($"Change to ${suggestion}", new TextChange(span, suggestion)) } : null);
            return null;
        }

        private void ReferenceFunctionByName(DecodedText value, Scope scope)
        {
            if (value == null || string.IsNullOrWhiteSpace(value.Value))
            {
                return;
            }
            string name = value.Value.Trim().TrimStart('@');
            TextSpan span = TrimmedSpan(value);
            if (value.Value.Trim().StartsWith("@", StringComparison.Ordinal))
            {
                span = TextSpan.FromBounds(span.Start + 1, span.End);
            }
            ReferenceFunction(name, span, scope);
        }

        /// <summary>A call to a function whose doc comment says @deprecated gets a warning with the reason.</summary>
        private void ReportIfDeprecated(Symbol fn, TextSpan span)
        {
            if (fn.Doc?.Deprecated is string reason)
            {
                Report(span, DiagnosticSeverity.Warning, DiagnosticCodes.Deprecated, $"@{fn.Name} is deprecated." + (reason.Length > 0 ? " " + reason : string.Empty));
            }
        }

        private Symbol ReferenceFunction(string name, TextSpan span, Scope scope, Signature contract = null)
        {
            int dot = name.IndexOf('.');
            if (dot > 0)
            {
                Symbol imported = ReferenceImportedFunction(name, dot, span, scope);
                if (contract != null && imported?.Kind == SymbolKind.Function) CheckSignature(new[] { imported.PositionalSignature });
                else if (contract != null && scope.Lookup(name[..dot], span.Start)?.Package is string package
                    && catalog.GetCommand(name[(dot + 1)..]) is CallableInfo aliased && aliased.Package == package)
                    CheckSignature(aliased.Signatures);
                return imported;
            }
            Symbol fn = scope.Lookup(name, int.MaxValue, includeMethods: true);
            if (fn != null && fn.Kind == SymbolKind.Function)
            {
                result.References.Add(new SymbolReference(fn, span, false, false));
                ReportIfDeprecated(fn, span);
                if (contract != null) CheckSignature(new[] { fn.PositionalSignature });
                return fn;
            }

            if (catalog.GetCommand(name) is CallableInfo command)
            {
                ReportDeprecated(command.Deprecated, $"@{command.Name}", span, span);
                CheckSignature(command.Signatures);
                if (command.Package != null)
                {
                    usedPackages.Add(command.Package);
                }
                return null;
            }

            IEnumerable<string> candidates = result.VisibleFunctions(span.Start).Select(s => s.Name);
            string suggestion = Spelling.Closest(name, candidates);
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UndefinedFunction,
                $"No function named '{name}'. Declare it with {FnHint(name)}." + (suggestion != null ? $" Did you mean '{suggestion}'?" : string.Empty),
                SuggestFix(span, name, candidates, n => n));
            return null;

            void CheckSignature(IReadOnlyList<Signature> signatures)
            {
                if (contract != null && !signatures.Any(candidate => candidate.AcceptsPositionalCall(contract)))
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                        $"'{name}' must accept {contract.FunctionLabel} here.");
            }
        }

        /// <summary><c>people.show</c> in a function name attribute: a function of a script (or package) imported with as="people".</summary>
        private Symbol ReferenceImportedFunction(string name, int dot, TextSpan span, Scope scope)
        {
            string aliasName = name.Substring(0, dot), member = name.Substring(dot + 1);
            TextSpan aliasSpan = new TextSpan(span.Start, dot);
            TextSpan memberSpan = TextSpan.FromBounds(span.Start + dot + 1, span.End);
            Symbol import = scope.Lookup(aliasName, aliasSpan.Start);
            if (import?.Kind != SymbolKind.Import)
            {
                IEnumerable<string> aliases = result.Symbols.Where(s => s.Kind == SymbolKind.Import).Select(s => s.Name);
                Report(aliasSpan, DiagnosticSeverity.Error, DiagnosticCodes.UndefinedFunction,
                    $"Nothing is imported as '{aliasName}'. Import it with " + (IsCode ? $"import \"...\" as {aliasName}." : $"<import path=\"...\" as=\"{aliasName}\" />."),
                    SuggestFix(aliasSpan, aliasName, aliases, n => n));
                return null;
            }
            result.References.Add(new SymbolReference(import, aliasSpan, false, false));
            if (member.Length == 0)
            {
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UndefinedFunction, $"Name a function of the import '{aliasName}' after the dot.");
                return null;
            }
            ReferenceMember(import, member, memberSpan);
            if (import.Shape.Fields.Count > 0 && !import.Shape.Fields.ContainsKey(member))
            {
                Report(memberSpan, DiagnosticSeverity.Error, DiagnosticCodes.UndefinedFunction, $"The import '{aliasName}' has no '{member}'.",
                    SuggestFix(memberSpan, member, import.Shape.Fields.Keys, n => n));
            }
            return import.Members.TryGetValue(member, out Symbol fn) ? fn : null;
        }

        private void CheckFunctionArgumentCount(Symbol fn, int count, TextSpan span)
        {
            int required = fn.RequiredParameterCount;
            int max = fn.Parameters.Count;
            if (count < required || count > max)
            {
                string expected = required == max ? $"{max}" : $"{required} to {max}";
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.ArgumentCount,
                    $"{fn.Signature} takes {expected} argument{(max == 1 && required == max ? string.Empty : "s")}, but {count} {(count == 1 ? "was" : "were")} given.");
            }
        }

        private static IReadOnlyList<QuickFix> SuggestFix(TextSpan span, string name, IEnumerable<string> candidates, Func<string, string> format)
        {
            string suggestion = Spelling.Closest(name, candidates);
            return suggestion != null ? new[] { new QuickFix($"Change to {format(suggestion)}", new TextChange(span, suggestion)) } : null;
        }

        /// <summary>Parses <c>who, greeting = 'Hello', count: int = 1</c>, and one-of groups (<c>add|remove: file</c>), with <see cref="ParameterList"/>.</summary>
        private List<FunctionParameter> ParseParameters(DecodedText value, bool report)
        {
            List<FunctionParameter> list = new List<FunctionParameter>();
            var problems = report ? new List<ParameterProblem>() : null;
            var checkedTypes = new HashSet<int>();
            foreach (ParameterEntry entry in ParameterList.Read(value.Value, problems))
            {
                FunctionParameter p = ParseParameter(value, entry, report, checkedTypes);
                if (p == null) continue;
                if (list.Any(x => x.Name == p.Name) && report)
                {
                    Report(p.Span, DiagnosticSeverity.Error, DiagnosticCodes.DuplicateDeclaration, $"The parameter '{p.Name}' is listed twice.");
                }
                list.Add(p);
            }
            if (report)
            {
                // A group's names and the bars between them share one colour in the editor.
                foreach (FunctionParameter p in list.Where(p => p.InGroup)) result.OneOfSpans.Add(p.Span);
                foreach (ParameterEntry group in ParameterList.Read(value.Value).Where(e => e.InGroup).GroupBy(e => e.Group).Select(g => g.First()))
                    foreach (int bar in ParameterList.Bars(value.Value, group.Start, group.Start + group.Length))
                        result.OneOfSpans.Add(value.ToSource(new TextSpan(bar, 1)));
            }
            foreach (ParameterProblem problem in problems ?? Enumerable.Empty<ParameterProblem>())
            {
                TextSpan at = value.ToSource(new TextSpan(problem.Start, Math.Max(problem.Length, 1)));
                // fn label(name ,  ): the error runs to the bracket, so the caret after the space is on it and its fix takes the space too.
                if (problem.Message == Commas.Trailing)
                {
                    int end = at.End;
                    while (end < source.Text.Length && source.Text[end] is ' ' or '\t') end++;
                    at = TextSpan.FromBounds(at.Start, end);
                }
                Report(at, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, problem.Message,
                    problem.Message is Commas.Empty or Commas.Trailing ? new[] { new QuickFix(Commas.RemoveFix, new TextChange(at, string.Empty)) } : null);
            }

            if (report)
            {
                bool sawDefault = false;
                // A group's members are passed by name, so they sit anywhere in the list.
                foreach (FunctionParameter p in list.Where(p => !p.InGroup))
                {
                    if (p.HasDefault)
                    {
                        sawDefault = true;
                    }
                    else if (sawDefault)
                    {
                        Report(p.Span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"'{p.Name}' needs a default value because an earlier parameter has one.");
                    }
                }
            }
            return list;
        }

        private FunctionParameter ParseParameter(DecodedText value, ParameterEntry entry, bool report, HashSet<int> checkedTypes)
        {
            string part = value.Value.Substring(entry.Start, entry.Length);
            string def = entry.Default;
            string type = entry.Type;
            string name = entry.Name;
            int nameStart = entry.NameStart;
            if (name.StartsWith("$", StringComparison.Ordinal))
            {
                name = name.Substring(1);
                nameStart++;
            }

            TextSpan span = value.ToSource(new TextSpan(nameStart, name.Length));
            if (entry.Optional || name.Length == 0 || !Lexer.IsIdentStart(name[0]) || !name.All(Lexer.IsIdentChar))
            {
                if (report)
                {
                    Report(value.ToSource(new TextSpan(entry.Start, entry.Length)), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                        $"'{part.Trim()}' isn't a valid parameter. Write name, name: type, name = default, or a group such as add|remove: file.");
                }
                return null;
            }

            TextSpan typeSpan = type != null ? value.ToSource(new TextSpan(entry.TypeStart, type.Length)) : default;
            // A shared type (add|remove: file) is checked once, for the group's first member.
            bool checkType = report && type != null && !(entry.InGroup && entry.GroupSharesType && checkedTypes.Contains(entry.TypeStart));
            if (checkType)
            {
                checkedTypes.Add(entry.TypeStart);
                CheckMoneyRates(type, typeSpan);
                CheckTypeArguments(type, typeSpan);
                ReferenceTypeName(type, typeSpan);
            }
            if (checkType && KScript.Runtime.DerivedTypes.IsDerivedName(TypeBase(type)))
            {
                CheckDerivedType(type, typeSpan);
            }
            else if (checkType && !IsBuiltInTypeName(TypeBase(type)) && TypeBase(type) != MaskContract.Contract
                && !(types ??= new TypeInference(catalog, result)).IsTypeParameter(TypeBase(type), typeSpan.Start) && !DeclaredEnums().Contains(TypeBase(type)) && !TypeNames().Contains(TypeBase(type)))
            {
                Report(typeSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, DeclaredElsewhere(TypeBase(type)) is string elsewhere ? Wording.Of($"Unknown type '{type}'.{elsewhere}")
                        : Wording.Of($"Unknown type '{type}'. Use one of: {string.Join(", ", BuiltInTypes.Concat(SemanticTypeNames))}, or declare it with <enum name=\"{type}\" values=\"...\" />."),
                    ImportTypeFixes(TypeBase(type), new TextSpan(typeSpan.Start, TypeBase(type).Length)));
            }

            if (report && def != null)
            {
                ParseResult parsed = ExpressionParser.ParseExpression(def);
                if (!parsed.Success && (type == null || RawTextKindOf(type, null, span.Start) == null))
                {
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.ExpressionSyntax, $"The default for '{name}' isn't a valid expression: {parsed.Errors[0].Words}");
                }
                else if (type != null && entry.DefaultStart >= 0)
                {
                    // fn mark(status: Status = drat): a default is a value of the parameter's type, checked as a let's is.
                    int from = entry.DefaultStart;
                    var written = new DecodedText(def, Enumerable.Range(0, def.Length + 1).Select(i => value.ToSource(from + i)).ToArray());
                    CheckTypedValue(written, type, null, span.Start);
                }
            }

            return new FunctionParameter { Name = name, Type = type, Default = def, Span = span, Group = entry.Group, GroupOptional = entry.GroupOptional };
        }

        /// <summary>Splits <c>[a, b]</c> (or <c>a, b</c>) into names and their document spans.</summary>
        private static IEnumerable<(string Name, TextSpan Span)> SplitNames(DecodedText value)
        {
            foreach ((string listed, int at) in KScript.Metadata.NameList.Split(value.Value))
            {
                string name = listed;
                int start = at;
                if (name.StartsWith("$", StringComparison.Ordinal) || name.StartsWith("@", StringComparison.Ordinal))
                {
                    name = name.Substring(1);
                    start++;
                }
                if (name.Length > 0)
                {
                    yield return (name, value.ToSource(new TextSpan(start, name.Length)));
                }
            }
        }

        #endregion

        #region Paths and misc

        private string ResolvePath(string relative)
        {
            // GetFullPath only rejects a path with a NUL in it.
            if (string.IsNullOrWhiteSpace(relative) || directory == null || relative.Contains('{') || relative.Contains('\0'))
            {
                return null;
            }
            string trimmed = relative.Trim().TrimStart('/');
            return System.IO.Path.GetFullPath(System.IO.Path.Combine(Kind == DocumentKind.Script ? directory : SiteRoot(), trimmed));
        }

        /// <summary>
        /// Where an &lt;import path&gt; points, the way pages load it: from the importing file's folder, or from the site
        /// folder when it starts with /. A component in _components/ imports ../lib/x.kscript.
        /// </summary>
        private string ResolveImportPath(string relative)
        {
            if (Kind == DocumentKind.Script || string.IsNullOrWhiteSpace(relative) || directory == null || relative.Contains('{') || relative.Contains('\0'))
            {
                return ResolvePath(relative);
            }
            string trimmed = relative.Trim();
            return trimmed.StartsWith('/') ? ResolvePath(trimmed) : System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, trimmed));
        }

        private string siteRoot;

        private string SiteRoot() => siteRoot ??= TemplateContracts.SiteRoot(files, directory);

        private void CheckPath(string relative, TextSpan span, string kind)
        {
            string full = kind == "import" ? ResolveImportPath(relative) : ResolvePath(relative);
            if (full == null)
            {
                return;
            }
            if (files.FileExists(full))
            {
                result.Links.Add(new DocumentLink(span, full, kind));
            }
            else if (kind == "import")
            {
                // An import that can't be found stops the script, and what it would declare is unknown: one error here,
                // and the names it would have given aren't reported again (see OneReportPerMistake).
                brokenImport = true;
                string folder = System.IO.Path.GetDirectoryName(full);
                string name = System.IO.Path.GetFileName(full);
                string close = folder != null && files.DirectoryExists(folder)
                    ? Spelling.Closest(name, files.ListFiles(folder, "*").Select(System.IO.Path.GetFileName)) : null;
                string meant = close == null ? null : relative[..(relative.Length - System.IO.Path.GetFileName(relative.TrimEnd('/')).Length)] + close;
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.ImportNotFound,
                    $"There is no file at {relative}.{(meant != null ? $" Did you mean {meant}?" : string.Empty)}",
                    meant != null ? new[] { new QuickFix($"Change to {meant}", new TextChange(span, meant)) } : null);
            }
            else
            {
                Report(span, DiagnosticSeverity.Warning, DiagnosticCodes.InvalidAttributeValue, $"File not found: {relative}");
            }
        }

        /// <summary>True when an import of this file names a file that isn't there.</summary>
        private bool brokenImport;

        private static bool IsYes(string value) => FlagText.IsYes(value);

        private static TextSpan TrimmedSpan(DecodedText value)
        {
            string v = value.Value;
            int start = 0;
            int end = v.Length;
            while (start < end && char.IsWhiteSpace(v[start]))
            {
                start++;
            }
            while (end > start && char.IsWhiteSpace(v[end - 1]))
            {
                end--;
            }
            return value.ToSource(TextSpan.FromBounds(start, end));
        }

        /// <summary>
        /// Reports a problem. A message written as an interpolated string is a <see cref="Wording"/>, so a .kscript file
        /// reads it in its own terms (statements and arguments, no tags).
        /// </summary>
        private void Report(TextSpan span, DiagnosticSeverity severity, string code, Wording wording, IReadOnlyList<QuickFix> fixes = null)
        {
            string message = wording?.For(IsCode);
            // An old spelling is an error in a .kscript file, whatever the rule that found it asked for.
            if (IsCode && OldSpellings.IsOldSpelling(code)) severity = DiagnosticSeverity.Error;
            if (result.Diagnostics.Any(d => d.Span.Equals(span) && d.Code == code))
            {
                return;
            }
            result.Diagnostics.Add(new Diagnostic(span, severity, code, message, fixes));
        }

        #endregion
    
        /// <summary>A type without its [] and ?: Repo for Repo[]?.</summary>
        /// <summary>
        /// A declared type written where a value gets its type (<c>u: User</c>, <c>all: User[]</c>, <c>w: User?</c>) is a
        /// reference to it: the name alone, so a rename keeps the <c>[]</c>, <c>?</c> or rules after it.
        /// </summary>
        private void ReferenceTypeName(string text, TextSpan span, Scope scope = null)
        {
            string name = TypeBase(text);
            if (KScript.Runtime.DerivedTypes.IsDerivedName(name))
            {
                ReferenceDerivedType(text, span);
                return;
            }
            TextSpan nameSpan = name.Length > 0 && name.Length <= span.Length && text.TrimStart().StartsWith(name, StringComparison.Ordinal)
                ? new TextSpan(span.Start, name.Length) : span;
            if ((scope ?? result.RootScope).Lookup(name, span.Start) is Symbol symbol && symbol.SourcePath == null && IsTypeSymbol(symbol))
            {
                result.References.Add(new SymbolReference(symbol, nameSpan, false, false));
            }
            else
            {
                ReferenceImportedType(text, nameSpan);
            }
        }

        private static string TypeBase(string type)
        {
            string t = TypeText.WithoutOptional(TypeInference.WithoutTypeArguments(type.Trim()));
            while (TypeText.ItemOf(t) is string item)
            {
                t = item;
            }
            return t;
        }

        private HashSet<string> declaredEnums;

        /// <summary>The names of the &lt;enum&gt; types declared anywhere in this document.</summary>
        private HashSet<string> DeclaredEnums() => declaredEnums ??= new HashSet<string>(
            result.Markup.DescendantElements().Where(x => x.Name == "enum").Select(x => x.GetAttributeValue("name")?.Trim().TrimStart('$')).Where(n => !string.IsNullOrEmpty(n)),
            StringComparer.Ordinal);
    }
}

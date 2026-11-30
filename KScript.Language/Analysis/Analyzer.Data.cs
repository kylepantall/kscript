using System.Globalization;
using KScript.Runtime;
using KScript.Data;
using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>KScript.Data in the editor: the columns a query, create or update names are the model's.</summary>
    public sealed partial class Analyzer
    {
        private void CheckModelArgument(ExprNode value, ExpressionRegion region, bool acceptsTableName)
        {
            // A compound expression's inferred shape is a hint for completion. For example, $value ?? 42
            // may still be a model. Diagnose concrete values and declared variables only.
            if (value is not (LiteralNode or ListNode or MapNode or LambdaNode or IdentifierNode or VariableNode))
            {
                return;
            }
            TypeShape shape = Infer(value, region);
            // Both model declarations and their records carry ModelInfo at run time.
            if (shape.Kind is KType.Model or KType.Record || shape.Type is KType.Any or KType.Record
                || (value is VariableNode && !shape.Declared))
            {
                return;
            }
            if (acceptsTableName && shape.Type == KType.String)
            {
                if (value is LiteralNode { Kind: LiteralKind.String, Template: null } text && string.IsNullOrWhiteSpace(text.Value))
                {
                    Report(region.Source.ToSource(value.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, "A table name cannot be blank.");
                }
                return;
            }
            // A map or type returned by an opaque call can still carry a model at run time.
            if (shape.Name == null && (shape.Type == KType.Type || (shape.Type == KType.Map && value is not MapNode)))
            {
                return;
            }
            string expected = acceptsTableName ? "a model or a table name" : "a model";
            Report(region.Source.ToSource(value.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                $"This argument needs {expected}, but its type is {shape.Display()}.");
        }

        /// <summary>
        /// <c>@db('posts')</c>: a blank table name is an error, as at run time. A name no migration or model makes is
        /// a warning (with the closest one) when every table the project's saved files make is known, since a
        /// database can hold tables made some other way.
        /// </summary>
        private void CheckDbTable(IReadOnlyList<ArgumentNode> arguments, ExpressionRegion region)
        {
            if (DataTables.TableArgument(arguments) is not ArgumentNode argument) return;
            TextSpan span = region.Source.ToSource(argument.Value.Span);
            if (argument.Value is LiteralNode { Kind: LiteralKind.String, Template: null } text && string.IsNullOrWhiteSpace(text.Value))
            {
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, "A table name cannot be blank. Write the table's name: @db('posts').");
                return;
            }
            string table = DataTables.TableName(argument);
            if (table == null || !result.ReadsDisk) return;
            var known = DataTables.Known(result, span.Start, out bool complete);
            if (!complete || known.Count == 0 || known.ContainsKey(table)) return;
            string[] names = known.Keys.OrderBy(n => n, StringComparer.Ordinal).ToArray();
            string close = Suggestions.Closest(table, names);
            Report(span, DiagnosticSeverity.Warning, DiagnosticCodes.UnknownColumn,
                $"No migration or model makes a table '{table}'." + (close != null ? $" Did you mean {close}?" : $" The tables are: {string.Join(", ", names)}."),
                close == null ? null : new[] { new QuickFix($"Change to {close}", new TextChange(Inner(span, argument.Value, table), close)) });
        }

        /// <summary>The span of the name itself inside a quoted argument.</summary>
        private static TextSpan Inner(TextSpan span, ExprNode value, string name) =>
            value is LiteralNode ? new TextSpan(span.Start + 1, name.Length) : span;

        private static bool IsModelMixin(MarkupElement model) => IsYes(model.GetAttributeValue("mixin"));

        private readonly Dictionary<MarkupElement, IReadOnlyDictionary<string, string>> effectiveModelOptions = new();

        private IReadOnlyDictionary<string, string> ModelOptions(MarkupElement model)
        {
            if (effectiveModelOptions.TryGetValue(model, out var options)) return options;
            // A cycle is diagnosed when checking the base list. Stop here to keep field completion usable.
            effectiveModelOptions[model] = new Dictionary<string, string>();
            ModelComposition.TryReadBases(model.GetAttributeValue("with"), out var parents, out _);
            options = ModelComposition.Merge(parents.Select(parent =>
            {
                MarkupElement declaration = TypeElementNamed(parent.Name);
                return (declaration != null && IsModelElement(declaration) ? ModelOptions(declaration) : null, parent);
            }), model);
            effectiveModelOptions[model] = options;
            return options;
        }

        private void CheckModelBases(MarkupElement model, MarkupAttribute attribute)
        {
            if (!ModelComposition.TryReadBases(attribute.ValueText, out var bases, out string problem))
            {
                Report(TrimmedSpan(attribute.Value), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, problem);
                return;
            }

            bool ReachesModel(MarkupElement parent, HashSet<MarkupElement> seen) =>
                parent == model || seen.Add(parent) && WithNames(parent)
                    .Select(TypeElementNamed).Any(e => e != null && ReachesModel(e, seen));

            foreach (var parent in bases)
            {
                string name = parent.Name;
                MarkupElement declaration = TypeElementNamed(name);
                if (declaration == null && result.RootScope.Lookup(name, model.Span.Start) == null
                    && catalog.Packages.Keys.FirstOrDefault(p => catalog.SourcesOf(p).Any(s => s.Text.Contains("model " + name + "(", StringComparison.Ordinal))) is string shipping)
                {
                    // Ownable ships with KScript.Auth: the fix is the import.
                    TextChange import = ImportChange(result, shipping);
                    Report(TrimmedSpan(attribute.Value), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                        $"{name} comes with {shipping}. Import it: import {shipping}.",
                        import != null ? new[] { new QuickFix($"Import {shipping}", import) } : null);
                }
                else if (declaration == null || RefinedRoot(declaration) != null || IsEnumName(name))
                    Report(TrimmedSpan(attribute.Value), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                        $"'{name}' must name an imported or declared model, model mixin or record type.");
                else if (ReachesModel(declaration, new HashSet<MarkupElement>()))
                    Report(TrimmedSpan(attribute.Value), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"Extending '{name}' creates a cycle.");
                else
                {
                    Symbol symbol = result.RootScope.Lookup(name, model.Span.Start);
                    int index = attribute.ValueText.IndexOf(name, StringComparison.Ordinal);
                    if (symbol != null && index >= 0)
                        result.References.Add(new SymbolReference(symbol, attribute.Value.ToSource(new TextSpan(index, name.Length)), false, false));
                }
            }
        }

        /// <summary>Each field named in a model option must exist when the model is declared.</summary>
        private void CheckModelOptions(MarkupElement model, ElementInfo element, string modelName)
        {
            if (IsModelMixin(model))
            {
                foreach (MarkupAttribute attribute in model.Attributes.Where(a => a.Name is "table" or "connection" or "auto_create"))
                    Report(attribute.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                        $"A model mixin cannot set {attribute.Name}.");
                return;
            }
            if (model.GetAttribute("with") is MarkupAttribute inherited)
            {
                foreach (var option in ModelOptions(model).Where(o => model.GetAttribute(o.Key) == null))
                {
                    FieldNameType kind = FieldNameType.Of(element.GetAttribute(option.Key));
                    string[] known = result.ModelOptionFields(model, option.Key).Select(f => f.Name).ToArray();
                    if (kind is { IsSelf: true, IsList: false })
                        CheckColumnName(modelName, option.Value.Trim(), TrimmedSpan(inherited.Value), "field", known, DiagnosticSeverity.Error);
                    else if (kind is { IsSelf: true, IsList: true })
                        foreach ((string name, _) in NameList.Split(option.Value))
                            CheckColumnName(modelName, name, TrimmedSpan(inherited.Value), "field", known, DiagnosticSeverity.Error);
                }
            }
            CheckSelfFieldOptions(model, element, modelName);
        }

        /// <summary>
        /// Each field named in an option typed <c>Self.fields</c> (a model's <c>hidden:</c>, a job's <c>unique_by:</c>)
        /// must be one of the fields declared there, and is linked to it for hover, definition and colour.
        /// </summary>
        private void CheckSelfFieldOptions(MarkupElement model, ElementInfo element, string modelName)
        {
            foreach (MarkupAttribute option in model.Attributes)
            {
                FieldNameType kind = FieldNameType.Of(element.GetAttribute(option.Name));
                if (kind is not { IsSelf: true } || option.Value == null)
                {
                    continue;
                }
                if (kind.IsList) CheckNameList(option, element.GetAttribute(option.Name));

                FieldInfo[] fields = result.ModelOptionFields(model, option.Name).ToArray();
                string[] known = fields.Select(f => f.Name).ToArray();
                void Named(string name, TextSpan span)
                {
                    CheckColumnName(modelName, name, span, "field", known, DiagnosticSeverity.Error);
                    if (fields.FirstOrDefault(f => f.Name == name) is FieldInfo field)
                    {
                        result.NamedColumns.Add(new NamedColumn(span, name, modelName, "field", field.DeclaredType ?? field.Shape?.Display(), field.Declaration));
                        ReferenceField(field, span);
                    }
                }
                if (!kind.IsList)
                {
                    string key = option.ValueText.Trim();
                    if (key.Length > 0)
                    {
                        Named(key, TrimmedSpan(option.Value));
                    }
                    continue;
                }
                foreach ((string name, int start) in NameList.Split(option.ValueText))
                {
                    Named(name, option.Value.ToSource(new TextSpan(start, name.Length)));
                }
            }
        }

        /// <summary>
        /// Checks the field names a KScript.Data method is given, as its parameter types say (<see cref="DataColumns"/>):
        /// <c>User->where(nmae: 'Joan')</c> and <c>->order_by(agee)</c> are errors that suggest the closest field, and
        /// <c>->where(views: 'many')</c> is a value that can't be the field's type.
        /// </summary>
        private void CheckColumns(CallableInfo method, TypeShape receiver, IReadOnlyList<ArgumentNode> args, ExpressionRegion region)
        {
            TypeShape record = DataColumns.FieldsOf(receiver);
            if (record == null || args == null || region == null)
            {
                return;
            }
            int position = 0;
            foreach (ArgumentNode a in args)
            {
                if (a.Name != null)
                {
                    // ->replicate(except: [slug]): a parameter of the method's own that names fields.
                    if (DataColumns.Use(method?.Signatures.FirstOrDefault()?.Parameters.FirstOrDefault(p => p.Name == a.Name)) == ColumnUse.Field)
                    {
                        CheckFieldNames(record, a, region);
                        continue;
                    }
                    ColumnUse named = DataColumns.Named(method, a.Name);
                    if (named == ColumnUse.None) continue;
                    if (!Column(record, a.Name, region.Source.ToSource(a.NameSpan), relationsOnly: false)) continue;
                    if (named == ColumnUse.Value && record.Fields.TryGetValue(a.Name, out FieldInfo field))
                    {
                        if (a.Value != null && field.DeclaredType != null)
                            result.ExpectedTypes.Add(new ExpectedType(region.Source.ToSource(a.Value.Span), field.DeclaredType, field.Shape?.ValueChoices));
                        CheckFieldValue(record, field, a.Value, region);
                    }
                    continue;
                }
                ColumnUse use = DataColumns.Use(DataColumns.Positional(method, position++));
                if (use == ColumnUse.Relation && (BareWord(a)?.Word ?? (a.Value as MemberNode)?.DottedName) is string path)
                {
                    string first = path.Split('.')[0];
                    TextSpan whole = region.Source.ToSource(a.Value.Span);
                    Column(record, first, new TextSpan(whole.Start, first.Length), relationsOnly: true);
                    continue;
                }
                if (use == ColumnUse.Field) CheckFieldNames(record, a, region);
            }
        }

        /// <summary>An argument that names fields: one bare word (<c>->pluck(title)</c>) or each name in a list (<c>->pick([title, views])</c>).</summary>
        private void CheckFieldNames(TypeShape record, ArgumentNode a, ExpressionRegion region)
        {
            if (BareWord(a) is var (word, _, node))
            {
                Column(record, word, region.Source.ToSource(node.Span), relationsOnly: false);
            }
            else if (a.Value is ListNode list)
            {
                foreach (ExprNode item in list.Items)
                {
                    if (item is IdentifierNode id && id.Name != "_") Column(record, id.Name, region.Source.ToSource(id.Span), relationsOnly: false);
                    else if (item is LiteralNode { Kind: LiteralKind.String, Template: null } text && text.Value.Length > 0)
                        Column(record, text.Value, region.Source.ToSource(new TextSpan(item.Span.Start + 1, item.Span.Length - 2)), relationsOnly: false);
                }
            }
        }

        /// <summary>
        /// A literal set or compared to a field (<c>->where(views: 'many')</c>) that can't be the field's type, as
        /// <c>Post.views</c> would say. Lists (any of them), null and worked-out values are left to run time.
        /// </summary>
        private void CheckFieldValue(TypeShape record, FieldInfo field, ExprNode value, ExpressionRegion region)
        {
            string type = field.DeclaredType;
            if (type == null || DataColumns.IsRelation(field)) return;
            object literal = value switch
            {
                LiteralNode { Kind: LiteralKind.String, Template: null } text => text.Value,
                LiteralNode { Kind: LiteralKind.Number } number => double.Parse(number.Value, System.Globalization.CultureInfo.InvariantCulture),
                LiteralNode { Kind: LiteralKind.Bool } flag => flag.Value == "true",
                IdentifierNode word => word.Name,
                _ => null,
            };
            if (literal == null) return;
            string problem = LiteralProblem(literal, type, region.Scope, region.Source.ToSource(value.Span.Start));
            if (problem != null)
                Report(region.Source.ToSource(value.Span), DiagnosticSeverity.Error, DiagnosticCodes.InvalidTypedValue,
                    $"{problem} {record.Name}.{field.Name} is {type}.");
        }

        /// <summary>
        /// KS5014: a model in a project with migrations whose table the migrations don't make as it is now. Only for a
        /// file on disk, since the saved models and migrations are what kscript db diff reads.
        /// </summary>
        private void CheckDrift(MarkupElement e)
        {
            string name = e.GetAttributeValue("name")?.Trim();
            if (string.IsNullOrEmpty(name) || directory == null || files is EmptyFileSystem || result.Path == null || !File.Exists(result.Path))
            {
                return;
            }
            // A default that can't be its field's type is an error at the default; a migration for it would be wrong too.
            if (e.ChildElements.Any(HasInvalidDefault))
            {
                return;
            }
            if (!KScript.Data.Migrations.Drift.Of(directory).TryGetValue(name, out string change))
            {
                return;
            }
            MarkupAttribute attribute = e.GetAttribute("name");
            TextSpan span = attribute?.Value != null ? TrimmedSpan(attribute.Value) : e.NameSpan;
            Report(span, DiagnosticSeverity.Warning, DiagnosticCodes.ModelDrift,
                $"The migrations don't make {name}'s table as it is now: it needs a migration to {change}. Run kscript db diff to write it.");
        }

        /// <summary>True for a field whose default="..." is a literal (or raw word) its type can't hold: <c>color: NoteColor = 'r'</c>.</summary>
        private bool HasInvalidDefault(MarkupElement field)
        {
            string type = field.GetAttributeValue("type")?.Trim();
            string text = field.GetAttributeValue("default")?.Trim();
            if (!IsKScriptElementName(field, "field") || string.IsNullOrEmpty(type) || string.IsNullOrEmpty(text))
            {
                return false;
            }
            ParseResult parsed = ExpressionParser.ParseExpression(text);
            string kind = RawTextKindOf(type, null, field.Span.Start);
            object literal = kind != null && (!parsed.Success || Interpreter.IsRawWord(parsed.Root, kind, null, null, typed: true)) && !NamesDeclaredMember(parsed, null, field.Span.Start)
                ? text
                : parsed.Success ? parsed.Root switch
                {
                    LiteralNode { Template: null, Kind: LiteralKind.Number } n => double.Parse(n.Value, CultureInfo.InvariantCulture),
                    LiteralNode { Template: null, Kind: LiteralKind.String } l => l.Value,
                    _ => null,
                } : null;
            return literal != null && LiteralProblem(literal, type, null, field.Span.Start) != null;
        }

        /// <summary>
        /// The column names a migration step gives (<c>Index(columns: [note_id])</c>, <c>DropField(table: 'posts', name: 'bio')</c>):
        /// each is checked against the columns its table has there, when they are all known, and kept for hover and definition.
        /// </summary>
        private void CheckTableColumns(MarkupElement e, MarkupAttribute attribute, AttributeInfo info)
        {
            List<TableColumn> columns = ColumnNames.For(e, info, result.Path, result.ReadsDisk, out string table, out bool complete);
            if (columns == null) return;
            string[] known = columns.Select(c => c.Name).Distinct(StringComparer.Ordinal).ToArray();
            foreach ((string name, TextSpan span) in ColumnNames.Names(attribute, info))
            {
                if (columns.FirstOrDefault(c => c.Name == name) is TableColumn column)
                    result.NamedColumns.Add(new NamedColumn(span, name, table, "column", column.Type, column.Declaration));
                else if (complete)
                    CheckColumnName(table ?? "The table", name, span, "column", known, DiagnosticSeverity.Error);
            }
        }

        /// <summary>Checks one field name against the record's; false when it isn't one.</summary>
        private bool Column(TypeShape record, string name, TextSpan span, bool relationsOnly)
        {
            string[] known = record.Fields.Values.Where(f => !relationsOnly || DataColumns.IsRelation(f)).Select(f => f.Name).ToArray();
            CheckColumnName(record.Name, name, span, relationsOnly ? "relation" : "field", known, DiagnosticSeverity.Error);
            if (!known.Contains(name, StringComparer.Ordinal)) return false;
            ReferenceField(record.Fields[name], span);
            return true;
        }

        private void CheckColumnName(string modelName, string name, TextSpan span, string what, string[] known, DiagnosticSeverity severity)
        {
            if (known.Contains(name, StringComparer.Ordinal))
            {
                return;
            }
            string close = Suggestions.Closest(name, known);
            Report(span, severity, DiagnosticCodes.UnknownColumn,
                $"{modelName} has no {what} '{name}'." + (close != null ? $" Did you mean {close}?" : known.Length > 0 ? $" Its {what}s are: {string.Join(", ", known)}." : $" {modelName} has no {what}s."),
                close == null ? null : new[] { new QuickFix($"Change to {close}", new TextChange(span, close)) });
        }
    }
}

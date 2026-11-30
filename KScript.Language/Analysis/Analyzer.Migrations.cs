using System.Globalization;
using KScript.Data;
using KScript.Data.Migrations;
using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// A migration's column (<c>Field</c>, <c>AddField</c>, <c>ChangeField</c>) as a typed slot: its default must be a value
    /// its type holds (one of an enum's values), a table it names must be one the migrations make, and a
    /// CreateTable lists each column once.
    /// </summary>
    public sealed partial class Analyzer
    {
        private static readonly HashSet<string> ColumnSteps = new(StringComparer.Ordinal) { "Field", "AddField", "ChangeField" };

        /// <summary>True for an element that declares a migration column.</summary>
        private static bool IsMigrationColumn(MarkupElement e, ElementInfo info) =>
            ColumnSteps.Contains(info.Name) && info.GetAttribute("references") != null && info.GetAttribute("values") != null;

        private void CheckMigrationColumn(MarkupElement e, ElementInfo info)
        {
            if (!IsMigrationColumn(e, info)) return;
            CheckColumnValuesEnum(e);
            CheckColumnDefault(e);
            // The model's words first: on values: [] "Add red, blue" says more than "needs its values".
            CheckColumnAgainstModel(e);
            CheckColumnAuto(e);
            if (info.Name == "Field") CheckColumnListedOnce(e);
        }

        /// <summary>
        /// <c>values: NoteColor</c> or <c>values: colours.NoteColor</c>: the enum the column takes its words from. The name
        /// is a use of the enum (hover, go to definition, the import counts as used), and an error when no enum has it.
        /// </summary>
        private void CheckColumnValuesEnum(MarkupElement e)
        {
            if (e.GetAttribute("values") is not { Value: not null } attr || !ColumnValues.IsEnumName(attr.ValueText)) return;
            TextSpan span = TrimmedSpan(attr.Value);
            string text = attr.ValueText.Trim();
            List<string> words = ColumnValues.Of(e, result.RootScope, out Symbol named, out string member);
            if (named != null && member != null)
            {
                int dot = text.IndexOf('.');
                result.References.Add(new SymbolReference(named, new TextSpan(span.Start, dot), false, false));
                ReferenceMember(named, member, new TextSpan(span.Start + dot + 1, member.Length));
            }
            else if (named != null)
            {
                result.References.Add(new SymbolReference(named, span, false, false));
            }
            // An import whose file can't be read yet has no members to check against.
            if (words != null || named is { Kind: SymbolKind.Import } && named.Shape.Fields.Count == 0) return;
            string message = named is { Kind: SymbolKind.Import } && member != null
                ? $"The import '{text.Substring(0, text.IndexOf('.'))}' has no enum '{member}'."
                : named != null ? $"{text} isn't an enum: values: names an enum (values: NoteColor) or lists the words (values: [low, high])."
                : $"No enum is named {text} here." + (DeclaredElsewhere(text) ?? " Import the file that declares it, or list the words: values: [low, high].");
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, message, named == null ? ImportTypeFixes(text, span) : null);
        }

        /// <summary>
        /// As the migration does: <c>auto</c> only on an int key (<c>type: int, key, auto</c>), and an enum column
        /// lists its values (<c>values: []</c> holds none).
        /// </summary>
        private void CheckColumnAuto(MarkupElement e)
        {
            string type = ColumnNames.Unquote(e.GetAttributeValue("type"));
            ColumnKind? kind = type == null ? null : ColumnSpec.KindOf(type);
            if (e.GetAttribute("auto") is { } auto && Flagged(auto) && kind != null && (kind != ColumnKind.Integer || e.GetAttribute("key") is not { } key || !Flagged(key)))
                Report(auto.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, ColumnSpec.AutoNeedsIntKey);
            if (kind == ColumnKind.Enum && e.GetAttribute("values") is { Value: not null } values && values.ValueText.Trim() is "[]" or "")
                Report(TrimmedSpan(values.Value) is { Length: > 0 } span ? span : values.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, ColumnSpec.EnumNeedsValues);

            // A bare flag (auto) or auto: true; a value worked out at run time counts as set.
            static bool Flagged(MarkupAttribute a) => a.Value == null || a.ValueText.Trim() is not ("false" or "no");
        }

        /// <summary><c>default:</c> against the column's type: <c>type: number, default: 'abc'</c>, or an enum default that isn't one of its values.</summary>
        private void CheckColumnDefault(MarkupElement e)
        {
            string type = ColumnNames.Unquote(e.GetAttributeValue("type"));
            if (e.GetAttribute("default") is not { Value: not null } attr || type == null || ColumnSpec.KindOf(type) is not ColumnKind kind) return;
            ParseResult parsed = ExpressionParser.ParseExpression(attr.ValueText.Trim());
            if (!parsed.Success) return;
            object literal = parsed.Root switch
            {
                LiteralNode { Template: null, Kind: LiteralKind.Number } n => double.Parse(n.Value, CultureInfo.InvariantCulture),
                LiteralNode { Template: null, Kind: LiteralKind.String } s => s.Value,
                LiteralNode { Kind: LiteralKind.Bool } b => b.Value == "true",
                IdentifierNode word when kind == ColumnKind.Enum => word.Name,
                _ => null,
            };
            if (literal == null) return;
            TextSpan span = TrimmedSpan(attr.Value);
            if (kind == ColumnKind.Enum)
            {
                List<string> values = ColumnValues.Of(e, result.RootScope) ?? new List<string>();
                if (literal is not string word || values.Count == 0 || values.Contains(word, StringComparer.Ordinal)) return;
                string close = Suggestions.Closest(word, values);
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    $"'{word}' isn't one of this column's values: {string.Join(", ", values)}." + (close != null ? $" Did you mean {close}?" : ""),
                    close == null ? null : new[] { new QuickFix($"Change to {close}", new TextChange(span, $"'{close}'")) });
                return;
            }
            string problem = kind switch
            {
                ColumnKind.Integer => literal is double d && d == Math.Floor(d) || literal is string t && long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ? null : "an int column holds a whole number: default: 0.",
                ColumnKind.Real => literal is double || literal is string t && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? null : "a number column holds a number: default: 0.",
                ColumnKind.Bool => literal is bool ? null : "a bool column holds true or false.",
                ColumnKind.Text or ColumnKind.Email or ColumnKind.Handle or ColumnKind.Uuid or ColumnKind.Password => literal is string ? null : $"a {type} column holds text, in quotes: default: ''.",
                _ => null,
            };
            if (problem == null) return;
            string shown = literal switch { string s => $"'{s}'", bool b => b ? "true" : "false", _ => Convert.ToString(literal, CultureInfo.InvariantCulture) };
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, $"The default {shown} doesn't fit: {problem}");
        }

        /// <summary>
        /// A migration column against the model field it stores: <c>type:</c> must be the column type the field needs
        /// (<c>x: number</c> is <c>type: number</c>), and an enum column's <c>values:</c> must be the field's enum's values
        /// (<c>color: NoteColor</c>). Not when a later migration on disk changes the column again: that one decides.
        /// The models are read from disk, the migration as it is being edited.
        /// </summary>
        private void CheckColumnAgainstModel(MarkupElement e)
        {
            if (directory == null || !result.ReadsDisk || result.Path == null) return;
            if (ColumnNames.ModelColumnAt(e, result.Path, out bool decides) is not ModelColumn model || !decides) return;
            string fieldType = ColumnNames.FieldType(model);
            if (e.GetAttribute("type") is { Value: not null } typeAttr && ColumnNames.Unquote(typeAttr.ValueText) is string written
                && ColumnSpec.KindOf(written) != null && model.Type != null && written != model.Type)
            {
                TextSpan span = TrimmedSpan(typeAttr.Value);
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    $"{model.Field} is {fieldType}, so its column is type: {model.Type}, not {written}.",
                    new[] { new QuickFix($"Change to {model.Type}", new TextChange(span, model.Type)) });
                return;
            }
            if (model.Words == null || e.GetAttribute("values") is not { Value: not null } attr) return;
            if (ColumnValues.IsEnumName(attr.ValueText))
            {
                // values: NoteColor: the enum's words, so it fits the model when they are the same.
                if (ColumnValues.Of(e, result.RootScope) is not List<string> named) return;
                string[] lacking = model.Words.Where(w => !named.Contains(w, StringComparer.Ordinal)).ToArray();
                string[] extra = named.Where(w => !model.Words.Contains(w, StringComparer.Ordinal)).ToArray();
                if (lacking.Length == 0 && extra.Length == 0) return;
                Report(TrimmedSpan(attr.Value), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    $"{attr.ValueText.Trim()} isn't {fieldType}'s values, so {model.Field} can't be stored in it. {fieldType} is: {string.Join(", ", model.Words)}.");
                return;
            }
            var listed = new List<string>();
            var suggested = new HashSet<string>(StringComparer.Ordinal);
            foreach ((string word, int start) in NameList.Split(attr.ValueText))
            {
                listed.Add(word);
                if (model.Words.Contains(word, StringComparer.Ordinal)) continue;
                TextSpan span = attr.Value.ToSource(new TextSpan(start, word.Length));
                string close = Suggestions.Closest(word, model.Words.ToArray());
                if (close != null) suggested.Add(close);
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    $"'{word}' isn't a {fieldType} value, so {model.Field} can't hold it. {fieldType} is: {string.Join(", ", model.Words)}."
                    + (close != null ? $" Did you mean {close}?" : string.Empty),
                    close == null ? null : new[] { new QuickFix($"Change to {close}", new TextChange(span, close)) });
            }
            // A typo (purpel) is reported once, at the word, with the fix: not again as purple missing.
            string[] missing = model.Words.Where(w => !listed.Contains(w, StringComparer.Ordinal) && !suggested.Contains(w)).ToArray();
            if (missing.Length == 0) return;
            string names = string.Join(", ", missing);
            Report(TrimmedSpan(attr.Value), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                $"Add {names}: {model.Field} is {fieldType}, which can also be {names}.");
        }

        /// <summary>
        /// An attribute that names a table (<see cref="TableNameType"/>: <c>references: 'posts'</c>, <c>AddField(table: 'posts')</c>,
        /// <c>DropTable(name: 'posts')</c>) names one the project's migrations (or this one, above it) make.
        /// </summary>
        private void CheckTableName(MarkupElement e, MarkupAttribute attr, AttributeInfo info)
        {
            if (attr.Value == null || ColumnNames.Unquote(attr.ValueText) is not string table) return;
            // Only a saved file in a project knows every table: the earlier migrations and the models on disk.
            if (!result.ReadsDisk || result.Path == null || !File.Exists(result.Path)) return;
            List<string> names = ColumnNames.TableNamesAt(e, result.Path, out bool complete);
            if (!complete || names.Count == 0 || names.Contains(table, StringComparer.Ordinal)) return;
            string close = Suggestions.Closest(table, names);
            TextSpan span = ColumnNames.Names(attr, info).First().Span;
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UnknownColumn,
                $"No migration makes a table '{table}'." + (close != null ? $" Did you mean {close}?" : $" The tables are: {string.Join(", ", names)}."),
                close == null ? null : new[] { new QuickFix($"Change to {close}", new TextChange(span, close)) });
        }

        /// <summary>
        /// A step against the tables the migrations have made by then, as the migration would find them: AddField of a
        /// column the table has already and DropIndex of an index it doesn't have are errors. Against the models,
        /// which may differ on purpose for now: AddField of a column no model has, and DropField of one a model still
        /// has, are warnings, since kscript db diff would undo them.
        /// </summary>
        private void CheckMigrationStep(MarkupElement e, ElementInfo info)
        {
            if (info.Package != "KScript.Data" || info.Name is not ("AddField" or "DropField" or "DropIndex")) return;
            if (!result.ReadsDisk || result.Path == null || !File.Exists(result.Path)) return;
            string table = ColumnNames.Unquote(e.GetAttributeValue("table"));
            if (table == null) return;
            ColumnNames.TableState state = ColumnNames.StateAt(e, result.Path, disk: true);
            bool known = state.Complete && state.Migrated.Contains(table);
            string column = ColumnNames.Unquote(e.GetAttributeValue("name"));
            TextSpan at = e.GetAttribute("name") is { Value: not null } name ? TrimmedSpan(name.Value) : e.NameSpan;
            switch (info.Name)
            {
                case "AddField" when column != null:
                    if (known && state.Tables.TryGetValue(table, out var columns) && columns.Any(c => c.Name == column))
                        Report(at, DiagnosticSeverity.Error, DiagnosticCodes.DuplicateDeclaration, AddColumnStep.HasColumn(table, column));
                    else if (directory != null && Drift.HasModelTable(directory, table) && ColumnNames.ModelColumnAt(e, result.Path, out _) == null)
                        Report(at, DiagnosticSeverity.Warning, DiagnosticCodes.UnknownColumn,
                            $"No model has {table}.{column}, so kscript db diff would drop it again. Add the field to the model too.");
                    break;
                case "DropField" when column != null:
                    if (ColumnNames.ModelColumnAt(e, result.Path, out bool decides) is { } model && decides)
                        Report(at, DiagnosticSeverity.Warning, DiagnosticCodes.UnknownColumn,
                            $"{model.Field} is still in the model, so kscript db diff would add {column} back. Remove the field from the model too.");
                    break;
                case "DropIndex":
                    List<string> names = NameList.Names(e.GetAttributeValue("columns") ?? string.Empty);
                    bool unique = e.GetAttribute("unique") is { } u && (u.Value == null || u.ValueText.Trim() is not ("false" or "no"));
                    if (known && names.Count > 0 && !state.HasIndex(table, names, unique))
                        Report(e.GetAttribute("columns") is { Value: not null } c ? TrimmedSpan(c.Value) : e.NameSpan, DiagnosticSeverity.Error,
                            DiagnosticCodes.UnknownColumn, DropIndexStep.NoIndex(table, names, unique));
                    break;
            }
        }

        /// <summary>A CreateTable lists each column once.</summary>
        private void CheckColumnListedOnce(MarkupElement e)
        {
            if (e.Parent is not MarkupElement table || e.GetAttribute("name") is not { Value: not null } attr || ColumnNames.Unquote(attr.ValueText) is not string name) return;
            bool earlier = table.Children.OfType<MarkupElement>()
                .TakeWhile(f => f != e)
                .Any(f => ElementInfo.BareName(f.Name) == "Field" && ColumnNames.Unquote(f.GetAttributeValue("name")) == name);
            if (!earlier) return;
            string tableName = ColumnNames.Unquote(table.GetAttributeValue("name")) ?? "This table";
            Report(TrimmedSpan(attr.Value), DiagnosticSeverity.Error, DiagnosticCodes.DuplicateDeclaration, $"{tableName} already has a column '{name}'. Keep one.");
        }
    }
}

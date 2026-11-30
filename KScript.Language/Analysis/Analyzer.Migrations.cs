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
    /// its type holds (one of an enum's values), its references: must name a table the migrations make, and a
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
            CheckColumnDefault(e);
            CheckColumnReference(e, info);
            if (info.Name == "Field") CheckColumnListedOnce(e);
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
                List<string> values = NameList.Names(e.GetAttributeValue("values") ?? "");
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

        /// <summary><c>references: 'posts'</c> names a table the project's migrations (or this one, above it) make.</summary>
        private void CheckColumnReference(MarkupElement e, ElementInfo info)
        {
            if (e.GetAttribute("references") is not { Value: not null } attr || ColumnNames.Unquote(attr.ValueText) is not string table) return;
            // Only a saved file in a project knows every table: the earlier migrations and the models on disk.
            if (!result.ReadsDisk || result.Path == null || !File.Exists(result.Path)) return;
            var tables = ColumnNames.TablesAt(e, result.Path, result.ReadsDisk, out bool complete, out _);
            // A table may point at itself: a comment's parent_id references comments.
            if (e.Parent is MarkupElement { } around && ColumnNames.Unquote(around.GetAttributeValue("name")) is string own && ElementInfo.BareName(around.Name) == "CreateTable")
                tables[own] = new List<TableColumn>();
            if (!complete || tables.Count == 0 || tables.ContainsKey(table)) return;
            string[] names = tables.Keys.OrderBy(n => n, StringComparer.Ordinal).ToArray();
            string close = Suggestions.Closest(table, names);
            TextSpan span = ColumnNames.Names(attr, info.GetAttribute("references")).First().Span;
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UnknownColumn,
                $"No migration makes a table '{table}'." + (close != null ? $" Did you mean {close}?" : $" The tables are: {string.Join(", ", names)}."),
                close == null ? null : new[] { new QuickFix($"Change to {close}", new TextChange(span, close)) });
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

using KScript.Language.Catalog;
using KScript.Syntax.Markup;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        private void AnalyzeLetOrSet(MarkupElement e, bool isLet, Scope scope, List<Action> unused)
        {
            ElementInfo info = catalog.GetElement(e.Name);
            MarkupAttribute nameAttr = e.GetAttribute("name");
            MarkupAttribute valueAttr = e.GetAttribute("value");
            MarkupText text = e.SingleText;
            bool hasText = text != null && !text.IsWhitespace;

            foreach (MarkupElement child in e.ChildElements)
            {
                Report(child.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MisplacedElement, $"<{e.Name}> holds a value or assignments, not elements.");
            }

            if (nameAttr == null)
            {
                if (valueAttr != null || e.GetAttribute("op") != null)
                {
                    Report(e.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MissingAttribute, $"<{e.Name}> needs a 'name' for its value.");
                }
                foreach (MarkupAttribute attr in e.Attributes.Where(a => a.Name != "name" && a.Name != "value" && a.Name != "op"))
                {
                    if (attr.Value != null && info.GetAttribute(attr.Name) is AttributeInfo ai)
                    {
                        AnalyzeAttribute(e, attr, ai, scope);
                    }
                }
                if (!hasText)
                {
                    Report(e.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MissingAttribute,
                        isLet ? new Wording("<let> needs a name and a value: <let name=\"x\" value=\"3\" /> or <let>x = 3</let>.", "A variable needs a name and a value: x = 3.")
                              : new Wording("<set> needs a name and a value: <set name=\"x\" value=\"3\" /> or <set>x = 3</set>.", "An assignment needs a name and a value: x = 3."));
                    return;
                }
                AnalyzeStatementsContent(e, scope, declare: isLet);
                return;
            }

            // name="..." form: the value is the attribute or the text, evaluated before the name exists.
            TypeShape shape = TypeShape.Unknown;
            if (valueAttr != null && hasText)
            {
                Report(valueAttr.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttribute, $"<{e.Name}> has both a value attribute and text. Use one.");
            }

            ExpressionRegion region = null;
            string declaredType = e.GetAttributeValue("type")?.Trim();
            if (valueAttr?.Value != null && CheckTypedValue(valueAttr.Value, declaredType, scope, e.Span.Start))
            {
                // Raw text for its type: @kyle for a handle, red for an enum.
            }
            else if (valueAttr?.Value != null)
            {
                region = AnalyzeExpressionRegion(valueAttr.Value, RegionKind.Expression, scope, e, valueAttr);
            }
            else if (hasText && CheckTypedValue(text.Content, declaredType, scope, e.Span.Start))
            {
            }
            else if (hasText)
            {
                region = AnalyzeExpressionRegion(text.Content, RegionKind.Expression, scope, e, null);
            }
            else if (isLet)
            {
                Report(e.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MissingAttribute, $"<let> needs a value: a value attribute or text.");
            }
            else
            {
                Report(e.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MissingAttribute, $"<set> needs a value: a value attribute or text.");
            }

            if (region?.Parse?.Root != null)
            {
                shape = Infer(region.Parse.Root, region);
            }

            foreach (MarkupAttribute attr in e.Attributes.Where(a => a.Name != "name" && a.Name != "value"))
            {
                if (attr.Value != null && info.GetAttribute(attr.Name) is AttributeInfo ai)
                {
                    AnalyzeAttribute(e, attr, ai, scope);
                }
            }

            string type = e.GetAttributeValue("type")?.Trim();
            if (type != null)
            {
                shape = TypeNamed(type, e.Span.Start) ?? TypeShape.Unknown;
            }

            if (nameAttr.Value == null)
            {
                return;
            }

            if (isLet)
            {
                bool isConst = e.Name == "const" || IsYes(e.GetAttributeValue("const"));
                Symbol declared = DeclareFromAttribute(e, "name", scope, e.Span.End, isConst ? SymbolKind.Constant : SymbolKind.Variable, shape);
                if (declared != null && region?.Parse?.Root is LambdaNode lambda)
                {
                    declared.Description = "fn(" + string.Join(", ", lambda.Parameters.Select(p => p.Name)) + ")";
                }
                if (declared != null && e.Documentation is string doc)
                {
                    declared.Description = declared.Description != null ? declared.Description + "\n\n" + doc : doc;
                }
            }
            else
            {
                Symbol assigned = ReferenceVariableByName(nameAttr.Value, scope, isWrite: true, mustBeMutable: true);
                string op = e.GetAttributeValue("op")?.Trim();
                if (op == null || op == "=")
                {
                    Widen(assigned, shape);
                }
            }
        }

        /// <summary>&lt;enum name="Size" values="small, medium, large" /&gt;: a constant map of its values, usable as a parameter type.</summary>
        private void AnalyzeEnum(MarkupElement e, Scope scope)
        {
            MarkupAttribute valuesAttr = e.GetAttribute("values");
            var values = new List<string>();
            if (valuesAttr?.Value != null)
            {
                string text = valuesAttr.Value.Value;
                int start = 0;
                for (int i = 0; i <= text.Length; i++)
                {
                    if (i < text.Length && text[i] != ',')
                    {
                        continue;
                    }
                    string part = text.Substring(start, i - start);
                    string value = part.Trim();
                    int at = start + (part.Length - part.TrimStart().Length);
                    start = i + 1;
                    if (value.Length == 0)
                    {
                        continue;
                    }
                    TextSpan span = valuesAttr.Value.ToSource(new TextSpan(at, value.Length));
                    if (!Lexer.IsIdentStart(value[0]) || !value.All(Lexer.IsIdentChar))
                    {
                        Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"'{value}' can't be an enum value: use letters, digits and _, starting with a letter.");
                    }
                    else if (values.Contains(value, StringComparer.OrdinalIgnoreCase))
                    {
                        Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"'{value}' is listed twice.");
                    }
                    else
                    {
                        values.Add(value);
                    }
                }
            }

            TypeShape shape = new TypeShape(KType.Map);
            foreach (string v in values)
            {
                shape.Fields[v] = new FieldInfo(v, new TypeShape(KType.String), null, $"A value of {e.GetAttributeValue("name")?.Trim()}.");
            }
            Symbol declared = DeclareFromAttribute(e, "name", scope, e.Span.End, SymbolKind.Constant, shape);
            if (declared != null)
            {
                declared.EnumValues = values;
                declared.Description = (e.GetAttributeValue("description") is string d ? d + "\n\n" : string.Empty) + "enum: " + string.Join(", ", values);
            }
        }
    }
}

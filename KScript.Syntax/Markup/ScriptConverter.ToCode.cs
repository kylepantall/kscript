using KScript.Metadata;
using System.Text;

using KScript.Syntax.Text;
using KScript.Syntax.Grammar;

namespace KScript.Syntax.Markup
{
    public static partial class ScriptConverter
    {
        #region XML to .kscript

        private sealed class CodeWriter
        {
            public Func<string, string> ImportPath { get; init; }

            /// <summary>True for an element's attribute that holds a list of names.</summary>
            public Func<string, string, bool> NameList { get; init; }

            /// <summary>Describes an element by name, or null when nothing is known about elements.</summary>
            public Func<string, ElementInfo> Elements { get; init; }

            private readonly StringBuilder sb = new StringBuilder();
            private readonly Scopes scopes = new Scopes();

            public ConversionResult Result { get; } = new ConversionResult();

            private SourceText source;

            public void WriteDocument(MarkupDocument document)
            {
                source = document.Source;
                foreach (MarkupNode node in document.Children)
                {
                    switch (node)
                    {
                        case MarkupComment c:
                            WriteComment(c, 0);
                            break;
                        case MarkupElement e when e.Name == "kscript":
                            if (WritePackageImports(document, null))
                            {
                                sb.Append('\n');
                            }
                            WriteBody(e.Children, 0);
                            break;
                        case MarkupElement e:
                            if (WritePackageImports(document, e))
                            {
                                sb.Append('\n');
                            }
                            WriteElement(e, 0, chained: false);
                            break;
                    }
                }
                // XML's own spellings (lt, gt, eq...) are written the .kscript way.
                Result.Text = CodeSpellings.Normalize(sb.ToString().TrimEnd('\n') + "\n");
            }

            /// <summary>The imports of a package root (&lt;KScript.Routes&gt;), which are written above it rather than inside.</summary>
            private readonly HashSet<MarkupNode> hoisted = new HashSet<MarkupNode>();

            /// <summary>The packages of the elements best known as XML roots, for when nothing describes the elements.</summary>
            internal static readonly Dictionary<string, string> RootPackages = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Window"] = "KScript.UI",
                ["Routes"] = "KScript.Http",
                ["Document"] = "KScript.Document",
            };

            /// <summary>
            /// An XML file names a package in a tag (&lt;KScript.Window&gt;); a .kscript file names it only in an import.
            /// Writes <c>import KScript.UI</c> for each package a KScript.-prefixed element brings in and the file doesn't
            /// import, then the root's own imports, which go at the top of a .kscript file. True if anything was written.
            /// </summary>
            private bool WritePackageImports(MarkupDocument document, MarkupElement root)
            {
                var imported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (MarkupElement import in document.DescendantElements().Where(x => x.Name == "import"))
                {
                    if (import.GetAttributeValue("package")?.Trim() is { Length: > 0 } package)
                    {
                        imported.Add(ElementInfo.BareName(package));
                    }
                }
                bool wrote = false;
                foreach (MarkupElement e in document.DescendantElements().Where(x => x.Name.StartsWith("KScript.", StringComparison.Ordinal)))
                {
                    string bare = ElementInfo.BareName(e.Name);
                    string package = Elements?.Invoke(bare)?.Package ?? (RootPackages.TryGetValue(bare, out string known) ? known : null);
                    if (package == null)
                    {
                        Result.Warnings.Add($"<{e.Name}> on line {LineOf(e)} was written as {bare}: add the import of its package at the top.");
                        continue;
                    }
                    if (imported.Add(ElementInfo.BareName(package)))
                    {
                        Line(0, "import " + package);
                        wrote = true;
                    }
                }
                foreach (MarkupElement import in root?.ChildElements.Where(x => x.Name == "import") ?? Enumerable.Empty<MarkupElement>())
                {
                    hoisted.Add(import);
                    WriteElement(import, 0, chained: false);
                    wrote = true;
                }
                return wrote;
            }

            private static string Pad(int indent) => new string(' ', indent * 2);

            private void Line(int indent, string text) => sb.Append(Pad(indent)).Append(text).Append('\n');

            private void WriteBody(IReadOnlyList<MarkupNode> nodes, int indent)
            {
                MarkupElement previous = null;
                int blankRuns = 0;
                for (int i = 0; i < nodes.Count; i++)
                {
                    switch (nodes[i])
                    {
                        case MarkupText t when t.IsWhitespace:
                            // Keep one blank line where the XML had blank lines between statements.
                            if (previous != null && t.Value.Count(ch => ch == '\n') > 1 && i + 1 < nodes.Count)
                            {
                                blankRuns++;
                            }
                            break;
                        case MarkupText t:
                            Result.Warnings.Add($"Text outside an element was kept as a comment: \"{t.Value.Trim()}\".");
                            Line(indent, "// " + t.Value.Trim().Replace("\n", " "));
                            break;
                        case MarkupComment c:
                            if (c.IsDoc && NextElement(nodes, i) is MarkupElement documented && documented.GetAttribute("description") == null)
                            {
                                break;
                            }
                            if (!c.IsDoc && IsTrailing(nodes, i) && sb.Length > 0 && sb[sb.Length - 1] == '\n')
                            {
                                // <let ... />  <!-- note --> stays on its line: count = 0 // note
                                sb.Length--;
                                sb.Append(" // ").Append(XmlExamples(c.Text.Trim())).Append('\n');
                                break;
                            }
                            FlushBlank(ref blankRuns);
                            WriteComment(c, indent);
                            previous = null;
                            break;
                        case MarkupElement e when hoisted.Contains(e):
                            break;
                        case MarkupElement e:
                            bool chained = previous != null && sb.Length > 0 && sb[sb.Length - 1] == '\n' && sb.ToString().TrimEnd('\n').EndsWith("}", StringComparison.Ordinal)
                                && ((e.Name == "elif" && previous.Name is "if" or "elif")
                                    || (e.Name == "else" && previous.Name is "if" or "elif" or "for"));
                            if (chained)
                            {
                                sb.Length--;
                                sb.Append(' ');
                                blankRuns = 0;
                            }
                            else
                            {
                                FlushBlank(ref blankRuns);
                            }
                            if (e.Name != "if" || NextElement(nodes, i)?.Name is "elif" or "else" || !WriteConditionalThrow(e, indent))
                            {
                                WriteElement(e, indent, chained);
                            }
                            previous = e;
                            break;
                    }
                }
            }

            private bool WriteConditionalThrow(MarkupElement condition, int indent)
            {
                if (condition.Attributes.Count != 1 || condition.GetAttributeValue("test")?.Trim() is not { Length: > 0 } test
                    || condition.ChildElements.FirstOrDefault() is not { Name: "throw" } error
                    || condition.Children.Any(c => c != error && c is not MarkupText { IsWhitespace: true })
                    || error.Children.Any(c => c is not MarkupText { IsWhitespace: true }))
                    return false;
                if (error.Attributes.Count == 0)
                {
                    Line(indent, "throw if " + test);
                    return true;
                }
                if (error.Attributes.Count != 1 || error.GetAttributeValue("value")?.Trim() is not { Length: > 1 } value || value[0] != '{'
                    || ExpressionParser.ParseExpression(value) is not { Root: MapNode, Errors.Count: 0 })
                    return false;
                Line(indent, "throw if " + test + " " + Reindent(value, Pad(indent)));
                return true;
            }

            private void FlushBlank(ref int blankRuns)
            {
                if (blankRuns > 0 && sb.Length > 0 && !sb.ToString().EndsWith("{\n", StringComparison.Ordinal) && !sb.ToString().EndsWith("\n\n", StringComparison.Ordinal))
                {
                    sb.Append('\n');
                }
                blankRuns = 0;
            }

            /// <summary>A one-line comment written after an element on the same line.</summary>
            private static bool IsTrailing(IReadOnlyList<MarkupNode> nodes, int index)
            {
                if (nodes[index] is not MarkupComment c || c.Text.Contains('\n') || c.Text.Trim().Length == 0) return false;
                int before = index - 1;
                if (before >= 0 && nodes[before] is MarkupText space && space.IsWhitespace && !space.Value.Contains('\n')) before--;
                return before >= 0 && before < index && nodes[before] is MarkupElement;
            }

            private static MarkupElement NextElement(IReadOnlyList<MarkupNode> nodes, int index)
            {
                for (int j = index + 1; j < nodes.Count; j++)
                {
                    if (nodes[j] is MarkupText t && t.IsWhitespace)
                    {
                        continue;
                    }
                    return nodes[j] as MarkupElement;
                }
                return null;
            }

            private void WriteComment(MarkupComment c, int indent)
            {
                if (c.IsBlock && !c.Text.Contains("*/", StringComparison.Ordinal))
                {
                    List<string> lines = c.Text.Split('\n').Select(XmlExamples).ToList();
                    if (lines.Count == 1)
                    {
                        Line(indent, "/* " + lines[0] + " */");
                        return;
                    }
                    Line(indent, "/*");
                    foreach (string line in lines)
                    {
                        if (line.Length == 0) sb.Append('\n'); else Line(indent, "  " + line);
                    }
                    Line(indent, "*/");
                    return;
                }
                string prefix = c.IsDoc ? "///" : "//";
                foreach (string line in c.IsDoc ? c.DocText.Split('\n').ToList() : DedentAll(c.Text))
                {
                    string converted = XmlExamples(line);
                    Line(indent, converted.Length == 0 ? prefix : prefix + " " + converted);
                }
            }

            private static readonly System.Text.RegularExpressions.Regex XmlExample =
                new System.Text.RegularExpressions.Regex(@"<[a-z][\w.\-]*(?:\s+[\w\-:]+=""[^""<>]*"")*\s*/>");

            /// <summary>
            /// One-line XML examples in a comment (<c>&lt;import path="lib/x.ks.xml" /&gt;</c>) are written the .kscript
            /// way (<c>import "lib/x.ks.xml"</c>); anything that doesn't convert to one line is kept as written.
            /// </summary>
            private string XmlExamples(string line) => XmlExample.Replace(line, m =>
            {
                MarkupDocument doc = MarkupParser.Parse("<kscript>" + m.Value + "</kscript>", DocumentKind.Script);
                if (doc.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                {
                    return m.Value;
                }
                var writer = new CodeWriter { ImportPath = ImportPath, NameList = NameList, Elements = Elements };
                writer.WriteDocument(doc);
                string text = writer.Result.Text.Trim();
                return text.Length == 0 || text.Contains('\n') ? m.Value : text;
            });

            private void WriteDoc(MarkupElement e, int indent)
            {
                string doc = e.Documentation;
                if (doc == null)
                {
                    return;
                }
                foreach (string line in doc.Split('\n'))
                {
                    Line(indent, line.Length == 0 ? "///" : "/// " + line);
                }
            }

            private void WriteElement(MarkupElement e, int indent, bool chained)
            {
                string pad = chained ? string.Empty : Pad(indent);
                string Attr(string name) => e.GetAttributeValue(name);
                bool Only(params string[] names) => e.Attributes.All(a => names.Contains(a.Name));

                switch (e.Name)
                {
                    case "let" or "const" when Only("name", "value", "const", "type", "description") && !e.ChildElements.Any():
                        {
                            string name = Attr("name")?.Trim();
                            string value = Attr("value") ?? TrimLayout(TextOf(e))?.Trim();
                            if (name == null)
                            {
                                WriteStatements(value, indent, declare: true);
                                return;
                            }
                            bool isConst = e.Name == "const" || IsYes(Attr("const"));
                            if (!isConst && scopes.IsInOuterScope(name))
                            {
                                Result.Warnings.Add($"<let name=\"{name}\"> declared a new ${name} inside a block, hiding the outer one. In .kscript, ${name} = ... changes the outer ${name} instead.");
                            }
                            WriteDoc(e, indent);
                            string type = Attr("type") != null ? ": " + Attr("type").Trim() : string.Empty;
                            sb.Append(pad).Append(isConst ? "const $" : "$").Append(name.TrimStart('$')).Append(type).Append(" = ")
                                .Append(value != null ? Reindent(value.Trim(), Pad(indent)) : "null").Append('\n');
                            scopes.Declare(name);
                            return;
                        }
                    case "set" when Only("name", "value", "op") && !e.ChildElements.Any():
                        {
                            string name = Attr("name")?.Trim().TrimStart('$');
                            string value = Attr("value") ?? TrimLayout(TextOf(e))?.Trim();
                            if (name == null)
                            {
                                WriteStatements(value, indent, declare: false);
                                return;
                            }
                            sb.Append(pad).Append('$').Append(name).Append(' ').Append(Attr("op")?.Trim() ?? "=").Append(' ')
                                .Append(Reindent(value ?? "null", Pad(indent))).Append('\n');
                            return;
                        }
                    case "do" when e.Attributes.Count == 0 && !e.ChildElements.Any():
                        WriteStatements(TrimLayout(TextOf(e))?.Trim(), indent, declare: false);
                        return;
                    case "echo" when Only("value", "format", "newline") && !e.ChildElements.Any():
                        {
                            string options = string.Join(", ", e.Attributes.Where(a => a.Name != "value").Select(a => FormatAttribute(e, a)));
                            sb.Append(pad).Append("echo").Append(options.Length > 0 ? "(" + options + ")" : string.Empty);
                            // XML lays its text out when it runs; a quoted string is printed as written, so it gets the laid-out text.
                            string text = ElementText.Tidy(TextOf(e));
                            if (Attr("value") is string v)
                            {
                                sb.Append(' ').Append(Reindent(v.Trim(), Pad(indent)));
                            }
                            else if (EchoedValue(text) is string value)
                            {
                                // <echo>{ $total * 2 }</echo> prints one value: echo $total * 2, not text that fills it in.
                                sb.Append(' ').Append(Reindent(value, Pad(indent)));
                            }
                            else if (!string.IsNullOrEmpty(text))
                            {
                                sb.Append(' ').Append(Quote(text));
                            }
                            sb.Append('\n');
                            return;
                        }
                    case "if" when Only("test"):
                    case "elif" when Only("test"):
                    case "while" when Only("test"):
                        WriteBlock(e.Name + " " + Attr("test")?.Trim(), e, indent, chained);
                        return;
                    case "guard" when Only("test"):
                        WriteBlock("guard " + Attr("test")?.Trim() + " else", e, indent, chained);
                        return;
                    case "else" when e.Attributes.Count == 0:
                        WriteBlock("else", e, indent, chained);
                        return;
                    case "for" when Only("each", "in", "at") && Attr("each") != null && Attr("in") != null:
                        {
                            scopes.Push();
                            foreach (string v in Attr("each").Split(','))
                            {
                                scopes.Declare(v);
                            }
                            scopes.Declare(Attr("at"));
                            string header = "for " + string.Join(", ", Attr("each").Split(',').Select(x => x.Trim().TrimStart('$')))
                                + (Attr("at") != null ? " at " + Attr("at").Trim().TrimStart('$') : string.Empty) + " in " + Attr("in").Trim();
                            WriteBlock(header, e, indent, chained, pushScope: false);
                            scopes.Pop();
                            return;
                        }
                    case "match" when Only("value") && e.ChildElements.All(c => c.Name is "case" or "default"):
                        {
                            sb.Append(pad).Append("match ").Append(Attr("value")?.Trim()).Append(" {\n");
                            foreach (MarkupNode node in e.Children)
                            {
                                if (node is MarkupComment c)
                                {
                                    WriteComment(c, indent + 1);
                                }
                                else if (node is MarkupElement branch)
                                {
                                    WriteArm(branch, indent + 1);
                                }
                            }
                            Line(indent, "}");
                            return;
                        }
                    case "extend" when Only("type", "description") && Attr("type") is string extended && IsName(extended.Trim())
                        && e.Children.All(n => n is MarkupComment || (n is MarkupText t && t.IsWhitespace) || n is MarkupElement { Name: "fn" }):
                        {
                            if (!chained)
                            {
                                WriteDoc(e, indent);
                            }
                            WriteBlock("extend " + extended.Trim(), e, indent, chained);
                            return;
                        }
                    case "policy" or "listener" when Only("for", "description") && Attr("for") is string model && IsName(model.Trim())
                        && e.Children.All(n => n is MarkupComment || (n is MarkupText t && t.IsWhitespace) || n is MarkupElement { Name: "fn" }):
                        {
                            if (!chained)
                            {
                                WriteDoc(e, indent);
                            }
                            WriteBlock(e.Name + " for " + model.Trim(), e, indent, chained);
                            return;
                        }
                    case "fn" when Only("name", "generics", "params", "value", "description", "override", "returns", "signature", "optional", "surface", TypeBody.PrivateWord) && Attr("name") != null
                        && (Attr(TypeBody.PrivateWord) == null || (TypeBody.IsPrivate(e) && e.Parent?.Name is "type" or "model"))
                        && (Attr("override") == null || (e.Parent?.Name == "extend" && IsYes(Attr("override"))))
                        && (Attr("surface") == null || (Attr("params") == null && ComponentScript.IsRender(e) && ComponentScript.Surfaces.Contains(Attr("surface").Trim()))):
                        {
                            if (!chained)
                            {
                                WriteDoc(e, indent);
                            }
                            string header = (TypeBody.IsPrivate(e) ? "private " : string.Empty) + (Attr("override") != null ? "override fn " : "fn ") + Attr("name").Trim()
                                + (Attr("optional") != null ? "?" : "") + (Attr("generics") is string generics ? "<" + generics.Trim() + ">" : string.Empty) + "(" + (Attr("surface")?.Trim() ?? Attr("params")?.Trim() ?? string.Empty) + ")";
                            if (Attr("returns") is string returns) header += ": " + returns.Trim();
                            if (Attr("signature") != null)
                            {
                                Line(indent, header + ";");
                                return;
                            }
                            scopes.Push();
                            foreach (string p in ParameterNames(Attr("params")))
                            {
                                scopes.Declare(p);
                            }
                            if (Attr("value") is string value && e.ChildElements.All(c => c.Name == "catch"))
                            {
                                sb.Append(pad).Append(header).Append(" => ").Append(Reindent(value.Trim(), Pad(indent))).Append('\n');
                                WriteAttachedCatches(e, indent, expressionBody: true);
                            }
                            else
                            {
                                WriteBlock(header, e, indent, chained, pushScope: false, children: e.Children.Where(n => n is not MarkupElement { Name: "catch" }).ToList());
                                WriteAttachedCatches(e, indent);
                            }
                            scopes.Pop();
                            return;
                        }
                    case "enum" when Only("name", "values", "description") && Attr("name") is string enumName && IsName(enumName.Trim()) && !enumName.Contains('.') && !e.ChildElements.Any() && (Attr("values") ?? string.Empty).All(c => c != '}'):
                        {
                            if (!chained)
                            {
                                WriteDoc(e, indent);
                            }
                            string values = string.Join(", ", KScript.Metadata.NameList.Names(Attr("values")));
                            Line(indent, "enum " + enumName.Trim() + (values.Length > 0 ? " { " + values + " }" : " { }"));
                            return;
                        }
                    case "type" or "model" or "event" when Attr("name") is string typeName && IsName(typeName.Trim()) && !typeName.Contains('.') && e.Children.All(IsTypeLine)
                        && TypeRuleLines(e) is List<string> rules:
                        {
                            if (!chained)
                            {
                                WriteDoc(e, indent);
                            }
                            // fields="login: string, id: int" becomes one line per field, the way .kscript writes types.
                            List<string> fieldLines = FieldsAsLines(Attr("fields"));
                            // The options of every declaration go in its brackets: model User(timestamps, unique: [email]).
                            string options = string.Join(", ", e.Attributes.Where(a => a.Name is not ("name" or "description" or "with" or "extends") && !RuleAttributes.Contains(a.Name)
                                && !(a.Name == "fields" && fieldLines != null)).Select(a => ModelOption(e, a) ?? FormatAttribute(e, a)));
                            sb.Append(pad).Append(e.Name).Append(' ').Append(typeName.Trim()).Append(options.Length > 0 ? "(" + options + ")" : string.Empty);
                            if (Attr("with") is string with)
                            {
                                // with="User, Auditable" is with [User, Auditable].
                                string bases = with.Trim().TrimStart('[').TrimEnd(']');
                                // One base needs no brackets: extends Timestamps.
                                if (e.Name == "model") sb.Append(OneBase(bases) ? " extends " + bases.Trim() : " extends [" + bases.Trim() + "]");
                                else sb.Append(" with [").Append(string.Join(", ", bases.Split(',').Select(b => b.Trim()).Where(b => b.Length > 0))).Append(']');
                            }
                            if (Attr("extends") is string contract) sb.Append(" extends ").Append(contract.Trim());
                            if (!e.ChildElements.Any() && rules.Count == 0 && fieldLines == null && Attr("extends") == null)
                            {
                                sb.Append('\n');
                                return;
                            }
                            // A refinement type with only short rules fits on one line: type Age with [int] { min: 0; max: 150 }.
                            if (!e.ChildElements.Any() && fieldLines == null && !e.Children.OfType<MarkupComment>().Any() && rules.Count <= 3 && rules.Sum(r => r.Length) <= 60)
                            {
                                sb.Append(" { ").Append(string.Join("; ", rules)).Append(" }\n");
                                return;
                            }
                            sb.Append(" {\n");
                            foreach (string rule in rules)
                            {
                                Line(indent + 1, rule);
                            }
                            foreach (string fieldLine in fieldLines ?? new List<string>())
                            {
                                Line(indent + 1, fieldLine);
                            }
                            scopes.Push();
                            foreach (MarkupNode node in e.Children)
                            {
                                if (node is MarkupComment c)
                                {
                                    WriteComment(c, indent + 1);
                                }
                                else if (node is MarkupElement child && child.Name == "field")
                                {
                                    WriteField(child, indent + 1);
                                }
                                else if (node is MarkupElement check && check.Name == "validate")
                                {
                                    WriteDoc(check, indent + 1);
                                    string message = check.GetAttributeValue("message");
                                    Line(indent + 1, "validate: " + Reindent(check.GetAttributeValue("test").Trim(), Pad(indent + 1)) + (message != null ? ", " + Quote(message) : string.Empty));
                                }
                                else if (node is MarkupElement normalize && normalize.Name is "normalize" or "value")
                                {
                                    WriteDoc(normalize, indent + 1);
                                    Line(indent + 1, normalize.Name + ": " + Reindent(normalize.GetAttributeValue("value").Trim(), Pad(indent + 1)));
                                }
                                else if (node is MarkupElement { Name: "fn" } method)
                                {
                                    WriteElement(method, indent + 1, false);
                                }
                                else if (node is MarkupElement { Name: CodeParser.ConstructWord } construct)
                                {
                                    WriteConstruct(construct, indent + 1);
                                }
                                else if (node is MarkupElement nested && ComponentScript.IsNestedDeclaration(nested))
                                {
                                    WriteElement(nested, indent + 1, false);
                                }
                            }
                            scopes.Pop();
                            Line(indent, "}");
                            WriteAttachedCatches(e, indent);
                            return;
                        }
                    case "call" when Only("fn", "args", "into") && Attr("fn") != null && !e.Children.Any():
                        {
                            // <call fn="greet" args="'x'" into="r" /> is @greet('x'), or r = @greet('x').
                            string call = "@" + Attr("fn").Trim().TrimStart('@') + "(" + (Attr("args")?.Trim() ?? string.Empty) + ")";
                            if (Attr("into") is string to)
                            {
                                scopes.Declare(to);
                                call = "$" + to.Trim().TrimStart('$') + " = " + call;
                            }
                            Line(indent, call);
                            return;
                        }
                    case "return" when Only("value") && !e.Children.Any():
                        Line(indent, Attr("value") is string rv ? "return " + Reindent(rv.Trim(), Pad(indent)) : "return");
                        return;
                    case "wait" when Only("duration") && Attr("duration") is string duration && !e.Children.Any():
                        Line(indent, "wait(duration: " + duration.Trim() + ")");
                        return;
                    case "exit" when Only("code") && !e.Children.Any():
                        Line(indent, Attr("code") is string code ? "exit " + code.Trim() : "exit");
                        return;
                    case "strict" when e.Attributes.Count == 0 && !e.Children.Any():
                    case "break" when e.Attributes.Count == 0 && !e.Children.Any():
                    case "continue" when e.Attributes.Count == 0 && !e.Children.Any():
                        Line(indent, e.Name);
                        return;
                    case "throw" when Only("value") && Attr("value") != null && !e.Children.Any():
                        Line(indent, "throw " + Reindent(Attr("value").Trim(), Pad(indent)));
                        return;
                    case "throw" when e.Attributes.Count == 0 && !e.Children.Any(c => !(c is MarkupText t && t.IsWhitespace)):
                        Line(indent, "throw");
                        return;
                    case "error" when Attr("name") is string errorName && IsName(errorName.Trim()) && !errorName.Contains('.') && e.Children.All(IsFieldLine)
                        && (Attr("extends") == null || IsName(Attr("extends").Trim())):
                        {
                            if (!chained)
                            {
                                WriteDoc(e, indent);
                            }
                            string options = string.Join(", ", e.Attributes.Where(a => a.Name is not ("name" or "description" or "extends")).Select(a => FormatAttribute(e, a)));
                            sb.Append(pad).Append("error ").Append(errorName.Trim()).Append(options.Length > 0 ? "(" + options + ")" : string.Empty);
                            if (Attr("extends") is string extends)
                            {
                                sb.Append(" extends ").Append(extends.Trim());
                            }
                            if (!e.ChildElements.Any())
                            {
                                sb.Append('\n');
                                return;
                            }
                            sb.Append(" {\n");
                            foreach (MarkupNode node in e.Children)
                            {
                                if (node is MarkupComment c)
                                {
                                    WriteComment(c, indent + 1);
                                }
                                else if (node is MarkupElement field)
                                {
                                    WriteField(field, indent + 1);
                                }
                            }
                            Line(indent, "}");
                            return;
                        }
                    case "job" when Attr("name") is string jobName && IsName(jobName.Trim()) && !jobName.Contains('.')
                        && e.Children.All(n => IsFieldLine(n) || n is MarkupElement { Name: "fn" }):
                        {
                            if (!chained)
                            {
                                WriteDoc(e, indent);
                            }
                            List<string> fieldLines = FieldsAsLines(Attr("fields"));
                            string options = string.Join(", ", e.Attributes.Where(a => a.Name is not ("name" or "description") && !(a.Name == "fields" && fieldLines != null)).Select(a => FormatAttribute(e, a)));
                            sb.Append(pad).Append("job ").Append(jobName.Trim()).Append(options.Length > 0 ? "(" + options + ")" : string.Empty);
                            if (!e.ChildElements.Any() && fieldLines == null)
                            {
                                sb.Append('\n');
                                return;
                            }
                            sb.Append(" {\n");
                            foreach (string fieldLine in fieldLines ?? new List<string>())
                            {
                                Line(indent + 1, fieldLine);
                            }
                            scopes.Push();
                            foreach (MarkupNode node in e.Children)
                            {
                                if (node is MarkupComment c)
                                {
                                    WriteComment(c, indent + 1);
                                }
                                else if (node is MarkupElement child && child.Name == "field")
                                {
                                    WriteField(child, indent + 1);
                                }
                                else if (node is MarkupElement method)
                                {
                                    WriteElement(method, indent + 1, false);
                                }
                            }
                            scopes.Pop();
                            Line(indent, "}");
                            return;
                        }
                    case "throw" when Only("type", "message") && !e.ChildElements.Any() && (Attr("type") == null || IsName(Attr("type").Trim())):
                        {
                            string message = Attr("message") ?? (TextOf(e) is string thrown ? ElementText.Tidy(thrown) : null);
                            Line(indent, "throw" + (Attr("type") != null ? " " + Attr("type").Trim() : string.Empty) + (message != null ? " " + DoubleQuote(message) : string.Empty));
                            return;
                        }
                    case "try" when e.Attributes.Count == 0:
                        WriteTry(e, indent, chained);
                        return;
                    case "import" when Only("package", "path", "as", "names") && !e.Children.Any():
                        {
                            string line = Attr("package") != null ? "import " + Attr("package").Trim()
                                : Attr("names") != null ? "import " + Attr("names").Trim() + " from " + DoubleQuote(ConvertedImport(Attr("path")))
                                : "import " + DoubleQuote(ConvertedImport(Attr("path") ?? string.Empty));
                            Line(indent, line + (Attr("as") != null ? " as " + Attr("as").Trim() : string.Empty));
                            return;
                        }
                }

                WriteGeneric(e, indent, chained);
            }

            private static readonly string[] RuleAttributes = { "min", "max", "pattern", "one_of", "not", KScript.Metadata.TypeVariants.Rule, "parse" };

            /// <summary>
            /// A model's lists of fields as they go in its brackets, names as they are:
            /// <c>unique: [email, [team, slug]]</c>, <c>hidden: [password]</c>. Null for anything else.
            /// </summary>
            /// <summary>True when a model's bases are one name, with no comma outside brackets: Timestamps, Audit(hidden: [a, b]).</summary>
        private static bool OneBase(string bases)
        {
            int depth = 0;
            foreach (char c in bases)
            {
                if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}') depth--;
                else if (c == ',' && depth == 0) return false;
            }
            return bases.Trim().Length > 0;
        }

        private static string ModelOption(MarkupElement e, MarkupAttribute a)
            {
                string value = a.Value?.Value?.Trim();
                if (e.Name != "model" || string.IsNullOrEmpty(value))
                {
                    return null;
                }
                // A flag that is on is its bare name: model Post(timestamps, soft_deletes).
                ModelSetting setting = Lexicon.ModelSetting(a.Name);
                if (setting?.Form == ModelSettingForm.Flag && IsYes(value))
                {
                    return a.Name;
                }
                return setting?.Form == ModelSettingForm.List
                    ? a.Name + ": " + (value.StartsWith('[') ? value : "[" + string.Join(", ", value.Split(',').Select(v => v.Trim()).Where(v => v.Length > 0)) + "]")
                    : null;
            }

            /// <summary>
            /// A type's rule attributes as .kscript lines (<c>min: 0</c>, <c>pattern: /^[a-z]+$/</c>, <c>one_of: [a, b]</c>),
            /// or null if one can't be written as a line.
            /// </summary>
            private static List<string> TypeRuleLines(MarkupElement e)
            {
                var lines = new List<string>();
                foreach (string name in RuleAttributes)
                {
                    string value = e.GetAttributeValue(name)?.Trim();
                    if (value == null)
                    {
                        continue;
                    }
                    if (name == KScript.Metadata.TypeVariants.Rule)
                    {
                        // One name per line or all on one: the converter writes them on one line, in order.
                        lines.Add(name + ": [" + string.Join(", ", KScript.Metadata.NameList.Split(value).Select(n => n.Name)) + "]");
                        continue;
                    }
                    if (value.Contains('\n'))
                    {
                        return null;
                    }
                    string written = name switch
                    {
                        "pattern" => value.StartsWith('/') ? value : Quote(value),
                        "min" or "max" => NumberText.IsNumber(value) ? value : Quote(value),
                        "one_of" or "not" or KScript.Metadata.TypeVariants.Rule => value.StartsWith('[') ? value : "[" + string.Join(", ", value.Split(',').Select(v => v.Trim()).Where(v => v.Length > 0)) + "]",
                        _ => value,
                    };
                    lines.Add(name + ": " + written);
                }
                return lines;
            }

            /// <summary>What the body of a .kscript type can hold: fields, validate, normalize and value rules, fn methods, comments.</summary>
            private static bool IsTypeLine(MarkupNode node)
            {
                if (node is MarkupElement { Name: "catch" } || IsFieldLine(node))
                {
                    return true;
                }
                if (node is MarkupElement nested && ComponentScript.IsNestedDeclaration(nested))
                {
                    // A component's own type, model, enum or error is written the way it is at the top of a file.
                    return nested.Name is "type" or "model" ? nested.Children.All(IsTypeLine) : !nested.ChildElements.Any(c => c.Name != "field");
                }
                if (node is MarkupElement { Name: CodeParser.ConstructWord } construct)
                {
                    return construct.Attributes.All(a => a.Name == "description")
                        && construct.ChildElements.Where(c => c.Name == "field").All(f => IsFieldLine(f) && f.GetAttribute("value") == null);
                }
                if (!(node is MarkupElement e) || e.Children.Any(c => !(c is MarkupText t && t.IsWhitespace)))
                {
                    return node is MarkupElement fn && fn.Name == "fn";
                }
                return e.Name switch
                {
                    "validate" => e.Attributes.All(a => a.Name is "test" or "message") && e.GetAttribute("test")?.Value != null
                        && (e.GetAttributeValue("message") is not string m || !m.Contains('\n')),
                    "normalize" or "value" => e.Attributes.All(a => a.Name == "value") && e.GetAttribute("value")?.Value != null,
                    "fn" => true,
                    _ => false,
                };
            }

            /// <summary>
            /// &lt;construct&gt; is <c>construct({ x: number, y: number = 0 }) { ... }</c>: its fields one per line in the
            /// braces, then its statements as the block.
            /// </summary>
            private void WriteConstruct(MarkupElement construct, int indent)
            {
                WriteDoc(construct, indent);
                int start = sb.Length;
                Line(indent, CodeParser.ConstructWord + "({");
                int fields = sb.Length;
                foreach (MarkupNode node in construct.Children)
                {
                    if (node is not MarkupElement { Name: "field" } field) continue;
                    WriteField(field, indent + 1);
                    sb.Insert(sb.Length - 1, ',');
                }
                string close = "})";
                // A few short fields fit on the line: construct({ name: string, done: bool = false }).
                string[] lines = sb.ToString(fields, sb.Length - fields).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToArray();
                if (lines.Length is > 0 and <= 3 && lines.Sum(l => l.Length) <= 60 && !lines.Any(l => l.StartsWith('/')))
                {
                    sb.Length = start;
                    close = CodeParser.ConstructWord + "({ " + string.Join(" ", lines).TrimEnd(',') + " })";
                }
                List<MarkupNode> body = construct.Children.Where(n => n is not MarkupElement { Name: "field" }).ToList();
                if (body.All(n => n is MarkupText { IsWhitespace: true }))
                {
                    Line(indent, close);
                    return;
                }
                WriteBlock(close, construct, indent, chained: false, children: body);
            }

            /// <summary>A &lt;field&gt; the one-line form can hold, a comment, or layout.</summary>
            private static bool IsFieldLine(MarkupNode node)
            {
                if (node is MarkupComment || (node is MarkupText t && t.IsWhitespace))
                {
                    return true;
                }
                if (!(node is MarkupElement f) || f.Name != "field" || f.Children.Any(c => !(c is MarkupText ft && ft.IsWhitespace)))
                {
                    return false;
                }
                if (f.Attributes.Any(a => a.Name is not ("name" or "type" or "from" or "default" or "optional" or "value" or "description" or TypeBody.PrivateWord)))
                {
                    return false;
                }
                if (f.GetAttribute(TypeBody.PrivateWord) != null && !(TypeBody.IsPrivate(f) && f.Parent?.Name is "type" or "model"))
                {
                    return false;
                }
                string name = f.GetAttributeValue("name")?.Trim() ?? string.Empty;
                string type = f.GetAttributeValue("type")?.Trim();
                string optional = f.GetAttributeValue("optional")?.Trim();
                return IsName(name.TrimEnd('?')) && !name.Contains('.')
                    && (type == null || (type.Length > 0 && type.All(c => Lexer.IsIdentChar(c) || c is '.' or '[' or ']' or '?' or '(' or ')' or ':' or ',' or ' ' or '\'' or '-')))
                    && (optional == null || (optional.Length > 0 && FlagText.Read(optional) != null))
                    && !(f.GetAttribute("default") != null && f.GetAttribute("value") != null);
            }

            /// <summary><c>&lt;field name="stars" type="int" from="stargazers_count" /&gt;</c> is <c>stars: int from stargazers_count</c>.</summary>
            private void WriteField(MarkupElement f, int indent)
            {
                string Attr(string name) => f.GetAttributeValue(name)?.Trim();
                WriteDoc(f, indent);
                string name = Attr("name");
                if (FlagText.IsYes(Attr("optional")) && !name.EndsWith('?'))
                {
                    name += "?";
                }
                var line = new StringBuilder(TypeBody.IsPrivate(f) ? "private " + name : name);
                if (Attr("type") is string type)
                {
                    line.Append(": ").Append(type);
                }
                if (Attr("from") is string from)
                {
                    bool bare = from.Length > 0 && from.All(c => !char.IsWhiteSpace(c) && c is not (';' or '}' or '=' or '"'));
                    line.Append(" from ").Append(bare ? from : DoubleQuote(from));
                }
                if (Attr("default") is string defaultValue)
                {
                    // A field with no type reads its value after ':' when the value can't be taken for a type.
                    bool colon = Attr("type") == null && Attr("from") == null && TypeBody.ValueAt(defaultValue, 0);
                    line.Append(colon ? ": " : " = ").Append(Reindent(defaultValue, Pad(indent)));
                }
                else if (Attr("value") is string value)
                {
                    line.Append(" => ").Append(Reindent(value, Pad(indent)));
                }
                Line(indent, line.ToString());
            }

            private static bool IsName(string s) => s.Length > 0 && Lexer.IsIdentStart(s[0]) && s.All(c => Lexer.IsIdentChar(c) || c == '.');

            private string ConvertedImport(string src) => ImportPath(src.Trim());

            private static ExprNode AssignedRoot(ExprNode target)
            {
                while (target is MemberNode or IndexNode)
                {
                    target = target is MemberNode m ? m.Target : ((IndexNode)target).Target;
                }
                return target;
            }

            private void WriteStatements(string statements, int indent, bool declare)
            {
                if (string.IsNullOrWhiteSpace(statements))
                {
                    return;
                }
                if (declare)
                {
                    foreach (ExprNode node in ExpressionParser.ParseStatements(statements).Nodes)
                    {
                        if (node is AssignmentNode a && a.Operator == "=")
                        {
                            scopes.Declare(a.Name);
                        }
                    }
                }
                // One statement per line (a .kscript line ending in ; starts a new statement anyway).
                ParseResult parsed = ExpressionParser.ParseStatements(statements);
                if (parsed.Errors.Count > 0)
                {
                    Line(indent, Reindent(statements.Trim(), Pad(indent)));
                    return;
                }
                foreach (ExprNode node in parsed.Nodes)
                {
                    string statement = statements.Substring(node.Span.Start, node.Span.End - node.Span.Start).Trim();
                    if (node is AssignmentNode a && AssignedRoot(a.Target) is IdentifierNode { Span.Length: > 0 } root && root.Name != "this"
                        && statement.StartsWith(root.Name, StringComparison.Ordinal))
                    {
                        statement = "$" + statement; // x = 3 is written $x = 3
                    }
                    Line(indent, Reindent(statement, Pad(indent)));
                }
            }

            private void WriteBlock(string header, MarkupElement e, int indent, bool chained, bool pushScope = true, IReadOnlyList<MarkupNode> children = null)
            {
                string pad = chained ? string.Empty : Pad(indent);
                children ??= e.Children;
                if (!children.Any(c => !(c is MarkupText t && t.IsWhitespace)))
                {
                    sb.Append(pad).Append(header).Append(" { }\n");
                    return;
                }
                sb.Append(pad).Append(header).Append(" {\n");
                if (pushScope)
                {
                    scopes.Push();
                }
                WriteBody(children, indent + 1);
                if (pushScope)
                {
                    scopes.Pop();
                }
                Line(indent, "}");
            }

            /// <summary>
            /// A &lt;case&gt; or &lt;default&gt; as a match arm: <c>1, 2 =&gt; { }</c>, <c>_ when $n &gt; 9 =&gt; { }</c>,
            /// <c>_ =&gt; { }</c>. An arm that holds one short statement is written on its line: <c>1 =&gt; echo 'one'</c>.
            /// </summary>
            private void WriteArm(MarkupElement branch, int indent)
            {
                string values = branch.Name == "default" ? null : branch.GetAttributeValue("is")?.Trim();
                string test = branch.Name == "default" ? null : branch.GetAttributeValue("when")?.Trim();
                string head = (string.IsNullOrEmpty(values) ? "_" : values) + (string.IsNullOrEmpty(test) ? string.Empty : " when " + test) + " =>";

                List<MarkupNode> body = branch.Children.Where(c => !(c is MarkupText t && t.IsWhitespace)).ToList();
                if (body.Count == 1 && body[0] is MarkupElement)
                {
                    int mark = sb.Length;
                    scopes.Push();
                    WriteBody(branch.Children, indent);
                    scopes.Pop();
                    string statement = sb.ToString(mark, sb.Length - mark).Trim('\n');
                    sb.Length = mark;
                    if (statement.IndexOf('\n') < 0 && statement.IndexOf(',') < 0 && statement.IndexOf("//", StringComparison.Ordinal) < 0)
                    {
                        Line(indent, head + " " + statement.Trim());
                        return;
                    }
                }
                WriteBlock(head, branch, indent, chained: false);
            }

            /// <summary>The names in a catch's type: <c>NotFound, Conflict</c>, <c>NotFound | Conflict</c> or <c>[IO, Network]</c>.</summary>
            private static List<string> ErrorTypeNames(string text) => KScript.Metadata.NameList.Names(text, bars: true);

            private void WriteTry(MarkupElement e, int indent, bool chained)
            {
                string pad = chained ? string.Empty : Pad(indent);
                List<MarkupNode> body = e.Children.Where(c => !(c is MarkupElement x && x.Name is "catch" or "finally")).ToList();
                sb.Append(pad).Append("try {\n");
                scopes.Push();
                WriteBody(body, indent + 1);
                scopes.Pop();
                sb.Append(Pad(indent)).Append('}');
                WriteClauses(e.ChildElements.Where(c => c.Name is "catch" or "finally"), indent);
            }

            private void WriteAttachedCatches(MarkupElement e, int indent, bool expressionBody = false)
            {
                if (!e.ChildElements.Any(c => c.Name == "catch")) return;
                if (!expressionBody) sb.Length--;
                WriteClauses(e.ChildElements.Where(c => c.Name == "catch"), indent, expressionBody);
            }

            private void WriteClauses(IEnumerable<MarkupElement> clauses, int indent, bool newLine = false)
            {
                foreach (MarkupElement clause in clauses)
                {
                    scopes.Push();
                    sb.Append(newLine ? Pad(indent) : " ");
                    newLine = false;
                    if (clause.Name == "finally")
                    {
                        sb.Append("finally");
                    }
                    else
                    {
                        sb.Append("catch");
                        string name = clause.GetAttributeValue("as")?.Trim().TrimStart('$');
                        List<string> types = clause.GetAttributeValue("type") is string type ? ErrorTypeNames(type) : null;
                        if (types != null && types.All(t => IsName(t) && char.IsUpper(t[0])) && types.Count > 0)
                        {
                            // catch NotFound | Conflict as e
                            sb.Append(' ').Append(string.Join(" | ", types));
                            if (name != null)
                            {
                                sb.Append(" as ").Append(name);
                            }
                        }
                        else
                        {
                            if (clause.GetAttributeValue("type") is string raw)
                            {
                                sb.Append("(type: ").Append(FormatValue(raw)).Append(')');
                            }
                            if (name != null && name.Length > 0 && char.IsUpper(name[0]))
                            {
                                // A capitalised name would read as an error type.
                                sb.Append(types == null ? " Error" : string.Empty).Append(" as ").Append(name);
                            }
                            else if (name != null)
                            {
                                sb.Append(' ').Append(name);
                            }
                        }
                        if (name != null)
                        {
                            scopes.Declare(name);
                        }
                        if (clause.GetAttributeValue("when") is string when)
                        {
                            sb.Append(" when ").Append(when.Trim());
                        }
                    }
                    if (!clause.Children.Any(c => !(c is MarkupText t && t.IsWhitespace)))
                    {
                        sb.Append(" { }");
                    }
                    else
                    {
                        sb.Append(" {\n");
                        WriteBody(clause.Children, indent + 1);
                        sb.Append(Pad(indent)).Append('}');
                    }
                    scopes.Pop();
                }
                sb.Append('\n');
            }

            private void WriteGeneric(MarkupElement e, int indent, bool chained)
            {
                string pad = chained ? string.Empty : Pad(indent);
                if (BlockStatements.Contains(e.Name) && e.Name != "kscript")
                {
                    Result.Warnings.Add($"<{e.Name}> on line {LineOf(e)} has a shape the short form can't hold, so it was written as {e.Name}(...).");
                }
                // A package is named only in an import: <KScript.Window> is Window (see WritePackageImports).
                sb.Append(pad).Append(ElementInfo.BareName(e.Name));
                if (e.Attributes.Count > 0)
                {
                    string positional = CodeArguments.Positional(e.Name);
                    IEnumerable<string> arguments = e.Attributes.Where(a => a.Name == positional && a.Value != null).Select(a => FormatAttribute(e, a) is string written && written.StartsWith(a.Name + ": ", StringComparison.Ordinal) ? written[(a.Name.Length + 2)..] : a.ValueText)
                        .Concat(e.Attributes.Where(a => a.Name != positional || a.Value == null).Select(a => FormatAttribute(e, a)));
                    sb.Append('(').Append(string.Join(", ", arguments)).Append(')');
                }
                List<MarkupNode> content = e.Children.Where(c => !(c is MarkupText t && t.IsWhitespace)).ToList();
                bool hasElements = content.Any(c => c is MarkupElement);
                string text = hasElements ? null : TrimLayout(TextOf(e));
                if (!string.IsNullOrEmpty(text))
                {
                    sb.Append(' ').Append(DoubleQuote(text));
                }
                if (hasElements)
                {
                    if (content.OfType<MarkupText>().Any())
                    {
                        Result.Warnings.Add($"<{e.Name}> on line {LineOf(e)} mixes text and elements; the text was kept as comments.");
                    }
                    sb.Append(" {\n");
                    scopes.Push();
                    WriteBody(e.Children, indent + 1);
                    scopes.Pop();
                    sb.Append(Pad(indent)).Append('}');
                }
                sb.Append('\n');
            }

            private int LineOf(MarkupElement e) => source.GetPosition(e.Span.Start).Line + 1;

            private string FormatAttribute(MarkupElement e, MarkupAttribute a)
            {
                if (a.Value == null || a.ValueText.Trim() == "yes")
                {
                    return a.Name;
                }
                ElementInfo element = Elements?.Invoke(ElementInfo.BareName(e.Name));
                AttributeInfo info = element?.GetAttribute(a.Name);
                bool text = info != null && info.Kind is AttributeKind.Template or AttributeKind.Path;
                if (CodeArguments.TakesFunctions(ElementInfo.BareName(e.Name), info))
                {
                    // <spawn fn="send"> becomes spawn(fn: @send): a function is @name wherever one is named.
                    return a.Name + ": " + CodeArguments.FunctionNames(a.ValueText, code: true);
                }
                if (NameList(e.Name, a.Name) && global::KScript.Metadata.NameList.Names(a.ValueText) is { Count: > 1 } names
                    && names.All(n => IsSafeBare(n)))
                {
                    // <Middleware use="log, cors"> becomes Middleware(use: [log, cors]); text in a list is quoted.
                    return a.Name + ": [" + string.Join(", ", names.Select(n => text ? "'" + n + "'" : n)) + "]";
                }
                if (Elements == null)
                {
                    return a.Name + ": " + FormatValue(a.ValueText);
                }
                return a.Name + ": " + FormatByKind(a, info, element);
            }

            /// <summary>
            /// The value as .kscript writes it for what the argument holds: quotes make a string and everything else
            /// is code, so text is quoted, values and names are bare, lists are arrays and handlers are in braces.
            /// </summary>
            private static string FormatByKind(MarkupAttribute a, AttributeInfo info, ElementInfo element)
            {
                string value = a.ValueText;
                string trimmed = value.Trim();
                AttributeKind kind = info?.Kind ?? (a.Name.StartsWith("on_", StringComparison.Ordinal) || a.Name.StartsWith("on-", StringComparison.Ordinal) ? AttributeKind.Statements : AttributeKind.Template);
                switch (kind)
                {
                    case AttributeKind.Statements:
                        return "{ " + trimmed + " }";
                    case AttributeKind.Expression:
                        return IsSafeBare(trimmed) || IsWholeString(trimmed) ? trimmed : "(" + trimmed + ")";
                    case AttributeKind.ExpressionList:
                        return IsSafeBare(trimmed) || IsWholeString(trimmed) ? trimmed : "[" + trimmed + "]";
                    case AttributeKind.Bool:
                        if (CodeArguments.IsBoolWord(trimmed.ToLowerInvariant()))
                        {
                            return FlagText.IsYes(trimmed) ? "true" : "false";
                        }
                        // { not $ready }: a condition worked out when it is read is written as the condition.
                        return trimmed.Length > 2 && trimmed[0] == '{' && trimmed[trimmed.Length - 1] == '}' && IsSafeBare(trimmed.Substring(1, trimmed.Length - 2).Trim())
                            ? trimmed.Substring(1, trimmed.Length - 2).Trim()
                            : Quote(value);
                    case AttributeKind.Template:
                    case AttributeKind.Text:
                    case AttributeKind.Path:
                    case AttributeKind.Selector:
                        if (info?.IsName == true && IsSafeBare(trimmed))
                        {
                            return trimmed;
                        }
                        // An argument the element doesn't list (a component's input) that is one { value } is that value.
                        if (info == null && trimmed.Length > 2 && trimmed[0] == '{' && trimmed.IndexOf('}') == trimmed.Length - 1
                            && trimmed.Substring(1, trimmed.Length - 2).Trim() is { Length: > 0 } lone && lone[0] is '$' or '@' && IsSafeBare(lone))
                        {
                            return lone;
                        }
                        return IsNumber(trimmed) ? trimmed : Quote(value);
                    default:
                        if (CodeArguments.IsList(kind, info) && !IsSafeBare(trimmed))
                        {
                            return "[" + trimmed + "]";
                        }
                        return FormatValue(value);
                }
            }

            private static bool IsNumber(string value) => NumberText.IsNumber(value);

            /// <summary>True when the value is one "double quoted" string and nothing else.</summary>
            private static bool IsWholeString(string value) =>
                value.Length >= 2 && value[0] == '"' && !value.Contains('\n') && Quotes.Close(value, 0, value.Length) == value.Length - 1;

            /// <summary>Writes a value bare when the parser would read it back unchanged, else in double quotes.</summary>
            private static string FormatValue(string value)
            {
                return IsSafeBare(value) ? value : Quote(value);
            }

            private static bool IsSafeBare(string value)
            {
                if (value.Length == 0 || value != value.Trim() || value.Contains('\n') || value.Contains("//") || value[0] == '"' || value == "yes")
                {
                    return false;
                }
                int depth = 0;
                char quote = '\0';
                foreach (char c in value)
                {
                    if (quote != '\0')
                    {
                        if (c == quote)
                        {
                            quote = '\0';
                        }
                        continue;
                    }
                    switch (c)
                    {
                        case '\'':
                        case '"':
                            quote = c;
                            break;
                        case '(':
                        case '[':
                        case '{':
                            depth++;
                            break;
                        case ')':
                        case ']':
                        case '}':
                            if (--depth < 0)
                            {
                                return false;
                            }
                            break;
                        case ',' when depth == 0:
                        case ';' when depth == 0:
                            return false;
                    }
                }
                return depth == 0 && quote == '\0';
            }
        }

        /// <summary>
        /// Text as a string literal, in the cleanest form that reads back unchanged: 'single quotes' when nothing in it
        /// is filled in and it holds no quote, line break or line-join backslash; otherwise "double quotes" with the
        /// parser's two escapes, \" and \\.
        /// </summary>
        /// <summary>
        /// The expression of element text that is one <c>{ expr }</c> and nothing else, or null. It is echoed as a value
        /// (<c>echo [1, 2]-&gt;count()</c>), which prints the same as the text that fills it in.
        /// </summary>
        internal static string EchoedValue(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Contains('\n'))
            {
                return null;
            }
            // Element text reads $name and @call() bare too: <echo>$total</echo> is echo $total.
            Template template = TemplateParser.Parse(text, allowBareReferences: true);
            List<TemplateSegment> parts = template.Segments.Where(s => !(s.Kind == TemplateSegmentKind.Text && string.IsNullOrWhiteSpace(s.Text))).ToList();
            if (parts.Count != 1 || parts[0] is not { Expression.Success: true } segment
                || segment.Kind is not (TemplateSegmentKind.Interpolation or TemplateSegmentKind.Reference))
            {
                return null;
            }
            string written = text.Substring(segment.Span.Start, segment.Span.Length);
            string inside = (segment.Kind == TemplateSegmentKind.Interpolation ? written.Substring(1, written.Length - 2) : written).Trim();
            return inside.Length == 0 ? null : inside;
        }

        internal static string Quote(string text)
        {
            return CanSingleQuote(text) ? "'" + text + "'" : DoubleQuote(text);
        }

        /// <summary>"text" with the parser's two escapes, \" and \\: for the places only double quotes are read (an import's file, an element's text).</summary>
        internal static string DoubleQuote(string text)
        {
            var sb = new StringBuilder("\"");
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '"')
                {
                    sb.Append("\\\"");
                }
                else if (c == '\\' && (i + 1 == text.Length || text[i + 1] == '"' || text[i + 1] == '\\'))
                {
                    sb.Append("\\\\");
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.Append('"').ToString();
        }

        /// <summary>True when <paramref name="text"/> reads back the same in 'single quotes', which have no escapes and fill nothing in.</summary>
        internal static bool CanSingleQuote(string text) =>
            text.IndexOfAny(new[] { '\'', '$', '{', '}', '\n', '\r' }) < 0 && !text.EndsWith('\\');

        #endregion
    }
}

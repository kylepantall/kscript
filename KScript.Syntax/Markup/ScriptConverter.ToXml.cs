using KScript.Metadata;
using System.Text;

using KScript.Syntax.Text;
using KScript.Syntax.Grammar;

namespace KScript.Syntax.Markup
{
    public static partial class ScriptConverter
    {
        #region .kscript to XML

        private sealed class XmlWriter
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
                foreach (int open in document.FunctionBlocks.Keys.Order())
                {
                    // XML attributes hold expressions, not statements: the block is copied, and won't run as XML.
                    Result.Warnings.Add($"The fn block {{ }} on line {source.GetPosition(open).Line + 1} holds statements, which XML can't: {BlockFunctions.Instead}");
                }
                if (!WritePackageRoot(document))
                {
                    WriteNodes(document.Children, 0);
                }
                Result.Text = sb.ToString().TrimEnd('\n') + "\n";
            }

            /// <summary>
            /// A .kscript file that is one thing (<c>import KScript.Http</c>, its other imports, then <c>Routes { }</c>) is
            /// the XML file whose root names the package: &lt;KScript.Routes&gt;, with the other imports inside it. False
            /// when the file isn't that shape, and is written as a &lt;kscript&gt; script.
            /// </summary>
            private bool WritePackageRoot(MarkupDocument document)
            {
                List<MarkupElement> roots = document.RootElements.ToList();
                if (roots.Count != 1 || roots[0].Name != "kscript" || roots[0].Attributes.Count > 0 || roots[0].Children.Any(n => n is MarkupText t && !t.IsWhitespace))
                {
                    return false;
                }
                MarkupElement script = roots[0];
                List<MarkupElement> others = script.ChildElements.Where(e => e.Name != "import").ToList();
                if (others.Count != 1 || !char.IsUpper(others[0].Name[0]))
                {
                    return false;
                }
                MarkupElement main = others[0];
                string package = Elements?.Invoke(main.Name)?.Package ?? (CodeWriter.RootPackages.TryGetValue(main.Name, out string known) ? known : null);
                List<MarkupElement> imports = script.ChildElements.Where(e => e.Name == "import").ToList();
                MarkupElement packageImport = package == null ? null : imports.FirstOrDefault(i =>
                    string.Equals(ElementInfo.BareName(i.GetAttributeValue("package")?.Trim()), ElementInfo.BareName(package), StringComparison.OrdinalIgnoreCase) && i.GetAttribute("as") == null);
                if (packageImport == null || script.Children.SkipWhile(n => n != main).Skip(1).Any(n => n is MarkupElement))
                {
                    return false;
                }
                imports.Remove(packageImport);

                var top = new List<MarkupNode>(document.Children.TakeWhile(n => n != script));
                top.AddRange(script.Children.TakeWhile(n => n != main).Where(n => n is MarkupComment));
                top.Add(main);
                top.AddRange(script.Children.SkipWhile(n => n != main).Skip(1).Where(n => n is MarkupComment));
                top.AddRange(document.Children.SkipWhile(n => n != script).Skip(1));

                string name = main.Name;
                List<MarkupNode> children = main.Children.ToList();
                try
                {
                    main.Name = "KScript." + name;
                    if (imports.Count > 0)
                    {
                        var moved = new List<MarkupNode>(imports);
                        if (children.Any(n => n is MarkupElement || n is MarkupComment))
                        {
                            moved.Add(new MarkupText { Content = DecodedText.Plain("\n\n", 0) });
                        }
                        main.Children.InsertRange(0, moved);
                    }
                    WriteNodes(top, 0);
                }
                finally
                {
                    main.Name = name;
                    main.Children.Clear();
                    main.Children.AddRange(children);
                }
                return true;
            }

            private static string Pad(int indent) => new string(' ', indent * 2);

            private void WriteChildren(MarkupElement e, int indent) => WriteNodes(e.Children, indent);

            private void WriteNodes(IReadOnlyList<MarkupNode> nodes, int indent)
            {
                var comment = new List<string>();
                void FlushComment()
                {
                    if (comment.Count == 0)
                    {
                        return;
                    }
                    WriteCommentLines(comment, indent);
                    comment.Clear();
                }

                for (int i = 0; i < nodes.Count; i++)
                {
                    switch (nodes[i])
                    {
                        case MarkupComment c when comment.Count == 0 && IsTrailing(nodes, i) && sb.Length > 0 && sb[sb.Length - 1] == '\n':
                            // count = 0 // note stays on its line: <let ... /> <!-- note -->
                            sb.Length--;
                            sb.Append(" <!-- ").Append(c.Text.Trim().Replace("--", "- -")).Append(" -->\n");
                            break;
                        case MarkupComment c:
                            // Consecutive // lines become one XML comment. (/// lines are descriptions, not comments.)
                            comment.AddRange(c.Text.Replace("\r\n", "\n").Split('\n'));
                            break;
                        case MarkupText t when t.IsWhitespace && t.Value.Count(ch => ch == '\n') > 1:
                            FlushComment();
                            if (i > 0 && i + 1 < nodes.Count && !sb.ToString().EndsWith("\n\n", StringComparison.Ordinal))
                            {
                                sb.Append('\n');
                            }
                            break;
                        case MarkupElement child:
                            FlushComment();
                            WriteElement(child, indent);
                            break;
                    }
                }
                FlushComment();
            }

            /// <summary>A one-line // comment written after a statement on the same line.</summary>
            private bool IsTrailing(IReadOnlyList<MarkupNode> nodes, int index)
            {
                if (source == null || index == 0 || nodes[index] is not MarkupComment c || c.Text.Contains('\n') || nodes[index - 1] is not MarkupElement previous)
                {
                    return false;
                }
                int from = previous.Span.End, to = c.Span.Start;
                return from <= to && to <= source.Length && source.Text.IndexOf('\n', from, to - from) < 0;
            }

            private void WriteCommentLines(List<string> lines, int indent)
            {
                List<string> body = DedentAll(string.Join("\n", lines).Replace("--", "- -"));
                if (body.Count <= 1)
                {
                    sb.Append(Pad(indent)).Append("<!-- ").Append(body.FirstOrDefault() ?? string.Empty).Append(" -->\n");
                    return;
                }
                sb.Append(Pad(indent)).Append("<!--\n");
                foreach (string line in body)
                {
                    sb.Append(line.Length > 0 ? Pad(indent + 1) + line : string.Empty).Append('\n');
                }
                sb.Append(Pad(indent)).Append("-->\n");
            }

            private void WriteElement(MarkupElement e, int indent)
            {
                // Scope bookkeeping mirrors the runtime: a block's body is a new scope.
                switch (e.Name)
                {
                    case "let":
                        if (e.GetAttributeValue("name") is string declared)
                        {
                            scopes.Declare(declared);
                        }
                        break;
                    case "do" when TextOf(e) != null:
                        WriteAssignment(e, indent);
                        return;
                }

                List<MarkupAttribute> attributes = e.Attributes.ToList();
                // let const="yes" is written as <const>, the element made for it.
                string tag = e.Name;
                if (tag == "let" && attributes.Any(a => a.Name == "const" && IsYes(a.ValueText)))
                {
                    tag = "const";
                    attributes.RemoveAll(a => a.Name == "const");
                }
                string doc = e.GetAttributeValue("description");
                if (doc != null && (doc.Contains('\n') || doc.TrimStart().StartsWith("@", StringComparison.Ordinal) || doc.Contains("\n@")))
                {
                    // Long or tagged docs read better as a <!--- doc comment --> than as an attribute.
                    attributes.RemoveAll(a => a.Name == "description");
                    string body = doc.Replace("--", "- -");
                    sb.Append(Pad(indent)).Append("<!---\n");
                    foreach (string line in body.Split('\n'))
                    {
                        sb.Append(line.Length > 0 ? Pad(indent + 1) + line : string.Empty).Append('\n');
                    }
                    sb.Append(Pad(indent)).Append("-->\n");
                }

                // A long value reads better as element text: <let name="people">[ ... ]</let>.
                string textValue = null;
                // echo 'hi' prints the text as written: <echo>hi</echo>, as echo "hi" does.
                if (e.Name == "echo" && attributes.Count == 1 && attributes[0].Name == "value" && !e.Children.Any()
                    && attributes[0].ValueText.Trim() is string said && said.Length >= 2 && said[0] == '\'' && Quotes.Close(said, 0, said.Length) == said.Length - 1
                    && said[1..^1] is string plain && ScriptConverter.CanSingleQuote(plain) && plain.Length > 0 && ElementText.Tidy(plain) == plain)
                {
                    attributes.Clear();
                    textValue = plain;
                }
                if (e.Name is "let" or "set" or "const" && e.GetAttributeValue("value") is string v && v.Contains('\n') && !e.Children.Any())
                {
                    attributes.RemoveAll(a => a.Name == "value");
                    textValue = Reindent(v, Pad(indent + 1));
                }

                sb.Append(Pad(indent)).Append('<').Append(tag);
                if (attributes.Count == 1 && attributes[0].Name == ShorthandCondition.AttributeFor(tag)
                    && ShorthandCondition.CanWrite(attributes[0].ValueText))
                {
                    // <if $ready> rather than <if test="$ready">.
                    sb.Append(' ').Append(attributes[0].ValueText.Trim());
                    attributes.Clear();
                }
                foreach (MarkupAttribute a in attributes)
                {
                    sb.Append(' ').Append(a.Name);
                    if (a.Value != null && e.Name == "import" && a.Name == "path")
                    {
                        sb.Append("=\"").Append(EscapeAttribute(ImportPath(a.ValueText.Trim()))).Append('"');
                    }
                    else if (a.Value != null && CodeArguments.TakesFunctions(ElementInfo.BareName(e.Name), Elements?.Invoke(ElementInfo.BareName(e.Name))?.GetAttribute(a.Name)))
                    {
                        // spawn(fn: @send) becomes <spawn fn="send">, and tools: [@a, @b] becomes tools="a, b".
                        sb.Append("=\"").Append(EscapeAttribute(CodeArguments.FunctionNames(a.ValueText, code: false))).Append('"');
                    }
                    else if (a.Value != null && NameList(e.Name, a.Name) && global::KScript.Metadata.NameList.IsArray(a.ValueText))
                    {
                        // Middleware(use: [log, cors]) becomes <Middleware use="log, cors">.
                        sb.Append("=\"").Append(EscapeAttribute(string.Join(", ", global::KScript.Metadata.NameList.Names(a.ValueText)))).Append('"');
                    }
                    else if (a.Value != null)
                    {
                        sb.Append("=\"").Append(EscapeAttribute(Reindent(a.ValueText, Pad(indent + 1)))).Append('"');
                    }
                }

                List<MarkupNode> content = e.Children.Where(c => !(c is MarkupText t && t.IsWhitespace)).ToList();
                if (textValue != null)
                {
                    sb.Append('>').Append(EscapeText(textValue)).Append("</").Append(tag).Append(">\n");
                    return;
                }
                if (content.Count == 0)
                {
                    sb.Append(" />\n");
                    return;
                }
                if (content.All(c => c is MarkupText) && e.Name == "echo" && e.GetAttribute("value") == null
                    && string.Concat(content.Cast<MarkupText>().Select(t => t.Value)) is string exact && ElementText.Tidy(exact) != exact)
                {
                    // echo "  - item" prints its spaces, which XML text would lose: the string goes in value instead.
                    sb.Append(" value=\"").Append(EscapeAttribute(Quote(exact))).Append("\" />\n");
                    return;
                }
                if (content.All(c => c is MarkupText))
                {
                    sb.Append('>').Append(EscapeText(string.Concat(content.Cast<MarkupText>().Select(t => t.Value)))).Append("</").Append(tag).Append(">\n");
                    return;
                }

                sb.Append(">\n");
                bool block = e.Name != "kscript" && !e.Name.StartsWith("KScript.", StringComparison.Ordinal);
                if (block)
                {
                    scopes.Push();
                }
                switch (e.Name)
                {
                    case "for":
                        foreach (string name in (e.GetAttributeValue("each") ?? string.Empty).Split(','))
                        {
                            scopes.Declare(name);
                        }
                        scopes.Declare(e.GetAttributeValue("at"));
                        break;
                    case "fn":
                        foreach (string p in ParameterNames(e.GetAttributeValue("params")))
                        {
                            scopes.Declare(p);
                        }
                        break;
                    case "catch":
                        scopes.Declare(e.GetAttributeValue("as"));
                        break;
                    case "type":
                        // A type's methods and its construct block change its fields: field = ... is a <set>.
                        foreach (MarkupElement field in TypeBody.Fields(e))
                        {
                            scopes.Declare(field.GetAttributeValue("name")?.Trim().TrimEnd('?'));
                        }
                        break;
                }
                foreach (MarkupNode node in e.Children)
                {
                    if (node is MarkupText t && !t.IsWhitespace)
                    {
                        sb.Append(Pad(indent + 1)).Append(EscapeText(t.Value.Trim())).Append('\n');
                    }
                }
                WriteChildren(e, indent + 1);
                if (block)
                {
                    scopes.Pop();
                }
                sb.Append(Pad(indent)).Append("</").Append(tag).Append(">\n");
            }

            /// <summary>
            /// x = 3 in a .kscript file declares x the first time. XML says which: &lt;let&gt; for a new name,
            /// &lt;set&gt; for a change, &lt;do&gt; for calls and anything else.
            /// </summary>
            private void WriteAssignment(MarkupElement e, int indent)
            {
                string text = TextOf(e)?.Trim() ?? string.Empty;
                ParseResult parsed = ExpressionParser.ParseStatements(text);
                if (parsed.Errors.Count == 0 && parsed.Nodes.Count == 1 && parsed.Nodes[0] is AssignmentNode a
                    && a.Target is VariableNode or IdentifierNode)
                {
                    string value = Reindent(text.Substring(a.Value.Span.Start, a.Value.Span.End - a.Value.Span.Start).Trim(), Pad(indent + 1));
                    string name = a.Name;
                    if (a.Operator == "=" && !scopes.IsVisible(name))
                    {
                        scopes.Declare(name);
                        WriteNamed("let", name, null, value, indent);
                        return;
                    }
                    WriteNamed("set", name, a.Operator == "=" ? null : a.Operator, value, indent);
                    return;
                }

                bool declares = false;
                foreach (ExprNode node in parsed.Nodes)
                {
                    if (node is AssignmentNode s && s.Operator == "=" && s.Target is VariableNode or IdentifierNode && !scopes.IsVisible(s.Name))
                    {
                        declares = true;
                        scopes.Declare(s.Name);
                    }
                }
                if (declares)
                {
                    Result.Warnings.Add($"\"{text}\" declares new variables and does other things; it was written as <let> text, which declares every name it assigns.");
                }
                sb.Append(Pad(indent)).Append(declares ? "<let>" : "<do>").Append(EscapeText(Reindent(text, Pad(indent + 1)))).Append(declares ? "</let>\n" : "</do>\n");
            }

            private void WriteNamed(string element, string name, string op, string value, int indent)
            {
                sb.Append(Pad(indent)).Append('<').Append(element).Append(" name=\"").Append(name).Append('"');
                if (op != null)
                {
                    sb.Append(" op=\"").Append(EscapeAttribute(op)).Append('"');
                }
                if (value.Contains('\n'))
                {
                    sb.Append('>').Append(EscapeText(value)).Append("</").Append(element).Append(">\n");
                    return;
                }
                sb.Append(" value=\"").Append(EscapeAttribute(value)).Append("\" />\n");
            }

            // '>' is fine in XML (so -> and |> stay readable); only ']]>' needs it escaped.
            private static string EscapeText(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace("]]>", "]]&gt;");

            private static string EscapeAttribute(string s) => EscapeText(s).Replace("\"", "&quot;");
        }

        #endregion
    }
}

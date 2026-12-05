using System.Text;

using KScript.Language.Analysis;
using KScript.Metadata;
using KScript.Language.Catalog;
using KScript.Syntax.Markup;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    public sealed partial class LanguageService
    {
        private static readonly Dictionary<string, string> OperatorDocs = KScript.Syntax.Grammar.OperatorTable.All
            .Where(o => o.Summary != null).ToDictionary(o => o.Text, o => o.Summary, StringComparer.Ordinal);

        public HoverResult GetHover(DocumentAnalysis analysis, int offset)
        {
            // $minutes+$hours with the pointer on +: the editor asks at the end of $minutes, but the character is the operator.
            string all = analysis.Source.Text;
            if (offset > 0 && offset < all.Length && Lexer.IsIdentChar(all[offset - 1]) && !Lexer.IsIdentChar(all[offset])
                && analysis.InnermostRegion(r => r.SourceSpan.Start < offset && offset < r.SourceSpan.End, offset) is ExpressionRegion around
                && OperatorStartingAt(around, around.Source.FromSource(offset)) is HoverResult op)
            {
                return op;
            }
            if (DocCommentAt(analysis, offset) is DocCommentSpot docComment)
            {
                // A name the comment points at (@see @welcome) hovers as the symbol it links to.
                return DocCommentHover(analysis, offset, docComment)
                    ?? (analysis.ReferenceAt(offset) is { InDocComment: true } mention ? new HoverResult(SymbolMarkdown(analysis, mention.Symbol), mention.Span) : null);
            }
            if (MaskTypeHover(analysis, offset) is HoverResult maskType)
            {
                return maskType;
            }
            if (MaskHover(analysis, offset) is HoverResult mask)
            {
                return mask;
            }
            if (TypeBodyHover(analysis, offset) is HoverResult body)
            {
                return body;
            }
            if (HeaderWordHover(analysis, offset) is HoverResult headerWord)
            {
                return headerWord;
            }
            if (TypeNameHover(analysis, offset) is HoverResult typeName)
            {
                return typeName;
            }
            // .published in a Status slot: the enum's value it stands for.
            if (analysis.DotTargets.FirstOrDefault(t => t.Span.Start <= offset && offset <= t.Span.End) is { Shown: not null } dot)
            {
                string values = dot.Enum?.EnumValues is List<string> words ? $"\n\n{dot.Enum.Name} is one of: {string.Join(", ", words)}." : string.Empty;
                return new HoverResult($"```kscript-code\n{dot.Shown}\n```\nThe slot takes a {dot.Shown.Substring(0, dot.Shown.IndexOf('.'))}, so .{dot.Shown.Substring(dot.Shown.IndexOf('.') + 1)} is its value.{values}", dot.Span);
            }
            if (analysis.NamedColumnAt(offset) is NamedColumn column)
            {
                string type = column.Type != null ? $": `{column.Type}`" : string.Empty;
                return new HoverResult($"**{column.Name}**{type}\n\nA {column.What} of {column.Owner ?? "the table"}.", column.Span);
            }
            if (StatementElementHover(analysis, offset) is HoverResult statement)
            {
                return statement;
            }
            if (analysis.BuiltInErrorAt(offset) is (string errorName, TextSpan errorSpan))
            {
                return new HoverResult(ErrorTypeMarkdown(errorName) + DocsLink(errorName), errorSpan);
            }
            Cursor cursor = Locate(analysis, offset);
            if (cursor.InAttributeValue && ShorthandHover(cursor) is HoverResult shorthand)
            {
                return shorthand;
            }

            if (cursor.InElementName || cursor.InEndTagName)
            {
                MarkupElement e = cursor.TagElement;
                TextSpan span = cursor.InElementName ? e.NameSpan : e.EndNameSpan.Value;
                ElementInfo info = Catalog.GetElement(e.Name);
                // const x = 1 is a <let>: the hover is about the word written.
                string written = analysis.Source.Text.Substring(span.Start, span.Length);
                if (analysis.Markup.Syntax == SourceSyntax.Code && written != e.Name && KScript.Syntax.Grammar.Lexicon.Statement(written)?.Help is string help)
                {
                    return new HoverResult($"**{written}**\n\n{help}{DocsLink(written)}", span);
                }
                if (info != null)
                {
                    return new HoverResult(ElementMarkdown(info, analysis.Markup.Syntax == SourceSyntax.Code) + (info.Planned ? string.Empty : DocsLink(info.Name)), span);
                }
                RetiredInfo retired = Catalog.GetRetiredElement(e.Name);
                if (retired != null)
                {
                    return new HoverResult(retired.Renamed ? retired.Message($"**{e.Name}**") : $"**<{e.Name}>** was removed in KScript 2.\n\n{retired.Replacement}", span);
                }
                DocumentLink link = analysis.LinkAt(offset);
                if (link != null)
                {
                    return new HoverResult($"**<{e.Name}>** component\n\n`{link.TargetPath}`", span);
                }
                return null;
            }

            if (cursor.InAttributeName)
            {
                ElementInfo info = Catalog.GetElement(cursor.TagElement.Name);
                AttributeInfo a = info?.GetAttribute(cursor.Attribute.Name);
                if (a == null && analysis.MarkupAt(offset).Kind != DocumentKind.Script &&
                    !global::KScript.Pages.PageElementNames.KScript.Contains(cursor.TagElement.Name) && ComponentFile(analysis.Path, cursor.TagElement.Name) == null)
                    a = global::KScript.Pages.LiveAttributes.Get(cursor.Attribute.Name);
                if (a != null)
                {
                    return new HoverResult($"**{a.Name}** ({KindLabel(a)}{(a.Required ? ", required" : string.Empty)})\n\n{DeprecationLine(a.Deprecated, a.Name)}{a.Description}{OptionsLine(a)}{HereLine(analysis, cursor.TagElement, a)}{(info != null && !info.Planned ? DocsLink(info.Name) : string.Empty)}", cursor.Attribute.NameSpan);
                }
                RetiredInfo retired = Catalog.GetRetiredAttribute(info, cursor.Attribute.Name);
                if (retired != null)
                {
                    return new HoverResult(retired.Renamed ? retired.Message($"**{cursor.Attribute.Name}**") : $"**{cursor.Attribute.Name}** was removed in KScript 2.\n\n{retired.Replacement}", cursor.Attribute.NameSpan);
                }
                return null;
            }

            SymbolReference reference = analysis.ReferenceAt(offset);
            // A field used in code ($post.title) is described by what the expression knows about it.
            if (reference?.Symbol.Kind == SymbolKind.Field && cursor.Region != null && cursor.InCode
                && ExpressionHover(analysis, cursor.Region, cursor.LocalIndex) is HoverResult fieldHover)
            {
                return fieldHover;
            }
            if (reference != null)
            {
                string markdown = reference.IsPatternLiteral
                    ? $"```kscript-code\n{analysis.Source[reference.Span]}: {reference.Symbol.Name}\n```"
                    : SymbolMarkdown(analysis, reference.Symbol);
                return new HoverResult(markdown, reference.Span);
            }

            if (cursor.Region != null && cursor.InCode)
            {
                return ExpressionHover(analysis, cursor.Region, cursor.LocalIndex);
            }

            DocumentLink fileLink = analysis.LinkAt(offset);
            if (fileLink != null)
            {
                return new HoverResult($"`{fileLink.TargetPath}`", fileLink.Span);
            }
            return null;
        }

        /// <summary>locale(set: 'fr') in a &lt;do&gt;: the statement's name and argument names hover as the element's.</summary>
        private HoverResult StatementElementHover(DocumentAnalysis analysis, int offset)
        {
            foreach (MarkupElement e in analysis.StatementElements)
            {
                if (!e.Span.Contains(offset)) continue;
                ElementInfo info = Catalog.GetElement(e.Name);
                if (info == null) return null;
                if (e.NameSpan.Start <= offset && offset <= e.NameSpan.End)
                    return new HoverResult(ElementMarkdown(info, code: true) + (info.Planned ? string.Empty : DocsLink(info.Name)), e.NameSpan);
                foreach (MarkupAttribute attr in e.Attributes)
                {
                    if (attr.NameSpan.Start <= offset && offset <= attr.NameSpan.End && info.GetAttribute(attr.Name) is AttributeInfo a)
                        return new HoverResult($"**{a.Name}** ({KindLabel(a)}{(a.Required ? ", required" : string.Empty)})\n\n{DeprecationLine(a.Deprecated, a.Name)}{a.Description}{OptionsLine(a)}{(info.Planned ? string.Empty : DocsLink(info.Name))}", attr.NameSpan);
                }
            }
            return null;
        }

        private HoverResult ExpressionHover(DocumentAnalysis analysis, ExpressionRegion region, int index)
        {
            if (ArgumentNameHover(analysis, region, index) is HoverResult argument)
            {
                return argument;
            }

            ExprNode node = NodeAt(region, index);
            switch (node)
            {
                case CastNode cast when cast.OperatorSpan.Contains(index):
                    return new HoverResult("**as**\n\nConverts the value to the named type and checks its rules.", region.Source.ToSource(cast.OperatorSpan));

                case CastNode cast when cast.TypeSpan.Contains(index) && InferAt(analysis, region, cast).Type != KType.Any:
                    return new HoverResult($"`{cast.TypeName}`", region.Source.ToSource(cast.TypeSpan));

                case CommandCallNode c when c.NameSpan.Contains(index):
                {
                    CallableInfo command = Catalog.GetCommand(c.Name) ?? PackageAliasCommand(analysis, region, c.Name);
                    TextSpan span = region.Source.ToSource(c.NameSpan);
                    if (command != null)
                    {
                        return new HoverResult(CallableMarkdown(command) + HoverExtras(command, analysis), span);
                    }
                    RetiredInfo retired = Catalog.GetRetiredCommand(c.Name);
                    return retired != null ? new HoverResult($"**@{c.Name}** was removed in KScript 2.\n\n{retired.Replacement}", span) : null;
                }

                case MethodCallNode m when m.NameSpan.Contains(index):
                    return MethodHover(analysis, region, m.Name, m.Target, m.NameSpan, m);

                // In |> upper(), the node under the cursor is the identifier, not the call around it.
                case IdentifierNode id2:
                {
                    PipeNode pipe = region.Nodes.SelectMany(n => n.DescendantsAndSelf()).OfType<PipeNode>().FirstOrDefault(p => p.Right is CallNode cn && cn.Callee == id2);
                    if (pipe != null)
                    {
                        return MethodHover(analysis, region, id2.Name, pipe.Left, id2.Span);
                    }
                    break;
                }

                // 1h + 30m: the operator a native type declares, with what it gives.
                case BinaryNode binary when binary.OperatorSpan.Contains(index)
                    && TypeInference.NativeBinary(binary.Operator, InferAt(analysis, region, binary.Left), InferAt(analysis, region, binary.Right)) is NativeOperatorInfo native:
                    return new HoverResult($"```kscript-code\n{native.Display}: {native.Result}\n```\n\n{native.Summary}", region.Source.ToSource(binary.OperatorSpan));

                case MemberNode member when member.NameSpan.Contains(index):
                {
                    if (ConfigField(analysis, region, member) is ConfigKey setting)
                        return new HoverResult($"```kscript-code\n{setting.Name}: {setting.Type}\n```", region.Source.ToSource(member.NameSpan));
                    TypeShape target = InferAt(analysis, region, member.Target);
                    if (target.Fields.TryGetValue(member.Name, out FieldInfo field))
                    {
                        return new HoverResult($"```kscript-code\n.{field.Name}: {field.Shape.Pretty()}\n```" + (field.Description != null ? "\n\n" + field.Description : string.Empty),
                            region.Source.ToSource(member.NameSpan));
                    }
                    if ((Catalog.GetField(target.Kind, member.Name) ?? Catalog.GetField(target.Type, member.Name)) is ValueFieldInfo builtIn)
                    {
                        return new HoverResult($"```kscript-code\n{builtIn.Receiver}.{builtIn.Name}: {builtIn.Type ?? KType.Any}\n```\n\n{builtIn.Description}"
                            + (ExampleBlock(builtIn.Example, analysis.Markup.Syntax == SourceSyntax.Code) is string example ? "\n\n" + example : string.Empty), region.Source.ToSource(member.NameSpan));
                    }
                    break;
                }
            }

            // Operators and keywords, from the token under the cursor.
            foreach (TextSpan code in region.CodeSpans)
            {
                foreach (Token token in Lexer.Tokenize(region.Source.Value, code.Start, Math.Min(code.End, region.Source.Value.Length)))
                {
                    if (token.Span.Start <= index && index <= token.Span.End
                        && (token.Kind == TokenKind.Punctuation || token.Kind == TokenKind.Identifier) && OperatorDocs.TryGetValue(token.Text, out string doc))
                    {
                        return new HoverResult($"**{token.Text}**\n\n{doc}{RangeNote(region, token.Span)}", region.Source.ToSource(token.Span));
                    }
                }
            }

            if (node is LiteralNode || node is ListNode || node is MapNode || node is BinaryNode)
            {
                TypeShape shape = InferAt(analysis, region, node);
                if (shape.Type != KType.Any)
                {
                    return new HoverResult($"```kscript-code\n{shape}\n```", region.Source.ToSource(node.Span));
                }
            }
            return null;
        }

        /// <summary>
        /// For <c>..</c> or <c>..=</c> between numbers written out (<c>1..=10 step 3</c>), the first and last values and how
        /// many there are, so whether the end is taken in can be seen without running it. Empty otherwise.
        /// </summary>
        private static string RangeNote(ExpressionRegion region, TextSpan operatorSpan)
        {
            IEnumerable<ExprNode> roots = region.Parse != null ? region.Parse.Nodes : region.Template?.Expressions.Select(s => s.Node) ?? Enumerable.Empty<ExprNode>();
            RangeNode range = roots.Where(r => r != null).SelectMany(r => r.DescendantsAndSelf()).OfType<RangeNode>().FirstOrDefault(r => r.OperatorSpan.Start == operatorSpan.Start && r.OperatorSpan.Length == operatorSpan.Length);
            if (range == null || Number(range.Start) is not double start || Number(range.End) is not double end) return string.Empty;
            double step = range.Step == null ? (end >= start ? 1 : -1) : Number(range.Step) ?? 0;
            if (step == 0) return string.Empty;
            double span = (end - start) / step;
            double count = range.Inclusive
                ? (span < -Math.Abs(span) * 1e-12 ? 0 : Math.Floor(span + Math.Max(Math.Abs(span), 1) * 1e-12) + 1)
                : Math.Ceiling(span - Math.Abs(span) * 1e-12);
            if (count <= 0) return "\n\nThis range is empty.";
            string Show(double n) => Math.Round(n, 10).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string last = Show(start + (count - 1) * step);
            return count == 1 ? $"\n\nHere: just {Show(start)}." : $"\n\nHere: {Show(start)} to {last}, {Show(count)} values.";
        }

        private static double? Number(ExprNode node) => node switch
        {
            LiteralNode { Kind: LiteralKind.Number } literal when double.TryParse(literal.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value) => value,
            UnaryNode { Operator: "-" } minus when Number(minus.Operand) is double inner => -inner,
            _ => null,
        };

        /// <summary>The hover of an operator whose first character is at <paramref name="index"/>, or null.</summary>
        private static HoverResult OperatorStartingAt(ExpressionRegion region, int index)
        {
            foreach (TextSpan code in region.CodeSpans)
            {
                foreach (Token token in Lexer.Tokenize(region.Source.Value, code.Start, Math.Min(code.End, region.Source.Value.Length)))
                {
                    if (token.Span.Start == index && token.Kind == TokenKind.Punctuation && OperatorDocs.TryGetValue(token.Text, out string doc))
                    {
                        return new HoverResult($"**{token.Text}**\n\n{doc}{RangeNote(region, token.Span)}", region.Source.ToSource(token.Span));
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// A native type or enum named where a type is written (<c>tz: timezone</c>, <c>fn f(size: Size)</c>,
        /// <c>type="timezone"</c>): what it is and what it accepts.
        /// </summary>
        /// <summary>
        /// Hover for a word of a header that isn't a statement (<see cref="KScript.Syntax.Grammar.Lexicon.HeaderWords"/>):
        /// the <c>with</c> of <c>type Percent with [int] {</c>, <c>extends</c>, <c>override fn</c>, <c>private</c>, a for's <c>in</c>.
        /// </summary>
        private HoverResult HeaderWordHover(DocumentAnalysis analysis, int offset)
        {
            if (analysis.Markup.Syntax != SourceSyntax.Code) return null;
            string text = analysis.Source.Text;
            int start = WordStart(text, offset), end = offset;
            while (end < text.Length && Lexer.IsIdentChar(text[end])) end++;
            if (start == end || (start > 0 && text[start - 1] is '$' or '@' or '.' or '>')) return null;
            string word = text.Substring(start, end - start);
            if (!KScript.Syntax.Grammar.Lexicon.HeaderWords.TryGetValue(word, out var help)) return null;
            MarkupElement e = analysis.Markup.FindElementAt(start);
            bool inHeader = e != null && start >= e.Span.Start && start < e.StartTagSpan.End && !(e.Attributes.Any(a => a.Span.Contains(start) && a.NameSpan.Length == 0 && a.Span.Length > 0));
            bool fits = word switch
            {
                "with" or "extends" => inHeader && KScript.Syntax.Grammar.DeclarationBlocks.Keywords.Contains(e.Name),
                "in" or "at" => inHeader && e.Name == "for",
                // override fn and private x: the first word of a member's line.
                _ => text.LastIndexOf('\n', Math.Max(0, start - 1)) is int nl && string.IsNullOrWhiteSpace(text.Substring(nl + 1, start - nl - 1)),
            };
            return fits ? new HoverResult($"**{word}**\n\n{help.Help}{DocsLink(help.Docs)}", TextSpan.FromBounds(start, end)) : null;
        }

        private HoverResult TypeNameHover(DocumentAnalysis analysis, int offset)
        {
            string text = analysis.Source.Text;
            int start = WordStart(text, offset), end = offset;
            while (end < text.Length && Lexer.IsIdentChar(text[end]))
            {
                end++;
            }
            if (start == end || (start > 0 && (text[start - 1] == '$' || text[start - 1] == '@' || text[start - 1] == '.')))
            {
                return null;
            }
            int p = start;
            while (p > 0 && (text[p - 1] == ' ' || text[p - 1] == '\t'))
            {
                p--;
            }
            bool typePosition = (p > 0 && text[p - 1] == ':' && !(p > 1 && text[p - 2] == ':'))
                || (p >= 6 && text.Substring(p - 6, 6) == "type=\"")
                // type Percent with [int]: the types it is built from.
                || (analysis.Markup.Syntax == SourceSyntax.Code && analysis.Markup.FindElementAt(start) is { Name: "type" or "model" } declaration
                    && declaration.GetAttribute("with") is { NameSpan.Length: 0 } with && with.Span.Contains(start));
            string name = text.Substring(start, end - start);
            // A built-in type's hover links to its docs; a type of the project's own says where it is declared.
            string docs = CoreTypes.ContainsKey(name) || NativeTypes.Get(name) != null ? DocsLink(name) : string.Empty;
            return typePosition && TypeMarkdown(analysis, name) is string markdown ? new HoverResult(markdown + docs, TextSpan.FromBounds(start, end)) : null;
        }

        /// <summary>A built-in error type: what it extends, its HTTP status and what it means.</summary>
        internal static string ErrorTypeMarkdown(string name)
        {
            KScript.Runtime.ErrorType type = KScript.Runtime.ErrorTypes.BuiltIn[name];
            string extends = type.Parent == null ? string.Empty : " extends " + type.Parent.Name;
            string status = type.Status is int code ? $" Its HTTP status is {code}." : string.Empty;
            // <type> reads as a tag that a hover drops: write it as code.
            string description = System.Text.RegularExpressions.Regex.Replace(type.Description, @"<([a-z]+)>", "`$1`");
            return $"```kscript-code\nerror {type.Name}{extends}\n```\nA built-in error type. {description}{status}";
        }

        /// <summary>The types every value starts as, for hover where a type is written (<c>name: string(min: 1)</c>).</summary>
        private static readonly Dictionary<string, string> CoreTypes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["string"] = "Text: `'Joan'`, or `\"Hello $name\"` to fill values in. `string(min: 1, max: 40)` limits its length.",
            ["int"] = "A whole number: `42`. `int(min: 0, max: 10)` limits its range.",
            ["float"] = "A number with a fraction: `2.5`. `float(min: 0)` limits its range.",
            ["number"] = "Any number, whole or not: `42`, `2.5`. `number(min: 0)` limits its range.",
            ["bool"] = "`true` or `false`.",
            ["list"] = "A list of values: `[1, 2, 3]`. `string[]` is a list of one type.",
            ["map"] = "Keys and values: `{ name: 'Joan', age: 41 }`. Declare a `type` to name its fields.",
            ["date"] = "A date and time: `@now()`, `@today()`, or text such as `'2026-11-30'`.",
            ["any"] = "Any value: the type isn't checked.",
            ["fn"] = "A function: `fn(x) => $x * 2`, or a declared one by name.",
        };

        /// <summary>Markdown for a native type or enum: what it is, an example, and the values it accepts. Null for other names.</summary>
        internal string TypeMarkdown(DocumentAnalysis analysis, string name)
        {
            if (EnumValuesOf(analysis, name) is IReadOnlyList<string> members)
            {
                return $"```kscript-code\nenum {name}\n```\n\nOne of: " + string.Join(", ", members.Select(m => "`" + m + "`")) + ".";
            }
            if (KScript.Metadata.NativeTypes.Get(name) is not KScript.Metadata.NativeTypeInfo native)
            {
                return CoreTypes.TryGetValue(name, out string about) ? $"```kscript-code\n{name}\n```\n\n{about}" : null;
            }
            StringBuilder sb = new StringBuilder($"```kscript-code\n{name}\n```\n\n{native.Description}");
            sb.Append("\n\nExample: `").Append(native.Example.Trim('\'')).Append('`');
            if (native.Options.Count > 0)
            {
                sb.Append("\n\nOptions: ").Append(string.Join(", ", native.Options.Select(o => "`" + o + "`")));
            }
            List<KScript.Runtime.NativeValueSuggestion> values = AcceptedValues(analysis, name);
            if (values.Count > 0)
            {
                sb.Append("\n\nAccepts ").Append(values.Count > 12 ? $"{values.Count} values, such as " : string.Empty)
                  .Append(string.Join(", ", values.Take(12).Select(v => "`" + v.Value + "`"))).Append(values.Count > 12 ? ", ..." : string.Empty)
                  .Append(". The editor suggests them where a ").Append(name).Append(" is expected.");
            }
            return sb.ToString();
        }

        /// <summary><c>math.sqrt</c> through <c>import KScript.Math as math</c>: the package's command, or null.</summary>
        private CallableInfo PackageAliasCommand(DocumentAnalysis analysis, ExpressionRegion region, string name)
        {
            int dot = name.IndexOf('.');
            if (dot <= 0 || analysis.RootScope?.Lookup(name.Substring(0, dot), int.MaxValue) is not Symbol { Kind: SymbolKind.Import, Package: string package })
            {
                return null;
            }
            CallableInfo command = Catalog.GetCommand(name.Substring(dot + 1));
            return command?.Package == package ? command : null;
        }

        private HoverResult MethodHover(DocumentAnalysis analysis, ExpressionRegion region, string name, ExprNode target, TextSpan nameSpan, MethodCallNode call = null)
        {
            TypeShape receiver = InferAt(analysis, region, target);
            Symbol fn = analysis.RootScope.Lookup(name, int.MaxValue);
            if (fn?.Kind == SymbolKind.Function)
            {
                return new HoverResult(SymbolMarkdown(analysis, fn), region.Source.ToSource(nameSpan));
            }
            if (analysis.ExtensionMethod(receiver, name) is Symbol extension)
            {
                return new HoverResult(SymbolMarkdown(analysis, extension), region.Source.ToSource(nameSpan));
            }
            CallableInfo method = Catalog.GetMethods(name, new TypeInference(Catalog, analysis).ReceiverType(name, receiver)).FirstOrDefault();
            if (method == null)
            {
                return null;
            }
            // A KScript.Data query chain: the SQL it sends.
            string sql = call != null && method.Role == CallableRole.Records ? QuerySql.Sketch(call, n => InferAt(analysis, region, n)) : null;
            string extra = sql != null ? "\n\nThe SQL, roughly (? are the values):\n```sql\n" + sql + "\n```" : string.Empty;
            return new HoverResult(CallableMarkdown(method, receiver) + extra + HoverExtras(method, analysis), region.Source.ToSource(nameSpan));
        }

        #region Markdown

        /// <summary>"**Deprecated.** Why. Use X instead." and a blank line, or empty when not deprecated.</summary>
        internal static string DeprecationLine(Deprecation d, string subject)
        {
            if (d == null)
            {
                return string.Empty;
            }
            string rest = d.Describe(subject).Substring(subject.Length + " is deprecated.".Length).Trim();
            return rest.Length == 0 ? "**Deprecated.**\n\n" : "**Deprecated.** " + rest + "\n\n";
        }

        /// <summary>An element's docs, written for the file: <paramref name="code"/> shows names and the example in .kscript form.</summary>
        internal static string ElementMarkdown(ElementInfo e, bool code = false)
        {
            StringBuilder sb = new StringBuilder();
            string codeHelp = code ? CodeStatementHelp.For(e.Name) : null;
            sb.Append(code ? "**" + e.Name + "**" : "**<" + e.Name + ">**");
            if (e.Planned)
            {
                sb.Append(" (KScript 2, planned: no package implements it yet)");
            }
            sb.Append("\n\n").Append(DeprecationLine(e.Deprecated, code ? e.Name : "<" + e.Name + ">")).Append(codeHelp ?? TagsAsCode(e.Description, code));
            if (e.Package != null && e.Package != "KScript.Core")
            {
                sb.Append("\n\nFrom ").Append(e.Package).Append(e.Context == ElementContext.Page ? " (pages)." : ".");
            }
            var options = code ? CodeStatementHelp.Options(e).ToList() : e.Attributes;
            if (options.Count > 0)
            {
                sb.Append(code ? "\n\n| Argument | |\n|---|---|\n" : "\n\n| Attribute | |\n|---|---|\n");
                foreach (AttributeInfo a in options)
                {
                    sb.Append("| ").Append(a.Deprecated != null ? "~~`" + a.Name + "`~~" : "`" + a.Name + "`").Append(a.Required ? " (required)" : string.Empty).Append(" | ")
                      .Append((DeprecationLine(a.Deprecated, a.Name).Trim() + " " + TagsAsCode(a.Description, code)
                          + (a.For != TypeKinds.Any ? " For " + TypeOptions.Describe(a.For) + " only." : string.Empty)).Trim().Replace("|", "\\|").Replace("\n", " ")).Append(" |\n");
                }
            }
            // A page element's example is a page: HTML, highlighted as the editor highlights a page.
            if (e.Context == ElementContext.Page && !string.IsNullOrWhiteSpace(e.Example))
            {
                sb.Append("\n\n```html\n").Append(e.Example.Trim()).Append("\n```");
            }
            else if (ExampleBlock(e.Example, code) is string example)
            {
                sb.Append("\n\n").Append(example);
            }
            return sb.ToString();
        }

        /// <summary>The fence language VS Code highlights with the .kscript grammar (the extension registers it by this name).</summary>
        internal const string CodeFence = "kscript-code";

        /// <summary>The fence language VS Code highlights with the .ks.xml grammar.</summary>
        internal const string MarkupFence = "kscript";

        /// <summary>
        /// A built-in's example as a fenced block, written the way this file is written and highlighted by the same grammar
        /// as the editor: XML examples become .kscript in a .kscript file (missing imports added, own fields as .name,
        /// laid out as Format Document lays it out), an expression is echoed, a page's HTML stays HTML and a stylesheet
        /// stays a stylesheet. Null when there is no example, or it doesn't convert cleanly (BuiltInExampleTests keeps
        /// that from happening).
        /// </summary>
        internal static string ExampleBlock(string example, bool code)
        {
            if (string.IsNullOrWhiteSpace(example))
            {
                return null;
            }
            return ExampleBlocks.GetOrAdd((example.Trim(), code), key =>
            {
                (string text, bool asCode) = key;
                bool markup = text.StartsWith('<');
                if (markup && IsPageMarkup(text))
                {
                    return MarkdownFence.Wrap("html", text);
                }
                if (!markup && IsStylesheet(text))
                {
                    return MarkdownFence.Wrap("kscript-css", text);
                }
                string shown = markup ? (asCode ? ExampleAsCode(text) : text)
                    : asCode ? Tidy(StatementLike(text) ? text : "echo " + text)
                    : "<echo>{ " + text.Replace("&", "&amp;").Replace("<", "&lt;") + " }</echo>";
                return shown == null ? null : MarkdownFence.Wrap(asCode ? CodeFence : MarkupFence, shown);
            });
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, bool), string> ExampleBlocks = new();

        /// <summary>True when an example written as code is already statements (several lines, an assignment, an echo), not one value to echo.</summary>
        private static bool StatementLike(string example) =>
            example.Contains('\n') || example.StartsWith("echo ", StringComparison.Ordinal) || System.Text.RegularExpressions.Regex.IsMatch(example, @"^\$?[A-Za-z_][\w.]*\s*=[^=]");

        /// <summary>A page's HTML (<c>&lt;a href="{@route(...)}"&gt;</c>): its first tag isn't a script element.</summary>
        private static bool IsPageMarkup(string xml) =>
            System.Text.RegularExpressions.Regex.Matches(xml, @"<([A-Za-z][\w.-]*)").Any(tag =>
                (LanguageCatalog.Default.GetElement(tag.Groups[1].Value) ?? LanguageCatalog.Default.GetElement(ElementInfo.BareName(tag.Groups[1].Value)))
                    is not { } e || !e.Context.HasFlag(ElementContext.Script)
                    // <button> is HTML; the lookup ignores case, and finds Button.
                    || !string.Equals(ElementInfo.BareName(e.Name), ElementInfo.BareName(tag.Groups[1].Value), StringComparison.Ordinal));

        /// <summary>A stylesheet rule with values filled in (<c>.card { padding: {@css_var(...)}; }</c>), as a .ks.css file holds.</summary>
        private static bool IsStylesheet(string text) =>
            System.Text.RegularExpressions.Regex.IsMatch(text, @"^(@media\b|[.#:]?[A-Za-z][\w-]*(:[\w-]+)?\s*\{|:root\b)")
            && (text.Contains(';') || System.Text.RegularExpressions.Regex.IsMatch(text, @"\{\s*@"));

        /// <summary>
        /// Code as someone writes it today: the safe fixes <c>kscript check --fix</c> applies (own fields as .name, one
        /// spelling), the package imports it needs, and laid out by Format Document.
        /// </summary>
        private static string Tidy(string code)
        {
            // Each missing package is imported once, though several lines may ask for it.
            HashSet<string> imported = new HashSet<string>(StringComparer.Ordinal);
            (string fixedText, _) = Fixer.Apply(code + "\n", "example.kscript",
                also: d => d.Code == DiagnosticCodes.MissingImport && d.Fixes[0].Changes.Count > 0 && imported.Add(d.Fixes[0].Changes[0].NewText.Trim()));
            // A blank line after the imports, as every script has.
            fixedText = System.Text.RegularExpressions.Regex.Replace(fixedText, @"\A((?:import [^\n]*\n)+)(?=[^\n])", "$1\n");
            KScript.Language.Formatting.FormatResult formatted = KScript.Language.Formatting.CodeFormatter.Format(fixedText);
            return (formatted.Text ?? fixedText).Trim();
        }

        private static readonly System.Text.RegularExpressions.Regex TagMention = new System.Text.RegularExpressions.Regex(@"<(/?)([A-Za-z][\w.-]*)(\s*/)?>");

        /// <summary>
        /// Markdown hides a bare &lt;describe&gt; as an HTML tag, so element names in prose become code: <c>`&lt;describe&gt;`</c>,
        /// or <c>`describe`</c> in a .kscript file. Text already in backticks is left as it is.
        /// </summary>
        internal static string TagsAsCode(string text, bool code)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text;
            }
            string[] parts = text.Split('`');
            for (int i = 0; i < parts.Length; i += 2)
            {
                parts[i] = TagMention.Replace(parts[i], m => code ? "`" + m.Groups[2].Value + "`" : "`" + m.Value + "`");
            }
            return string.Join("`", parts);
        }

        /// <summary>An XML example in .kscript form, or null when it doesn't convert cleanly.</summary>
        internal static string ExampleAsCode(string xml)
        {
            MarkupDocument document = MarkupParser.Parse("<kscript>\n" + xml + "\n</kscript>", DocumentKind.Script);
            if (document.Diagnostics.Count > 0)
            {
                return null;
            }
            ConversionResult converted = ScriptConverter.ToCode(document);
            return converted.Warnings.Count > 0 ? null : Tidy(converted.Text);
        }

        internal static string CallableMarkdown(CallableInfo c, TypeShape receiver = null)
        {
            StringBuilder sb = new StringBuilder("```kscript-code\n");
            foreach (string label in c.Labels)
            {
                sb.Append(label);
                TypeShape returns = c.Kind == CallableKind.Method && receiver != null ? TypeInference.MethodResult(c, receiver) : new TypeShape(c.ReturnType);
                if (returns.Type != KType.Any)
                {
                    sb.Append(": ").Append(returns.Display());
                }
                sb.Append('\n');
            }
            sb.Append("```\n");
            if (c.Deprecated != null)
            {
                sb.Append('\n').Append(DeprecationLine(c.Deprecated, c.Prefix + c.Name).TrimEnd());
            }
            if (!string.IsNullOrEmpty(c.Description))
            {
                sb.Append('\n').Append(c.Description);
            }
            foreach (ParameterInfo p in c.Signatures.SelectMany(s => s.Parameters).Where(p => p.Deprecated != null).GroupBy(p => p.Name).Select(g => g.First()))
            {
                sb.Append("\n\n").Append(DeprecationLine(p.Deprecated, "`" + p.Name + "`").TrimEnd());
            }
            if (c.Kind == CallableKind.Method && c.ReceiverType != KType.Any)
            {
                sb.Append("\n\nA ").Append(c.ReceiverType).Append(" method");
                if (receiver != null && receiver.Type != KType.Any)
                {
                    sb.Append("; this value is ").Append(receiver);
                }
                sb.Append('.');
            }
            if (c.Planned)
            {
                sb.Append("\n\n_KScript 2, planned: no package implements it yet._");
            }
            else if (c.Package != null && c.Package != "KScript.Core")
            {
                sb.Append("\n\nFrom ").Append(c.Package).Append('.');
            }
            return sb.ToString();
        }

        /// <summary>
        /// What a hover adds below a command's or method's description: its example, written the way this file is
        /// written, and a link that opens its page in the docs (when the editor can run the link: <see cref="DocsCommand"/>).
        /// </summary>
        internal string HoverExtras(CallableInfo c, DocumentAnalysis analysis)
        {
            StringBuilder sb = new StringBuilder();
            if (ExampleBlock(c.Example, analysis.Markup.Syntax == SourceSyntax.Code) is string example)
            {
                sb.Append("\n\n**Example**\n").Append(example);
            }
            if (!c.Planned)
            {
                sb.Append(DocsLink(c.Name));
                // The docs popup looks the name up, so it says which one: @now, or list->count rather than every count.
                docsSearch = c.Kind == CallableKind.Method ? $"{c.ReceiverType}->{c.Name}" : "@" + c.Name;
            }
            return sb.ToString();
        }

        /// <summary>
        /// The "Open docs" link at the end of a hover, which opens the docs on what they have for <paramref name="search"/>
        /// (a keyword, element, command or method name), or empty when the editor can't run the link (<see cref="DocsCommand"/>).
        /// </summary>
        internal string DocsLink(string search)
        {
            docsSearch = search;
            if (DocsCommand == null || string.IsNullOrEmpty(search)) return string.Empty;
            // The command's arguments as a JSON list, written by hand so nothing is serialised by reflection.
            string args = new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonValue.Create(search)).ToJsonString();
            return "\n\n[Open docs](command:" + DocsCommand + "?" + Uri.EscapeDataString(args) + ")";
        }

        /// <summary>A constant's value as written, when it is short enough to show on one line of a hover.</summary>
        private static string ShortValue(string written) =>
            written != null && written.Length <= 60 && !written.Contains('\n', StringComparison.Ordinal) ? written : null;

        /// <summary>The file an aliased member comes from, as the import writes it, or null for anything else.</summary>
        private static string ImportedFrom(Symbol s) =>
            s.Alias == null ? null
            : s.Alias.DeclaringElement?.GetAttributeValue("path")?.Trim() is { Length: > 0 } path ? path
            : s.Alias.SourcePath != null ? System.IO.Path.GetFileName(s.Alias.SourcePath) : null;

        internal string SymbolMarkdown(DocumentAnalysis analysis, Symbol s)
        {
            StringBuilder sb = new StringBuilder("```kscript-code\n");
            switch (s.Kind)
            {
                case SymbolKind.Function:
                    sb.Append(s.Signature);
                    if (s.ReturnShape.Type != KType.Any)
                    {
                        sb.Append(": ").Append(s.ReturnShape.Pretty());
                    }
                    break;
                case SymbolKind.Import:
                    sb.Append("import ").Append(s.Name);
                    break;
                case SymbolKind.Field:
                    sb.Append(s.FieldOf).Append('.').Append(s.Name);
                    if (s.Shape.Type != KType.Any)
                    {
                        sb.Append(": ").Append(s.Shape.Pretty());
                    }
                    break;
                case SymbolKind.Constant when s.Alias != null:
                    sb.Append("const ").Append(s.Alias.Name).Append('.').Append(s.Name);
                    if (s.Shape.Type != KType.Any)
                    {
                        sb.Append(": ").Append(s.Shape.Pretty());
                    }
                    if (ShortValue(s.ConstantText) is string value)
                    {
                        sb.Append(" = ").Append(value);
                    }
                    break;
                case SymbolKind.Constant when s.IsTypeDeclaration:
                    sb.Append(s.Shape.Kind == KType.Model ? s.Shape.Display() : s.Name);
                    break;
                default:
                    sb.Append(s.Kind switch
                    {
                        SymbolKind.Constant => "const ",
                        SymbolKind.Parameter => "param ",
                        SymbolKind.LoopVariable => "loop ",
                        SymbolKind.BuiltIn => "built-in ",
                        SymbolKind.FrontMatter => "front matter ",
                        _ => "let ",
                    }).Append('$').Append(s.Name);
                    if (s.Shape.Type != KType.Any)
                    {
                        sb.Append(": ").Append(s.Shape.Pretty());
                    }
                    break;
            }
            sb.Append("\n```");
            if (s.Shape.Fields.Count > 0 && s.Kind != SymbolKind.Import && (s.Shape.Type != KType.Map || s.Shape.Name != null))
            {
                // Built-in values such as $request, $err or $event: their type name doesn't show the fields, so list
                // them with their types. Hovering a field (.data) gives its description.
                sb.Append("\n\nFields: ").Append(string.Join(", ", s.Shape.Fields.Values.Select(f => "`" + f.Name + (f.Shape.IsVague ? string.Empty : ": " + f.Shape.Display(1)) + "`")));
            }
            // An aliased member with no doc comment of its own has a stand-in description naming its file, which the
            // "Imported as" line below says already.
            bool standIn = ImportedFrom(s) != null && s.Description?.StartsWith("Imported from ", StringComparison.Ordinal) == true;
            DocComment doc = !standIn && s.Kind is SymbolKind.Function or SymbolKind.Constant or SymbolKind.Variable ? s.Doc : null;
            DocLinker link = DocLinks(analysis, s);
            if (!standIn && s.Kind == SymbolKind.Function && s.DocumentationWithErrors(link: link) is { Length: > 0 } functionDoc)
            {
                sb.Append("\n\n").Append(functionDoc);
            }
            else if (doc != null)
            {
                sb.Append("\n\n").Append(doc.ToMarkdown(link: link));
            }
            else if (!string.IsNullOrEmpty(s.Description) && !standIn)
            {
                sb.Append("\n\n").Append(s.Description);
            }
            if (s.Kind == SymbolKind.Parameter && s.DeclaringElement != null
                && analysis.Symbols.FirstOrDefault(f => f.Kind == SymbolKind.Function && f.DeclaringElement == s.DeclaringElement)?.Doc?.ParamText(s.Name) is string paramDoc
                && paramDoc.Length > 0)
            {
                sb.Append("\n\n").Append(paramDoc);
            }
            if (s.Kind == SymbolKind.Import && s.Members.Count > 0)
            {
                List<string> fns = s.Members.Values.Where(m => m.Kind == SymbolKind.Function).Select(m => "`" + m.Name + "`").ToList();
                List<string> others = s.Members.Values.Where(m => m.Kind != SymbolKind.Function).Select(m => "`" + m.Name + "`").ToList();
                if (fns.Count > 0)
                {
                    sb.Append("\n\nFunctions: ").Append(string.Join(", ", fns));
                }
                if (others.Count > 0)
                {
                    sb.Append("\n\nConstants and types: ").Append(string.Join(", ", others));
                }
            }
            if (MaskDeclaration.Read(analysis.TypeElement(s))?.Picture() is string picture)
            {
                sb.Append("\n\n").Append(picture);
            }
            if (ImportedFrom(s) is string from)
            {
                sb.Append("\n\nImported as ").Append(s.Alias.Name).Append(" from ").Append(from);
            }
            if (s.ExtensionOf != null)
            {
                sb.Append("\n\nAdded to ").Append(s.ExtensionOf).Append(" by `extend` in ")
                  .Append(s.SourcePath != null ? System.IO.Path.GetFileName(s.SourcePath) : "this file").Append('.');
            }
            if (s.Kind != SymbolKind.BuiltIn && s.DeclarationSpan.Length > 0 && s.SourcePath == null)
            {
                sb.Append("\n\nDeclared on line ").Append(analysis.Source.GetPosition(s.DeclarationSpan.Start).Line + 1).Append('.');
            }
            return sb.ToString();
        }

        #endregion
    }
}

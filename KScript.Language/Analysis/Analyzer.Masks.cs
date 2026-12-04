using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        /// <summary>Where a mask's symbols say any or same (same(...) too): the words are known there, and nowhere else.</summary>
        private readonly HashSet<TextSpan> maskAnySpans = new HashSet<TextSpan>();

        /// <summary>Notes a symbol's value of any, same or same(...), so the words aren't reported as unknown there.</summary>
        private void NoteMaskWord(ExprNode value, Func<TextSpan, TextSpan> toSource)
        {
            switch (value)
            {
                case IdentifierNode { Name: MaskContract.Any or MaskContract.Same } word:
                    maskAnySpans.Add(toSource(word.Span));
                    break;
                case CallNode { Callee: IdentifierNode { Name: MaskContract.Same } callee }:
                    maskAnySpans.Add(toSource(callee.Span));
                    break;
            }
        }

        /// <summary>Block(symbols: { '#': any }): a mask made with other symbols, where any is the word for a cell that isn't part of the shape.</summary>
        private void NoteMaskSymbols(CallNode call, ExpressionRegion region)
        {
            if (call.Callee is not IdentifierNode id || call.ArgumentList == null) return;
            int at = region.Source.ToSource(id.Span.Start);
            if (!MaskContract.IsMaskType(result.TypeElement(result.RootScope.Innermost(at).Lookup(id.Name, at)))) return;
            MarkupElement type = result.TypeElement(result.RootScope.Innermost(at).Lookup(id.Name, at));
            if (call.Arguments.FirstOrDefault(a => a.Name == MaskContract.Symbols)?.Value is not MapNode map) return;
            foreach (MapEntryNode entry in map.Entries) NoteMaskWord(entry.Value, region.Source.ToSource);
            // The same checks as in the declaration, against the mask's own layout.
            if (MaskDeclaration.Read(type) is not MaskDeclaration mask || map.Entries.Any(e => e.Value == null)) return;
            string Written(ExprNode value) => region.Source.Value.Substring(value.Span.Start, value.Span.Length).Trim();
            var made = map.Entries.Select(e => new MaskDeclaration.Symbol(e.Key, region.Source.ToSource(e.KeySpan), region.Source.ToSource(e.Value.Span),
                MaskDeclaration.MeaningOf(e.Value), Written(e.Value))).ToList();
            ArgumentNode symbols = call.Arguments.First(a => a.Name == MaskContract.Symbols);
            CheckSymbols(mask, made, result.Source.Text, new QuickFix("Remove symbols:", new TextChange(ArgumentWithComma(call.Arguments, symbols, region), string.Empty)), made: true);
        }

        /// <summary>The bare flags of ->shapes(): its built-in shapes and rotated. Any other first argument is the mask.</summary>
        internal static readonly string[] ShapeFlags = { "square", "rectangle", "line", "circle", "rotated", MaskContract.Repeated };

        /// <summary>The arguments that only the built-in shapes take.</summary>
        private static readonly string[] BuiltInShapeArguments = { "of", "size", "radius", "distance" };

        /// <summary>
        /// ->shapes() on text, a list, a grid or a 3D list. The first argument written without a name is the mask (or a list
        /// of masks), checked to extend Mask; like: is the removed spelling. of:, size:, radius: and distance: are for the
        /// built-in shapes only. A built-in shape on a grid or text needs of:, as its cells can hold anything. The run reports the same.
        /// </summary>
        private void CheckShapesCall(MethodCallNode m, TypeShape receiver, ExpressionRegion region)
        {
            if (m.Name != "shapes" || (receiver.Type != KType.List && receiver.Type != KType.String) || m.ArgumentList == null) return;
            IReadOnlyList<ArgumentNode> args = m.Arguments;
            if (args.FirstOrDefault(a => a.Name == "like") is ArgumentNode like) ReportLike(m, like, region);
            ArgumentNode mask = MaskArgument(args);
            if (mask != null) CheckMasksNamed(mask.Value, region, "->shapes()", InputDimensions(receiver));
            bool builtIn = args.Any(a => a.Name == null && a.Value is IdentifierNode { Name: "square" or "rectangle" or "line" or "circle" });
            if (mask == null && !builtIn && m.ArgumentList.Closed && !args.Any(a => a.Name == "like"))
            {
                Report(region.Source.ToSource(m.NameSpan), DiagnosticSeverity.Error, DiagnosticCodes.MissingAttribute, MaskContract.NameOne);
            }
            if (args.FirstOrDefault(a => a.Name == null && a.Value is IdentifierNode { Name: MaskContract.Repeated }) is ArgumentNode repeated && (mask == null || builtIn))
            {
                Report(region.Source.ToSource(repeated.Value.Span), DiagnosticSeverity.Error, DiagnosticCodes.InvalidArgumentValue, MaskContract.RepeatedIsForMasks,
                    new[] { new QuickFix("Remove repeated", new TextChange(ArgumentWithComma(args, repeated, region), string.Empty)) });
            }
            if (mask != null && !builtIn)
            {
                foreach (ArgumentNode extra in args.Where(a => a.Name != null && BuiltInShapeArguments.Contains(a.Name)))
                {
                    TextSpan name = region.Source.ToSource(extra.NameSpan);
                    string masks = mask.Value is IdentifierNode id ? id.Name + "'s" : "A mask's";
                    Report(name, DiagnosticSeverity.Error, DiagnosticCodes.UnknownParameter,
                        $"{extra.Name}: is for the built-in shapes. {masks} own characters say what it matches.",
                        new[] { new QuickFix($"Remove {extra.Name}:", new TextChange(ArgumentWithComma(args, extra, region), string.Empty)) });
                }
            }
            if (!builtIn || (receiver.Type == KType.List && receiver.Element?.Type != KType.List) || args.Any(a => a.Name == "of")) return;
            ArgumentNode shape = args.First(a => a.Name == null && a.Value is IdentifierNode { Name: "square" or "rectangle" or "line" or "circle" });
            string word = ((IdentifierNode)shape.Value).Name;
            int after = region.Source.ToSource(args.Last(a => a.Name == null && a.Value is IdentifierNode { Name: "square" or "rectangle" or "line" or "circle" }).Value.Span.End);
            Report(region.Source.ToSource(shape.Value.Span), DiagnosticSeverity.Error, DiagnosticCodes.MissingAttribute,
                $"Say which cells of the grid make the {word}: ->shapes({word}, of: '#'). A grid's cells can hold anything, so there's no default.",
                new[] { new QuickFix("Add of:", new TextChange(new TextSpan(after, 0), ", of: '#'")) });
        }

        /// <summary>->find_all() and ->matches() take a regex; a mask named there is looked for with ->shapes().</summary>
        private void CheckMaskForRegex(MethodCallNode m, TypeShape receiver, ExpressionRegion region)
        {
            if (m.Name is not ("find_all" or "matches") || receiver.Type != KType.String || m.ArgumentList == null || m.Arguments.Count == 0) return;
            if (m.Arguments[0].Value is not IdentifierNode id) return;
            int at = region.Source.ToSource(id.Span.Start);
            if (!MaskContract.IsMaskType(result.TypeElement(result.RootScope.Innermost(at).Lookup(id.Name, at)))) return;
            Report(region.Source.ToSource(id.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, MaskContract.MaskNotRegex(m.Name, id.Name),
                new[] { new QuickFix($"Write ->shapes({id.Name})", new TextChange(region.Source.ToSource(m.NameSpan), "shapes")) });
        }

        /// <summary>The argument of ->shapes() that holds the mask: mask: by name, or the first one without a name that isn't a flag.</summary>
        internal static ArgumentNode MaskArgument(IReadOnlyList<ArgumentNode> args) =>
            args.FirstOrDefault(a => a.Name == "mask")
            ?? (args.Count > 0 && args[0].Name == null && !(args[0].Value is IdentifierNode { Name: var n } && ShapeFlags.Contains(n))
                && args[0].Value is not UnaryNode { Operator: "not" } ? args[0] : null);

        /// <summary>like: Tree was the old spelling: the mask now goes first, ->shapes(Tree).</summary>
        private void ReportLike(MethodCallNode m, ArgumentNode like, ExpressionRegion region)
        {
            IReadOnlyList<ArgumentNode> args = m.Arguments;
            string value = region.Source.Value.Substring(like.Value.Span.Start, like.Value.Span.Length).Trim();
            // The fix writes the mask first and keeps the other arguments in their order.
            var rest = args.Where(a => a != like).Select(a => region.Source.Value.Substring(a.Span.Start, a.Span.Length).Trim());
            TextSpan inside = TextSpan.FromBounds(region.Source.ToSource(args[0].Span.Start), region.Source.ToSource(args[^1].Span.End));
            Report(region.Source.ToSource(like.NameSpan), DiagnosticSeverity.Error, DiagnosticCodes.RetiredAttribute, MaskContract.LikeRemoved,
                new[] { new QuickFix($"Write ->shapes({value})", new TextChange(inside, string.Join(", ", new[] { value }.Concat(rest)))) });
        }

        /// <summary>An argument and the comma that joins it to the next one (or the one before, when it's last), for a fix that removes it.</summary>
        private static TextSpan ArgumentWithComma(IReadOnlyList<ArgumentNode> args, ArgumentNode arg, ExpressionRegion region)
        {
            int i = args.ToList().IndexOf(arg);
            if (args.Count == 1) return region.Source.ToSource(arg.Span);
            return i + 1 < args.Count
                ? TextSpan.FromBounds(region.Source.ToSource(arg.Span.Start), region.Source.ToSource(args[i + 1].Span.Start))
                : TextSpan.FromBounds(region.Source.ToSource(args[i - 1].Span.End), region.Source.ToSource(arg.Span.End));
        }

        /// <summary>
        /// ->shapes(Tree), and an argument for a Mask parameter, name a type that must extend Mask; a type of this file that
        /// doesn't gets a fix that adds it. An empty list names no mask.
        /// </summary>
        /// <summary>How many dimensions a list going into ->shapes() has (1 a row, 2 a grid, 3 layers), or null when its items aren't known.</summary>
        private static int? InputDimensions(TypeShape receiver)
        {
            static bool Known(TypeShape t) => t != null && t.Type != KType.Any && t.Type != KType.List;
            if (receiver.Type != KType.List || receiver.Element == null) return null;
            if (Known(receiver.Element)) return 1;
            if (receiver.Element.Type != KType.List || receiver.Element.Element == null) return null;
            if (Known(receiver.Element.Element)) return 2;
            return receiver.Element.Element.Type == KType.List ? 3 : null;
        }

        private void CheckMasksNamed(ExprNode value, ExpressionRegion region, string taker, int? dimensions = null)
        {
            if (value is ListNode { Items.Count: 0 })
            {
                Report(region.Source.ToSource(value.Span), DiagnosticSeverity.Error, DiagnosticCodes.InvalidArgumentValue, MaskContract.NoMasks);
                return;
            }
            IEnumerable<ExprNode> named = value is ListNode list ? list.Items : new[] { value };
            foreach (IdentifierNode id in named.OfType<IdentifierNode>())
            {
                int at = region.Source.ToSource(id.Span.Start);
                Symbol symbol = result.RootScope.Innermost(at).Lookup(id.Name, at);
                if (result.TypeElement(symbol) is not MarkupElement type) continue;
                if (MaskContract.IsMaskType(type))
                {
                    // A mask with more layers (or rows) than the input has dimensions can never fit it.
                    if (dimensions is int dims && MaskDeclaration.Read(type) is { Cells.Count: > 0 } drawn
                        && (drawn.Layers > 1 && dims < 3 || dims == 1 && drawn.LayerList.Max(l => l.Rows) > 1))
                    {
                        Report(region.Source.ToSource(id.Span), DiagnosticSeverity.Error, DiagnosticCodes.InvalidArgumentValue,
                            MaskContract.TooManyDimensions(id.Name, drawn.Layers, dims, drawn.LayerList.Max(l => l.Rows)));
                    }
                    continue;
                }
                QuickFix[] fixes = symbol.SourcePath == null && type.GetAttribute("name") is { Value: not null } name && type.GetAttribute("extends") == null
                    ? new[] { new QuickFix($"Make {id.Name} extend Mask", new TextChange(new TextSpan(name.Value.SourceSpan.End, 0), " extends " + MaskContract.Contract)) }
                    : Array.Empty<QuickFix>();
                Report(region.Source.ToSource(id.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, MaskContract.NotAMask("the type " + id.Name, taker), fixes);
            }
        }

        /// <summary>
        /// A mask declared in this file: a type that extends Mask, holding a layout, symbols if some character isn't
        /// itself, and fns. Its layout is a text block with something drawn in it, layers of the same height and no tabs;
        /// its symbols are one character each, listed once, used by the layout and needed (not a character mapped to itself).
        /// </summary>
        private void CheckMaskLayout(MarkupElement type)
        {
            if (MaskDeclaration.Read(type) is not MaskDeclaration mask) return;
            string source = result.Source.Text;
            string name = type.GetAttributeValue("name")?.Trim() ?? MaskContract.Contract;

            foreach (MarkupElement member in type.ChildElements.Where(f => f.Name == "field"))
            {
                if (member.GetAttribute("name") is not { Value: not null } word) continue;
                string field = word.ValueText.Trim().TrimEnd('?');
                TextSpan wordSpan = TrimmedSpan(word.Value);
                if (field != MaskContract.Layout && field != MaskContract.Symbols)
                {
                    Report(wordSpan, DiagnosticSeverity.Error, DiagnosticCodes.MisplacedElement, MaskContract.OnlyMembers);
                    continue;
                }
                // layout = ... : a mask's members are written with a colon.
                if (member.GetAttribute("default") is { Value: not null } value && Separator(source, wordSpan.End, value.Value.SourceSpan.Start) is int equals)
                {
                    Report(new TextSpan(equals, 1), DiagnosticSeverity.Error, DiagnosticCodes.RetiredAttribute, MaskContract.WithColon(field),
                        new[] { new QuickFix($"Write {field}:", new TextChange(TextSpan.FromBounds(wordSpan.End, value.Value.SourceSpan.Start), ": ")) });
                }
            }

            if (mask.LayoutField != null && mask.LayoutField.GetAttribute("default") is not { Value: not null } && mask.LayoutField.GetAttribute("type") == null
                && mask.LayoutField.GetAttribute("name") is { Value: not null } bare)
            {
                // layout: ``` ``` with nothing between the fences.
                Report(TrimmedSpan(bare.Value), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, MaskContract.EmptyLayout);
            }
            if (mask.LayoutRegex != null)
            {
                if (mask.SymbolsField?.GetAttribute("name") is { Value: not null } symbolsName)
                    Report(TrimmedSpan(symbolsName.Value), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, MaskContract.RegexLayoutNoSymbols,
                        new[] { new QuickFix("Remove symbols", new TextChange(WholeLine(source, mask.SymbolsField.Span), string.Empty)) });
                return;
            }
            if (mask.LayoutField?.GetAttribute("default") is { Value: not null } layout)
            {
                bool text = ExpressionParser.ParseExpression(layout.ValueText) is { Success: true, Root: LiteralNode { Kind: LiteralKind.String, Template: null } }
                    || layout.ValueText.TrimStart().StartsWith("```", StringComparison.Ordinal);
                if (!text)
                    Report(mask.LayoutSpan, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, MaskContract.LayoutIsText);
                else if (mask.Cells.Count == 0)
                    Report(mask.LayoutSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, MaskContract.EmptyLayout);
                else
                {
                    foreach (MaskDeclaration.Cell tab in mask.Cells.Where(c => c.Symbol == "\t"))
                        Report(tab.Span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, MaskContract.TabInLayout);
                    MaskDeclaration.Layer first = mask.LayerList[0];
                    foreach (MaskDeclaration.Layer layer in mask.LayerList.Skip(1).Where(l => l.Rows != first.Rows))
                        Report(layer.FirstLine, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, MaskContract.LayerRows(layer.Index + 1, layer.Rows, first.Rows));
                    if (mask.Characters.All(mask.IsAny))
                        Report(mask.LayoutSpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, MaskContract.AllAny(name));
                }
            }

            if (mask.SymbolsField?.GetAttribute("default") is { Value: not null } symbolsValue)
            {
                if (mask.SymbolList == null)
                {
                    // { '‸' } while a key is typed isn't reported: only a value that isn't a map at all.
                    if (mask.SymbolsBraces == null)
                        Report(TrimmedSpan(symbolsValue.Value), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, MaskContract.SymbolsNotAMap("this"));
                    return;
                }
                CheckSymbols(mask, mask.SymbolList, source, new QuickFix("Remove symbols", new TextChange(WholeLine(source, mask.SymbolsField.Span), string.Empty)));
            }
        }

        /// <summary>
        /// A mask's symbols, in its declaration or where one is made (Tree(symbols: { ... })): one character each, listed
        /// once, any not null, used by the layout, and not a character mapped to itself. <paramref name="removeAll"/> is the
        /// fix when the last needed entry goes.
        /// </summary>
        private void CheckSymbols(MaskDeclaration mask, IReadOnlyList<MaskDeclaration.Symbol> list, string source, QuickFix removeAll, bool made = false)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (MaskDeclaration.Symbol symbol in list)
            {
                if (symbol.Meaning == MaskDeclaration.Meaning.Anything) maskAnySpans.Add(symbol.ValueSpan);
                if (symbol.Meaning == MaskDeclaration.Meaning.Same) maskAnySpans.Add(new TextSpan(symbol.ValueSpan.Start, MaskContract.Same.Length));
                if (symbol.Meaning == MaskDeclaration.Meaning.Value && symbol.Written is "'same'" or "\"same\"")
                {
                    Report(symbol.ValueSpan, DiagnosticSeverity.Warning, DiagnosticCodes.InvalidAttributeValue, MaskContract.SameQuoted,
                        new[] { new QuickFix("Write same", new TextChange(symbol.ValueSpan, MaskContract.Same)) });
                }
                TextSpan entry = SymbolEntryWithComma(symbol, source);
                QuickFix remove = new QuickFix($"Remove '{symbol.Character}'", new TextChange(entry, string.Empty));
                if (System.Globalization.StringInfo.ParseCombiningCharacters(symbol.Character).Length != 1)
                {
                    Report(symbol.KeySpan, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, MaskContract.OneCharacter(symbol.Character));
                    continue;
                }
                if (!seen.Add(symbol.Character))
                {
                    Report(symbol.KeySpan, DiagnosticSeverity.Error, DiagnosticCodes.DuplicateDeclaration, MaskContract.ListedTwice(symbol.Character), new[] { remove });
                    continue;
                }
                if (symbol.Meaning == MaskDeclaration.Meaning.Null)
                {
                    Report(symbol.ValueSpan, DiagnosticSeverity.Error, DiagnosticCodes.RetiredAttribute, MaskContract.NullIsAny,
                        new[] { new QuickFix("Write any", new TextChange(symbol.ValueSpan, MaskContract.Any)) });
                }
                if (mask.Cells.Count > 0 && !mask.Characters.Contains(symbol.Character))
                {
                    Report(symbol.KeySpan, DiagnosticSeverity.Warning, DiagnosticCodes.UnusedMaskSymbol, MaskContract.NotInLayout(symbol.Character), new[] { remove });
                    continue;
                }
                // Where one is made, '#': '#' is needed when the declaration says '#' is something else.
                if (symbol.Meaning == MaskDeclaration.Meaning.Value && IsItself(symbol) && !(made && mask.MeaningOf(symbol.Character) != MaskDeclaration.Meaning.Self))
                {
                    // The last entry takes symbols with it, as a mask without exceptions doesn't need one.
                    QuickFix fix = list.Count(s => s.Meaning != MaskDeclaration.Meaning.Value || !IsItself(s)) == 0
                        ? removeAll
                        : remove;
                    Report(TextSpan.FromBounds(symbol.KeySpan.Start, symbol.ValueSpan.End), DiagnosticSeverity.Warning, DiagnosticCodes.MaskSymbolItself,
                        MaskContract.AlreadyItself(symbol.Character), new[] { fix });
                }
            }
        }

        /// <summary>'#': '#' (or "#"): a character mapped to the character it already matches.</summary>
        private static bool IsItself(MaskDeclaration.Symbol symbol) =>
            ExpressionParser.ParseExpression(symbol.Written) is { Success: true, Root: LiteralNode { Kind: LiteralKind.String, Template: null, Value: string value } } && value == symbol.Character;

        /// <summary>The offset of an = between a member's name and its value, or null when it's written with a colon.</summary>
        private static int? Separator(string source, int nameEnd, int valueStart)
        {
            if (nameEnd < 0 || valueStart > source.Length || valueStart <= nameEnd) return null;
            string between = source.Substring(nameEnd, valueStart - nameEnd);
            int equals = between.IndexOf('=');
            return equals >= 0 && !between.Contains(':') ? nameEnd + equals : null;
        }

        /// <summary>A symbols entry and the comma that joins it to the next (or the one before, when it's last).</summary>
        private static TextSpan SymbolEntryWithComma(MaskDeclaration.Symbol symbol, string source)
        {
            int start = symbol.KeySpan.Start, end = symbol.ValueSpan.End;
            int after = end;
            while (after < source.Length && source[after] is ' ' or '\t') after++;
            if (after < source.Length && source[after] == ',')
            {
                after++;
                while (after < source.Length && source[after] is ' ' or '\t' or '\r' or '\n') after++;
                return TextSpan.FromBounds(start, after);
            }
            int before = start;
            while (before > 0 && source[before - 1] is ' ' or '\t' or '\r' or '\n') before--;
            if (before > 0 && source[before - 1] == ',') return TextSpan.FromBounds(before - 1, end);
            return TextSpan.FromBounds(start, end);
        }

        /// <summary>The lines a span covers, with their line break, for a fix that removes them.</summary>
        private static TextSpan WholeLine(string source, TextSpan span)
        {
            int start = span.Start;
            while (start > 0 && source[start - 1] is ' ' or '\t') start--;
            int end = span.End;
            while (end < source.Length && source[end] is ' ' or '\t' or '\r') end++;
            if (end < source.Length && source[end] == '\n') end++;
            return TextSpan.FromBounds(start, end);
        }
    }
}

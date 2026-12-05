using KScript.Language.Analysis;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    /// <summary>
    /// A mask in the editor: a type with a <c>layout</c> (a picture, one character a cell) and <c>symbols</c> (what a
    /// character matches when it isn't itself), used by <c>-&gt;shapes(Tree)</c>. Hovers say what each character matches, and completion
    /// writes the two lines and the symbols the layout still needs. All of it reads the mask through <see cref="MaskDeclaration"/>.
    /// </summary>
    public sealed partial class LanguageService
    {
        internal const string LayoutHelp =
            "The picture. One character is one cell, and each matches a cell holding the same character unless `symbols` says otherwise. "
            + "A blank line starts the next layer. `$input->shapes({0})` finds every place the picture fits. The indentation every line shares isn't part of it.";

        internal const string SymbolsHelp =
            "What a layout character matches, when it is not itself: a value (`t: 'taken'`), a regex (`/[#@]/`), a `fn(cell)` that gives true, "
            + "or `any` for a cell that isn't part of the shape.";

        private static readonly System.Text.RegularExpressions.Regex WrittenKeys = new System.Text.RegularExpressions.Regex(@"'((?:\\.|[^'\\])+)'\s*:", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>The mask whose type block holds this offset, or null.</summary>
        private static MaskDeclaration MaskAt(DocumentAnalysis analysis, int offset)
        {
            if (analysis.Markup.Syntax != SourceSyntax.Code) return null;
            MarkupElement e = analysis.Markup.FindElementAt(offset);
            while (e != null && e.Name != "type") e = e.Parent;
            return MaskDeclaration.Read(e);
        }

        /// <summary>The word Mask where a type is written (shape: Mask, Mask[], extends Mask), when the script has no Mask of its own.</summary>
        private static HoverResult MaskTypeHover(DocumentAnalysis analysis, int offset)
        {
            string text = analysis.Source.Text;
            int start = offset, end = offset;
            while (start > 0 && Lexer.IsIdentChar(text[start - 1])) start--;
            while (end < text.Length && Lexer.IsIdentChar(text[end])) end++;
            if (text.Substring(start, end - start) != MaskContract.Contract || analysis.RootScope.Lookup(MaskContract.Contract, int.MaxValue) != null) return null;
            int before = start;
            while (before > 0 && text[before - 1] is ' ' or '\t') before--;
            bool typed = before > 0 && text[before - 1] is ':' or '[' or '|' || text.Substring(0, before).EndsWith("extends", StringComparison.Ordinal);
            if (!typed) return null;
            return new HoverResult($"```kscript-code\nMask\n```\n{MaskContract.Description}\n\nA Mask parameter or field takes any type that extends Mask, "
                + "as the type itself (Tree) or one made from it (Tree(symbols: { ... })). `Mask[]` takes a list of them.", TextSpan.FromBounds(start, end));
        }

        /// <summary>A hover on a mask's layout character, a symbols key, or the words layout and symbols.</summary>
        private static HoverResult MaskHover(DocumentAnalysis analysis, int offset)
        {
            if (MaskAt(analysis, offset) is not MaskDeclaration mask) return null;
            string name = mask.Type.GetAttributeValue("name")?.Trim() ?? "Mask";
            if (mask.Type.GetAttribute("extends") is { Value: not null } extends && extends.Value.SourceSpan is TextSpan contract
                && contract.Start <= offset && offset <= contract.End)
            {
                return new HoverResult($"```kscript-code\ntype {name} extends Mask\n```\n{MaskContract.Description}\n\n{string.Format(LayoutHelp, name)}", contract);
            }
            if (mask.Cells.FirstOrDefault(c => c.Span.Start <= offset && offset < c.Span.End) is MaskDeclaration.Cell cell)
            {
                int uses = mask.Cells.Count(c => c.Symbol == cell.Symbol);
                string layer = mask.Layers > 1 ? $"layer {cell.Layer + 1}, " : string.Empty;
                return new HoverResult($"**{name}** layout, {layer}row {cell.Row + 1}, column {cell.Column + 1}\n\n{mask.Describe(cell.Symbol)}\n\n"
                    + $"Used {Times(uses)}.", cell.Span);
            }
            if (mask.Symbols?.Values.FirstOrDefault(s => s.Meaning == MaskDeclaration.Meaning.Anything && s.ValueSpan.Start <= offset && offset <= s.ValueSpan.End) is MaskDeclaration.Symbol any)
            {
                return new HoverResult($"```kscript-code\n{MaskContract.Any}\n```\n{MaskContract.AnyHelp}\n\nIn {name}, '{any.Character}' is any.", any.ValueSpan);
            }
            if (mask.Symbols?.Values.FirstOrDefault(s => s.Meaning == MaskDeclaration.Meaning.Same && s.ValueSpan.Start <= offset && offset <= s.ValueSpan.Start + MaskContract.Same.Length) is MaskDeclaration.Symbol same)
            {
                return new HoverResult($"```kscript-code\n{same.Written}\n```\n{MaskContract.SameHelp}\n\nIn {name}, '{same.Character}' is same.",
                    new TextSpan(same.ValueSpan.Start, MaskContract.Same.Length));
            }
            if (BlankLayerLine(mask, analysis.Source.Text, offset) is (int startsLayer, TextSpan line))
            {
                return new HoverResult($"**{name}** layout\n\nLayer {startsLayer} starts here. A blank line in the layout starts the next layer.", line);
            }
            if (mask.Symbols?.Values.FirstOrDefault(s => s.KeySpan.Start <= offset && offset <= s.KeySpan.End) is MaskDeclaration.Symbol symbol)
            {
                int uses = mask.Cells.Count(c => c.Symbol == symbol.Character);
                string where = uses == 0 && mask.Cells.Count > 0 ? $"The layout has no '{symbol.Character}'." : $"The layout uses it {Times(uses)}.";
                return new HoverResult($"**{name}** symbol '{symbol.Character}'\n\n{mask.Describe(symbol.Character)}\n\n{where}", symbol.KeySpan);
            }
            foreach ((MarkupElement field, string help) in new[] { (mask.LayoutField, string.Format(LayoutHelp, name)), (mask.SymbolsField, SymbolsHelp) })
            {
                if (field?.GetAttribute("name") is not { Value: not null } word) continue;
                TextSpan span = word.Value.SourceSpan;
                if (offset < span.Start || offset > span.End) continue;
                string label = field == mask.LayoutField ? "layout: string" : "symbols: map";
                return new HoverResult($"```kscript-code\n{name}.{label}\n```\n{help}", span);
            }
            return null;
        }

        /// <summary>The blank line inside a layout at this offset, and the number of the layer it starts.</summary>
        private static (int Layer, TextSpan Line)? BlankLayerLine(MaskDeclaration mask, string text, int offset)
        {
            if (mask.LayerList.Count < 2) return null;
            int start = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
            int end = text.IndexOf('\n', offset);
            if (end < 0 || text.Substring(start, end - start).Trim().Length > 0) return null;
            // The layer whose first row comes after this line, where the one before it starts above.
            MaskDeclaration.Layer next = mask.LayerList.Skip(1).FirstOrDefault(l => l.FirstLine.Start > end);
            if (next == null || mask.LayerList[next.Index - 1].FirstLine.Start >= start) return null;
            return (next.Index + 1, TextSpan.FromBounds(start, end));
        }

        private static string Times(int count) => count == 1 ? "once" : count == 2 ? "twice" : count + " times";

        /// <summary>
        /// Inside the { } of a mask's symbols, where a key goes: each character the layout uses and symbols doesn't
        /// list yet, as <c>'.': any</c>, in the order the layout uses them.
        /// </summary>
        private static List<CompletionItem> MaskSymbolCompletions(DocumentAnalysis analysis, int offset)
        {
            MaskDeclaration mask = MaskAt(analysis, offset);
            bool made = false;
            if (mask?.SymbolsBraces is not TextSpan braces)
            {
                if (MadeMaskAt(analysis, offset) is not (MaskDeclaration madeMask, TextSpan madeBraces)) return null;
                (mask, braces, made) = (madeMask, madeBraces, true);
            }
            string text = analysis.Source.Text;
            bool closed = text[braces.End - 1] == '}' && braces.Length > 1;
            if (offset <= braces.Start || (closed ? offset >= braces.End : offset > braces.End)) return null;
            // Only where a key starts: after the {, a comma or a new line, with at most a quote typed.
            int start = offset;
            if (start > braces.Start + 1 && text[start - 1] is '\'' or '"') start--;
            int before = start;
            while (before > braces.Start && text[before - 1] is ' ' or '\t' or '\r' or '\n') before--;
            if (text[before - 1] is not ('{' or ',')) return null;
            // A key already being written (the '#' of '#': ...) isn't offered again.
            HashSet<string> written = mask.Symbols != null && !made
                ? mask.Symbols.Values.Where(s => s.KeySpan.Start > offset || s.KeySpan.End < start).Select(s => s.Character).ToHashSet(StringComparer.Ordinal)
                // While the map doesn't read yet ({ '#': '#', '‸' }), the keys written before and after the caret.
                : WrittenKeys.Matches(text.Substring(braces.Start, braces.Length)).Where(m => braces.Start + m.Index + m.Length <= start || braces.Start + m.Index > offset)
                    .Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
            int order = 0;
            return mask.Characters.Where(c => !written.Contains(c)).Select(c => new CompletionItem
            {
                Label = "'" + c + "'",
                Kind = CompletionKind.Field,
                Detail = "a character of the layout",
                Documentation = $"'{c}' is in the layout, and matches '{c}' until symbols says otherwise: a value, a regex, a fn(cell), or any for a cell that isn't part of the shape.",
                InsertText = "'" + c.Replace("\\", "\\\\").Replace("'", "\\'") + "': ${1:any}",
                IsSnippet = true,
                // The quote the editor closed after the caret ('‸') goes too.
                ReplaceSpan = TextSpan.FromBounds(start, start < offset && offset < text.Length && text[offset] == text[start] ? offset + 1 : offset),
                FilterText = "'" + c,
                SortText = "0" + (order++).ToString("D3"),
            }).ToList();
        }

        private static readonly string RegexLayoutHelp = "A regex layout reads the cells along a row, any length: `layout: /[roygbv]+/`. "
            + "Name a part with (?<name>...), and each point's symbol says which part it fell in. With ->shapes(..., repeated), it gives each size of cutter that fits, smallest first.";

        private static readonly System.Text.RegularExpressions.Regex MaskMemberValue =
            new System.Text.RegularExpressions.Regex(@"^[ \t]*(layout|symbols)[ \t]*:[ \t]*(\w*)$", System.Text.RegularExpressions.RegexOptions.Compiled);

        private static readonly System.Text.RegularExpressions.Regex MaskSymbolValue =
            new System.Text.RegularExpressions.Regex(@"'(?:\\.|[^'\\])*'[ \t]*:[ \t]*(\w*)$", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// The value of a mask's member: after <c>layout:</c> the text block, after <c>symbols:</c> its braces, and after
        /// a symbol's colon <c>any</c> first, then a value, a regex and a <c>fn(cell)</c>. Nothing else: no variables, no
        /// types. Null anywhere else.
        /// </summary>
        private static List<CompletionItem> MaskValueCompletions(DocumentAnalysis analysis, int offset)
        {
            if (MaskAt(analysis, offset) is not MaskDeclaration mask) return null;
            string text = analysis.Source.Text;
            if (mask.SymbolsBraces is TextSpan braces && offset > braces.Start && offset <= braces.End)
            {
                int from = text.LastIndexOfAny(new[] { '{', ',' }, Math.Max(braces.Start, offset - 1));
                if (from < braces.Start || MaskSymbolValue.Match(text, from + 1, offset - from - 1) is not { Success: true } value) return null;
                TextSpan word = TextSpan.FromBounds(offset - value.Groups[1].Length, offset);
                CompletionItem Item(string label, string insert, string detail, string doc, string sort) => new CompletionItem
                {
                    Label = label, Kind = label is MaskContract.Any or MaskContract.Same ? CompletionKind.Keyword : CompletionKind.Snippet, Detail = detail, Documentation = doc,
                    InsertText = insert, IsSnippet = true, ReplaceSpan = word, SortText = sort,
                    FilterText = label is MaskContract.Any or MaskContract.Same ? null : label.StartsWith(MaskContract.Same, StringComparison.Ordinal) ? MaskContract.Same : label.Substring(0, 1),
                };
                return new List<CompletionItem>
                {
                    Item(MaskContract.Any, MaskContract.Any, "not part of the shape", MaskContract.AnyHelp, "0"),
                    Item(MaskContract.Same, MaskContract.Same, "cells that all hold one value", MaskContract.SameHelp, "1"),
                    Item("same(/…/)", "same(/${1:[a-z]}/)", "one value, narrowed", MaskContract.SameHelp, "2"),
                    Item("'…'", "'${1}'", "a cell holding this value", "Matches a cell holding this value: `'t': 'taken'`.", "3"),
                    Item("/…/", "/${1}/", "a cell whose text fits", "Matches a cell whose text fits the regex: `'#': /[#@]/`.", "4"),
                    Item("fn(cell) =>", "fn(cell) => ${1:\\$cell == '#'}", "a cell this gives true for", "Matches a cell when the function gives true: `'#': fn(cell) => $cell == '#'`.", "5"),
                };
            }
            int lineStart = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
            if (MaskMemberValue.Match(text.Substring(lineStart, offset - lineStart)) is not { Success: true } member) return null;
            TextSpan replace = TextSpan.FromBounds(offset - member.Groups[2].Length, offset);
            string name = mask.Type.GetAttributeValue("name")?.Trim() ?? "Mask";
            return member.Groups[1].Value == MaskContract.Layout
                ? new List<CompletionItem>
                {
                    new CompletionItem
                    {
                        Label = "```text", Kind = CompletionKind.Snippet, Detail = "the picture, one character a cell", Documentation = string.Format(LayoutHelp, name),
                        InsertText = "```text\n\t${1:#.#}\n```", IsSnippet = true, ReplaceSpan = replace, FilterText = "```", SortText = "0",
                    },
                    new CompletionItem
                    {
                        Label = "/…/", Kind = CompletionKind.Snippet, Detail = "a regex that reads cells along a row", Documentation = RegexLayoutHelp,
                        InsertText = "/${1:#+}/", IsSnippet = true, ReplaceSpan = replace, FilterText = "/", SortText = "1",
                    },
                }
                : new List<CompletionItem> { new CompletionItem
                {
                    Label = "{ }", Kind = CompletionKind.Snippet, Detail = "what a layout character matches, when it is not itself", Documentation = SymbolsHelp,
                    InsertText = "{ $0 }", IsSnippet = true, ReplaceSpan = replace, FilterText = "{", SuggestAgain = true,
                } };
        }

        /// <summary>The mask made where the caret is in its symbols' braces (<c>Tree(symbols: { ‸ })</c>), and where they are.</summary>
        private static (MaskDeclaration Mask, TextSpan Braces)? MadeMaskAt(DocumentAnalysis analysis, int offset)
        {
            if (analysis.RegionAt(offset) is not ExpressionRegion region) return null;
            int index = region.Source.FromSource(offset);
            if (InnermostCall(region, index) is not (CallNode { Callee: IdentifierNode id }, ArgumentList args)) return null;
            ArgumentNode symbols = args.Arguments.FirstOrDefault(a => a.Name == MaskContract.Symbols && a.Value != null
                && a.Value.Span.Start < index && index <= a.Value.Span.End && region.Source.Value[a.Value.Span.Start] == '{');
            if (symbols == null) return null;
            int at = region.Source.ToSource(id.Span.Start);
            return MaskDeclaration.Read(analysis.TypeElement(analysis.RootScope.Innermost(at).Lookup(id.Name, at))) is MaskDeclaration mask
                ? (mask, region.Source.ToSource(symbols.Value.Span)) : null;
        }

        /// <summary>
        /// A new line in a mask: <c>layout</c>, and once it has one, <c>symbols</c> with a character of the layout as
        /// its key, for a character that isn't itself.
        /// </summary>
        private static IEnumerable<CompletionItem> MaskLineCompletions(DocumentAnalysis analysis, MarkupElement type, TextSpan replace)
        {
            MaskDeclaration mask = MaskDeclaration.Read(type);
            // A field already written counts, except the one the caret is naming now.
            bool Has(string name) => type.ChildElements.Any(f => f.Name == "field" && f.GetAttributeValue("name")?.Trim().TrimEnd('?') == name
                && f.GetAttribute("name")?.Value?.SourceSpan is TextSpan word && !(word.Start <= replace.Start && replace.Start <= word.End));
            string name = type.GetAttributeValue("name")?.Trim() ?? "Mask";
            if (!Has("layout"))
            {
                yield return new CompletionItem
                {
                    Label = "layout",
                    Kind = CompletionKind.Field,
                    Detail = "mask picture for ->shapes()",
                    Documentation = string.Format(LayoutHelp, name),
                    InsertText = "layout: ```text\n\t${1:#.#}\n```",
                    IsSnippet = true,
                    ReplaceSpan = replace,
                    SortText = "2layout",
                };
            }
            if (mask?.LayoutField != null && !Has("symbols"))
            {
                // The key is a character of the layout, the one after its first: the first is most often the shape itself (#).
                string key = mask.Characters.Skip(1).FirstOrDefault() ?? mask.Characters.FirstOrDefault() ?? ".";
                yield return new CompletionItem
                {
                    Label = "symbols",
                    Kind = CompletionKind.Field,
                    Detail = "what a layout character matches, when it is not itself",
                    Documentation = SymbolsHelp,
                    InsertText = "symbols: { '${1:" + key.Replace("\\", "\\\\").Replace("'", "\\'").Replace("}", "\\}").Replace("$", "\\$") + "}': ${2:any} }",
                    IsSnippet = true,
                    ReplaceSpan = replace,
                    SortText = "0symbols",
                    Preselect = true,
                };
            }
        }

        /// <summary>
        /// Where a mask goes: the first argument of <c>-&gt;shapes(‸)</c>, an argument for a <c>Mask</c> or <c>Mask[]</c>
        /// parameter, or an item of a list there (<c>-&gt;shapes([Block, ‸])</c>). The script's masks come first (not those
        /// the list already names); in <c>-&gt;shapes()</c> its built-in shapes and other names and flags follow. Not the
        /// script's other variables and functions: they aren't masks. Null anywhere else.
        /// </summary>
        private List<CompletionItem> MaskArgumentCompletions(DocumentAnalysis analysis, int offset)
        {
            if (analysis.RegionAt(offset) is not ExpressionRegion region) return null;
            int index = region.Source.FromSource(offset);
            if (index < 0) return null;
            string text = region.Source.Value;
            index = Math.Clamp(index, 0, text.Length);
            int wordStart = WordStart(text, index);
            if (wordStart > 0 && text[wordStart - 1] is '$' or '@' or '.' or '>' or '\'' or '"') return null;
            int p = wordStart;
            while (p > 0 && char.IsWhiteSpace(text[p - 1])) p--;
            if (p == 0 || text[p - 1] is not ('(' or ',' or '[')) return null;
            if (AfterWord(text, wordStart, "not")) return null;
            (ExprNode node, ArgumentList args) = InnermostCall(region, wordStart);
            if (node == null) return null;
            // In a list: the argument the list is, and the masks it names already.
            ArgumentNode list = args.Arguments.FirstOrDefault(a => a.Value is ListNode l && l.Span.Start < wordStart && (wordStart < l.Span.End || text[l.Span.End - 1] != ']'));
            if (list == null && text[p - 1] == '[') return null;
            var listed = new HashSet<string>(list?.Value is ListNode named ? named.Items.OfType<IdentifierNode>().Where(i => !(i.Span.Start <= wordStart && wordStart <= i.Span.End)).Select(i => i.Name) : Enumerable.Empty<string>(), StringComparer.Ordinal);
            int at = list?.Span.Start ?? wordStart;
            bool shapes = node is MethodCallNode { Name: "shapes" };
            bool maskSlot;
            if (shapes)
            {
                var others = args.Arguments.Where(a => !(a.Span.Start <= at && at <= a.Span.End)).ToList();
                maskSlot = list != null ? Analysis.Analyzer.MaskArgument(args.Arguments) == list : Analysis.Analyzer.MaskArgument(others) == null && others.All(a => a.Name != "mask");
            }
            else
            {
                List<SignatureInfo> signatures = SignaturesFor(analysis, region, node, out int piped);
                maskSlot = signatures.Count > 0 && signatures.All(sig => sig.Details != null && sig.ParameterTypes != null
                    && OpenParameter(sig, args, at, piped) is int slot && slot < sig.ParameterTypes.Count
                    && sig.ParameterTypes[slot]?.Trim() is string type && (type == MaskContract.Contract || type == MaskContract.Contract + "[]"));
            }
            if (!maskSlot) return null;
            TextSpan replace = region.Source.ToSource(TextSpan.FromBounds(wordStart, index));
            var items = MasksVisible(analysis, offset).Where(m => !listed.Contains(m.Name)).Select(m => new CompletionItem
            {
                Label = m.Name,
                Kind = CompletionKind.Value,
                Detail = "mask",
                Documentation = m.Description,
                ReplaceSpan = replace,
                SortText = "0" + m.Name,
            }).ToList();
            if (!shapes || list != null) return items;
            // The built-in shapes and the other names and flags of ->shapes(), after the masks; not mask: itself.
            List<CompletionItem> names = ParameterNameCompletions(analysis, region, wordStart, replace, out _, out _);
            items.AddRange(names.Where(n => n.Label != "mask:" && n.Label != "mask").Select(n => new CompletionItem
            {
                Label = n.Label, Kind = n.Kind, Detail = n.Detail, Documentation = n.Documentation, InsertText = n.InsertText, IsSnippet = n.IsSnippet,
                ReplaceSpan = n.ReplaceSpan, FilterText = n.FilterText, Deprecated = n.Deprecated,
                // The built-in shapes next, in their order, then the other names and flags.
                SortText = Array.IndexOf(BuiltInShapes, n.Label) is int shape and >= 0 ? "1" + shape : "2" + (n.SortText ?? n.Label),
                SuggestAgain = n.SuggestAgain, ShowsSignature = n.ShowsSignature, AdditionalEdits = n.AdditionalEdits, Preselect = n.Preselect,
            }));
            return items;
        }

        private static readonly string[] BuiltInShapes = { "square", "rectangle", "line", "circle" };

        /// <summary>The masks a script can name at <paramref name="offset"/>: its own and those it imports, by name.</summary>
        private static List<(string Name, string Description)> MasksVisible(DocumentAnalysis analysis, int offset)
        {
            var masks = new List<(string Name, string Description)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Symbol symbol in analysis.ScopeAt(offset).VisibleAt(offset))
            {
                if (!seen.Add(symbol.Name) || !MaskContract.IsMaskType(analysis.TypeElement(symbol))) continue;
                masks.Add((symbol.Name, symbol.Description));
            }
            return masks.OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
        }
    }
}

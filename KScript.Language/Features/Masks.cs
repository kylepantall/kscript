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

        private static string Times(int count) => count == 1 ? "once" : count == 2 ? "twice" : count + " times";

        /// <summary>
        /// Inside the { } of a mask's symbols, where a key goes: each character the layout uses and symbols doesn't
        /// list yet, as <c>'.': any</c>, in the order the layout uses them.
        /// </summary>
        private static List<CompletionItem> MaskSymbolCompletions(DocumentAnalysis analysis, int offset)
        {
            if (MaskAt(analysis, offset) is not { SymbolsBraces: TextSpan braces } mask) return null;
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
            HashSet<string> written = mask.Symbols != null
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
    }
}

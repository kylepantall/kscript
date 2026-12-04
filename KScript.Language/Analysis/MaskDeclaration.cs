using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// The one reader of a mask written in a type: its <c>layout</c> (a picture of the shape, one character a cell, a
    /// blank line between layers) and its <c>symbols</c> (what a character matches when it isn't itself). The checks,
    /// hovers, completion and colours all ask here, so they agree with each other and with the run (<see cref="MaskLayout"/>).
    /// <code>
    /// type Tree extends Mask {
    ///     layout: ```text
    ///         #.#
    ///         ...
    ///     ```
    ///     symbols: { '.': any }
    /// }
    /// </code>
    /// </summary>
    public sealed class MaskDeclaration
    {
        /// <summary>
        /// What a character matches, as hovers and colours tell it apart: itself (not in symbols), a value, a regex, a
        /// fn, any (not part of the shape), or null (the retired spelling of any).
        /// </summary>
        public enum Meaning { Self, Value, Regex, Test, Anything, Null, Same }

        /// <summary>One character of the layout, where it's written.</summary>
        public sealed record Cell(string Symbol, TextSpan Span, int Layer, int Row, int Column);

        /// <summary>One entry of symbols: the character, where its key and value are written, and what it matches.</summary>
        public sealed record Symbol(string Character, TextSpan KeySpan, TextSpan ValueSpan, Meaning Meaning, string Written);

        /// <summary>A layer of the layout: where its rows start in the source, and how many rows it has.</summary>
        public sealed record Layer(int Index, int Rows, TextSpan FirstLine);

        private MaskDeclaration() { }

        public MarkupElement Type { get; private init; }
        public MarkupElement LayoutField { get; private init; }
        public MarkupElement SymbolsField { get; private init; }

        /// <summary>The layout's characters in reading order (layer, row, column), with their places in the source.</summary>
        public IReadOnlyList<Cell> Cells { get; private init; } = Array.Empty<Cell>();

        /// <summary>Every distinct character the layout uses, in the order they first appear.</summary>
        public IReadOnlyList<string> Characters { get; private init; } = Array.Empty<string>();

        /// <summary>The layout's layers, top first. A layout with no blank line inside it has one.</summary>
        public IReadOnlyList<Layer> LayerList { get; private init; } = Array.Empty<Layer>();

        public int Layers => Math.Max(1, LayerList.Count);

        /// <summary>The symbols map's entries in the order they're written, duplicates included; null when symbols isn't written as a map.</summary>
        public IReadOnlyList<Symbol> SymbolList { get; private init; }

        /// <summary>The symbols map's entries by character (the first, when one is listed twice), or null when symbols isn't written as a map.</summary>
        public IReadOnlyDictionary<string, Symbol> Symbols { get; private init; }

        /// <summary>Where the symbols map's { and } are (the } may be missing while it's written), for completing its keys; null when it isn't a map.</summary>
        public TextSpan? SymbolsBraces { get; private init; }

        /// <summary>Where the layout's value is written.</summary>
        public TextSpan LayoutSpan { get; private init; }

        /// <summary>The layout's regex as written (/[roygbv]+/) when the layout is a regex, which reads cells along a row; else null.</summary>
        public string LayoutRegex { get; private init; }

        /// <summary>The first place the layout uses <paramref name="symbol"/>, or null.</summary>
        public Cell FirstCell(string symbol) => Cells.FirstOrDefault(c => c.Symbol == symbol);

        /// <summary>What <paramref name="symbol"/> matches: what symbols says, else itself.</summary>
        public Meaning MeaningOf(string symbol) => Symbols != null && Symbols.TryGetValue(symbol, out Symbol s) ? s.Meaning : Meaning.Self;

        /// <summary>Whether <paramref name="symbol"/> is any: not part of the shape.</summary>
        public bool IsAny(string symbol) => MeaningOf(symbol) is Meaning.Anything or Meaning.Null;

        /// <summary>The mask a type's block declares, or null when it doesn't extend Mask or has no layout text.</summary>
        public static MaskDeclaration Read(MarkupElement type)
        {
            if (!MaskContract.IsMaskType(type)) return null;
            MarkupElement Field(string name) => type.ChildElements.FirstOrDefault(f => f.Name == "field" && f.GetAttributeValue("name")?.Trim().TrimEnd('?') == name);
            MarkupElement layoutField = Field(MaskContract.Layout);
            MarkupElement symbolsField = Field(MaskContract.Symbols);
            (List<Cell> cells, List<Layer> layers, TextSpan layoutSpan) = (new List<Cell>(), new List<Layer>(), default);
            string layoutRegex = null;
            if (layoutField?.GetAttribute("default") is { Value: not null } layout)
            {
                layoutSpan = Trimmed(layout.Value);
                if (ExpressionParser.ParseExpression(layout.ValueText) is { Success: true, Root: LiteralNode { Kind: LiteralKind.Regex } })
                    layoutRegex = layout.ValueText.Trim();
                else
                    (cells, layers) = CellsOf(layout.Value);
            }

            List<Symbol> list = null;
            Dictionary<string, Symbol> symbols = null;
            TextSpan? braces = null;
            if (symbolsField?.GetAttribute("default") is { Value: not null } written)
            {
                // Its braces even while a key is half written ({ '‸' }), so completion still knows where it is.
                if (Trimmed(written.Value) is TextSpan whole && whole.Length > 0 && written.Value.Value.TrimStart().StartsWith('{')) braces = whole;
                if (ExpressionParser.ParseExpression(written.ValueText) is { Success: true, Root: MapNode map })
                {
                    list = new List<Symbol>();
                    symbols = new Dictionary<string, Symbol>(StringComparer.Ordinal);
                    foreach (MapEntryNode entry in map.Entries)
                    {
                        string value = written.ValueText.Substring(entry.Value.Span.Start, entry.Value.Span.Length).Trim();
                        var symbol = new Symbol(entry.Key, written.Value.ToSource(entry.KeySpan), written.Value.ToSource(entry.Value.Span), MeaningOf(entry.Value), value);
                        list.Add(symbol);
                        symbols.TryAdd(entry.Key, symbol);
                    }
                }
            }
            return new MaskDeclaration
            {
                Type = type,
                LayoutField = layoutField,
                SymbolsField = symbolsField,
                Cells = cells,
                Characters = cells.Select(c => c.Symbol).Distinct().ToList(),
                LayerList = layers,
                SymbolList = list,
                Symbols = symbols,
                SymbolsBraces = braces,
                LayoutSpan = layoutSpan,
                LayoutRegex = layoutRegex,
            };
        }

        /// <summary>
        /// The layout drawn for a hover (a blank line between layers), then a legend line per character:
        /// <c>'#' itself</c>, <c>'.' any</c>, <c>'t' 'taken'</c>, <c>'#' /[#@]/</c>.
        /// </summary>
        public string Picture()
        {
            if (LayoutRegex != null) return $"```kscript-code\n{LayoutRegex}\n```\nA regex: it reads cells along a row, any length.";
            if (Cells.Count == 0) return null;
            var lines = new List<string>();
            foreach (IGrouping<int, Cell> layer in Cells.GroupBy(c => c.Layer).OrderBy(g => g.Key))
            {
                if (lines.Count > 0) lines.Add(string.Empty);
                foreach (IGrouping<int, Cell> row in layer.GroupBy(c => c.Row).OrderBy(g => g.Key))
                {
                    var line = new System.Text.StringBuilder();
                    foreach (Cell cell in row.OrderBy(c => c.Column))
                    {
                        line.Append(' ', Math.Max(0, cell.Column - line.Length)).Append(cell.Symbol);
                    }
                    lines.Add(line.ToString());
                }
            }
            IEnumerable<string> legend = Characters.Select(c => $"'{c}' " + (MeaningOf(c) switch
            {
                Meaning.Self => "itself",
                Meaning.Anything or Meaning.Null => MaskContract.Any,
                _ => Symbols[c].Written,
            }));
            return "```text\n" + string.Join("\n", lines) + "\n```\n" + string.Join(" · ", legend);
        }

        /// <summary>How a hover says what <paramref name="symbol"/> matches: <c>'#' matches a cell holding '#'</c>, <c>'.' is any</c>.</summary>
        public string Describe(string symbol)
        {
            Symbol s = Symbols != null && Symbols.TryGetValue(symbol, out Symbol found) ? found : null;
            return (s?.Meaning ?? Meaning.Self) switch
            {
                Meaning.Self => $"'{symbol}' matches a cell holding '{symbol}'.",
                Meaning.Anything or Meaning.Null => $"'{symbol}' is any: not part of the shape. The cell can hold anything, and can hang over the edge.",
                Meaning.Regex => $"'{symbol}' matches a cell whose text fits `{s.Written}`.",
                Meaning.Test => $"'{symbol}' matches a cell when `{s.Written}` gives true for it.",
                Meaning.Same => s.Written == MaskContract.Same
                    ? $"'{symbol}' is same: every '{symbol}' cell holds one value, and another same character holds a different one."
                    : $"'{symbol}' is `{s.Written}`: every '{symbol}' cell holds one value that fits it, and another same character holds a different one.",
                _ => $"'{symbol}' matches a cell holding `{s.Written}`.",
            };
        }

        internal static Meaning MeaningOf(ExprNode value) => value switch
        {
            LiteralNode { Kind: LiteralKind.Null } => Meaning.Null,
            IdentifierNode { Name: MaskContract.Any } => Meaning.Anything,
            IdentifierNode { Name: MaskContract.Same } => Meaning.Same,
            CallNode { Callee: IdentifierNode { Name: MaskContract.Same } } => Meaning.Same,
            LiteralNode { Kind: LiteralKind.Regex } => Meaning.Regex,
            LambdaNode => Meaning.Test,
            _ => Meaning.Value,
        };

        /// <summary>
        /// The characters of a text-block layout where they're written: the lines between the fences, less the
        /// indentation they share (as <see cref="MaskLayout"/> reads them at run time), with a blank line between layers.
        /// </summary>
        private static (List<Cell>, List<Layer>) CellsOf(DecodedText value)
        {
            var cells = new List<Cell>();
            var layers = new List<Layer>();
            string written = value.Value;
            var lines = new List<(int Start, string Text)>();
            string trimmed = written.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                int open = written.IndexOf("```", StringComparison.Ordinal);
                int first = written.IndexOf('\n', open);
                int last = written.LastIndexOf('\n');
                if (first < 0) return (cells, layers);
                // A block still being written has no closing fence yet: every line after the opening one counts.
                bool closed = written.Substring(last + 1).Trim().StartsWith("```", StringComparison.Ordinal);
                int end = closed ? last : written.Length;
                for (int at = first + 1; at <= end;)
                {
                    int next = written.IndexOf('\n', at);
                    if (next < 0 || next > end) next = end;
                    lines.Add((at, written.Substring(at, next - at).TrimEnd('\r')));
                    at = next + 1;
                }
            }
            else if (ExpressionParser.ParseExpression(written) is { Success: true, Root: LiteralNode { Kind: LiteralKind.String, Template: null } } && trimmed.Length >= 2)
            {
                // layout: '##' on one line.
                int start = written.IndexOf(trimmed[0]) + 1;
                lines.Add((start, trimmed.Substring(1, trimmed.Length - 2)));
            }
            int shared = MaskLayout.Shared(lines.Select(l => l.Text));
            int top = lines.FindIndex(l => l.Text.Trim().Length > 0);
            if (top < 0) return (cells, layers);
            int bottom = lines.FindLastIndex(l => l.Text.Trim().Length > 0);
            int layer = 0, row = 0;
            bool blank = false;
            for (int i = top; i <= bottom; i++)
            {
                (int start, string line) = lines[i];
                if (line.Trim().Length == 0)
                {
                    blank = true;
                    continue;
                }
                if (blank)
                {
                    layer++;
                    row = 0;
                    blank = false;
                }
                if (row == 0) layers.Add(new Layer(layer, 0, value.ToSource(new TextSpan(start, line.Length))));
                layers[^1] = layers[^1] with { Rows = row + 1 };
                string picture = line.Length > shared ? line.Substring(shared) : string.Empty;
                var walk = System.Globalization.StringInfo.GetTextElementEnumerator(picture);
                int column = 0;
                while (walk.MoveNext())
                {
                    string symbol = walk.GetTextElement();
                    cells.Add(new Cell(symbol, value.ToSource(new TextSpan(start + shared + walk.ElementIndex, symbol.Length)), layer, row, column++));
                }
                row++;
            }
            return (cells, layers);
        }

        private static TextSpan Trimmed(DecodedText value)
        {
            string v = value.Value;
            int start = 0, end = v.Length;
            while (start < end && char.IsWhiteSpace(v[start])) start++;
            while (end > start && char.IsWhiteSpace(v[end - 1])) end--;
            return value.ToSource(TextSpan.FromBounds(start, end));
        }
    }
}

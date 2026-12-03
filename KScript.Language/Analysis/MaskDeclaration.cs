using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// The one reader of a mask written in a type: its <c>layout</c> (a picture of the shape, one character a cell) and
    /// its <c>symbols</c> (what each character matches). The checks, hovers, completion and colours all ask here, so
    /// they agree with each other and with the run (<see cref="MaskLayout"/>).
    /// <code>
    /// type Tree {
    ///     layout: ```text
    ///         #.#
    ///         ...
    ///     ```
    ///     symbols: { '#': '#', '.': null }
    /// }
    /// </code>
    /// </summary>
    public sealed class MaskDeclaration
    {
        /// <summary>What a symbol matches, as hovers and colours tell it apart.</summary>
        public enum Meaning { Value, Regex, Test, Anything }

        /// <summary>One character of the layout, where it's written.</summary>
        public sealed record Cell(string Symbol, TextSpan Span, int Row, int Column);

        /// <summary>One entry of symbols: the character, where its key is written, and what it matches.</summary>
        public sealed record Symbol(string Character, TextSpan KeySpan, Meaning Meaning, string Written);

        private MaskDeclaration() { }

        public MarkupElement Type { get; private init; }
        public MarkupElement LayoutField { get; private init; }
        public MarkupElement SymbolsField { get; private init; }

        /// <summary>The layout's characters in reading order, with their places in the source (empty when it isn't a text block).</summary>
        public IReadOnlyList<Cell> Cells { get; private init; } = Array.Empty<Cell>();

        /// <summary>Every distinct character the layout uses, in the order they first appear.</summary>
        public IReadOnlyList<string> Characters { get; private init; } = Array.Empty<string>();

        /// <summary>The symbols map's entries, or null when symbols isn't written as a map.</summary>
        public IReadOnlyDictionary<string, Symbol> Symbols { get; private init; }

        /// <summary>Where the symbols map's { and } are (the } may be missing while it's written), for completing its keys; null when it isn't a map.</summary>
        public TextSpan? SymbolsBraces { get; private init; }

        /// <summary>Where the layout's value is written.</summary>
        public TextSpan LayoutSpan { get; private init; }

        /// <summary>The layout's characters that symbols doesn't say anything about, in the order they first appear.</summary>
        public IEnumerable<string> Unmapped => Symbols == null ? Enumerable.Empty<string>() : Characters.Where(c => !Symbols.ContainsKey(c));

        /// <summary>The first place the layout uses <paramref name="symbol"/>, or null.</summary>
        public Cell FirstCell(string symbol) => Cells.FirstOrDefault(c => c.Symbol == symbol);

        /// <summary>The mask a type's block declares, or null when it has no layout field with a value.</summary>
        public static MaskDeclaration Read(MarkupElement type, string source)
        {
            if (!MaskContract.IsMaskType(type)) return null;
            MarkupElement Field(string name) => type.ChildElements.FirstOrDefault(f => f.Name == "field" && f.GetAttributeValue("name")?.Trim().TrimEnd('?') == name);
            MarkupElement layoutField = Field("layout");
            if (layoutField?.GetAttribute("default") is not { Value: not null } layout) return null;
            if (ExpressionParser.ParseExpression(layout.ValueText) is not { Success: true, Root: LiteralNode { Kind: LiteralKind.String, Template: null } text }) return null;

            TextSpan layoutSpan = Trimmed(layout.Value);
            List<Cell> cells = CellsOf(source, layoutSpan);
            List<string> characters = cells.Count > 0
                ? cells.Select(c => c.Symbol).Distinct().ToList()
                : MaskLayout.Lines(text.Value).SelectMany(line => line).Distinct().ToList();

            MarkupElement symbolsField = Field("symbols");
            Dictionary<string, Symbol> symbols = null;
            TextSpan? braces = null;
            if (symbolsField?.GetAttribute("default") is { Value: not null } first && Trimmed(first.Value) is TextSpan whole
                && whole.Length > 0 && source[whole.Start] == '{')
            {
                // Its braces even while a key is half written ({ '‸' }), so completion still knows where it is.
                braces = whole;
            }
            if (symbolsField?.GetAttribute("default") is { Value: not null } written
                && ExpressionParser.ParseExpression(written.ValueText) is { Success: true, Root: MapNode map })
            {
                symbols = new Dictionary<string, Symbol>(StringComparer.Ordinal);
                foreach (MapEntryNode entry in map.Entries)
                {
                    string value = written.ValueText.Substring(entry.Value.Span.Start, entry.Value.Span.Length).Trim();
                    symbols.TryAdd(entry.Key, new Symbol(entry.Key, written.Value.ToSource(entry.KeySpan), MeaningOf(entry.Value), value));
                }
            }
            return new MaskDeclaration
            {
                Type = type,
                LayoutField = layoutField,
                SymbolsField = symbolsField,
                Cells = cells,
                Characters = characters,
                Symbols = symbols,
                SymbolsBraces = braces,
                LayoutSpan = layoutSpan,
            };
        }

        /// <summary>How a hover says what <paramref name="symbol"/> matches: <c>'#' matches '#'</c>, <c>'.' matches anything</c>.</summary>
        public string Describe(string symbol)
        {
            if (Symbols == null || !Symbols.TryGetValue(symbol, out Symbol s))
                return $"'{symbol}' isn't in symbols yet, so the mask can't be used. Add it, such as '{symbol}': null for anything.";
            return s.Meaning switch
            {
                Meaning.Anything => $"'{symbol}' matches anything: any cell, or none past the grid's edge.",
                Meaning.Regex => $"'{symbol}' matches a cell whose text fits `{s.Written}`.",
                Meaning.Test => $"'{symbol}' matches a cell when `{s.Written}` gives true for it.",
                _ => $"'{symbol}' matches a cell holding `{s.Written}`.",
            };
        }

        private static Meaning MeaningOf(ExprNode value) => value switch
        {
            LiteralNode { Kind: LiteralKind.Null } => Meaning.Anything,
            LiteralNode { Kind: LiteralKind.Regex } => Meaning.Regex,
            LambdaNode => Meaning.Test,
            _ => Meaning.Value,
        };

        /// <summary>
        /// The characters of a text-block layout where they're written: the lines between the fences, less the
        /// indentation they share (as <see cref="MaskLayout"/> reads them at run time).
        /// </summary>
        private static List<Cell> CellsOf(string source, TextSpan span)
        {
            var cells = new List<Cell>();
            string written = source.Substring(span.Start, span.Length);
            if (!written.StartsWith("```", StringComparison.Ordinal)) return cells;
            int first = written.IndexOf('\n');
            int last = written.LastIndexOf('\n');
            if (first < 0 || last <= first) return cells;
            var lines = new List<(int Start, string Text)>();
            for (int at = first + 1; at <= last;)
            {
                int end = written.IndexOf('\n', at);
                if (end < 0 || end > last) end = last;
                lines.Add((span.Start + at, written.Substring(at, end - at).TrimEnd('\r')));
                at = end + 1;
                if (end == last) break;
            }
            int shared = lines.Where(l => l.Text.Trim().Length > 0)
                .Select(l => l.Text.Length - l.Text.TrimStart(' ', '\t').Length).DefaultIfEmpty(0).Min();
            // Blank lines at either end aren't part of the picture, as at run time.
            int top = lines.FindIndex(l => l.Text.Trim().Length > 0);
            if (top < 0) return cells;
            int bottom = lines.FindLastIndex(l => l.Text.Trim().Length > 0);
            for (int row = 0; row + top <= bottom; row++)
            {
                (int start, string line) = lines[row + top];
                if (line.Length <= shared) continue;
                var walk = System.Globalization.StringInfo.GetTextElementEnumerator(line.Substring(shared));
                int column = 0;
                while (walk.MoveNext())
                {
                    string symbol = walk.GetTextElement();
                    cells.Add(new Cell(symbol, new TextSpan(start + shared + walk.ElementIndex, symbol.Length), row, column++));
                }
            }
            return cells;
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

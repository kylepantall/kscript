using KScript.Metadata;
using KScript.Syntax.Markup;

namespace KScript.Runtime
{
    public sealed partial class CorePackage
    {
        /// <summary>A place in a grid, and what to give back for it: the point it came from, or a cell { row, column, value }.</summary>
        private readonly record struct Spot(long Row, long Column, object Item);

        /// <summary>
        /// ->shapes(): finds squares, rectangles, lines and circles among the points of a list, or among the cells of a
        /// grid that hold a value. Each match is given once, as its points in reading order.
        /// </summary>
        private static void RegisterShapeMethods(PackageBuilder p)
        {
            const string signature = "mask?: any, square?: bool, rectangle?: bool, line?: bool, circle?: bool, of?: any, rotated?: bool, size?: number, radius?: number, distance?: straight|steps|moves, repeated?: bool, blank?: any";
            const string help = "Every place a mask fits (->shapes(Tree), or ->shapes([Block, Ell]) for several), and every square, rectangle, line or circle "
                + "(name one or several: ->shapes(square, circle, of: '#')) made by the cells that hold of: (a value, or a regex). "
                + "It looks through text (each line a row, each character a cell, a blank line between layers), a list of values (one row), a grid ($grid[row][column]) "
                + "or a 3D list ($cube[layer][row][column]); the built-in shapes also take a list of points { row, column }. "
                + "A mask is a type that extends Mask: its layout is a picture, one character a cell, and each character matches a cell holding the same character, unless its symbols say otherwise "
                + "(a value, a regex, a fn(cell), same for cells that all hold one value, or any for a cell that isn't part of the shape). A layout can be a regex too, which reads cells along a row, any length. "
                + "With repeated, the mask is stamped again and again from the top left until it covers the input, the copies at the edges cut off: every copy must hold what the first does, "
                + "and each match is the first copy, with copies, how many there were (a regex layout gives one match per size that fits, smallest first). "
                + "blank: (a value, a regex or a fn(cell)) names the input cells that fit anything, and copies and same cells fill each other's blanks in. "
                + "Each match is { kind, points }: kind is the mask's name or the shape, and each point is { row, column, value } (with symbol for a mask, and layer in 3D). "
                + "With rotated, a mask is tried turned every way the input allows (back to front in a row, the four quarter turns in a grid, all 24 ways round in 3D), "
                + "and squares, rectangles and lines may lean. A line needs size:, and a circle radius: and distance: straight (the default), steps or moves.";
            p.Method(KType.List, "shapes", signature, help, KType.List, (t, c) => FindShapes(c, L(t)));
            p.Method(KType.String, "shapes", signature, help, KType.List, (t, c) => FindShapes(c, TextCells(S(t))));
        }

        /// <summary>
        /// Text as cells, as ->shapes() reads it: each line a row and each character a cell, as ->grid() reads it. A blank
        /// line between lines starts the next layer, so text with blank lines is a 3D list.
        /// </summary>
        private static List<object> TextCells(string text)
        {
            List<List<string[]>> layers = KScript.Syntax.Text.MaskLayout.Layers(text, keepIndentation: true);
            List<object> Grid(List<string[]> rows) => rows.Select(r => (object)r.Cast<object>().ToList()).ToList();
            return layers.Count == 1 ? Grid(layers[0]) : layers.Select(l => (object)Grid(l)).ToList();
        }

        private static List<object> FindShapes(CallContext call, List<object> items)
        {
            List<string> kinds = ShapeKinds.Where((kind, i) => Values.Truthy(call.Arg(i + 1, kind))).ToList();
            object masks = call.Has(0, "mask") ? call.Arg(0, "mask") : null;
            if (kinds.Count == 0 && masks == null)
                throw call.Error(MaskContract.NameOne, ErrorTypes.Argument);
            bool rotated = Values.Truthy(call.Arg(6, "rotated"));
            bool repeated = Values.Truthy(call.Arg(10, MaskContract.Repeated));
            Blank blank = new Blank(call, call.Has(11, MaskContract.Blank) ? call.Arg(11, MaskContract.Blank) : null);
            if (repeated && (masks == null || kinds.Count > 0)) throw call.Error(MaskContract.RepeatedIsForMasks, ErrorTypes.Argument);
            var found = new List<object>();
            if (masks != null)
            {
                if (kinds.Count == 0) NoArgument(call, "mask", (5, "of"), (7, "size"), (8, "radius"), (9, "distance"));
                found.AddRange(MaskMatches(call, items, masks, rotated, repeated, blank));
                if (kinds.Count == 0) return found;
            }
            // ShapeKinds has the most exact first, so a square is a square, not also a rectangle.
            if (!kinds.Contains("line")) NoArgument(call, string.Join(" or ", kinds), (7, "size"));
            if (!kinds.Contains("circle")) NoArgument(call, string.Join(" or ", kinds), (8, "radius"), (9, "distance"));
            if (rotated && kinds.All(k => k == "circle") && masks == null)
                throw call.Error("A circle looks the same turned, so rotated adds nothing: use ->shapes(circle, radius: ...).", ErrorTypes.Argument);
            List<Spot> spots = SpotsOf(call, items, call.Has(5, "of") ? call.Arg(5, "of") : null, call.Has(5, "of"), blank);
            var at = new Dictionary<(long, long), Spot>();
            foreach (Spot spot in spots) at.TryAdd((spot.Row, spot.Column), spot);
            var ordered = at.Values.OrderBy(s => s.Row).ThenBy(s => s.Column).ToList();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            string shape = null;
            void Keep(IEnumerable<(long Row, long Column)> corners)
            {
                var sorted = corners.Distinct().OrderBy(p => p.Row).ThenBy(p => p.Column).ToList();
                if (seen.Add(string.Join(";", sorted))) found.Add(Match(shape, sorted.Select(p => at[p].Item)));
            }
            bool Has((long, long) place) => at.ContainsKey(place);

            foreach (string kind in kinds)
            {
            shape = kind;
            switch (shape)
            {
                case "square":
                case "rectangle":
                    for (int a = 0; a < ordered.Count; a++)
                    {
                        for (int b = a + 1; b < ordered.Count; b++)
                        {
                            (long r1, long c1) = (ordered[a].Row, ordered[a].Column);
                            (long r2, long c2) = (ordered[b].Row, ordered[b].Column);
                            long dr = r2 - r1, dc = c2 - c1;
                            if (!rotated && dr != 0 && dc != 0) continue;
                            if (shape == "square")
                            {
                                // a to b is one side; a quarter turn of it either way leads to the other two corners.
                                foreach (int turn in new[] { 1, -1 })
                                {
                                    (long, long) third = (r2 - turn * dc, c2 + turn * dr), fourth = (r1 - turn * dc, c1 + turn * dr);
                                    if (Has(third) && Has(fourth)) Keep(new[] { (r1, c1), (r2, c2), third, fourth });
                                }
                                continue;
                            }
                            // a to b is one side; any point the same way from a as from b, at a right angle, makes a rectangle.
                            foreach (Spot other in ordered)
                            {
                                long er = other.Row - r1, ec = other.Column - c1;
                                if ((er == 0 && ec == 0) || er * dr + ec * dc != 0) continue;
                                if (Has((r2 + er, c2 + ec))) Keep(new[] { (r1, c1), (r2, c2), (other.Row, other.Column), (r2 + er, c2 + ec) });
                            }
                        }
                    }
                    break;

                case "line":
                {
                    int size = WholeArgument(call, 7, "size", "->shapes(line) needs size:, how many points in a row make a line: ->shapes(line, size: 4).", 2);
                    var steps = new List<(long, long)> { (0, 1), (1, 0) };
                    if (rotated) steps.AddRange(new (long, long)[] { (1, 1), (1, -1) });
                    foreach (Spot start in ordered)
                        foreach ((long dr, long dc) in steps)
                        {
                            var line = Enumerable.Range(0, size).Select(i => (start.Row + i * dr, start.Column + i * dc)).ToList();
                            if (line.All(Has)) Keep(line);
                        }
                    break;
                }

                case "circle":
                {
                    int radius = WholeArgument(call, 8, "radius", "->shapes(circle) needs radius:, how far the ring is from its centre: ->shapes(circle, radius: 3).", 1);
                    string distance = call.Has(9, "distance") ? Values.ToStr(call.Arg(9, "distance")) : "straight";
                    var ring = new List<(long, long)>();
                    for (long dr = -radius; dr <= radius; dr++)
                        for (long dc = -radius; dc <= radius; dc++)
                        {
                            bool on = distance switch
                            {
                                "steps" => Math.Abs(dr) + Math.Abs(dc) == radius,
                                "moves" => Math.Max(Math.Abs(dr), Math.Abs(dc)) == radius,
                                _ => dr * dr + dc * dc == (long)radius * radius,
                            };
                            if (on) ring.Add((dr, dc));
                        }
                    if (ordered.Count == 0) break;
                    long top = ordered.Min(s => s.Row), bottom = ordered.Max(s => s.Row), left = ordered.Min(s => s.Column), right = ordered.Max(s => s.Column);
                    for (long row = top + radius; row <= bottom - radius; row++)
                        for (long column = left + radius; column <= right - radius; column++)
                        {
                            var points = ring.Select(o => (row + o.Item1, column + o.Item2)).ToList();
                            if (points.All(Has)) Keep(points);
                        }
                    break;
                }
            }
            }
            return found;
        }

        /// <summary>The shapes ->shapes() knows, most exact first: a square is also a rectangle, and is given as a square.</summary>
        private static readonly string[] ShapeKinds = { "square", "rectangle", "line", "circle" };

        /// <summary>A list's items, or the one value as a list of one.</summary>
        private static List<object> OneOrMany(object value) => Values.Unwrap(value) is List<object> many ? many.Select(Values.Unwrap).ToList() : new List<object> { Values.Unwrap(value) };

        /// <summary>One match: what kind of shape it is, and its points in reading order.</summary>
        private static Dictionary<string, object> Match(string kind, IEnumerable<object> points) =>
            new Dictionary<string, object>(StringComparer.Ordinal) { ["kind"] = kind, ["points"] = points.ToList() };

        /// <summary>One cell of a mask: where it sits (layer, row, column) and the character drawn there.</summary>
        private readonly record struct MaskCell(int Layer, int Row, int Column, string Symbol);

        /// <summary>
        /// ->shapes(Tree): every place in the input where each character of the mask's layout fits the cell under it. A
        /// character matches a cell holding the same character, unless the mask's symbols say otherwise; a character whose
        /// symbol is any isn't part of the shape. With rotated, the mask turned every way the input allows too. Each place
        /// is given once, as the cells it matched { row, column, value, symbol }, with layer in 3D. A regex layout reads
        /// cells along a row instead, and repeated stamps the mask over the whole input.
        /// </summary>
        private static List<object> MaskMatches(CallContext call, List<object> items, object masks, bool rotated, bool repeated, Blank blank)
        {
            Cells input = Cells.Of(call, items);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var found = new List<object>();
            List<object> each = OneOrMany(masks);
            if (each.Count == 0) throw call.Error(MaskContract.NoMasks, ErrorTypes.Argument);
            foreach (object mask in each) found.AddRange(MaskMatches(call, input, mask, rotated, repeated, blank, seen));
            return found;
        }

        private static List<object> MaskMatches(CallContext call, Cells input, object given, bool rotated, bool repeated, Blank blank, HashSet<string> seen)
        {
            object mask = Values.Unwrap(given);
            RecordType maskType = mask as RecordType ?? (mask as Record)?.Type;
            if (maskType is not { IsMask: true }) throw call.Error(MaskContract.NotAMask(Values.Describe(given)), ErrorTypes.Argument);
            string kind = maskType.Name;
            if (mask is RecordType type) mask = type.Construct(call.Interpreter, Array.Empty<object>(), new Dictionary<string, object>());
            if (mask is not Dictionary<string, object> fields || !fields.TryGetValue(MaskContract.Layout, out object layoutValue))
                throw call.Error(MaskContract.NotAMask(Values.Describe(given)), ErrorTypes.Argument);
            var symbols = new Dictionary<string, object>(StringComparer.Ordinal);
            if (fields.TryGetValue(MaskContract.Symbols, out object symbolsValue) && Values.Unwrap(symbolsValue) is not null)
            {
                if (Values.Unwrap(symbolsValue) is not Dictionary<string, object> written)
                    throw call.Error(MaskContract.SymbolsNotAMap(Values.Describe(symbolsValue)), ErrorTypes.Argument);
                foreach (var entry in written)
                {
                    // '.': null was renamed to any; the editor reports it too.
                    if (Values.Unwrap(entry.Value) is null) throw call.Error($"{kind}'s symbols: {MaskContract.NullIsAny}", ErrorTypes.Argument);
                    if (Values.Unwrap(entry.Value) is string text && text == MaskContract.Same) throw call.Error($"{kind}'s symbols: {MaskContract.SameQuoted}", ErrorTypes.Argument);
                    symbols[entry.Key] = entry.Value;
                }
            }
            if (Values.Unwrap(layoutValue) is RegexValue regexLayout)
            {
                if (symbols.Count > 0) throw call.Error($"{kind}: {MaskContract.RegexLayoutNoSymbols}", ErrorTypes.Argument);
                return RegexMaskMatches(call, input, kind, regexLayout, rotated, repeated, blank, seen);
            }
            if (Values.Unwrap(layoutValue) is not string) throw call.Error($"{kind}: {MaskContract.LayoutIsText}", ErrorTypes.Argument);
            List<List<string[]>> layers = KScript.Syntax.Text.MaskLayout.Layers(Values.ToStr(layoutValue));
            if (layers.Count == 0) throw call.Error(MaskContract.EmptyLayout, ErrorTypes.Argument);

            object MeaningOf(string symbol) => symbols.TryGetValue(symbol, out object meaning) ? meaning : symbol;

            // Every character of the layout; the shape is those whose symbol isn't any.
            var drawn = new List<MaskCell>();
            for (int l = 0; l < layers.Count; l++)
                for (int r = 0; r < layers[l].Count; r++)
                    for (int c = 0; c < layers[l][r].Length; c++)
                        drawn.Add(new MaskCell(l, r, c, layers[l][r][c]));
            List<MaskCell> shape = drawn.Where(c => !IsAny(MeaningOf(c.Symbol))).ToList();
            if (shape.Count == 0) throw call.Error(MaskContract.AllAny(kind), ErrorTypes.Argument);
            if (layers.Count > 1 && input.Dimensions < 3) throw call.Error(MaskContract.TooManyDimensions(kind, layers.Count, input.Dimensions), ErrorTypes.Argument);

            // Each way the mask turns: its shape, and (for repeated) the whole drawing, any cells included.
            var turns = new List<(List<MaskCell> Shape, List<MaskCell> Whole)>();
            var seenTurns = new HashSet<string>(StringComparer.Ordinal);
            foreach (Func<MaskCell, MaskCell> turn in Turns(rotated ? input.Dimensions : 0))
            {
                List<MaskCell> turned = Normalised(shape.Select(turn));
                if (seenTurns.Add(string.Join(";", turned.Select(c => $"{c.Layer},{c.Row},{c.Column},{c.Symbol}")))) turns.Add((turned, Normalised(drawn.Select(turn))));
            }
            if (input.Dimensions == 1 && turns.All(t => t.Whole.Any(c => c.Row > 0)))
                throw call.Error(MaskContract.TooManyDimensions(kind, layers.Count, 1, rows: layers.Max(l => l.Count)), ErrorTypes.Argument);

            bool Fits(string symbol, object value) => blank.Is(value) || SymbolMatches(call, MeaningOf(symbol), value);

            var found = new List<object>();
            if (repeated)
            {
                foreach ((_, List<MaskCell> whole) in turns)
                    if (Stamped(call, input, kind, whole, MeaningOf, Fits, blank) is Dictionary<string, object> match
                        && seen.Add("repeated:" + string.Join(";", whole.Select(c => $"{c.Layer},{c.Row},{c.Column},{c.Symbol}"))))
                        found.Add(match);
                return found;
            }

            foreach ((List<MaskCell> turn, _) in turns)
            {
                int depth = turn.Max(c => c.Layer), height = turn.Max(c => c.Row), across = turn.Max(c => c.Column);
                for (int layer = 0; layer + depth < input.Layers; layer++)
                    for (int top = 0; top + height < input.Rows(layer); top++)
                        for (int left = 0; left + across < input.Width(layer); left++)
                        {
                            var cells = new List<(MaskCell At, object Value)>();
                            bool fits = true;
                            foreach (MaskCell c in turn)
                            {
                                var at = new MaskCell(layer + c.Layer, top + c.Row, left + c.Column, c.Symbol);
                                if (!input.TryGet(at.Layer, at.Row, at.Column, out object value) || !Fits(c.Symbol, value))
                                {
                                    fits = false;
                                    break;
                                }
                                cells.Add((at, value));
                            }
                            if (!fits || SameValues(cells.Select(x => (x.At.Symbol, x.Value)), MeaningOf, blank) is not Dictionary<string, object> same) continue;
                            var ordered = cells.OrderBy(x => x.At.Layer).ThenBy(x => x.At.Row).ThenBy(x => x.At.Column).ToList();
                            if (!seen.Add(string.Join(";", ordered.Select(x => $"{x.At.Layer},{x.At.Row},{x.At.Column}")))) continue;
                            found.Add(Match(kind, ordered.Select(x => Point(input, x.At, blank.Is(x.Value) && same.TryGetValue(x.At.Symbol, out object known) ? known : x.Value))));
                        }
            }
            return found;
        }

        /// <summary>One point of a mask's match: { row, column, value, symbol }, with layer in 3D.</summary>
        private static object Point(Cells input, MaskCell at, object value)
        {
            var point = new Dictionary<string, object>(StringComparer.Ordinal);
            if (input.Dimensions == 3) point["layer"] = (double)at.Layer;
            point["row"] = (double)at.Row;
            point["column"] = (double)at.Column;
            point["value"] = value;
            point["symbol"] = at.Symbol;
            return point;
        }

        /// <summary>
        /// The value each same character holds in one match, or null when the cells don't agree: every cell drawn with a
        /// same character holds one value (blank cells fit it), and two same characters hold different values.
        /// </summary>
        private static Dictionary<string, object> SameValues(IEnumerable<(string Symbol, object Value)> cells, Func<string, object> meaningOf, Blank blank)
        {
            var held = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach ((string symbol, object value) in cells)
            {
                if (Values.Unwrap(meaningOf(symbol)) is not SameSymbol || blank.Is(value)) continue;
                if (held.TryGetValue(symbol, out object other)) { if (!Values.LooseEquals(other, value)) return null; }
                else held[symbol] = value;
            }
            var values = held.Values.ToList();
            for (int a = 0; a < values.Count; a++)
                for (int b = a + 1; b < values.Count; b++)
                    if (Values.LooseEquals(values[a], values[b])) return null;
            return held;
        }

        /// <summary>
        /// ->shapes(Checker, repeated): the drawing stamped from the top left again and again until it covers the input,
        /// the copies at the edges cut off. Every cell must fit its symbol and hold what the same cell of every other
        /// copy holds (blank cells fit, and are filled in from the copies that know). The match is the first copy, with
        /// copies, how many were stamped; null when it doesn't fit.
        /// </summary>
        private static Dictionary<string, object> Stamped(CallContext call, Cells input, string kind, List<MaskCell> whole,
            Func<string, object> meaningOf, Func<string, object, bool> fits, Blank blank)
        {
            int depth = whole.Max(c => c.Layer) + 1, height = whole.Max(c => c.Row) + 1, across = whole.Max(c => c.Column) + 1;
            var at = whole.ToDictionary(c => (c.Layer, c.Row, c.Column));
            var known = new Dictionary<(int, int, int), object>();
            bool any = false;
            for (int layer = 0; layer < input.Layers; layer++)
                for (int row = 0; row < input.Rows(layer); row++)
                    for (int column = 0; column < input.Width(layer); column++)
                    {
                        if (!input.TryGet(layer, row, column, out object value)) continue;
                        var place = (layer % depth, row % height, column % across);
                        // A gap in a drawing that isn't square, or an any cell: not part of the shape.
                        if (!at.TryGetValue(place, out MaskCell cell) || IsAny(meaningOf(cell.Symbol))) continue;
                        if (!fits(cell.Symbol, value)) return null;
                        any = true;
                        if (blank.Is(value)) continue;
                        if (known.TryGetValue(place, out object first)) { if (!Values.LooseEquals(first, value)) return null; }
                        else known[place] = value;
                    }
            if (!any) return null;
            var firstCopy = new List<(MaskCell At, object Value)>();
            foreach (MaskCell cell in whole)
            {
                if (IsAny(meaningOf(cell.Symbol)) || !input.TryGet(cell.Layer, cell.Row, cell.Column, out object value)) continue;
                firstCopy.Add((cell, known.TryGetValue((cell.Layer, cell.Row, cell.Column), out object filled) ? filled : value));
            }
            if (SameValues(firstCopy.Select(x => (x.At.Symbol, x.Value)), meaningOf, blank) == null) return null;
            int copies = Copies(input.Layers, depth) * Copies(Enumerable.Range(0, input.Layers).Select(input.Rows).DefaultIfEmpty(0).Max(), height)
                * Copies(Enumerable.Range(0, input.Layers).Select(input.Width).DefaultIfEmpty(0).Max(), across);
            Dictionary<string, object> match = Match(kind, firstCopy.Select(x => Point(input, x.At, x.Value)));
            match["copies"] = (double)copies;
            return match;
        }

        private static int Copies(int length, int size) => Math.Max(1, (length + size - 1) / size);

        /// <summary>
        /// A mask whose layout is a regex: it reads the cells along each row (with rotated, back to front and down and up
        /// the columns too), each cell as its text, and each match that starts and ends between cells is a match. A
        /// named group (?&lt;name&gt;...) names the cells it covers in each point's symbol. With repeated (one row only),
        /// every size from 1 up whose cutter, filled in from all its copies, the regex fits whole.
        /// </summary>
        private static List<object> RegexMaskMatches(CallContext call, Cells input, string kind, RegexValue layout, bool rotated, bool repeated, Blank blank, HashSet<string> seen)
        {
            System.Text.RegularExpressions.Regex regex = blank.Given ? BlankRegex.Rewrite(layout.Regex) : layout.Regex;
            List<List<(int Layer, int Row, int Column, object Value)>> lines = input.Lines(rotated);
            var found = new List<object>();
            if (repeated)
            {
                List<List<(int Layer, int Row, int Column, object Value)>> rows = input.Lines(false).Where(l => l.Count > 0).ToList();
                if (rows.Count > 1) throw call.Error(MaskContract.RepeatedRegexOneRow, ErrorTypes.Argument);
                if (rotated) rows.AddRange(rows.Select(r => Enumerable.Reverse(r).ToList()).ToList());
                var whole = new System.Text.RegularExpressions.Regex(@"\A(?:" + regex + @")\z", regex.Options);
                foreach (var row in rows)
                    if (ShortestCutter(input, kind, whole, row, blank) is Dictionary<string, object> match
                        && seen.Add("repeated:" + string.Join(";", ((List<object>)match["points"]).Select(p => Values.ToStr(p)))))
                        found.Add(match);
                return found;
            }
            foreach (var line in lines)
                foreach (var points in RegexPoints(input, regex, line, blank))
                {
                    var ordered = points.OrderBy(p => p.Layer).ThenBy(p => p.Row).ThenBy(p => p.Column).ToList();
                    if (!seen.Add(string.Join(";", ordered.Select(p => $"{p.Layer},{p.Row},{p.Column}")))) continue;
                    found.Add(Match(kind, ordered.Select(p => Point(input, new MaskCell(p.Layer, p.Row, p.Column, p.Symbol), p.Value))));
                }
            return found;
        }

        /// <summary>
        /// The shortest cutter that, stamped again and again along <paramref name="row"/>, makes it: every cell holds what
        /// the cell one cutter back holds (blanks fit, and are filled in from the copies that know), and the filled-in
        /// cutter fits the regex whole. Each size stops at its first clash, so it costs little more than one pass.
        /// </summary>
        private static Dictionary<string, object> ShortestCutter(Cells input, string kind, System.Text.RegularExpressions.Regex whole,
            List<(int Layer, int Row, int Column, object Value)> row, Blank blank)
        {
            int n = row.Count;
            var text = new string[n];
            var isBlank = new bool[n];
            for (int i = 0; i < n; i++)
            {
                isBlank[i] = blank.Is(row[i].Value);
                text[i] = isBlank[i] ? null : Values.ToStr(row[i].Value);
            }
            var known = new string[n];
            for (int size = 1; size <= n; size++)
            {
                Array.Clear(known, 0, size);
                bool agree = true;
                for (int i = 0, at = 0; i < n; i++, at = at + 1 == size ? 0 : at + 1)
                {
                    if (isBlank[i]) continue;
                    if (known[at] == null) known[at] = text[i];
                    else if (!string.Equals(known[at], text[i], StringComparison.Ordinal)) { agree = false; break; }
                }
                if (!agree) continue;
                var cutter = new List<(int Layer, int Row, int Column, object Value)>(size);
                for (int i = 0; i < size; i++)
                    cutter.Add((row[i].Layer, row[i].Row, row[i].Column, known[i] != null && isBlank[i] ? FilledFrom(row, i, size, known[i]) : row[i].Value));
                if (RegexPoints(input, whole, cutter, blank).FirstOrDefault() is not { } points) continue;
                Dictionary<string, object> match = Match(kind, points.Select(p => Point(input, new MaskCell(p.Layer, p.Row, p.Column, p.Symbol), p.Value)));
                match["copies"] = (double)Copies(n, size);
                return match;
            }
            return null;
        }

        /// <summary>The value a blank cell takes from the copy that knows it: that copy's own value, so its type is kept.</summary>
        private static object FilledFrom(List<(int Layer, int Row, int Column, object Value)> row, int index, int size, string text)
        {
            for (int i = index + size; i < row.Count; i += size)
                if (Values.ToStr(row[i].Value) == text) return row[i].Value;
            return text;
        }

        /// <summary>
        /// Each match of <paramref name="regex"/> along one line of cells that starts and ends between cells, as its
        /// cells with the innermost named group each falls in (null when none). Blank cells are read as a placeholder
        /// that <see cref="BlankRegex"/> lets every single-cell part of the regex accept.
        /// </summary>
        private static IEnumerable<List<(int Layer, int Row, int Column, object Value, string Symbol)>> RegexPoints(Cells input,
            System.Text.RegularExpressions.Regex regex, List<(int Layer, int Row, int Column, object Value)> line, Blank blank)
        {
            var text = new System.Text.StringBuilder();
            var starts = new List<int>();
            foreach (var cell in line)
            {
                starts.Add(text.Length);
                text.Append(blank.Is(cell.Value) ? BlankRegex.Placeholder.ToString() : Values.ToStr(cell.Value));
            }
            starts.Add(text.Length);
            string[] names = regex.GetGroupNames().Where(n => !int.TryParse(n, out _)).ToArray();
            foreach (System.Text.RegularExpressions.Match m in regex.Matches(text.ToString()))
            {
                int first = starts.IndexOf(m.Index), last = starts.IndexOf(m.Index + m.Length);
                if (m.Length == 0 || first < 0 || last < 0) continue;
                var points = new List<(int, int, int, object, string)>();
                for (int i = first; i < last; i++)
                {
                    string symbol = null;
                    int narrowest = int.MaxValue;
                    foreach (string name in names)
                        foreach (System.Text.RegularExpressions.Capture capture in m.Groups[name].Captures)
                            if (capture.Index <= starts[i] && capture.Index + capture.Length >= starts[i + 1] && capture.Length < narrowest)
                                (symbol, narrowest) = (name, capture.Length);
                    points.Add((line[i].Layer, line[i].Row, line[i].Column, line[i].Value, symbol));
                }
                yield return points;
            }
        }

        /// <summary>A symbol's any: the cell isn't part of the shape.</summary>
        private static bool IsAny(object meaning) => Values.Unwrap(meaning) is AnySymbol;

        /// <summary>The cells moved so the smallest layer, row and column are 0.</summary>
        private static List<MaskCell> Normalised(IEnumerable<MaskCell> cells)
        {
            var list = cells.ToList();
            int l = list.Min(c => c.Layer), r = list.Min(c => c.Row), col = list.Min(c => c.Column);
            return list.Select(c => new MaskCell(c.Layer - l, c.Row - r, c.Column - col, c.Symbol))
                .OrderBy(c => c.Layer).ThenBy(c => c.Row).ThenBy(c => c.Column).ToList();
        }

        /// <summary>
        /// The ways a mask can be turned in an input of <paramref name="dimensions"/> (0 for no turning): back to front in
        /// a row, the four quarter turns in a grid (a one-line mask then runs down the columns too), and all 24 ways round in 3D.
        /// </summary>
        private static IEnumerable<Func<MaskCell, MaskCell>> Turns(int dimensions)
        {
            yield return c => c;
            if (dimensions == 1) yield return c => new MaskCell(c.Layer, c.Row, -c.Column, c.Symbol);
            if (dimensions == 2)
            {
                yield return c => new MaskCell(c.Layer, c.Column, -c.Row, c.Symbol);
                yield return c => new MaskCell(c.Layer, -c.Row, -c.Column, c.Symbol);
                yield return c => new MaskCell(c.Layer, -c.Column, c.Row, c.Symbol);
            }
            if (dimensions != 3) yield break;
            // Every way to point the three axes, keeping the turn a turn (not a mirror image): 24.
            int[][] orders = { new[] { 0, 1, 2 }, new[] { 1, 2, 0 }, new[] { 2, 0, 1 }, new[] { 0, 2, 1 }, new[] { 2, 1, 0 }, new[] { 1, 0, 2 } };
            for (int o = 0; o < orders.Length; o++)
                for (int signs = 0; signs < 8; signs++)
                {
                    int flips = (signs & 1) + ((signs >> 1) & 1) + ((signs >> 2) & 1);
                    // An even order (the first three) keeps its handedness with an even number of flips; an odd one needs an odd number.
                    if ((o < 3) != (flips % 2 == 0)) continue;
                    if (o == 0 && signs == 0) continue;
                    int[] order = orders[o];
                    int s = signs;
                    yield return c =>
                    {
                        int[] axes = { c.Layer, c.Row, c.Column };
                        int Axis(int i) => ((s >> i) & 1) == 1 ? -axes[order[i]] : axes[order[i]];
                        return new MaskCell(Axis(0), Axis(1), Axis(2), c.Symbol);
                    };
                }
        }

        /// <summary>
        /// What ->shapes() looks through, as layers of rows of cells: a list of values is one row, a grid one layer, a
        /// 3D list its layers. Rows may differ in length.
        /// </summary>
        private sealed class Cells
        {
            private readonly List<List<List<object>>> layers;

            private Cells(List<List<List<object>>> layers, int dimensions)
            {
                this.layers = layers;
                Dimensions = dimensions;
            }

            public int Dimensions { get; }
            public int Layers => layers.Count;
            public int Rows(int layer) => layers[layer].Count;
            public int Width(int layer) => layers[layer].Select(r => r.Count).DefaultIfEmpty(0).Max();

            public bool TryGet(int layer, int row, int column, out object value)
            {
                value = null;
                if (layer < 0 || layer >= layers.Count || row < 0 || row >= layers[layer].Count || column < 0 || column >= layers[layer][row].Count) return false;
                value = layers[layer][row][column];
                return true;
            }

            /// <summary>
            /// The rows of every layer as lines of cells, with where each cell is. With <paramref name="turned"/>, each
            /// row back to front as well, and in a grid or 3D the columns top to bottom and bottom to top.
            /// </summary>
            public List<List<(int Layer, int Row, int Column, object Value)>> Lines(bool turned)
            {
                var lines = new List<List<(int, int, int, object)>>();
                for (int layer = 0; layer < Layers; layer++)
                {
                    var rows = new List<List<(int, int, int, object)>>();
                    for (int row = 0; row < Rows(layer); row++)
                        rows.Add(layers[layer][row].Select((value, column) => (layer, row, column, value)).ToList());
                    lines.AddRange(rows);
                    if (!turned) continue;
                    lines.AddRange(rows.Select(r => Enumerable.Reverse(r).ToList()));
                    if (Dimensions == 1) continue;
                    for (int column = 0; column < Width(layer); column++)
                    {
                        var down = new List<(int, int, int, object)>();
                        for (int row = 0; row < Rows(layer); row++)
                            if (TryGet(layer, row, column, out object value)) down.Add((layer, row, column, value));
                            else if (down.Count > 0) break;
                        lines.Add(down);
                        lines.Add(Enumerable.Reverse(down).ToList());
                    }
                }
                return lines;
            }

            public static Cells Of(CallContext call, List<object> items)
            {
                List<object> List(object value) => Values.Unwrap(value) as List<object>;
                if (items.Count == 0 || List(items[0]) == null)
                {
                    if (items.Any(i => List(i) != null)) throw Mixed(call);
                    return new Cells(new() { new() { items.Select(Values.Unwrap).ToList() } }, 1);
                }
                List<object> firstRow = List(items[0]);
                bool cube = firstRow.Count > 0 && List(firstRow[0]) != null;
                var layers = new List<List<List<object>>>();
                foreach (object item in items)
                {
                    List<object> rows = List(item) ?? throw Mixed(call);
                    if (!cube)
                    {
                        if (rows.Any(c => List(c) != null)) throw Mixed(call);
                        continue;
                    }
                    layers.Add(rows.Select(r => (List(r) ?? throw Mixed(call)).Select(Values.Unwrap).ToList()).ToList());
                }
                if (!cube) layers.Add(items.Select(r => List(r).Select(Values.Unwrap).ToList()).ToList());
                return new Cells(layers, cube ? 3 : 2);
            }

            private static KScriptException Mixed(CallContext call) => call.Error(MaskContract.MixedInput, ErrorTypes.Argument);
        }

        /// <summary>A cell fits a symbol that is a value equal to it, a regex it matches, or a fn(cell) that is true for it.</summary>
        private static bool SymbolMatches(CallContext call, object meaning, object cell) => Values.Unwrap(meaning) switch
        {
            AnySymbol => true,
            SameSymbol same => same.Narrowed == null || SymbolMatches(call, same.Narrowed, cell),
            RegexValue regex => regex.Regex.IsMatch(Values.ToStr(cell)),
            ICallable check => Values.Truthy(call.Call(check, cell)),
            object value => Values.LooseEquals(cell, value),
        };

        /// <summary>The points of a list { row, column }, or the cells of a grid that hold of: (a value or a regex) as { row, column, value }.</summary>
        private static List<Spot> SpotsOf(CallContext call, List<object> items, object of, bool hasOf, Blank blank)
        {
            var spots = new List<Spot>();
            bool grid = items.Count > 0 && Values.Unwrap(items[0]) is List<object>;
            if (grid && !hasOf)
                throw call.Error("Say which cells of the grid make the shape: ->shapes(square, of: '#').", ErrorTypes.Argument);
            if (!grid && blank.Given)
                throw call.Error("blank: picks cells of a grid, and this is a list of points: leave blank: out, or call ->shapes() on the grid.", ErrorTypes.Argument);
            if (!grid && hasOf)
                throw call.Error("of: picks the cells of a grid, and this is a list of points, so every point counts: leave of: out, or call ->shapes() on the grid.", ErrorTypes.Argument);
            for (int i = 0; i < items.Count; i++)
            {
                object item = Values.Unwrap(items[i]);
                if (grid)
                {
                    var cells = item as List<object>
                        ?? throw call.Error($"->shapes() needs a grid (a list of lists) or a list of points, but item {i} is {Values.Describe(items[i])}.", ErrorTypes.Argument);
                    for (int column = 0; column < cells.Count; column++)
                    {
                        if (!blank.Is(cells[column]) && !SymbolMatches(call, of, cells[column])) continue;
                        spots.Add(new Spot(i, column, new Dictionary<string, object>(StringComparer.Ordinal) { ["row"] = (double)i, ["column"] = (double)column, ["value"] = cells[column] }));
                    }
                    continue;
                }
                if (item is not Dictionary<string, object> point || !point.TryGetValue("row", out object row) || !point.TryGetValue("column", out object column2))
                    throw call.Error($"->shapes() needs points with a row and a column, such as ->positions_of('#') gives, but item {i} is {Values.Describe(items[i])}.", ErrorTypes.Argument);
                double r = Values.ToNumber(row, "A row"), col = Values.ToNumber(column2, "A column");
                if (r != Math.Floor(r) || col != Math.Floor(col))
                    throw call.Error($"->shapes() needs whole-number rows and columns, but item {i} is at row {Values.ToStr(row)}, column {Values.ToStr(column2)}.", ErrorTypes.Argument);
                spots.Add(new Spot((long)r, (long)col, items[i]));
            }
            return spots;
        }

        /// <summary>blank: on ->shapes(): the input cells that fit anything (a value, a regex or a fn(cell)); none when it isn't given.</summary>
        private sealed class Blank
        {
            private readonly CallContext call;
            private readonly object what;

            public Blank(CallContext call, object what)
            {
                this.call = call;
                this.what = Values.Unwrap(what);
                if (this.what is AnySymbol or SameSymbol) throw call.Error("blank: is the value, regex or fn(cell) that names the cells that fit anything: blank: '?'.", ErrorTypes.Argument);
            }

            public bool Given => what != null;

            public bool Is(object cell) => what != null && SymbolMatches(call, what, cell);
        }

        private static void NoArgument(CallContext call, string shape, params (int Index, string Name)[] arguments)
        {
            foreach ((int index, string name) in arguments)
                if (call.Has(index, name) && call.Arg(index, name) != null)
                    throw call.Error(shape == "mask" ? $"{name}: doesn't apply to a mask: its symbols say which cells it matches." : $"{name}: doesn't apply to a {shape}. size: is for a line, and radius: and distance: for a circle.", ErrorTypes.Argument);
        }

        private static int WholeArgument(CallContext call, int index, string name, string missing, int least)
        {
            if (!call.Has(index, name) || call.Arg(index, name) == null) throw call.Error(missing, ErrorTypes.Argument);
            double value = Values.ToNumber(call.Arg(index, name), name + ":");
            if (value != Math.Floor(value) || value < least || value > 10_000)
                throw call.Error($"{name}: is a whole number from {least}, not {Values.ToStr(call.Arg(index, name))}.", ErrorTypes.Argument);
            return (int)value;
        }
    }
}

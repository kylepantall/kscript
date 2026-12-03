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
            const string signature = "mask?: any, square?: bool, rectangle?: bool, line?: bool, circle?: bool, of?: any, rotated?: bool, size?: number, radius?: number, distance?: straight|steps|moves";
            const string help = "Every place a mask fits (->shapes(Tree), or ->shapes([Block, Ell]) for several), and every square, rectangle, line or circle "
                + "(name one or several: ->shapes(square, circle, of: '#')) made by the cells that hold of: (a value, or a regex). "
                + "It looks through text (each line a row, each character a cell, a blank line between layers), a list of values (one row), a grid ($grid[row][column]) "
                + "or a 3D list ($cube[layer][row][column]); the built-in shapes also take a list of points { row, column }. "
                + "A mask is a type that extends Mask: its layout is a picture, one character a cell, and each character matches a cell holding the same character, unless its symbols say otherwise "
                + "(a value, a regex, a fn(cell), or any for a cell that isn't part of the shape). "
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
            var found = new List<object>();
            if (masks != null)
            {
                if (kinds.Count == 0) NoArgument(call, "mask", (5, "of"), (7, "size"), (8, "radius"), (9, "distance"));
                found.AddRange(MaskMatches(call, items, masks, rotated));
                if (kinds.Count == 0) return found;
            }
            // ShapeKinds has the most exact first, so a square is a square, not also a rectangle.
            if (!kinds.Contains("line")) NoArgument(call, string.Join(" or ", kinds), (7, "size"));
            if (!kinds.Contains("circle")) NoArgument(call, string.Join(" or ", kinds), (8, "radius"), (9, "distance"));
            if (rotated && kinds.All(k => k == "circle") && masks == null)
                throw call.Error("A circle looks the same turned, so rotated adds nothing: use ->shapes(circle, radius: ...).", ErrorTypes.Argument);
            List<Spot> spots = SpotsOf(call, items, call.Has(5, "of") ? call.Arg(5, "of") : null, call.Has(5, "of"));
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
        /// is given once, as the cells it matched { row, column, value, symbol }, with layer in 3D.
        /// </summary>
        private static List<object> MaskMatches(CallContext call, List<object> items, object masks, bool rotated)
        {
            Cells input = Cells.Of(call, items);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var found = new List<object>();
            List<object> each = OneOrMany(masks);
            if (each.Count == 0) throw call.Error(MaskContract.NoMasks, ErrorTypes.Argument);
            foreach (object mask in each) found.AddRange(MaskMatches(call, input, mask, rotated, seen));
            return found;
        }

        private static List<object> MaskMatches(CallContext call, Cells input, object given, bool rotated, HashSet<string> seen)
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
                    symbols[entry.Key] = entry.Value;
                }
            }
            List<List<string[]>> layers = KScript.Syntax.Text.MaskLayout.Layers(Values.ToStr(layoutValue));
            if (layers.Count == 0) throw call.Error(MaskContract.EmptyLayout, ErrorTypes.Argument);

            // The cells that are part of the shape: every character but those whose symbol is any.
            var shape = new List<MaskCell>();
            for (int l = 0; l < layers.Count; l++)
                for (int r = 0; r < layers[l].Count; r++)
                    for (int c = 0; c < layers[l][r].Length; c++)
                    {
                        string symbol = layers[l][r][c];
                        if (!(symbols.TryGetValue(symbol, out object meaning) && IsAny(meaning))) shape.Add(new MaskCell(l, r, c, symbol));
                    }
            if (shape.Count == 0) throw call.Error(MaskContract.AllAny(kind), ErrorTypes.Argument);
            if (layers.Count > 1 && input.Dimensions < 3) throw call.Error(MaskContract.TooManyDimensions(kind, layers.Count, input.Dimensions), ErrorTypes.Argument);

            var turns = new List<List<MaskCell>>();
            var seenTurns = new HashSet<string>(StringComparer.Ordinal);
            foreach (Func<MaskCell, MaskCell> turn in Turns(rotated ? input.Dimensions : 0))
            {
                List<MaskCell> turned = Normalised(shape.Select(turn));
                if (seenTurns.Add(string.Join(";", turned.Select(c => $"{c.Layer},{c.Row},{c.Column},{c.Symbol}")))) turns.Add(turned);
            }
            if (input.Dimensions == 1 && turns.All(t => t.Any(c => c.Row > 0)))
                throw call.Error(MaskContract.TooManyDimensions(kind, layers.Count, 1, rows: layers.Max(l => l.Count)), ErrorTypes.Argument);

            var found = new List<object>();
            foreach (List<MaskCell> turn in turns)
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
                                if (!input.TryGet(at.Layer, at.Row, at.Column, out object value)
                                    || !SymbolMatches(call, symbols.TryGetValue(c.Symbol, out object meaning) ? meaning : c.Symbol, value))
                                {
                                    fits = false;
                                    break;
                                }
                                cells.Add((at, value));
                            }
                            if (!fits) continue;
                            var ordered = cells.OrderBy(x => x.At.Layer).ThenBy(x => x.At.Row).ThenBy(x => x.At.Column).ToList();
                            if (!seen.Add(string.Join(";", ordered.Select(x => $"{x.At.Layer},{x.At.Row},{x.At.Column}")))) continue;
                            found.Add(Match(kind, ordered.Select(x =>
                            {
                                var point = new Dictionary<string, object>(StringComparer.Ordinal);
                                if (input.Dimensions == 3) point["layer"] = (double)x.At.Layer;
                                point["row"] = (double)x.At.Row;
                                point["column"] = (double)x.At.Column;
                                point["value"] = x.Value;
                                point["symbol"] = x.At.Symbol;
                                return (object)point;
                            })));
                        }
            }
            return found;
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
            RegexValue regex => regex.Regex.IsMatch(Values.ToStr(cell)),
            ICallable check => Values.Truthy(call.Call(check, cell)),
            object value => Values.LooseEquals(cell, value),
        };

        /// <summary>The points of a list { row, column }, or the cells of a grid that hold of: (a value or a regex) as { row, column, value }.</summary>
        private static List<Spot> SpotsOf(CallContext call, List<object> items, object of, bool hasOf)
        {
            var spots = new List<Spot>();
            bool grid = items.Count > 0 && Values.Unwrap(items[0]) is List<object>;
            if (grid && !hasOf)
                throw call.Error("Say which cells of the grid make the shape: ->shapes(square, of: '#').", ErrorTypes.Argument);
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
                        if (!CellMatches(cells[column], of)) continue;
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

        /// <summary>A cell matches of: when it is equal to it, or when of: is a regex the cell's text matches.</summary>
        private static bool CellMatches(object cell, object of) =>
            Values.Unwrap(of) is RegexValue regex ? regex.Regex.IsMatch(Values.ToStr(cell)) : Values.LooseEquals(cell, of);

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

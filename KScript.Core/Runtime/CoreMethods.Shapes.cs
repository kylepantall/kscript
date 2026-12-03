using KScript.Metadata;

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
            p.Method(KType.List, "shapes", "square?: bool, rectangle?: bool, line?: bool, circle?: bool, like?: any, of?: any, rotated?: bool, size?: number, radius?: number, distance?: straight|steps|moves",
                "Every square, rectangle, line or circle (name one or several: ->shapes(square, circle, of: '#')) made by the points of a list { row, column }, or by the cells of a grid that hold of: (a value, or a regex). "
                + "Each match comes once, as its points in reading order; from a grid, each point is a cell { row, column, value }. Other points may sit inside a shape. "
                + "Without rotated, shapes stand level: squares and rectangles with level sides, lines across and down. With rotated, they may lean: a square can be a diamond, and a line can run diagonally. "
                + "A line needs size: (how many points), and a circle radius: and distance: straight (as the crow flies, the default), steps (across and down, a diamond on a grid) or moves (diagonals too, a square ring). "
                + "Each match is { kind, points }, and a match is given once even when it fits several kinds: a square is a square, not also a rectangle. "
                + "like: takes a mask, or a list of them, any type with a layout (a text block) and symbols (what each character of the layout means: a value, a regex, a fn(cell), or null for anything), and finds every place in a grid it fits; with rotated, turned too.",
                KType.List, (t, c) => FindShapes(c, L(t)));
        }

        private static List<object> FindShapes(CallContext call, List<object> items)
        {
            List<string> kinds = ShapeKinds.Where((kind, i) => Values.Truthy(call.Arg(i, kind))).ToList();
            bool hasLike = call.Has(4, "like") && call.Arg(4, "like") != null;
            if (kinds.Count > 0 == hasLike)
                throw call.Error(hasLike ? "->shapes() takes shapes or like:, not both: ->shapes(square, of: '#') or ->shapes(like: Cross)."
                    : "->shapes() needs a shape (square, rectangle, line or circle; name several to find them all), or like: and a mask: ->shapes(square, of: '#') or ->shapes(like: Cross).", ErrorTypes.Argument);
            bool rotated = Values.Truthy(call.Arg(6, "rotated"));
            if (hasLike)
            {
                NoArgument(call, "mask", (5, "of"), (7, "size"), (8, "radius"), (9, "distance"));
                return MaskMatches(call, items, call.Arg(4, "like"), rotated);
            }
            // ShapeKinds has the most exact first, so a square is a square, not also a rectangle.
            if (!kinds.Contains("line")) NoArgument(call, string.Join(" or ", kinds), (7, "size"));
            if (!kinds.Contains("circle")) NoArgument(call, string.Join(" or ", kinds), (8, "radius"), (9, "distance"));
            if (rotated && kinds.All(k => k == "circle"))
                throw call.Error("A circle looks the same turned, so rotated adds nothing: use ->shapes(circle, radius: ...).", ErrorTypes.Argument);
            List<Spot> spots = SpotsOf(call, items, call.Has(5, "of") ? call.Arg(5, "of") : null, call.Has(5, "of"));
            var at = new Dictionary<(long, long), Spot>();
            foreach (Spot spot in spots) at.TryAdd((spot.Row, spot.Column), spot);
            var ordered = at.Values.OrderBy(s => s.Row).ThenBy(s => s.Column).ToList();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var found = new List<object>();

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

        /// <summary>
        /// ->shapes(like: mask): every place in a grid where each character of the mask's layout fits the cell under it,
        /// by what the mask's symbols say the character means. With rotated, the layout turned a quarter, a half and three
        /// quarters too. Each place is given once, as the cells it matched { row, column, value, symbol }.
        /// </summary>
        private static List<object> MaskMatches(CallContext call, List<object> items, object like, bool rotated)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var found = new List<object>();
            foreach (object mask in OneOrMany(like)) found.AddRange(MaskMatches(call, items, mask, rotated, seen));
            return found;
        }

        private static List<object> MaskMatches(CallContext call, List<object> items, object like, bool rotated, HashSet<string> seen)
        {
            object mask = Values.Unwrap(like);
            string kind = mask is RecordType named ? named.Name : mask is Record record ? record.Type.Name : "mask";
            if (mask is RecordType type) mask = type.Construct(call.Interpreter, Array.Empty<object>(), new Dictionary<string, object>());
            if (mask is not Dictionary<string, object> fields || !fields.TryGetValue("layout", out object layoutValue) || !fields.TryGetValue("symbols", out object symbolsValue))
                throw call.Error($"like: takes a mask: a type with a layout (a text block) and symbols (what each character means), not {Values.Describe(like)}.", ErrorTypes.Argument);
            if (Values.Unwrap(symbolsValue) is not Dictionary<string, object> symbols)
                throw call.Error($"A mask's symbols is a map from each character of its layout to what it matches, not {Values.Describe(symbolsValue)}.", ErrorTypes.Argument);
            List<string[]> layout = Values.ToStr(layoutValue).Replace("\r\n", "\n").Trim('\n').Split('\n').Select(line => Characters(line).ToArray()).ToList();
            foreach (string symbol in layout.SelectMany(line => line).Distinct())
                if (!symbols.ContainsKey(symbol))
                    throw call.Error($"The mask's layout has '{symbol}', but its symbols don't say what it matches. Add it to symbols, such as '{symbol}': null for anything.", ErrorTypes.Argument);
            var rows = items.Select((r, i) => Values.Unwrap(r) as List<object>
                ?? throw call.Error($"->shapes(like:) looks through a grid (a list of lists), but item {i} is {Values.Describe(r)}.", ErrorTypes.Argument)).ToList();

            var turns = new List<List<string[]>> { layout };
            if (rotated)
                for (int i = 0; i < 3; i++) turns.Add(Turn(turns[^1]));
            var seenLayouts = new HashSet<string>(StringComparer.Ordinal);
            var found = new List<object>();
            int width = rows.Select(r => r.Count).DefaultIfEmpty(0).Max();
            foreach (List<string[]> turn in turns)
            {
                if (!seenLayouts.Add(string.Join("\n", turn.Select(line => string.Concat(line))))) continue;
                // The characters that match something: the others (null) match anything, even past the edge.
                var places = new List<(int Row, int Column, string Symbol)>();
                for (int r = 0; r < turn.Count; r++)
                    for (int col = 0; col < turn[r].Length; col++)
                        if (symbols.TryGetValue(turn[r][col], out object meaning) && Values.Unwrap(meaning) != null) places.Add((r, col, turn[r][col]));
                if (places.Count == 0) continue;
                int height = turn.Count, across = turn.Max(line => line.Length);
                for (int top = -height + 1; top < rows.Count; top++)
                {
                    for (int left = -across + 1; left < width; left++)
                    {
                        var cells = new List<(int Row, int Column, object Value, string Symbol)>();
                        bool fits = true;
                        foreach ((int r, int col, string symbol) in places)
                        {
                            int row = top + r, column = left + col;
                            if (row < 0 || row >= rows.Count || column < 0 || column >= rows[row].Count || !SymbolMatches(call, symbols[symbol], rows[row][column]))
                            {
                                fits = false;
                                break;
                            }
                            cells.Add((row, column, rows[row][column], symbol));
                        }
                        if (!fits) continue;
                        var ordered = cells.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column).ToList();
                        if (!seen.Add(string.Join(";", ordered.Select(cell => $"{cell.Row},{cell.Column}")))) continue;
                        found.Add(Match(kind, ordered.Select(cell => (object)new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            ["row"] = (double)cell.Row, ["column"] = (double)cell.Column, ["value"] = cell.Value, ["symbol"] = cell.Symbol,
                        })));
                    }
                }
            }
            return found;
        }

        /// <summary>A layout turned a quarter clockwise: its first column, read upwards, becomes its first line. Past the end of a short line is \\0, which matches anything.</summary>
        private static List<string[]> Turn(List<string[]> layout)
        {
            int height = layout.Count, width = layout.Max(line => line.Length);
            return Enumerable.Range(0, width).Select(col => Enumerable.Range(0, height).Select(r => layout[height - 1 - r])
                .Select(line => col < line.Length ? line[col] : "\0").ToArray()).ToList();
        }

        /// <summary>A cell fits a symbol that is a value equal to it, a regex it matches, or a fn(cell) that is true for it.</summary>
        private static bool SymbolMatches(CallContext call, object meaning, object cell) => Values.Unwrap(meaning) switch
        {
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

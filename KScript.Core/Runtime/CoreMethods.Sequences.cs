using System.Globalization;
using System.Text.RegularExpressions;

using KScript.Metadata;

namespace KScript.Runtime
{
    public sealed partial class CorePackage
    {
        /// <summary>The most lists ->combinations() and ->permutations() will build, so a slip like permutations of 20 items stops with an error instead of running out of memory.</summary>
        private const long MaxArrangements = 1_000_000;

        /// <summary>A number written in text, with an optional decimal part. A minus makes it negative unless a letter or digit comes right before it, so a range like 1-3 reads as 1 and 3, and x=-3 as -3.</summary>
        private static readonly Regex NumberInText = new Regex(@"(?:(?<![\p{L}\p{Nd}_])-)?\d+(?:\.\d+)?", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        private static readonly Regex BlankLines = new Regex(@"\n[ \t]*\n(?:[ \t]*\n)*", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        private static IEnumerable<object> NumbersIn(string text) =>
            NumberInText.Matches(text).Select(m => WholeNumbers.TryParseBig(m.Value, out object big) ? big : double.Parse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture));

        private static IEnumerable<object> NumbersIn(List<object> items)
        {
            foreach (object item in items)
            {
                switch (Values.Unwrap(item))
                {
                    case double or System.Numerics.BigInteger:
                        yield return Values.Unwrap(item);
                        break;
                    case string text:
                        foreach (object number in NumbersIn(text)) yield return number;
                        break;
                    case List<object> inner:
                        foreach (object number in NumbersIn(inner)) yield return number;
                        break;
                }
            }
        }

        /// <summary>Methods for reading structured text and working through sequences: numbers, blocks and grids in text; products, combinations, running totals, reading the rows and columns of a list of lists, and rotating lists; and a modulo that never goes negative.</summary>
        private static void RegisterSequenceMethods(PackageBuilder p)
        {
            string s = KType.String, l = KType.List, n = KType.Number;

            p.Method(s, "numbers", "", "Every number in the text, in order, as numbers: 'x=-3, y=12'->numbers() is [-3, 12]. A minus makes a number negative unless a letter or digit comes right before it, so '1-3'->numbers() is [1, 3].", "number[]", (t, c) =>
                NumbersIn(S(t)).ToList());
            p.Method(l, "numbers", "", "Every number in the list, in order: numbers stay as they are, text gives the numbers in it, and lists inside are read too, so ['-3 4', 5]->numbers() is [-3, 4, 5]. Other items are skipped.", "number[]", (t, c) =>
                NumbersIn(L(t)).ToList());
            p.Method(s, "blocks", "", "The parts of the text between blank lines, each trimmed of the line breaks around it: 'a\\nb\\n\\nc'->blocks() is ['a\\nb', 'c'].", "string[]", (t, c) =>
            {
                string text = S(t).Replace("\r\n", "\n").Trim('\n');
                return text.Length == 0 ? new List<object>() : BlankLines.Split(text).Select(b => (object)b.Trim('\n')).ToList();
            });
            p.Method(s, "grid", "", "The text as rows of characters, one list per line, for maps and mazes: '#.\\n.#'->grid() is [['#', '.'], ['.', '#']]. A line break at the end adds no empty row. Read a cell with $grid[row][column], and go through its rows or columns with ->cells(rows) or ->cells(columns).", "string[][]", (t, c) =>
            {
                string text = S(t).Replace("\r\n", "\n");
                if (text.EndsWith('\n')) text = text.Substring(0, text.Length - 1);
                return text.Length == 0 ? new List<object>() : text.Split('\n').Select(line => (object)Characters(line).Cast<object>().ToList()).ToList();
            });

            p.Method(l, "product", "fn(item)?", "The items multiplied together (or fn for each item); 1 for an empty list: [2, 3, 4]->product() is 24.", n, (t, c) =>
                Fold(L(t), c, "*", 1.0));
            p.Method(l, "combinations", "size: number", "Every way to pick size items, order not mattering, in list order: [1, 2, 3]->combinations(2) is [[1, 2], [1, 3], [2, 3]].", l, (t, c) =>
            {
                var items = L(t);
                int size = c.Int(0);
                if (size < 0) throw c.Error($"->combinations() needs a size of 0 or more, not {size}.", ErrorTypes.Argument);
                if (size > items.Count) return new List<object>();
                CheckArrangements(c, "->combinations()", Choose(items.Count, size));
                var result = new List<object>();
                var picked = new int[size];
                void Pick(int from, int depth)
                {
                    if (depth == size) { result.Add(new Arrangement(picked.Select(i => items[i]))); return; }
                    for (int i = from; i <= items.Count - (size - depth); i++) { picked[depth] = i; Pick(i + 1, depth + 1); }
                }
                Pick(0, 0);
                return result;
            });
            p.Method(l, "permutations", "size?: number", "Every ordering of size items (all of them by default), in list order: [1, 2, 3]->permutations(2) is [[1, 2], [1, 3], [2, 1], [2, 3], [3, 1], [3, 2]].", l, (t, c) =>
            {
                var items = L(t);
                int size = c.Has(0) && c.Arg(0) != null ? c.Int(0) : items.Count;
                if (size < 0) throw c.Error($"->permutations() needs a size of 0 or more, not {size}.", ErrorTypes.Argument);
                if (size > items.Count) return new List<object>();
                CheckArrangements(c, "->permutations()", Arrange(items.Count, size));
                var result = new List<object>();
                var used = new bool[items.Count];
                var picked = new int[size];
                void Pick(int depth)
                {
                    if (depth == size) { result.Add(new Arrangement(picked.Select(i => items[i]))); return; }
                    for (int i = 0; i < items.Count; i++)
                    {
                        if (used[i]) continue;
                        used[i] = true; picked[depth] = i;
                        Pick(depth + 1);
                        used[i] = false;
                    }
                }
                Pick(0);
                return result;
            });
            p.Method(l, "scan", "fn(total, item), initial?", "Like ->reduce(), but keeps every running total: [1, 2, 3]->scan(fn(total, n) => $total + $n) is [1, 3, 6]. Without initial, the first item starts the total.", l, (t, c) =>
            {
                var items = L(t);
                var result = new List<object>();
                bool started = c.Has(1);
                object total = started ? c.Arg(1) : null;
                foreach (object item in items)
                {
                    total = started ? c.Call(c.Fn(0), total, item) : item;
                    started = true;
                    result.Add(total);
                }
                return result;
            });
            p.Method(l, "cells", "(row: number | rows: bool)?, (column: number | columns: bool)?",
                "The cells of a list of lists, such as a ->grid(). On its own, or with `rows`, every row; with `columns`, every column, top to bottom. "
                + "row: picks one row and column: one column, each counted from 0 (-1 is the last). A row and a column together give the one cell where they meet. "
                + "Rows may be different lengths: a column skips the rows too short to reach it. "
                + "'ab\\ncd'->grid()->cells(columns) is [['a', 'c'], ['b', 'd']].", KType.Any, (t, c) => GridCells(c, L(t)));
            p.Method(l, "positions_of", "item",
                "Where an item is in a list of lists, such as a ->grid(): every cell equal to it (compared with ==), or for which a fn(cell) is true, as a point { row, column }, "
                + "row by row and left to right. '#.\\n.#'->grid()->positions_of('#') is [{ row: 0, column: 0 }, { row: 1, column: 1 }]. Look a point up with ->contains({ row: 1, column: 1 }).",
                l, (t, c) =>
            {
                var found = new List<object>();
                var rows = L(t);
                ICallable match = Values.Unwrap(c.Arg(0)) as ICallable;
                for (int row = 0; row < rows.Count; row++)
                {
                    var cells = Values.Unwrap(rows[row]) as List<object>
                        ?? throw c.Error($"->positions_of() looks through a list of lists, such as a ->grid(), but item {row} is {Values.Describe(rows[row])}. For a plain list, use ->index_of().", ErrorTypes.Argument);
                    for (int column = 0; column < cells.Count; column++)
                    {
                        if (match != null ? Values.Truthy(c.Call(match, cells[column])) : Values.LooseEquals(cells[column], c.Arg(0)))
                            found.Add(new Dictionary<string, object>(StringComparer.Ordinal) { ["row"] = (double)row, ["column"] = (double)column });
                    }
                }
                return found;
            });
            p.Method(l, "rotate", "by: number", "The items moved by places, wrapping round: [1, 2, 3, 4]->rotate(1) is [2, 3, 4, 1], and a negative by moves them the other way, [1, 2, 3, 4]->rotate(-1) is [4, 1, 2, 3].", l, (t, c) =>
            {
                var items = L(t);
                if (items.Count == 0) return new List<object>();
                int shift = (int)WrapIndex(c.Int(0), items.Count);
                return items.Skip(shift).Concat(items.Take(shift)).ToList();
            });

        }

        /// <summary>
        /// ->cells(row?, rows?, column?, columns?) on a list of lists: every row, every column, one row, one column, or
        /// one cell. The same reading a csv's ->cells() gives, so a ->grid() and a ```csv block are read the same way.
        /// </summary>
        private static object GridCells(CallContext call, List<object> items)
        {
            var rows = items.Select((r, i) => Values.Unwrap(r) as List<object>
                ?? throw call.Error($"->cells() reads a list of lists, such as a ->grid(), but item {i} is {Values.Describe(r)}.", ErrorTypes.Argument)).ToList();
            object rowArg = call.Arg(0, "row"), columnArg = call.Arg(2, "column");
            bool hasRow = rowArg != null, hasColumn = columnArg != null;
            bool allRows = Values.Truthy(call.Arg(1, "rows")), allColumns = Values.Truthy(call.Arg(3, "columns"));
            if (hasRow && allRows)
                throw call.Error("->cells() takes row: or rows, not both: row: 0 picks one row, and rows gives every row.", ErrorTypes.Argument);
            if (hasColumn && allColumns)
                throw call.Error("->cells() takes column: or columns, not both: column: 0 picks one column, and columns gives every column.", ErrorTypes.Argument);
            if (allRows && allColumns)
                throw call.Error("rows and columns read the same cells two ways, so give one: ->cells(rows) is a list of rows, and ->cells(columns) a list of columns.", ErrorTypes.Argument);
            if (hasRow && allColumns)
                throw call.Error($"One row already crosses every column, so columns adds nothing: use ->cells(row: {Values.ToStr(rowArg)}), or ->cells(row: {Values.ToStr(rowArg)}, column: 0) for one cell.", ErrorTypes.Argument);

            int width = rows.Select(r => r.Count).DefaultIfEmpty(0).Max();
            if (hasRow)
            {
                List<object> row = rows[GridIndex(call, rowArg, rows.Count, "row")];
                if (!hasColumn) return row.ToList();
                int at = GridIndex(call, columnArg, row.Count, "column", $"Row {Values.ToStr(rowArg)} has {row.Count} cell{(row.Count == 1 ? "" : "s")}");
                return row[at];
            }
            if (hasColumn)
                return GridColumn(rows, GridIndex(call, columnArg, width, "column", width == 0 ? null : $"The longest row has {width} cell{(width == 1 ? "" : "s")}"));
            if (allColumns)
                return Enumerable.Range(0, width).Select(at => (object)GridColumn(rows, at)).ToList();
            return rows.Select(r => (object)r.ToList()).ToList();
        }

        /// <summary>One column's cells, top to bottom, skipping rows too short to reach it.</summary>
        private static List<object> GridColumn(List<List<object>> rows, int at) =>
            rows.Where(r => at < r.Count).Select(r => r[at]).ToList();

        /// <summary>A row: or column: position, counted from 0 or back from -1, checked against how many there are.</summary>
        private static int GridIndex(CallContext call, object at, int count, string what, string counted = null)
        {
            double position = Values.ToNumber(at, what == "row" ? "A row" : "A column");
            if (position != Math.Floor(position))
                throw call.Error($"A {what} is a whole number from 0 (or from -1 for the last), not {Values.ToStr(at)}.", ErrorTypes.Argument);
            long index = position < 0 ? count + (long)position : (long)position;
            if (index < 0 || index >= count)
            {
                string has = counted ?? $"The list has {count} {what}{(count == 1 ? "" : "s")}";
                throw call.Error($"{has}, so there is no {what} {Values.ToStr(at)}. {(what == "row" ? "Rows" : "Columns")} count from 0, and -1 is the last.", ErrorTypes.Argument);
            }
            return (int)index;
        }

        /// <summary>The index wrapped into 0 up to count: -1 wraps to count - 1.</summary>
        private static int WrapIndex(int index, int count) => (index % count + count) % count;

        private static double Choose(int n, int k)
        {
            double result = 1;
            for (int i = 1; i <= k; i++) result = result * (n - k + i) / i;
            return result;
        }

        private static double Arrange(int n, int k)
        {
            double result = 1;
            for (int i = 0; i < k; i++) result *= n - i;
            return result;
        }

        private static void CheckArrangements(CallContext c, string method, double count)
        {
            if (count > MaxArrangements)
                throw c.Error(string.Format(CultureInfo.InvariantCulture, "{0} would make more than the {1:N0} lists it allows. Pick fewer items or a smaller size.", method, MaxArrangements), ErrorTypes.Limit);
        }
    }
}

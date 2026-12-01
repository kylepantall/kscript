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

        /// <summary>Methods for reading structured text and working through sequences: numbers, blocks and grids in text; products, combinations, running totals, transposing and rotating lists; and a modulo that never goes negative.</summary>
        private static void RegisterSequenceMethods(PackageBuilder p)
        {
            string s = KType.String, l = KType.List, n = KType.Number;

            p.Method(s, "numbers", "", "Every number in the text, in order, as numbers: 'x=-3, y=12'->numbers() is [-3, 12]. A minus makes a number negative unless a letter or digit comes right before it, so '1-3'->numbers() is [1, 3].", l, (t, c) =>
                NumberInText.Matches(S(t)).Select(m => WholeNumbers.TryParseBig(m.Value, out object big) ? big : double.Parse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture)).ToList());
            p.Method(s, "blocks", "", "The parts of the text between blank lines, each trimmed of the line breaks around it: 'a\\nb\\n\\nc'->blocks() is ['a\\nb', 'c'].", l, (t, c) =>
            {
                string text = S(t).Replace("\r\n", "\n").Trim('\n');
                return text.Length == 0 ? new List<object>() : BlankLines.Split(text).Select(b => (object)b.Trim('\n')).ToList();
            });
            p.Method(s, "grid", "", "The text as rows of characters, one list per line, for maps and mazes: '#.\\n.#'->grid() is [['#', '.'], ['.', '#']]. A line break at the end adds no empty row. Read a cell with $grid[row][column].", l, (t, c) =>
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
                    if (depth == size) { result.Add(picked.Select(i => items[i]).ToList()); return; }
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
                    if (depth == size) { result.Add(picked.Select(i => items[i]).ToList()); return; }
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
            p.Method(l, "transpose", "", "Turns rows into columns, for a list of lists such as a ->grid(): [[1, 2], [3, 4]]->transpose() is [[1, 3], [2, 4]]. Rows must be the same length.", l, (t, c) =>
            {
                var rows = L(t).Select((r, i) => Values.Unwrap(r) as List<object> ?? throw c.Error($"->transpose() needs a list of lists, but item {i} is {Values.Describe(r)}.", ErrorTypes.Argument)).ToList();
                if (rows.Count == 0) return new List<object>();
                int width = rows[0].Count;
                int uneven = rows.FindIndex(r => r.Count != width);
                if (uneven >= 0) throw c.Error($"->transpose() needs rows of the same length: row 0 has {width} items, row {uneven} has {rows[uneven].Count}.", ErrorTypes.Argument);
                return Enumerable.Range(0, width).Select(col => (object)rows.Select(r => r[col]).ToList()).ToList();
            });
            p.Method(l, "rotate", "by: number", "The items moved by places, wrapping round: [1, 2, 3, 4]->rotate(1) is [2, 3, 4, 1], and a negative by moves them the other way, [1, 2, 3, 4]->rotate(-1) is [4, 1, 2, 3].", l, (t, c) =>
            {
                var items = L(t);
                if (items.Count == 0) return new List<object>();
                int shift = (int)FloorMod(c.Int(0), items.Count);
                return items.Skip(shift).Concat(items.Take(shift)).ToList();
            });

            p.Method(n, "mod", "by: number", "The remainder after dividing by by, with the sign of by, so it never goes negative for a positive by: (-7)->mod(3) is 2, where -7 % 3 is -1. Good for wrapping round a dial or a grid.", n, (t, c) =>
            {
                double by = c.Num(0);
                if (by == 0) throw c.Error("->mod() can't divide by 0.", ErrorTypes.Argument);
                if (Values.Unwrap(t) is System.Numerics.BigInteger || Values.Unwrap(c.Arg(0)) is System.Numerics.BigInteger)
                {
                    WholeNumbers.TryWhole(t, out var p);
                    if (!WholeNumbers.TryWhole(c.Arg(0), out var q)) throw c.Error("->mod() of a whole number this big needs a whole number to divide by.", ErrorTypes.Argument);
                    var r = System.Numerics.BigInteger.Remainder(p, q);
                    return WholeNumbers.Settle(!r.IsZero && (r.Sign < 0) != (q.Sign < 0) ? r + q : r);
                }
                return FloorMod(N(t), by);
            });
        }

        private static double FloorMod(double value, double by)
        {
            double r = value % by;
            return r != 0 && (r < 0) != (by < 0) ? r + by : r;
        }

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

using KScript.Metadata;

namespace KScript.Runtime
{
    /// <summary>
    /// <c>csv</c>: text that holds valid CSV, such as a <c>```csv</c> block or <c>data: csv = 'name,age'</c>. It isn't
    /// a file: <c>@read_csv</c> takes a path, and a csv value reads itself with <c>->cells()</c>.
    /// Two values are == when they hold the same cells, however they are quoted or end their lines.
    /// </summary>
    public sealed class CsvType : NativeType
    {
        public const string TypeName = "csv";

        public override string Name => TypeName;

        public override string Description => "Text that holds valid CSV, such as a ```csv block. ->cells() reads its rows, columns and cells.";

        public override string Example => "'name,age'";

        public override RawText RawText => RawText.Word;

        // A word can't be CSV text worth writing: 'name,age' needs its quotes.
        public override bool TakesBareWords => false;

        // "isn't valid csv", "needs valid csv": csv is a format, not a thing to count.
        public override string Article => "valid";

        public override IReadOnlyList<string> StringMethods => NativeTypes.Searchable;

        public override IReadOnlyList<string> Completions => Array.Empty<string>();

        public override Equality Equality => Equality.By((a, b) => Values.StrictEquals(Cells((NativeText)a), Cells((NativeText)b)));

        public override Ordering Ordering => Ordering.None;

        public override Iteration Iteration => Iteration.None;

        protected override void DeclareOperators(NativeOperators o)
        {
        }

        protected override void DeclareListMembers(NativeListMembers l)
        {
        }

        protected override void DeclareMembers(NativeMembers m)
        {
            const string L = KType.List;
            const string Let = "<let name=\"prices\" value=\"```csv\n  fruit,price\n  apple,3\n  plum,5\n  ```\" />\n";
            const string Numbers = "<let name=\"readings\" value=\"```csv\n  387\n  942\n  945\n  ```\" />\n";
            const string Spaced = "<let name=\"puzzle\" value=\"```csv\n  -903 -642 446\n  200 818\n  ```\" />\n";
            m.Field("headers", L, "The names on its first line: ['fruit', 'price'] for a csv that starts fruit,price. Empty when the first line is all numbers, as that line is data.",
                (t, _) => Csv.HasHeader(((NativeText)t).Text) && Cells((NativeText)t).FirstOrDefault() is List<object> first ? first.Select(Values.ToStr).Cast<object>().ToList() : new List<object>(),
                Let + "<!-- ['fruit', 'price']: the first line names the columns -->\n<echo>{ $prices.headers }</echo>");
            m.Method("cells", "row?: number, column?, header?: bool, as?: type",
                "Its cells: every row, one row, one column, or the one cell where a row and a column meet. A row is counted from 0 (-1 is the last); a column is named by its header or counted from 0. "
                + "Rows are maps keyed by the header line, or lists of cells when there isn't one. The first line is a header unless every cell on it is a number: say `header` or `not header` to choose. "
                + "Cells written as numbers come out as numbers. Cells may be split by commas, tabs, semicolons, or spaces between numbers. With as: a type, the result is checked and turned into it.",
                KType.Any, (t, c) => Shapes.MapJson(c, Cells(c, (NativeText)t), 3),
                Let + "<!-- 'apple': the header line names each row's keys -->\n<echo>{ $prices->cells(row: 0).fruit }</echo>\n"
                    + "<!-- [3, 5]: the cells under the price header, as numbers -->\n<echo>{ $prices->cells(column: 'price') }</echo>\n"
                    + "<!-- 5: row 1 is plum, and its price is 5 -->\n<echo>{ $prices->cells(row: 1, column: 'price') }</echo>\n"
                    + Numbers + "<!-- 2274: every line is a number, so there's no header and every line is a row -->\n<echo>{ $readings->cells(column: 0)->sum() }</echo>\n"
                    + Spaced + "<!-- [-903, -642, 446]: spaces split the numbers on each line -->\n<echo>{ $puzzle->cells(row: 0) }</echo>");
            m.Method("save", "path: string",
                "Writes the CSV to a file. Adds .csv when the path has no extension.", KType.Null, (t, c) =>
                {
                    FencedFile.Write(c.Host, c.Str(0), c.Module?.Directory, "csv", ((NativeText)t).Text);
                    return null;
                }, Let + "<!-- writes prices.csv: the name has no extension, so .csv is added -->\n<do>$prices->save('prices')</do>");
        }

        public override (object Value, string Reason) Parse(string text)
        {
            string reason = Csv.Problem(text);
            return reason != null ? (null, reason) : (new NativeText(TypeName, text), null);
        }

        /// <summary>Every line's cells, as lists of text, for comparing two csv values.</summary>
        private static List<object> Cells(NativeText csv) => Csv.Read(null, new StringReader(csv.Text), header: false);

        /// <summary>
        /// ->cells(row?, column?, header?): every row, one row, one column, or one cell. The header is worked out from
        /// the first line unless the script says.
        /// </summary>
        private static object Cells(CallContext call, NativeText csv)
        {
            bool header = call.Has(2, "header") ? Values.Truthy(call.Arg(2, "header")) : Csv.HasHeader(csv.Text);
            List<(long Line, string[] Fields)> lines = Csv.Lines(call, csv.Text);
            string[] names = header && lines.Count > 0 ? lines[0].Fields : null;
            if (names != null && (names.Any(string.IsNullOrEmpty) || names.Distinct(StringComparer.Ordinal).Count() != names.Length))
                throw call.Error("CSV headers must be nonempty and unique. When the first line is data, say so: ->cells(not header).", ErrorTypes.Format);
            List<(long Line, string[] Fields)> rows = header ? lines.Skip(1).ToList() : lines;
            object rowArg = call.Arg(0, "row"), columnArg = call.Arg(1, "column");
            bool hasRow = call.Has(0, "row") && rowArg != null, hasColumn = call.Has(1, "column") && columnArg != null;

            if (hasRow)
            {
                double position = Values.ToNumber(rowArg, "A row");
                if (position != Math.Floor(position))
                    throw call.Error($"A row is a whole number from 0 (or from -1 for the last), not {Values.ToStr(rowArg)}.", ErrorTypes.Argument);
                int index = position < 0 ? rows.Count + (int)position : (int)position;
                if (index < 0 || index >= rows.Count)
                    throw call.Error($"The csv has {rows.Count} row{(rows.Count == 1 ? "" : "s")}{(header ? " under its header" : "")}, so it has no row {Values.ToStr(rowArg)}. Rows count from 0.", ErrorTypes.Argument);
                rows = new List<(long, string[])> { rows[index] };
            }
            if (hasColumn)
            {
                int at = ColumnIndex(call, names, columnArg);
                var cells = new List<object>();
                foreach ((long line, string[] fields) in rows)
                {
                    if (at >= fields.Length)
                        throw call.Error($"Line {line} of the csv has {fields.Length} cell{(fields.Length == 1 ? "" : "s")}, so it has no column {at}.", ErrorTypes.Format);
                    cells.Add(Csv.Cell(fields[at], typed: true));
                }
                return hasRow ? cells[0] : cells;
            }
            var result = new List<object>();
            foreach ((long line, string[] fields) in rows)
            {
                if (names == null)
                {
                    result.Add(fields.Select(field => Csv.Cell(field, typed: true)).ToList());
                    continue;
                }
                if (fields.Length != names.Length)
                    throw call.Error($"Line {line} of the csv has {fields.Length} cell{(fields.Length == 1 ? "" : "s")} and the header has {names.Length}, so it can't be a row of named cells. "
                        + "If the first line is data too, say so: ->cells(not header).", ErrorTypes.Format);
                result.Add(names.Zip(fields).ToDictionary(field => field.First, field => Csv.Cell(field.Second, typed: true), StringComparer.Ordinal));
            }
            return hasRow ? result[0] : result;
        }

        private static int ColumnIndex(CallContext call, string[] names, object at)
        {
            switch (Values.Unwrap(at))
            {
                case string name when names != null:
                    int index = Array.IndexOf(names, name);
                    if (index < 0)
                        throw call.Error($"The csv has no column '{name}'. Its headers are: {string.Join(", ", names)}.", ErrorTypes.Argument);
                    return index;
                case string name:
                    throw call.Error($"A column is named by the header line, and this csv has none. Count it from 0, such as ->cells(column: 0), instead of '{name}'.", ErrorTypes.Argument);
                case double or System.Numerics.BigInteger:
                    double position = Values.ToNumber(at, "A column");
                    if (position < 0 || position != Math.Floor(position))
                        throw call.Error($"A column is a whole number from 0, not {Values.ToStr(at)}.", ErrorTypes.Argument);
                    return (int)position;
                default:
                    throw call.Error("Name the column by its header, ->cells(column: 'price'), or count it from 0, ->cells(column: 0).", ErrorTypes.Argument);
            }
        }
    }
}

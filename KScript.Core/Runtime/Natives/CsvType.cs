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
            m.Method("cells", "(row: number | rows: bool)?, (column: any | columns: bool)?, header?: bool, as?: type",
                "Its cells. On its own, or with `rows`, every row; with `columns`, every column. row: picks one row, counted from 0 (-1 is the last); column: picks one column, named by its header or counted from 0. "
                + "A row and a column together give the one cell where they meet, and `rows` with column: gives every row's cell in that column. "
                + "Rows are maps keyed by the header line, or lists of cells when there isn't one; columns are a map of lists keyed by the header line, or a list of lists. "
                + "Without a header, rows may be different lengths: a column skips the rows too short to reach it. "
                + "The first line is a header unless every cell on it is a number: say `header` or `not header` to choose. "
                + "Cells written as numbers come out as numbers. Cells may be split by commas, tabs, semicolons, or spaces between numbers. With as: a type, the result is checked and turned into it.",
                KType.Any, (t, c) => Shapes.MapJson(c, Cells(c, (NativeText)t), 5),
                Let + "<!-- 'apple': the header line names each row's keys -->\n<echo>{ $prices->cells(row: 0).fruit }</echo>\n"
                    + "<!-- [3, 5]: the cells under the price header, as numbers -->\n<echo>{ $prices->cells(column: 'price') }</echo>\n"
                    + "<!-- 5: row 1 is plum, and its price is 5 -->\n<echo>{ $prices->cells(row: 1, column: 'price') }</echo>\n"
                    + "<!-- { fruit: ['apple', 'plum'], price: [3, 5] }: every column, keyed by its header -->\n<echo>{ $prices->cells(columns) }</echo>\n"
                    + Numbers + "<!-- 2274: every line is a number, so there's no header and every line is a row -->\n<echo>{ $readings->cells(column: 0)->sum() }</echo>\n"
                    + Spaced + "<!-- [-903, -642, 446]: spaces split the numbers on each line -->\n<echo>{ $puzzle->cells(row: 0) }</echo>\n"
                    + "<!-- [[-903, 200], [-642, 818], [446]]: the second row is too short for the third column -->\n<echo>{ $puzzle->cells(columns) }</echo>");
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
            bool header = call.Has(4, "header") ? Values.Truthy(call.Arg(4, "header")) : Csv.HasHeader(csv.Text);
            List<(long Line, string[] Fields)> lines = Csv.Lines(call, csv.Text);
            string[] names = header && lines.Count > 0 ? lines[0].Fields : null;
            if (names != null && (names.Any(string.IsNullOrEmpty) || names.Distinct(StringComparer.Ordinal).Count() != names.Length))
                throw call.Error("CSV headers must be nonempty and unique. When the first line is data, say so: ->cells(not header).", ErrorTypes.Format);
            List<(long Line, string[] Fields)> rows = header ? lines.Skip(1).ToList() : lines;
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
                throw call.Error($"A row's cells are already one a column, so columns adds nothing: use ->cells(row: {Values.ToStr(rowArg)}), or ->cells(row: {Values.ToStr(rowArg)}, column: 0) for one cell.", ErrorTypes.Argument);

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
                if (hasRow)
                {
                    (long line, string[] fields) = rows[0];
                    if (at >= fields.Length)
                        throw call.Error($"Line {line} of the csv has {fields.Length} cell{(fields.Length == 1 ? "" : "s")}, so it has no column {at}.", ErrorTypes.Format);
                    return Csv.Cell(fields[at], typed: true);
                }
                return Column(call, rows, names, at);
            }
            if (allColumns)
            {
                int width = names?.Length ?? rows.Select(r => r.Fields.Length).DefaultIfEmpty(0).Max();
                var columns = Enumerable.Range(0, width).Select(at => Column(call, rows, names, at)).ToList();
                return names == null ? columns.Cast<object>().ToList()
                    : names.Zip(columns).ToDictionary(column => column.First, column => (object)column.Second, StringComparer.Ordinal);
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

        /// <summary>
        /// One column's cells, top to bottom. Under a header every row must reach it; without one, rows too short to
        /// reach it are skipped, as puzzle input has rows of different lengths. No row reaching it at all is an error.
        /// </summary>
        private static List<object> Column(CallContext call, List<(long Line, string[] Fields)> rows, string[] names, int at)
        {
            var cells = new List<object>();
            foreach ((long line, string[] fields) in rows)
            {
                if (at < fields.Length)
                    cells.Add(Csv.Cell(fields[at], typed: true));
                else if (names != null)
                    throw call.Error($"Line {line} of the csv has {fields.Length} cell{(fields.Length == 1 ? "" : "s")}, so it has no column {at}.", ErrorTypes.Format);
            }
            if (cells.Count == 0 && rows.Count > 0)
            {
                int widest = rows.Max(r => r.Fields.Length);
                throw call.Error($"No row of the csv reaches column {at}: the longest has {widest} cell{(widest == 1 ? "" : "s")}, so columns go from 0 to {widest - 1}.", ErrorTypes.Format);
            }
            return cells;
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

using KScript.Metadata;

namespace KScript.Runtime
{
    /// <summary>
    /// <c>csv</c>: text that holds valid CSV, such as a <c>```csv</c> block or <c>data: csv = 'name,age'</c>. It isn't
    /// a file: <c>@read_csv</c> takes a path, and a csv value reads itself with <c>->rows()</c> and <c>->column()</c>.
    /// Two values are == when they hold the same cells, however they are quoted or end their lines.
    /// </summary>
    public sealed class CsvType : NativeType
    {
        public const string TypeName = "csv";

        public override string Name => TypeName;

        public override string Description => "Text that holds valid CSV, such as a ```csv block. ->rows() and ->column() read its cells.";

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
            m.Field("headers", L, "The names on its first line: ['fruit', 'price'] for a csv that starts fruit,price.",
                (t, _) => Cells((NativeText)t).FirstOrDefault() is List<object> first ? new List<object>(first) : new List<object>(),
                Let + "<!-- ['fruit', 'price']: the first line names the columns -->\n<echo>{ $prices.headers }</echo>");
            m.Method("rows", "header?: bool, as?: type",
                "Its rows: maps keyed by the header line, or lists of cells with `not header`. With as: a type, each row is checked and turned into a record (or the cells into its values).",
                L, (t, c) => Shapes.MapJson(c, Rows((NativeText)t, c.Bool(0, true)), 1),
                Let + "<!-- 'apple': the header line names each row's keys -->\n<echo>{ $prices->rows()->first().fruit }</echo>\n"
                    + "<!-- 3: without a header, the first line is a row too -->\n<echo>{ $prices->rows(not header)->count() }</echo>");
            m.Method("column", "at, header?: bool, as?: type",
                "One column's cells, top to bottom: by its header name, or by its position from 0. With `not header`, the first line is a row too. With as: a type, the cells are checked and turned into it, such as as: 'int[]'.",
                L, (t, c) => Shapes.MapJson(c, Column(c, (NativeText)t, c.Arg(0), c.Bool(1, true)), 2),
                Let + "<!-- ['3', '5']: the cells under the price header -->\n<echo>{ $prices->column('price') }</echo>\n"
                    + Numbers + "<!-- 2274: every line is a number, so there's no header -->\n<echo>{ $readings->column(0, not header, as: 'int[]')->sum() }</echo>");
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

        /// <summary>Every line's cells, as lists of text.</summary>
        private static List<object> Cells(NativeText csv) => Csv.Read(null, new StringReader(csv.Text), header: false);

        private static List<object> Rows(NativeText csv, bool header) => Csv.Read(null, new StringReader(csv.Text), header);

        private static List<object> Column(CallContext call, NativeText csv, object at, bool header)
        {
            List<object> lines = Cells(csv);
            List<object> names = header && lines.Count > 0 ? (List<object>)lines[0] : null;
            IEnumerable<object> rows = header ? lines.Skip(1) : lines;
            int index;
            switch (Values.Unwrap(at))
            {
                case string name when names != null:
                    index = names.IndexOf(name);
                    if (index < 0)
                        throw call.Error($"The csv has no column '{name}'. Its headers are: {string.Join(", ", names)}.", ErrorTypes.Argument);
                    break;
                case string name:
                    throw call.Error($"A column is named by the header line, and `not header` says there isn't one. Use its position from 0, such as ->column(0, not header), instead of '{name}'.", ErrorTypes.Argument);
                case double or System.Numerics.BigInteger:
                    double position = Values.ToNumber(at, "A column position");
                    if (position < 0 || position != Math.Floor(position))
                        throw call.Error($"A column's position is a whole number from 0, not {Values.ToStr(at)}.", ErrorTypes.Argument);
                    index = (int)position;
                    break;
                default:
                    throw call.Error("Name the column by its header, ->column('price'), or by its position from 0, ->column(0).", ErrorTypes.Argument);
            }
            var cells = new List<object>();
            int line = header ? 2 : 1;
            foreach (List<object> row in rows)
            {
                if (index >= row.Count)
                    throw call.Error($"Line {line} of the csv has {row.Count} cell{(row.Count == 1 ? "" : "s")}, so it has no column {index}.", ErrorTypes.Format);
                cells.Add(row[index]);
                line++;
            }
            return cells;
        }
    }
}

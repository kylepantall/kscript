using System.Text;

using Microsoft.VisualBasic.FileIO;

namespace KScript.Runtime
{
    /// <summary>
    /// The one CSV reader and writer: @read_csv and @write_csv (KScript.IO) read and write files with it, and
    /// <c>$text->convert(from: csv)</c> and <c>$rows->convert(to: csv)</c> work on text in memory.
    /// </summary>
    public static class Csv
    {
        /// <summary>
        /// Rows of maps by the header line, or rows of lists without one. Quoted fields may hold commas, quotes ("")
        /// and line breaks. Cells are split by the <see cref="Separator"/> the text uses. With
        /// <paramref name="typed"/>, a cell written as a number (<c>-903</c>, <c>2.5</c>) comes out as a number.
        /// </summary>
        public static List<object> Read(CallContext call, TextReader reader, bool header, bool typed = false)
        {
            List<(long Line, string[] Fields)> lines = Lines(call, reader.ReadToEnd());
            var rows = new List<object>();
            string[] names = header && lines.Count > 0 ? lines[0].Fields : null;
            if (names != null && (names.Any(string.IsNullOrEmpty) || names.Distinct(StringComparer.Ordinal).Count() != names.Length))
                throw Fail(call, "CSV headers must be nonempty and unique.");
            foreach ((long line, string[] fields) in names != null ? lines.Skip(1) : lines)
            {
                if (names == null)
                {
                    rows.Add(fields.Select(field => Cell(field, typed)).ToList());
                    continue;
                }
                if (fields.Length != names.Length)
                    throw Fail(call, $"CSV row on line {line} has {fields.Length} fields and the header has {names.Length}.");
                rows.Add(names.Zip(fields).ToDictionary(field => field.First, field => Cell(field.Second, typed), StringComparer.Ordinal));
            }
            return rows;
        }

        /// <summary>
        /// Every line's fields with its line number (from 1), split by the <see cref="Separator"/> the text uses. Blank
        /// lines are skipped.
        /// </summary>
        public static List<(long Line, string[] Fields)> Lines(CallContext call, string text)
        {
            var lines = new List<(long, string[])>();
            string separator = Separator(text);
            if (separator == Spaces)
            {
                string[] all = text.Replace("\r\n", "\n").Split('\n');
                for (int i = 0; i < all.Length; i++)
                {
                    string[] fields = all[i].Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length > 0) lines.Add((i + 1, fields));
                }
                return lines;
            }
            using var parser = new TextFieldParser(new StringReader(text)) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
            parser.SetDelimiters(separator);
            try
            {
                while (!parser.EndOfData)
                {
                    long line = parser.LineNumber;
                    lines.Add((line, parser.ReadFields()));
                }
            }
            catch (MalformedLineException ex)
            {
                throw Fail(call, $"Malformed CSV near line {ex.LineNumber}.");
            }
            return lines;
        }

        /// <summary>The <see cref="Separator"/> for cells split by runs of spaces or tabs, such as <c>-903 -642 446</c>.</summary>
        public const string Spaces = " ";

        /// <summary>
        /// What splits the cells of <paramref name="text"/>: a comma when any line has one, else a tab, else a semicolon,
        /// else <see cref="Spaces"/> when the lines after the first hold only numbers split by spaces (puzzle input such as
        /// <c>-903 -642 446</c>). Otherwise a comma, so each line is one cell, and <c>Ada Lovelace</c> stays one name.
        /// </summary>
        public static string Separator(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Contains(',')) return ",";
            if (text.Contains('\t')) return "\t";
            if (text.Contains(';')) return ";";
            List<string[]> lines = text.Split('\n')
                .Select(line => line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                .Where(fields => fields.Length > 0).ToList();
            bool numbers = lines.Skip(1).All(fields => fields.All(IsNumber)) && (lines.Count > 1 || lines.FirstOrDefault()?.All(IsNumber) == true);
            return numbers && lines.Any(fields => fields.Length > 1) ? Spaces : ",";
        }

        /// <summary>
        /// Whether the first line names the columns when a script doesn't say: it does unless every cell on it is a
        /// number, as in <c>387</c> or <c>-903 -642 446</c>, which are data.
        /// </summary>
        public static bool HasHeader(string text)
        {
            List<(long Line, string[] Fields)> lines;
            try { lines = Lines(null, text); }
            catch (KScriptException) { return true; }
            return lines.Count > 0 && !lines[0].Fields.All(field => IsNumber(field.Trim()));
        }

        private static readonly System.Text.RegularExpressions.Regex Number =
            new(@"^-?(0|[1-9][0-9]*)(\.[0-9]+)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// Whether a cell is written as a number: <c>-903</c>, <c>0.5</c>. Leading zeros (<c>007</c>), a plus sign and
        /// thousands separators aren't, so codes and phone numbers stay text.
        /// </summary>
        public static bool IsNumber(string cell) => cell != null && Number.IsMatch(cell);

        /// <summary>A cell as text, or as a number when <paramref name="typed"/> and it is written as one.</summary>
        public static object Cell(string cell, bool typed)
        {
            if (!typed || !IsNumber(cell)) return cell;
            if (WholeNumbers.TryParseBig(cell, out object whole)) return whole;
            return double.Parse(cell, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Why <paramref name="text"/> isn't CSV, in words that follow "isn't csv: ", or null when every line reads.
        /// Rows may have different numbers of cells: only a header line makes them match.
        /// </summary>
        public static string Problem(string text) => Problem(text, out _);

        /// <summary>As <see cref="Problem(string)"/>, with the line (from 1) the problem is on, so the editor can mark it.</summary>
        public static string Problem(string text, out int line)
        {
            line = 1;
            if (string.IsNullOrWhiteSpace(text)) return "it has no lines";
            string separator = Separator(text);
            if (separator == Spaces) return null;
            using var parser = new TextFieldParser(new StringReader(text)) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
            parser.SetDelimiters(separator);
            try
            {
                while (!parser.EndOfData) parser.ReadFields();
                return null;
            }
            catch (MalformedLineException ex)
            {
                line = (int)Math.Max(1, ex.LineNumber);
                return $"it is malformed CSV near line {ex.LineNumber}";
            }
        }

        private static KScriptException Fail(CallContext call, string message) =>
            call?.Error(message, ErrorTypes.Format) ?? new KScriptException(message, ErrorTypes.Format);

        /// <summary>
        /// CSV text for rows: maps under a header line (their first row's keys, or the headers given, which also pick
        /// and order the columns), or lists as they are. Every field is quoted, and lines end with CRLF.
        /// </summary>
        public static string Write(CallContext call, List<object> rows, IReadOnlyList<string> headers)
        {
            string[] names = headers?.ToArray();
            if (names == null && rows.FirstOrDefault() is Dictionary<string, object> first) names = first.Keys.ToArray();
            if (names != null && (names.Length == 0 || names.Any(string.IsNullOrEmpty) || names.Distinct(StringComparer.Ordinal).Count() != names.Length))
                throw call.Error("CSV headers must be nonempty and unique.", ErrorTypes.Argument);
            var text = new StringBuilder();
            if (names != null) Append(names);
            foreach (object row in rows)
            {
                switch (Values.Unwrap(row))
                {
                    case Dictionary<string, object> map when names != null:
                        Append(names.Select(key => Values.ToStr(map.GetValueOrDefault(key))));
                        break;
                    case List<object> fields when names == null || fields.Count == names.Length:
                        Append(fields.Select(Values.ToStr));
                        break;
                    default:
                        throw call.Error("Each CSV row must match the header or be a list of cells.", ErrorTypes.Argument);
                }
            }
            return text.ToString();

            void Append(IEnumerable<string> fields) =>
                text.AppendJoin(',', fields.Select(field => "\"" + field.Replace("\"", "\"\"") + "\"")).Append("\r\n");
        }
    }
}

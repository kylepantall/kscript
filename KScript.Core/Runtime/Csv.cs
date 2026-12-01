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
        /// and line breaks.
        /// </summary>
        public static List<object> Read(CallContext call, TextReader reader, bool header)
        {
            using var parser = new TextFieldParser(reader) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
            parser.SetDelimiters(",");
            var rows = new List<object>();
            try
            {
                string[] names = header && !parser.EndOfData ? parser.ReadFields() : null;
                if (names != null && (names.Any(string.IsNullOrEmpty) || names.Distinct(StringComparer.Ordinal).Count() != names.Length))
                    throw Fail(call, "CSV headers must be nonempty and unique.");
                while (!parser.EndOfData)
                {
                    long line = parser.LineNumber;
                    string[] fields = parser.ReadFields();
                    if (names == null)
                    {
                        rows.Add(fields.Cast<object>().ToList());
                        continue;
                    }
                    if (fields.Length != names.Length)
                        throw Fail(call, $"CSV row on line {line} has {fields.Length} fields and the header has {names.Length}.");
                    rows.Add(names.Zip(fields).ToDictionary(field => field.First, field => (object)field.Second, StringComparer.Ordinal));
                }
            }
            catch (MalformedLineException ex)
            {
                throw Fail(call, $"Malformed CSV near line {ex.LineNumber}.");
            }
            return rows;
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
            using var parser = new TextFieldParser(new StringReader(text)) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
            parser.SetDelimiters(",");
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

using KScript.Metadata;
using PackageBuilder = KScript.Runtime.KScriptPackage.PackageBuilder;

namespace KScript.Runtime
{
    /// <summary>
    /// The one way to change a value's format: <c>$text->convert(from: yaml)</c> reads text, <c>$rows->convert(to: csv)</c>
    /// writes a value, and both together turn one format into another. <c>->from(type: json)</c> and
    /// <c>->to(type: csv)</c> are its shortcuts, with the same options. Every value has them, and so do text values such
    /// as a <c>```csv</c> block, a json value or an HTTP response, which are read through their text.
    /// </summary>
    /// <summary>
    /// A value whose text <c>->convert(from:)</c> reads, such as an HTTP response's body. <see cref="Described"/> names it
    /// in errors: "The response from https://api.example.com/me isn't json".
    /// </summary>
    public interface IConvertibleText
    {
        string Text { get; }

        string Described { get; }
    }

    public static class Conversions
    {
        /// <summary>The formats text can be read from.</summary>
        public static readonly IReadOnlyList<string> From = new[] { "json", "yaml", "csv", "markdown", "latex" };

        /// <summary>The formats a value can be written as.</summary>
        public static readonly IReadOnlyList<string> To = new[] { "json", "yaml", "csv", "html", "markdown", "latex" };

        private static readonly object Gate = new object();
        private static readonly List<(string Package, string Format, int Priority, Func<CallContext, object, object> Write)> Writers = new();

        /// <summary>
        /// Lets a package write values as <paramref name="format"/>: KScript.Markdown writes Markdown as html, and
        /// KScript.Document writes documents as html, markdown and latex. <paramref name="write"/> gives null for a
        /// value it doesn't write. A writer is used only by scripts that import <paramref name="package"/>. When two
        /// imported packages write the same value, the higher <paramref name="priority"/> does.
        /// </summary>
        public static void AddWriter(string package, string format, Func<CallContext, object, object> write, int priority = 0)
        {
            if (!To.Contains(format)) throw new InvalidOperationException($"{format} isn't a format ->convert(to:) knows. Add it to Conversions.To.");
            lock (Gate)
            {
                // A package registers once per registry: the latest writer replaces its earlier one.
                Writers.RemoveAll(w => w.Package == package && w.Format == format);
                Writers.Add((package, format, priority, write));
                Writers.Sort((a, b) => b.Priority.CompareTo(a.Priority));
            }
        }

        /// <summary>A format's name as people write it: JSON, YAML, CSV, Markdown, LaTeX.</summary>
        private static string Display(string format) => format switch { "markdown" => "Markdown", "latex" => "LaTeX", _ => format.ToUpperInvariant() };

        private static string Words(IEnumerable<string> formats) => string.Join("|", formats.Select(f => "'" + f + "'"));

        internal static void Register(PackageBuilder p)
        {
            string from = Words(From), to = Words(To);
            p.Method(KType.Any, "convert", $"from?: {from}, to?: {to}, header?: bool, as?: type, headers?: list, indented?: bool",
                "Changes the value's format. from: reads text written in a format (json, yaml, csv, markdown or latex), and to: writes the value in one (json, yaml, csv, or html, markdown and latex for documents); give both to turn one into the other. "
                + "Reading csv: `not header` when there is no header line. Reading json, yaml or csv: as: a type checks the data and turns it into records. Writing csv: headers: picks and orders the columns. Writing json: indented spreads it over lines. "
                + "->from(type:) and ->to(type:) are shortcuts for from: and to: on their own.",
                KType.Any, (t, c) => Convert(c, t, Format(c, 0, From), Format(c, 1, To), c.Bool(2, true), c.Has(3) ? 3 : -1, c.Has(4) ? 4 : -1, c.Bool(5)));
            p.Method(KType.Any, "from", $"type: {from}, header?: bool, as?: type",
                "Reads text written in a format: a shortcut for ->convert(from: type). ->from(type: csv, not header) reads csv with no header line, and as: a type checks the data and turns it into records.",
                KType.Any, (t, c) => Convert(c, t, Format(c, 0, From), null, c.Bool(1, true), c.Has(2) ? 2 : -1, -1, false));
            p.Method(KType.Any, "to", $"type: {to}, headers?: list, indented?: bool",
                "Writes the value in a format: a shortcut for ->convert(to: type). headers: picks and orders csv columns, and indented spreads json over lines.",
                KType.Any, (t, c) => Convert(c, t, null, Format(c, 0, To), true, -1, c.Has(1) ? 1 : -1, c.Bool(2)));
            const string Prices = "<let name=\"prices\" value=\"[{ fruit: 'apple', price: 3 }, { fruit: 'plum', price: 5 }]\" />\n";
            p.Examples(
                ("any->convert",
                    "<!-- 'apple': the json text is read into a list of maps -->\n<echo>{ '[{\"fruit\": \"apple\"}]'->convert(from: json)->first().fruit }</echo>\n"
                    + Prices + "<!-- fruit,price on the first line, then one line a row: the maps' keys name the columns -->\n<echo>{ $prices->convert(to: csv) }</echo>\n"
                    + "<!-- 'apple: 3': yaml read, then written as json -->\n<echo>{ 'apple: 3'->convert(from: yaml, to: json) }</echo>"),
                ("any->from", "<!-- 3: the yaml text read into a map -->\n<echo>{ 'apple: 3'->from(type: yaml).apple }</echo>"),
                ("any->to", Prices + "<!-- the list written as json text -->\n<echo>{ $prices->to(type: json) }</echo>"));
        }

        private static string Format(CallContext c, int index, IReadOnlyList<string> formats)
        {
            if (!c.Has(index) || c.Arg(index) == null) return null;
            string format = Values.ToStr(c.Arg(index)).Trim().ToLowerInvariant();
            return formats.Contains(format) ? format
                : throw c.Error($"'{format}' isn't a format to {(ReferenceEquals(formats, From) ? "read from" : "write as")}. Use {string.Join(", ", formats)}.", ErrorTypes.Argument);
        }

        /// <summary>
        /// Reads <paramref name="value"/> as <paramref name="from"/> (when given), then writes it as <paramref name="to"/>
        /// (when given). <paramref name="asIndex"/> and <paramref name="headersIndex"/> are where those arguments are, or -1.
        /// </summary>
        public static object Convert(CallContext c, object value, string from, string to, bool header, int asIndex, int headersIndex, bool indented)
        {
            if (from == null && to == null)
                throw c.Error("Say which format to convert from or to: ->convert(from: json), ->convert(to: csv), or both.", ErrorTypes.Argument);
            if (asIndex >= 0 && from == null)
                throw c.Error("as: checks data that is read, so it goes with from: ->convert(from: json, as: Repo).", ErrorTypes.Argument);
            if (!header && from != "csv")
                throw c.Error("`not header` says a csv has no header line, so it goes with from: csv.", ErrorTypes.Argument);
            if (headersIndex >= 0 && to != "csv")
                throw c.Error("headers: picks the columns of csv, so it goes with to: csv.", ErrorTypes.Argument);
            if (indented && to != "json")
                throw c.Error("indented spreads json over lines, so it goes with to: json.", ErrorTypes.Argument);
            object data = from == null ? value : Read(c, value, from, header, asIndex);
            return to == null ? data : Write(c, data, to, headersIndex, indented);
        }

        private static object Read(CallContext c, object value, string from, bool header, int asIndex)
        {
            string text = TextOf(value) ?? throw c.Error($"Only text can be read as {from}, but this is {Values.Describe(value)}.", ErrorTypes.Type);
            string described = (Values.Unwrap(value) as IConvertibleText)?.Described;
            object data;
            try
            {
                data = from switch
                {
                    "json" => Values.ParseJson(text),
                    "yaml" => Yaml.Parse(text),
                    "csv" => Csv.Read(c, new StringReader(text), header),
                    "latex" => FencedFile.Source(text, latex: true),
                    _ => FencedFile.Source(text),
                };
            }
            catch (KScriptException ex) when (described != null)
            {
                throw new KScriptException($"{described} isn't {Display(from)} ({ex.Message}).", ex.Type);
            }
            return asIndex < 0 ? data : Shapes.MapAs(c.Interpreter, data, c.Arg(asIndex), described ?? "The data", c.Scope, c.Module);
        }

        private static object Write(CallContext c, object data, string to, int headersIndex, bool indented)
        {
            List<Func<CallContext, object, object>> writers;
            lock (Gate) writers = Writers.Where(w => w.Format == to && (c.Module == null || c.Module.Packages.Any(p => p.Name == w.Package))).Select(w => w.Write).ToList();
            foreach (var write in writers)
                if (write(c, data) is object written) return written;
            switch (to)
            {
                case "json":
                    return Native("json", Values.ToJson(data, indented));
                case "yaml":
                    return Yaml.Write(data);
                case "csv":
                    if (Values.Unwrap(data) is not List<object> rows)
                        throw c.Error($"Only a list of rows can be written as csv, but this is {Values.Describe(data)}.", ErrorTypes.Type);
                    string csv = Csv.Write(c, rows, headersIndex >= 0 && c.Arg(headersIndex) != null ? c.List(headersIndex).Select(Values.ToStr).ToList() : null);
                    return Native(CsvType.TypeName, csv);
                case "html":
                    throw c.Error(Values.Unwrap(data) is FencedFile or string
                        ? "Import KScript.Markdown (or KScript.Document, which renders maths too) to write Markdown as html: ->convert(from: markdown, to: html)."
                        : $"Only Markdown, LaTeX and documents can be written as html. This is {Values.Describe(data)}.", ErrorTypes.Type);
                default:
                    throw c.Error(Values.Unwrap(data) is FencedFile
                        ? $"Import KScript.Document to write a document as {to}."
                        : $"Only Markdown, LaTeX and documents can be written as {to}. This is {Values.Describe(data)}.", ErrorTypes.Type);
            }
        }

        /// <summary>Written text as a value of its native type (json, csv), or plain text when it is empty.</summary>
        private static object Native(string type, string text) => NativeTypeRegistry.Get(type).Parse(text).Value ?? text;

        /// <summary>The text a value holds: text itself, a native text value, a fenced block or an HTTP response's body.</summary>
        private static string TextOf(object value) => Values.Unwrap(value) switch
        {
            string s => s,
            ISemanticText native => native.Text,
            IConvertibleText source => source.Text,
            FencedFile fence => fence.ToText(),
            IKObject k when k.TryGetMember("text", out object text) && text is string s => s,
            IKObject k when k.TryGetMember("body", out object body) && body is string s => s,
            _ => null,
        };
    }
}

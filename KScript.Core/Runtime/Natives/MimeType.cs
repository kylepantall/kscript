using System.Text;

using KScript.Metadata;

namespace KScript.Runtime
{
    /// <summary>
    /// <c>mime</c>: a media type such as text/html or application/json, lowercased, with any parameters. Media types
    /// sort alphabetically, which groups them by their main type (application/..., image/..., text/...).
    /// </summary>
    public sealed class MimeType : NativeType
    {
        public override string Name => "mime";

        public override string Description => "A media type such as text/html or application/json, lowercased, with any parameters.";

        public override string Example => "application/json";

        public override RawText RawText => RawText.Word;

        public override string JsonFormat => "media-type";

        public override IReadOnlyList<string> StringMethods { get; } = NativeTypes.Searchable.Concat(new[] { "split" }).ToArray();

        public override IReadOnlyList<string> Completions => new[] { "application/json", "text/html", "text/plain", "text/csv", "image/png", "application/octet-stream" };

        public override Equality Equality => Equality.ByText;

        public override Ordering Ordering => Ordering.ByText;

        public override Iteration Iteration => Iteration.None;

        protected override void DeclareOperators(NativeOperators o)
        {
        }

        protected override void DeclareListMembers(NativeListMembers l)
        {
        }

        protected override void DeclareMembers(NativeMembers m)
        {
            const string S = KType.String;
            const string Let = "<let name=\"x\" type=\"mime\" value=\"'text/html; charset=utf-8'\" />\n";
            m.Field("main_type", S, "The part before /: text in text/html. (->type() is mime, as for any value.)", (t, _) => Part(t, "type"), Let + "<echo>{ $x.main_type }</echo>");
            m.Field("subtype", S, "The part after /: html in text/html.", (t, _) => Part(t, "subtype"), Let + "<echo>{ $x.subtype }</echo>");
            m.Field("essence", S, "The type and subtype without parameters: text/html.", (t, _) => Part(t, "essence"), Let + "<echo>{ $x.essence }</echo>");
            m.Field("params", KType.Map, "The parameters as a map: { charset: 'utf-8' }.", (t, _) => new Dictionary<string, object>((Dictionary<string, object>)Part(t, "params")),
                Let + "<echo>{ $x.params }</echo>");
            m.Method("is", "pattern: string", "True when it matches text/html, text/* or */*.", KType.Bool, (t, c) =>
            {
                string[] want = c.Str(0).Trim().ToLowerInvariant().Split('/');
                return want.Length == 2 && (want[0] == "*" || want[0] == (string)Part(t, "type")) && (want[1] == "*" || want[1] == (string)Part(t, "subtype"));
            }, Let + "<echo>{ $x->is('text/*') }</echo>");
        }

        private static object Part(object target, string name) => ((NativeText)target).Part(name);

        /// <summary>Common media types by file extension (without the dot). Anything else is application/octet-stream.</summary>
        private static readonly Dictionary<string, string> ByExtension = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["txt"] = "text/plain", ["md"] = "text/markdown", ["html"] = "text/html", ["htm"] = "text/html", ["css"] = "text/css",
            ["csv"] = "text/csv", ["tsv"] = "text/tab-separated-values", ["xml"] = "application/xml", ["js"] = "text/javascript", ["mjs"] = "text/javascript",
            ["json"] = "application/json", ["yaml"] = "application/yaml", ["yml"] = "application/yaml", ["pdf"] = "application/pdf",
            ["zip"] = "application/zip", ["gz"] = "application/gzip", ["tar"] = "application/x-tar", ["wasm"] = "application/wasm",
            ["png"] = "image/png", ["jpg"] = "image/jpeg", ["jpeg"] = "image/jpeg", ["gif"] = "image/gif", ["webp"] = "image/webp",
            ["svg"] = "image/svg+xml", ["ico"] = "image/x-icon", ["avif"] = "image/avif", ["bmp"] = "image/bmp", ["tif"] = "image/tiff", ["tiff"] = "image/tiff",
            ["mp3"] = "audio/mpeg", ["wav"] = "audio/wav", ["ogg"] = "audio/ogg", ["m4a"] = "audio/mp4", ["mp4"] = "video/mp4", ["webm"] = "video/webm", ["mov"] = "video/quicktime",
            ["woff"] = "font/woff", ["woff2"] = "font/woff2", ["ttf"] = "font/ttf", ["otf"] = "font/otf",
            ["doc"] = "application/msword", ["docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ["xls"] = "application/vnd.ms-excel", ["xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ["ppt"] = "application/vnd.ms-powerpoint", ["pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        };

        /// <summary>The media type for a file name, as a mime value: image/png for photo.png.</summary>
        public static object ForFile(string name)
        {
            string ext = System.IO.Path.GetExtension(name ?? string.Empty).TrimStart('.');
            string type = ByExtension.GetValueOrDefault(ext, "application/octet-stream");
            return new MimeType().Parse(type).Value;
        }

        public override (object Value, string Reason) Parse(string s)
        {
            s = s.Trim();
            string main = s.Split(';')[0].Trim().ToLowerInvariant();
            int slash = main.IndexOf('/');
            if (slash <= 0 || slash == main.Length - 1) return (null, "it needs a type and a subtype, as in text/html");
            bool Token(string t) => t.Length > 0 && t.All(c => char.IsAsciiLetterOrDigit(c) || "!#$&-^_.+".Contains(c));
            string type = main.Substring(0, slash), sub = main.Substring(slash + 1);
            if (!Token(type) || !Token(sub)) return (null, "the type and subtype can only use letters, digits and !#$&-^_.+");
            var parameters = new Dictionary<string, object>();
            var text = new StringBuilder(main);
            foreach (string p in s.Split(';').Skip(1).Select(x => x.Trim()).Where(x => x.Length > 0))
            {
                int eq = p.IndexOf('=');
                if (eq <= 0) return (null, $"'{p}' needs a name and a value, as in charset=utf-8");
                string name = p.Substring(0, eq).Trim().ToLowerInvariant(), value = p.Substring(eq + 1).Trim().Trim('"');
                parameters[name] = value;
                text.Append("; ").Append(name).Append('=').Append(value);
            }
            return (new NativeText("mime", text.ToString(), new Dictionary<string, object>
            {
                ["type"] = type,
                ["subtype"] = sub,
                ["essence"] = main,
                ["params"] = parameters,
            }), null);
        }
    }
}

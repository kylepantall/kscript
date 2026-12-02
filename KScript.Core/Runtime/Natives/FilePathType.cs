using KScript.Metadata;

namespace KScript.Runtime
{
    /// <summary>
    /// <c>file_path</c>: where a file or folder is, written without quotes as ./data/input.txt (from the script's
    /// folder), ../shared/rates.json (from the folder above) or ~/notes.md (from the home folder). Quoted text works
    /// too, for an absolute path or one with spaces: 'C:\Reports\May 2026.pdf'. Every command that takes a path
    /// takes one, and the editor suggests the files and folders that are there as you type.
    /// </summary>
    public sealed class FilePathType : NativeType
    {
        public override string Name => "file_path";

        public override bool HasLiteralForm => true;

        public override string Description => "Where a file or folder is: ./data/input.txt from the script's folder, ../shared/rates.json from the folder above, or ~/notes.md from the home folder. Quote one that is absolute or has spaces: '/var/log/app.log', 'C:\\Reports\\May 2026.pdf'.";

        public override string Example => "./data/input.txt";

        public override RawText RawText => RawText.Word;

        // data.txt on its own is a name (or a mistake), never a path: a path starts ./, ../ or ~/, or is quoted.
        public override bool TakesBareWords => false;

        public override IReadOnlyList<string> StringMethods => NativeTypes.Searchable.Concat(new[] { "split", "lower", "upper", "replace" }).ToArray();

        public override IReadOnlyList<string> Completions => new[] { "./" };

        public override Equality Equality => Equality.ByText;

        public override Ordering Ordering => Ordering.ByText;

        public override Iteration Iteration => Iteration.None;

        /// <summary>
        /// The files and folders where the path typed so far points: after ./da, those in the script's folder whose
        /// names start da; after ./data/, those in data. A folder ends in / so the next name can follow. Names
        /// starting with a dot (.git, .env) only show once a dot is typed.
        /// </summary>
        public override IEnumerable<NativeValueSuggestion> Suggest(NativeValueContext context)
        {
            string typed = context.Typed ?? string.Empty;
            string scriptFolder = context.DocumentPath != null ? System.IO.Path.GetDirectoryName(context.DocumentPath) : null;
            if (typed.Length == 0 || !(typed.StartsWith('.') || typed.StartsWith('~')))
            {
                typed = "./";
            }
            int slash = typed.LastIndexOf('/');
            if (slash < 0)
            {
                // . or .. or ~ so far: offer where each one starts.
                return new[] { "./", "../", "~/" }.Where(v => v.StartsWith(typed, StringComparison.Ordinal)).Select(v => new NativeValueSuggestion(v, "folder") { Continues = true });
            }
            string folderWritten = typed.Substring(0, slash + 1);
            string partial = typed.Substring(slash + 1);
            string folder = folderWritten.StartsWith('~')
                ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), folderWritten.Substring(Math.Min(2, folderWritten.Length)))
                : scriptFolder == null ? null : System.IO.Path.GetFullPath(System.IO.Path.Combine(scriptFolder, folderWritten));
            if (folder == null) return Array.Empty<NativeValueSuggestion>();
            return context.ListFolder(folder)
                .Select(entry => (Name: System.IO.Path.GetFileName(entry.TrimEnd('/', '\\')), IsFolder: entry.EndsWith('/') || entry.EndsWith('\\')))
                .Where(e => e.Name.Length > 0 && (partial.StartsWith('.') || !e.Name.StartsWith('.')) && e.Name.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
                .Where(e => e.Name.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or '~' or '%'))
                .OrderBy(e => e.IsFolder ? 0 : 1).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .Select(e => new NativeValueSuggestion(folderWritten + e.Name + (e.IsFolder ? "/" : string.Empty), e.IsFolder ? "folder" : "file") { Continues = e.IsFolder });
        }

        protected override void DeclareOperators(NativeOperators o)
        {
            const string P = "file_path";
            o.Binary("+", P, "string", P, "The path with more names added after a /: ./data + 'input.txt' is ./data/input.txt.", (a, b) => Join(a, (string)b));
        }

        protected override void DeclareListMembers(NativeListMembers l)
        {
        }

        protected override void DeclareMembers(NativeMembers m)
        {
            const string S = KType.String, L = KType.List;
            const string Let = "$p: file_path = ./reports/may/summary.final.pdf\n";
            m.Field("name", S, "The last name, extension included: summary.pdf in ./reports/summary.pdf.", (t, _) => Last(t), Let + "echo $p.name");
            m.Field("stem", S, "The last name without its extension: summary in ./reports/summary.pdf, summary.final in summary.final.pdf.", (t, _) => Stem(Last(t)), Let + "echo $p.stem");
            m.Field("extension", S, "The extension after the last dot, without the dot: pdf in ./reports/summary.pdf, or '' when there is none.", (t, _) => Extension(Last(t)), Let + "echo $p.extension");
            m.Field("folder", "file_path", "The path of the folder it is in: ./reports for ./reports/summary.pdf, and null for ./ itself.", (t, _) =>
            {
                List<string> parts = Segments(t);
                return parts.Count <= 1 ? null : Of(string.Join("/", parts.Take(parts.Count - 1)));
            }, Let + "echo $p.folder");
            m.Field("segments", L, "The names in order, as written: ['.', 'reports', 'summary.pdf'] for ./reports/summary.pdf.", (t, _) => Segments(t).Cast<object>().ToList(), Let + "echo $p.segments");
        }

        /// <summary>Any text that names a place: not empty, and without control characters. It is kept as written.</summary>
        public override (object Value, string Reason) Parse(string s)
        {
            s = s.Trim();
            if (s.Length == 0) return (null, "it is empty");
            if (s.Any(char.IsControl)) return (null, "it has a control character, such as a new line or a tab, in it");
            return (Of(s), null);
        }

        internal static NativeText Of(string text) =>
            new NativeText("file_path", text, new Dictionary<string, object> { ["segments"] = Split(text).Cast<object>().ToList() });

        private static List<string> Split(string text)
        {
            var parts = text.Split('/', '\\').ToList();
            // ./data/ is the folder data: a closing / adds no name.
            while (parts.Count > 1 && parts[^1].Length == 0) parts.RemoveAt(parts.Count - 1);
            return parts;
        }

        private static List<string> Segments(object t) => ((List<object>)((NativeText)t).Part("segments")).Cast<string>().ToList();

        private static string Last(object t) => Segments(t).LastOrDefault(p => p.Length > 0) ?? string.Empty;

        private static string Stem(string name)
        {
            int dot = name.LastIndexOf('.');
            return dot <= 0 ? name : name.Substring(0, dot);
        }

        private static string Extension(string name)
        {
            int dot = name.LastIndexOf('.');
            return dot <= 0 ? string.Empty : name.Substring(dot + 1);
        }

        private static object Join(object path, string more)
        {
            string text = ((NativeText)path).Text.TrimEnd('/', '\\');
            return Of(text + "/" + more.TrimStart('/', '\\'));
        }
    }
}

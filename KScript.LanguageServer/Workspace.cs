using KScript.Language.Analysis;
using KScript.Syntax;
using KScript.Syntax.Markup;

namespace KScript.LanguageServer
{
    public sealed class OpenDocument
    {
        public string Uri { get; set; }
        public string Path { get; set; }
        public string LanguageId { get; set; }
        public string Text { get; set; }
        public int Version { get; set; }
        public DocumentAnalysis Analysis { get; set; }

        /// <summary>
        /// The path the document is analysed as. A new, unsaved .kscript file has no path, and the parser is chosen by
        /// the file name, so it is given one in a folder that doesn't exist: nothing on disk is read for it.
        /// </summary>
        public string AnalysisPath => Path ?? (LanguageId == "kscript-code" ? UntitledCodePath : null);

        private static readonly string UntitledCodePath =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kscript-untitled-" + Guid.NewGuid().ToString("N"), "untitled.kscript");

        public DocumentKind Kind => Path != null ? MarkupParser.KindFromPath(Path) : LanguageId switch
        {
            "html" => DocumentKind.Page,
            "markdown" => DocumentKind.Markdown,
            _ => DocumentKind.Script,
        };
    }

    /// <summary>The documents open in the editor, layered over the disk so imports and components see unsaved edits.</summary>
    public sealed class Workspace : IFileSystem
    {
        private readonly Dictionary<string, OpenDocument> documents = new Dictionary<string, OpenDocument>(StringComparer.Ordinal);
        private readonly IFileSystem disk;

        public Workspace(IFileSystem disk = null) => this.disk = disk ?? DiskFileSystem.Instance;

        public IEnumerable<OpenDocument> Documents => documents.Values;

        public OpenDocument Get(string uri) => uri != null && documents.TryGetValue(uri, out OpenDocument d) ? d : null;

        public OpenDocument Open(string uri, string languageId, string text, int version)
        {
            OpenDocument doc = new OpenDocument { Uri = uri, Path = UriToPath(uri), LanguageId = languageId, Text = text, Version = version };
            documents[uri] = doc;
            return doc;
        }

        public void Close(string uri) => documents.Remove(uri);

        /// <summary>True when the file at a path is open in the editor (its text here may not be saved yet).</summary>
        public bool IsOpen(string path) => ByPath(path) != null;

        private OpenDocument ByPath(string path) =>
            path == null ? null : documents.Values.FirstOrDefault(d => d.Path != null && string.Equals(System.IO.Path.GetFullPath(d.Path), System.IO.Path.GetFullPath(path), PathComparison));

        private static StringComparison PathComparison => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        public bool FileExists(string path) => ByPath(path) != null || disk.FileExists(path);

        public bool DirectoryExists(string path) => disk.DirectoryExists(path);

        public string ReadText(string path) => ByPath(path)?.Text ?? disk.ReadText(path);

        public IEnumerable<string> ListFiles(string directory, string pattern) => disk.ListFiles(directory, pattern);

        public IEnumerable<string> ListDirectories(string directory) => disk.ListDirectories(directory);

        public static string UriToPath(string uri)
        {
            if (uri == null || !uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            try
            {
                return new Uri(uri).LocalPath;
            }
            catch (UriFormatException)
            {
                return null;
            }
        }

        public static string PathToUri(string path) => new Uri(System.IO.Path.GetFullPath(path)).AbsoluteUri;
    }
}

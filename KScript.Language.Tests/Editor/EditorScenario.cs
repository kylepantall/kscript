using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Language.Rules;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// One thing a person does in the editor, in a file of the fixture project (Fixtures/project): an edit with a
    /// ‸ caret, and what the editor must then offer or report. Scenarios are written as the editor should behave, like
    /// TypeScript's fourslash tests. One that still fails names the change that will fix it in <see cref="Pending"/>.
    /// </summary>
    public sealed record EditorScenario(string Id, string File, string Find, string Replace, EditorCheck Check)
    {
        /// <summary>The change that will make this scenario pass, while it still fails; null once it passes.</summary>
        public string Pending { get; init; }

        public EditorScenario Until(string change) => this with { Pending = change };

        public override string ToString() => Id;
    }

    /// <summary>A check run against the edited document; it returns why it failed, or null.</summary>
    public delegate string EditorCheck(EditorContext context);

    /// <summary>The fixture project with one file edited, analysed the way the language server analyses it.</summary>
    public sealed class EditorContext
    {
        public static readonly string Root = System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "project");

        private readonly Lazy<DocumentAnalysis> analysis;

        public EditorContext(EditorScenario scenario)
        {
            Path = System.IO.Path.GetFullPath(System.IO.Path.Combine(Root, scenario.File));
            // A Windows checkout may give the fixture CRLF line endings; scenarios are written with \n.
            string original = File.Exists(Path) ? File.ReadAllText(Path).Replace("\r\n", "\n", StringComparison.Ordinal) : string.Empty;
            string edited;
            if (scenario.Find == null)
            {
                edited = scenario.Replace ?? original;
            }
            else
            {
                int at = original.IndexOf(scenario.Find, StringComparison.Ordinal);
                if (at < 0) throw new InvalidOperationException($"{scenario.Id}: '{scenario.Find}' isn't in {scenario.File}.");
                edited = original.Substring(0, at) + scenario.Replace + original.Substring(at + scenario.Find.Length);
            }
            int caret = edited.IndexOf(TestHelpers.Caret);
            Offset = caret;
            Text = caret >= 0 ? edited.Remove(caret, 1) : edited;
            Files = new OverlayFiles(DiskFileSystem.Instance, Path, Text);
            Service = new LanguageService(files: Files);
            analysis = new Lazy<DocumentAnalysis>(() => Service.Analyze(Text, Path, rules: DocumentRules.ForProject(Root, Files)));
        }

        public string Path { get; }
        public string Text { get; }

        /// <summary>The caret's offset, or -1 when the scenario has none.</summary>
        public int Offset { get; }

        public IFileSystem Files { get; }
        public LanguageService Service { get; }
        public DocumentAnalysis Analysis => analysis.Value;

        public int RequireCaret() => Offset >= 0 ? Offset : throw new InvalidOperationException("This check needs a ‸ caret.");

        /// <summary>The line a span or offset is on, counted from 1, for messages.</summary>
        public int LineOf(int offset) => Analysis.Source.GetPosition(offset).Line + 1;

        public string Relative(string path) => System.IO.Path.GetRelativePath(Root, path).Replace('\\', '/');

        public string DescribeDiagnostics() => Analysis.Diagnostics.Count == 0 ? "(none)"
            : string.Join("; ", Analysis.Diagnostics.Select(d => $"{LineOf(d.Span.Start)}: {d.Severity} {d.Code} {d.Message}"));
    }

    /// <summary>The disk, with one file's text replaced by the text being edited.</summary>
    internal sealed class OverlayFiles : IFileSystem
    {
        private readonly IFileSystem disk;
        private readonly string path;
        private readonly string text;

        public OverlayFiles(IFileSystem disk, string path, string text)
        {
            this.disk = disk;
            this.path = Path.GetFullPath(path);
            this.text = text;
        }

        private bool IsEdited(string p) => p != null && string.Equals(Path.GetFullPath(p), path, StringComparison.Ordinal);

        public bool FileExists(string p) => IsEdited(p) || disk.FileExists(p);

        public bool DirectoryExists(string p) => disk.DirectoryExists(p) || Path.GetDirectoryName(path) == Path.GetFullPath(p);

        public string ReadText(string p) => IsEdited(p) ? text : disk.ReadText(p);

        public IEnumerable<string> ListFiles(string directory, string pattern)
        {
            List<string> found = disk.ListFiles(directory, pattern).ToList();
            if (Path.GetDirectoryName(path) == Path.GetFullPath(directory) && !found.Any(IsEdited)
                && System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern ?? "*", Path.GetFileName(path)))
                found.Add(path);
            return found;
        }

        public IEnumerable<string> ListDirectories(string directory) => disk.ListDirectories(directory);
    }
}

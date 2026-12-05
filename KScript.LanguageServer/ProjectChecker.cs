using KScript.Language.Analysis;
using KScript.Language.Catalog;
using KScript.Language.Rules;
using KScript.Projects;
using KScript.Syntax;
using KScript.Syntax.Text;
using KScript.Syntax.Markup;

namespace KScript.LanguageServer
{
    /// <summary>
    /// The one place a KScript file's problems are worked out, for <c>kscript check</c> and the editor alike: which
    /// files a project covers, the analysis with the project's rules, its lint settings, and the cache of what each
    /// file gave last time. Both go through here, so the editor's Problems panel and kscript check can't disagree.
    /// </summary>
    public sealed class ProjectChecker
    {
        private readonly IFileSystem files;
        private readonly LanguageCatalog catalog;
        private readonly bool all;

        // In a project, a file is analysed again only when it, or something its last analysis read, changed.
        private readonly Dictionary<string, CheckCache> caches = new Dictionary<string, CheckCache>(StringComparer.Ordinal);
        private readonly Dictionary<string, (ProjectConfig Config, string Key)> settingsKeys = new Dictionary<string, (ProjectConfig, string)>(StringComparer.Ordinal);

        /// <param name="files">What files are read through: the disk for kscript check, the editor's open files over it for the editor.</param>
        /// <param name="all">Analyse every file, rather than reuse what the last check found in files nothing has changed for.</param>
        public ProjectChecker(IFileSystem files = null, LanguageCatalog catalog = null, bool all = false)
        {
            this.files = files ?? DiskFileSystem.Instance;
            this.catalog = catalog ?? LanguageCatalog.Default;
            this.all = all;
        }

        /// <summary>
        /// A file's problems as plain values for <c>@check_script()</c> in KScript.Test: checked with its project's
        /// settings, even when lint.exclude leaves it out, and never through the cache.
        /// </summary>
        public static IReadOnlyList<Dictionary<string, object>> ProblemsAsValues(string path)
        {
            string text = File.ReadAllText(path);
            ProjectConfig config = ProjectConfig.FindAndLoad(Path.GetDirectoryName(path));
            var source = new SourceText(text);
            return new ProjectChecker(all: true).Analyze(text, path, config, lintPath: null).Diagnostics
                .OrderBy(d => d.Span.Start)
                .Select(d =>
                {
                    LinePosition at = source.GetPosition(d.Span.Start);
                    LinePosition end = source.GetPosition(d.Span.End);
                    return new Dictionary<string, object>
                    {
                        ["line"] = (double)(at.Line + 1),
                        ["column"] = (double)(at.Character + 1),
                        ["end_line"] = (double)(end.Line + 1),
                        ["end_column"] = (double)(end.Character + 1),
                        ["severity"] = d.Severity.ToString().ToLowerInvariant(),
                        ["code"] = d.Code,
                        ["message"] = (string)d.Message,
                        ["fixes"] = d.Fixes.Select(f => (object)f.Title).ToList(),
                    };
                }).ToList();
        }

        /// <summary>How many files came from the cache in this check.</summary>
        public int Reused => caches.Values.Sum(c => c.Reused);

        /// <summary>
        /// A file's analysis with its project's rules (rules.kscript) and lint settings (kscript.json) applied: what the
        /// editor shows for an open file. <paramref name="lintPath"/> is null for a file named on the command line,
        /// which is checked even when lint.exclude covers it.
        /// </summary>
        public DocumentAnalysis Analyze(string text, string path, ProjectConfig config, DocumentKind? kind = null, string lintPath = "") =>
            Lint(Analyze(text, path, config, files, catalog, kind), config, lintPath == string.Empty ? path : lintPath);

        /// <summary>
        /// The problems in a file, as kscript check reports them and the editor lists them for files that aren't open:
        /// from the cache when nothing the file's last analysis read has changed.
        /// </summary>
        public List<Diagnostic> Problems(string file, string text, ProjectConfig config, bool named = false)
        {
            CheckCache cache = CacheFor(config, out string settings);
            List<Diagnostic> found;
            KScript.Runtime.Timing.TimingFrame timing = KScript.Runtime.Timing.Timings.Phase("analyse", file);
            try
            {
                found = cache != null
                    ? cache.Check(file, text, settings, fs => Analyze(text, file, config, fs, catalog, null).Diagnostics)
                    : Analyze(text, file, config, files, catalog, null).Diagnostics;
            }
            finally
            {
                timing?.Leave();
            }
            timing = KScript.Runtime.Timing.Timings.Phase("lint", file);
            try
            {
                return LintRules.Apply(found, config, named ? null : file);
            }
            finally
            {
                timing?.Leave();
            }
        }

        /// <summary>Starts another check of the same files: what each file read is looked at afresh.</summary>
        public void Refresh()
        {
            foreach (CheckCache cache in caches.Values) cache.Refresh();
        }

        /// <summary>Keeps what was found for next time, in each project's .kscript/cache/check.json.</summary>
        public void Save()
        {
            foreach ((string root, CheckCache cache) in caches) cache.Save(root);
        }

        private static DocumentAnalysis Analyze(string text, string path, ProjectConfig config, IFileSystem files, LanguageCatalog catalog, DocumentKind? kind) =>
            Analyzer.Analyze(text, path, files, catalog, kind, DocumentRules.ForProject(config?.Directory, files));

        private static DocumentAnalysis Lint(DocumentAnalysis analysis, ProjectConfig config, string path)
        {
            LintRules.Apply(analysis.Diagnostics, config, path);
            return analysis;
        }

        private CheckCache CacheFor(ProjectConfig config, out string settings)
        {
            settings = null;
            if (config?.FilePath == null) return null;
            string root = Path.GetFullPath(config.Directory);
            if (!caches.TryGetValue(root, out CheckCache cache)) caches[root] = cache = all ? CheckCache.Empty(files) : CheckCache.Load(root, files);
            // The settings are part of what a file's problems depend on; a changed kscript.json is a new config.
            if (!settingsKeys.TryGetValue(root, out var known) || !ReferenceEquals(known.Config, config))
                settingsKeys[root] = known = (config, KScript.Runtime.Dependencies.SourceFingerprint.Hash(CheckCommand.DescribeConfig(config)));
            settings = known.Key;
            return cache;
        }

        #region Which files

        /// <summary>
        /// The files a folder check covers. Files inside a project (below a kscript.json) follow its lint.include and
        /// lint.exclude; other files are scripts, plus .html and .md pages when the folder looks like a site.
        /// </summary>
        /// <param name="configFor">The project a folder is in (null for none).</param>
        public static IEnumerable<string> FilesIn(string folder, Func<string, ProjectConfig> configFor, IFileSystem files = null)
        {
            files ??= DiskFileSystem.Instance;
            // .html and .md files are pages only in a kscript serve site; elsewhere they are left alone.
            bool site = IsSite(folder, files);
            var projectByDir = new Dictionary<string, ProjectConfig>(StringComparer.Ordinal);

            foreach (string f in AllFiles(folder, files))
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(f));
                if (!projectByDir.TryGetValue(dir, out ProjectConfig config))
                {
                    projectByDir[dir] = config = configFor(dir);
                }

                if (config != null)
                {
                    if (!config.IsExcluded(f) && config.IsIncluded(f))
                    {
                        yield return f;
                    }
                    continue;
                }

                // _templates/ holds `kscript make` templates ({{ }} placeholders), not runnable files.
                if (Path.GetRelativePath(folder, f).Replace('\\', '/').Split('/').Contains("_templates"))
                {
                    continue;
                }
                if (IsScriptName(f) || (site && IsPageName(f)))
                {
                    yield return f;
                }
            }
        }

        private static IEnumerable<string> AllFiles(string folder, IFileSystem files)
        {
            var pending = new Stack<string>();
            pending.Push(folder);
            while (pending.Count > 0)
            {
                string dir = pending.Pop();
                foreach (string file in files.ListFiles(dir, "*")) yield return file;
                foreach (string sub in files.ListDirectories(dir)) pending.Push(sub);
            }
        }

        /// <summary>
        /// The projects (folders holding a kscript.json) an editor folder shows: the one it is in, or else the ones
        /// inside it, looked for a few folders deep, past hidden folders, bin, obj and node_modules.
        /// </summary>
        public static IEnumerable<string> ProjectsIn(string folder, IFileSystem files = null, int depth = 4)
        {
            files ??= DiskFileSystem.Instance;
            for (string dir = folder; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                if (files.FileExists(Path.Combine(dir, ProjectConfig.FileName)))
                {
                    return new[] { dir };
                }
            }
            var found = new List<string>();
            var level = new List<string> { folder };
            for (int i = 0; i < depth && level.Count > 0; i++)
            {
                var next = new List<string>();
                foreach (string dir in level)
                {
                    foreach (string sub in files.ListDirectories(dir).OrderBy(d => d, StringComparer.Ordinal))
                    {
                        string name = Path.GetFileName(sub);
                        if (name.StartsWith('.') || name is "bin" or "obj" or "node_modules") continue;
                        if (files.FileExists(Path.Combine(sub, ProjectConfig.FileName))) found.Add(sub);
                        else next.Add(sub);
                    }
                }
                level = next;
            }
            return found;
        }

        /// <summary>The same markers the editor extension uses to spot a kscript serve site.</summary>
        private static readonly string[] SiteMarkers = { "_components", "_layouts", "_layout.html", ProjectConfig.FileName };

        private static bool IsSite(string folder, IFileSystem files) =>
            SiteMarkers.Any(m => files.DirectoryExists(Path.Combine(folder, m)) || files.FileExists(Path.Combine(folder, m)));

        public static bool IsScriptName(string f) => ScriptFiles.IsScript(f);

        public static bool IsPageName(string f) =>
            f.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

        #endregion
    }
}

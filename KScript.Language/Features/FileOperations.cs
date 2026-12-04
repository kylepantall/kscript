using System.Text.RegularExpressions;
using KScript.Language.Analysis;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;
using KScript.Metadata;

namespace KScript.Language.Features
{
    /// <summary>
    /// Edits that reach other files: finishing a fix that moves a declaration to its own file, and the import
    /// paths, file names and tags that follow when a file or a type is renamed.
    /// </summary>
    public sealed partial class LanguageService
    {
        private static readonly Regex ImportPath = new Regex(@"^([ \t]*import[ \t]+"")([^""\r\n]+)("")", RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex XmlImportPath = new Regex(@"(<import\b[^>]*?\bpath="")([^""]+)("")", RegexOptions.Compiled);

        /// <summary>
        /// A fix as the editor applies it. One that moves a declaration also imports the new file in the other files
        /// that use the name, and the new file keeps only the imports it uses.
        /// </summary>
        internal QuickFix Finish(DocumentAnalysis analysis, QuickFix fix)
        {
            if (fix.Moves == null || analysis.Path == null) return fix;
            FileChange created = fix.Files.FirstOrDefault(f => f.Kind == FileChangeKind.Create);
            if (created == null) return fix;
            var files = new List<FileChange>();
            foreach (FileChange f in fix.Files)
                files.Add(f == created ? FileChange.Create(created.Path, WithoutUnusedImports(created.Path, created.Contents)) : f);

            // The file the declaration leaves: the one the fix edits, or this one.
            string source = fix.Files.FirstOrDefault(f => f.Kind == FileChangeKind.Edit)?.Path ?? Path.GetFullPath(analysis.Path);
            var touched = new HashSet<string>(fix.Files.Select(f => f.Path).Append(Path.GetFullPath(analysis.Path)), StringComparer.Ordinal);
            string root = ProjectRoot(Path.GetDirectoryName(source));
            var word = new Regex($@"(?<![\w$@.]){Regex.Escape(fix.Moves)}\b");
            foreach (string user in ProjectScripts(root, ScriptExtensions))
            {
                string full = Path.GetFullPath(user);
                if (touched.Contains(full) || !ScriptFiles.IsScript(full) || Files.ReadText(full) is not string text || !word.IsMatch(text)) continue;
                MarkupDocument markup = MarkupParser.Parse(new SourceText(text), MarkupParser.KindFromPath(full), full);
                string dir = Path.GetDirectoryName(full);
                bool importsSource = Imports(markup, dir).Contains(source);
                if (!importsSource || Imports(markup, dir).Contains(created.Path)) continue;
                TextChange import = DeclarationMove.ImportChange(markup, DeclarationMove.Relative(dir, created.Path));
                if (import != null) files.Add(FileChange.Edit(full, import));
            }
            return new QuickFix(fix.Title, fix.Changes.ToArray()) { Files = files, Moves = fix.Moves };
        }

        /// <summary>The files a parsed script imports by path, as full paths.</summary>
        private static IEnumerable<string> Imports(MarkupDocument markup, string directory) =>
            markup.RootElements.FirstOrDefault()?.ChildElements.Where(c => c.Name == "import")
                .Select(c => c.GetAttributeValue("path")?.Trim()).Where(p => !string.IsNullOrEmpty(p) && !p.Contains('{'))
                .Select(p => Path.GetFullPath(Path.Combine(directory, p))) ?? Enumerable.Empty<string>();

        /// <summary>A new file's text with the import lines it doesn't use taken out, by analysing it where it will be.</summary>
        private string WithoutUnusedImports(string path, string contents)
        {
            DocumentAnalysis made = Analyzer.Analyze(contents, path, Files, Catalog);
            var unused = made.Diagnostics.Where(d => d.Code == DiagnosticCodes.UnusedImport)
                .Select(d => made.Source.GetPosition(d.Span.Start).Line).ToHashSet();
            if (unused.Count == 0) return contents;
            var lines = contents.Split('\n').Where((line, i) => !unused.Contains(i)).ToList();
            string text = string.Join("\n", lines);
            // No imports left: the declaration starts the file.
            return Regex.IsMatch(text, @"^\s*import\b") ? text : text.TrimStart('\n');
        }

        /// <summary>
        /// The import paths to change when files are renamed or moved: each file that imports a moved file by path,
        /// and each moved file whose own relative imports now start from another folder.
        /// </summary>
        public List<(string Path, TextChange Change)> RenameFileEdits(IReadOnlyList<(string OldPath, string NewPath)> moves, string projectFolder = null)
        {
            var edits = new List<(string, TextChange)>();
            if (moves.Count == 0) return edits;
            var moved = moves.ToDictionary(m => Path.GetFullPath(m.OldPath), m => Path.GetFullPath(m.NewPath), StringComparer.Ordinal);
            string root = projectFolder ?? ProjectRoot(Path.GetDirectoryName(moved.Keys.First()));
            // A folder that moves takes its files with it.
            string Moved(string full)
            {
                if (moved.TryGetValue(full, out string to)) return to;
                foreach ((string from, string target) in moved)
                {
                    string prefix = from.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (full.StartsWith(prefix, StringComparison.Ordinal)) return Path.Combine(target, full.Substring(prefix.Length));
                }
                return null;
            }
            foreach (string each in ProjectScripts(root, ScriptExtensions.Concat(PageExtensions).ToArray()))
            {
                string full = Path.GetFullPath(each);
                if (Files.ReadText(full) is not string text) continue;
                // A script imports from its own folder, a page from the site's root.
                bool script = ScriptFiles.IsScript(full);
                string dir = script ? Path.GetDirectoryName(full) : TemplateContracts.SiteRoot(Files, Path.GetDirectoryName(full));
                string newDir = script ? Path.GetDirectoryName(Moved(full) ?? full) : dir;
                foreach (Match m in ImportPath.Matches(text).Concat(XmlImportPath.Matches(text)))
                {
                    string written = m.Groups[2].Value;
                    if (written.Contains('{') || written.StartsWith("KScript.", StringComparison.Ordinal)) continue;
                    string target = Path.GetFullPath(Path.Combine(dir, written.TrimStart('/')));
                    string now = Moved(target) ?? target;
                    if (now == target && newDir == dir) continue;
                    string relative = DeclarationMove.Relative(newDir, now);
                    if (!script && written.StartsWith('/')) relative = "/" + relative;
                    if (relative != written) edits.Add((full, new TextChange(new TextSpan(m.Groups[2].Index, m.Groups[2].Length), relative)));
                }
            }
            return edits;
        }

        /// <summary>
        /// When a type is renamed, the file named after it is renamed too (types/post.kscript for Post), and a
        /// component's tag follows in the pages (<c>&lt;note-card&gt;</c> for NoteCard). Adds both to the result.
        /// </summary>
        private void FollowFileConventions(DocumentAnalysis analysis, Symbol symbol, string newName, RenameResult result)
        {
            if (!symbol.IsTypeDeclaration || symbol.DeclaringElement == null) return;
            string file = symbol.SourcePath ?? analysis.Path;
            if (file == null) return;
            file = Path.GetFullPath(file);
            string ext = file.EndsWith(".ks.xml", StringComparison.OrdinalIgnoreCase) ? ".ks.xml" : Path.GetExtension(file);
            string stem = Path.GetFileName(file)[..^ext.Length];
            if (stem != KebabName(symbol.Name)) return;
            string renamed = Path.Combine(Path.GetDirectoryName(file), KebabName(newName) + ext);
            if (Files.FileExists(renamed)) return;
            result.FileRenames.Add((file, renamed));

            // A component's tag in the pages, and a component file's import paths, follow it.
            string oldTag = KebabName(symbol.Name), newTag = KebabName(newName);
            MarkupDocument declaring = symbol.SourcePath == null ? analysis.Markup : null;
            bool component = declaring != null ? ComponentScript.FindType(declaring, symbol.Name) != null
                : Files.ReadText(file) is string declared && ComponentScript.FindType(MarkupParser.Parse(new SourceText(declared), MarkupParser.KindFromPath(file), file), symbol.Name) != null;
            if (!component) return;
            var tag = new Regex($@"(</?){Regex.Escape(oldTag)}(?=[\s/>])");
            foreach (string page in ProjectScripts(ProjectRoot(Path.GetDirectoryName(file)), ScriptExtensions.Concat(PageExtensions).ToArray()))
            {
                string full = Path.GetFullPath(page);
                if (Files.ReadText(full) is not string text) continue;
                foreach (Match m in tag.Matches(text))
                    result.OtherFileChanges.Add((full, new TextChange(new TextSpan(m.Index + m.Groups[1].Length, oldTag.Length), newTag)));
            }
        }

        /// <summary>
        /// The declarations in the project's own files under <paramref name="root"/>, one per name, with their kind;
        /// null when the folder has no kscript.json.
        /// </summary>
        private List<(string Name, string Path, string Kind)> ProjectDeclarationsIn(string root)
        {
            string file = Path.Combine(root, KScript.Projects.ProjectConfig.FileName);
            if (!Files.FileExists(file)) return null;
            KScript.Projects.ProjectConfig config = null;
            try { config = Files.ReadText(file) is string json ? KScript.Projects.ProjectConfig.Parse(json, file) : null; }
            catch (KScript.Projects.ProjectConfigException) { }
            return ProjectDeclarations.Find(Files, root, config)
                .DistinctBy(d => d.Name)
                .Select(d => (d.Name, d.Path, ProjectDeclarations.KindIn(Files, d.Path, d.Name) ?? "type"))
                .ToList();
        }

        /// <summary>
        /// The types, models, enums and errors the project keeps in files of their own that this script doesn't see
        /// yet, each with the import that brings it in. A file this script already imports with an alias gives its
        /// names through the alias (<c>colours.NoteColor</c>), with no second import. <paramref name="kinds"/> keeps
        /// only some kinds of declaration (enum for a migration's values:).
        /// </summary>
        private List<CompletionItem> ProjectTypeCompletions(DocumentAnalysis analysis, TextSpan replace, params string[] kinds)
        {
            var items = new List<CompletionItem>();
            if (analysis.Path == null || analysis.Kind != DocumentKind.Script || analysis.Markup.Syntax != SourceSyntax.Code) return items;
            string self = Path.GetFullPath(analysis.Path);
            string here = Path.GetDirectoryName(self);
            string root = ProjectRoot(here);
            var declarations = (List<(string Name, string Path, string Kind)>)analysis.ProjectScans.GetOrAdd("declarations|" + root, _ => ProjectDeclarationsIn(root));
            if (declarations == null) return items;
            var known = analysis.Symbols.Where(s => s.Alias == null && (s.IsTypeDeclaration || s.EnumValues != null || s.Shape.Type == KType.Type)).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
            var imported = Imports(analysis.Markup, here).ToHashSet(StringComparer.Ordinal);
            foreach ((string name, string path, string kind) in declarations)
            {
                if (path == self || known.Contains(name)) continue;
                if (kinds.Length > 0 && !kinds.Contains(kind)) continue;
                if (ImportAlias.For(analysis.Symbols, path) is Symbol alias)
                {
                    // Already imported as colours: colours.NoteColor, with nothing to add.
                    items.Add(new CompletionItem
                    {
                        Label = alias.Name + "." + name,
                        Kind = CompletionKind.Value,
                        Detail = $"{kind} (from {alias.Name})",
                        FilterText = name,
                        ReplaceSpan = replace,
                        SortText = "3" + name,
                    });
                    continue;
                }
                if (imported.Contains(path)) continue;
                string relative = DeclarationMove.Relative(here, path);
                TextChange import = DeclarationMove.ImportChange(analysis.Markup, relative);
                if (import == null || replace.Contains(import.Span.Start)) continue;
                items.Add(new CompletionItem
                {
                    Label = name,
                    Kind = CompletionKind.Value,
                    Detail = $"{kind} (import \"{relative}\")",
                    ReplaceSpan = replace,
                    SortText = "4" + name,
                    AdditionalEdits = new[] { import },
                });
            }
            return items;
        }

        /// <summary>OrderStatus -> order-status, the name kscript make gives a type's file.</summary>
        private static string KebabName(string name) => KScript.Syntax.Text.NameCase.Kebab(name);
    }
}

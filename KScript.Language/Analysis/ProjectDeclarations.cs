using System.Text.RegularExpressions;
using KScript.Projects;
using KScript.Syntax.Markup;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// The types, models, enums and errors a project keeps in their own files (types/, models/, errors/, or
    /// kscript.json's paths), found by reading those folders: what an import fix and import completion offer.
    /// </summary>
    internal static class ProjectDeclarations
    {
        /// <summary>The folders a declaration of its own lives in, by kscript.json's paths name.</summary>
        internal static readonly string[] Folders = { "types", "models", "errors" };

        private static readonly Regex Declaration = new Regex(@"^[ \t]*(type|model|enum|error)[ \t]+([A-Z][A-Za-z0-9_]*)\b", RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>What a project file declares a name as: type, model, enum or error. Null when it doesn't.</summary>
        internal static string KindIn(IFileSystem files, string path, string name) =>
            files.ReadText(path) is string text ? Declaration.Matches(text).FirstOrDefault(m => m.Groups[2].Value == name)?.Groups[1].Value : null;

        /// <summary>
        /// The declarations in the project's folders, by name and file. With <paramref name="name"/>, only that one:
        /// its conventional file (models/post.kscript) is read first, and a scan of the folders says what it found.
        /// </summary>
        internal static IEnumerable<(string Name, string Path)> Find(IFileSystem files, string projectDir, ProjectConfig config, string name = null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string folder in Folders)
            {
                string dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(projectDir, (config?.PathFor(folder) ?? folder).Trim('/', '\\')));
                if (!files.DirectoryExists(dir)) continue;
                var pending = new Stack<string>();
                pending.Push(dir);
                while (pending.Count > 0)
                {
                    string current = pending.Pop();
                    foreach (string sub in files.ListDirectories(current)) pending.Push(sub);
                    foreach (string path in files.ListFiles(current, "*").Where(ScriptFiles.IsScript).OrderBy(p => p, StringComparer.Ordinal))
                    {
                        if (!seen.Add(path)) continue;
                        string text = name == null ? files.ReadText(path) : files.ReadToScan(path);
                        if (text == null) continue;
                        if (name != null)
                        {
                            // The scan records whether the name is in the file at all, as the check cache tests it again.
                            // Where it is, whether the file declares it depends on the whole text, so that is recorded too.
                            bool mentioned = text.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
                            files.Scanned(path, name, mentioned);
                            if (!mentioned) continue;
                            files.Used(path, text);
                            if (Declaration.Matches(text).Any(m => m.Groups[2].Value == name)) yield return (name, path);
                            continue;
                        }
                        foreach (Match m in Declaration.Matches(text)) yield return (m.Groups[2].Value, path);
                    }
                }
            }
        }
    }
}

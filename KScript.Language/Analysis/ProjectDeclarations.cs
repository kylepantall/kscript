using System.Text.RegularExpressions;
using KScript.Projects;
using KScript.Syntax.Markup;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// The types, models, enums and errors a project declares in files that others import: first those kept in their
    /// own folders (types/, models/, errors/, or kscript.json's paths), then any declared at the top level of the
    /// project's other scripts (<c>type number_entry</c> in puzzle_input.kscript). What an import fix and import
    /// completion offer.
    /// </summary>
    internal static class ProjectDeclarations
    {
        /// <summary>The folders a declaration of its own lives in, by kscript.json's paths name.</summary>
        internal static readonly string[] Folders = { "types", "models", "errors" };

        private static readonly Regex Declaration = new Regex(@"^[ \t]*(type|model|enum|error)[ \t]+([A-Za-z_][A-Za-z0-9_]*)\b", RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>A declaration at the top level of any other script: not indented, so a nested one isn't taken.</summary>
        private static readonly Regex TopLevel = new Regex(@"^(type|model|enum|error)[ \t]+([A-Za-z_][A-Za-z0-9_]*)\b", RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>The most other script files read, so a huge folder can't stall the editor.</summary>
        private const int MaxFiles = 300;

        /// <summary>Folders that hold no project scripts of their own, or none that are imported for their types.</summary>
        private static readonly HashSet<string> Skipped = new HashSet<string>(StringComparer.Ordinal) { "node_modules", "bin", "obj", "_templates", "_components", "vendor", "tests" };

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

            // Then the rest of the project's scripts: a type can live next to the code that uses it.
            int count = 0;
            var others = new Queue<(string Dir, int Depth)>();
            others.Enqueue((System.IO.Path.GetFullPath(projectDir), 0));
            while (others.Count > 0)
            {
                (string dir, int depth) = others.Dequeue();
                foreach (string path in files.ListFiles(dir, "*").Where(ScriptFiles.IsScript).Where(ScriptFiles.IsCode).OrderBy(p => p, StringComparer.Ordinal))
                {
                    if (ScriptFiles.IsTest(path) || !seen.Add(path)) continue;
                    if (++count > MaxFiles) yield break;
                    string text = name == null ? files.ReadText(path) : files.ReadToScan(path);
                    if (text == null) continue;
                    if (name != null)
                    {
                        bool mentioned = text.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
                        files.Scanned(path, name, mentioned);
                        if (!mentioned) continue;
                        files.Used(path, text);
                    }
                    foreach (Match m in TopLevel.Matches(text))
                    {
                        if (name == null || m.Groups[2].Value == name) yield return (m.Groups[2].Value, path);
                    }
                }
                if (depth >= 8) continue;
                foreach (string child in files.ListDirectories(dir).OrderBy(c => c, StringComparer.Ordinal))
                {
                    string folder = System.IO.Path.GetFileName(child);
                    if (!folder.StartsWith('.') && !Skipped.Contains(folder)) others.Enqueue((child, depth + 1));
                }
            }
        }
    }
}

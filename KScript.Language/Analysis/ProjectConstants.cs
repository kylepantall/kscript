using System.Text.RegularExpressions;
using KScript.Syntax.Markup;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// The constants a project's scripts declare at their top level (<c>const $puzzle_input = ...</c> in
    /// lib/puzzle-input.kscript), found by reading the project's script files: what completion offers with the import
    /// it needs, and what an undefined <c>$puzzle_input</c> points to.
    /// </summary>
    internal static class ProjectConstants
    {
        /// <summary>The most script files read, so a huge folder can't stall the editor.</summary>
        private const int MaxFiles = 300;

        /// <summary>Folders that hold no project scripts of their own.</summary>
        private static readonly HashSet<string> Skipped = new HashSet<string>(StringComparer.Ordinal) { "node_modules", "bin", "obj", "_templates", "vendor" };

        /// <summary>A constant at the start of a line of a .kscript file: top-level code isn't indented.</summary>
        private static readonly Regex Code = new Regex(@"^const[ \t]+\$?([A-Za-z_][A-Za-z0-9_]*)\b", RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>A constant in a .ks.xml file: &lt;const name="..."&gt; or &lt;let name="..." const="yes"&gt;.</summary>
        private static readonly Regex Xml = new Regex(@"<(?:const\b[^>]*?\bname=""\$?([A-Za-z_][A-Za-z0-9_]*)""|let\b(?=[^>]*\bconst=""(?:yes|true)"")[^>]*?\bname=""\$?([A-Za-z_][A-Za-z0-9_]*)"")", RegexOptions.Compiled);

        /// <summary>
        /// The constants the project's scripts declare, by name and file; test files and this one (<paramref name="self"/>)
        /// are left out. With <paramref name="name"/>, only that one: a file is searched for the name first, so the check
        /// cache knows which files the answer depended on.
        /// </summary>
        internal static IEnumerable<(string Name, string Path)> Find(IFileSystem files, string projectDir, string self, string name = null)
        {
            int count = 0;
            var pending = new Queue<(string Dir, int Depth)>();
            pending.Enqueue((projectDir, 0));
            while (pending.Count > 0)
            {
                (string dir, int depth) = pending.Dequeue();
                foreach (string path in files.ListFiles(dir, "*").Where(ScriptFiles.IsScript).OrderBy(p => p, StringComparer.Ordinal))
                {
                    if (++count > MaxFiles) yield break;
                    if (ScriptFiles.IsTest(path) || self != null && string.Equals(System.IO.Path.GetFullPath(path), self, StringComparison.Ordinal)) continue;
                    string text = name == null ? files.ReadText(path) : files.ReadToScan(path);
                    if (text == null) continue;
                    if (name != null)
                    {
                        // The check cache tests the name again the same way, ignoring case.
                        bool mentioned = text.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
                        files.Scanned(path, name, mentioned);
                        if (!mentioned) continue;
                        files.Used(path, text);
                    }
                    foreach (string found in NamesIn(path, text))
                    {
                        if (name == null || found == name) yield return (found, System.IO.Path.GetFullPath(path));
                    }
                }
                if (depth >= 8) continue;
                foreach (string child in files.ListDirectories(dir).OrderBy(c => c, StringComparer.Ordinal))
                {
                    string folder = System.IO.Path.GetFileName(child);
                    if (!folder.StartsWith('.') && !Skipped.Contains(folder)) pending.Enqueue((child, depth + 1));
                }
            }
        }

        /// <summary>The names of the constants one script declares at its top level.</summary>
        private static IEnumerable<string> NamesIn(string path, string text) => ScriptFiles.IsCode(path)
            ? Code.Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal)
            : Xml.Matches(text).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Distinct(StringComparer.Ordinal);
    }
}

using System.Collections.Concurrent;

using KScript.Projects;
using KScript.Syntax.Markup;

namespace KScript.Runtime
{
    /// <summary>One type error that stops a strict script before it runs: where it is and what is wrong.</summary>
    public sealed record StrictProblem(int Offset, string Code, string Message);

    /// <summary>
    /// Strict types. A script is strict when it starts with <c>strict</c> (<c>&lt;strict /&gt;</c> in XML) or its
    /// project's kscript.json says <c>"strict": true</c>. In a strict script every value has a type the checker can
    /// prove, and a type error is an error: the script is checked when it loads and doesn't run until the checker is
    /// satisfied. The checker is the editor's (KScript.Language), which the kscript app hands to
    /// <see cref="Checker"/>; the runtime only knows which scripts are strict.
    /// </summary>
    public static class StrictTypes
    {
        /// <summary>The element, and the .kscript statement, that makes a script strict.</summary>
        public const string Element = "strict";

        /// <summary>
        /// Checks a strict script's text, given its full path (or null), and gives the type errors that stop it. Null
        /// when no checker is installed (a host without KScript.Language): strict scripts then run as others do.
        /// </summary>
        public static Func<string, string, IReadOnlyList<StrictProblem>> Checker { get; set; }

        private sealed record ProjectEntry(string File, DateTime Modified, bool Strict);

        private static readonly ConcurrentDictionary<string, ProjectEntry> Projects = new ConcurrentDictionary<string, ProjectEntry>(StringComparer.Ordinal);

        // A strict script is checked once per text: a server loads the same unchanged script again and again.
        private static readonly ConcurrentDictionary<(string Path, string Text), IReadOnlyList<StrictProblem>> Checked = new();

        /// <summary>True when the document says <c>strict</c> at its top level.</summary>
        public static bool Declares(MarkupElement root) =>
            root != null && root.ChildElements.Any(e => e.Name == Element);

        /// <summary>True when the module is strict: it says so, or its project does.</summary>
        public static bool IsStrict(Module module) =>
            Declares(module.Root) || (module.Path != null && ProjectIsStrict(module.Directory));

        /// <summary>True when the nearest kscript.json above <paramref name="directory"/> says <c>"strict": true</c>.</summary>
        public static bool ProjectIsStrict(string directory)
        {
            if (directory == null) return false;
            if (Projects.TryGetValue(directory, out ProjectEntry cached) && Fresh(cached)) return cached.Strict;
            ProjectEntry entry = Load(directory);
            Projects[directory] = entry;
            return entry.Strict;
        }

        private static bool Fresh(ProjectEntry entry) => entry.File == null || File.GetLastWriteTimeUtc(entry.File) == entry.Modified;

        private static ProjectEntry Load(string directory)
        {
            string file = ProjectConfig.Find(directory);
            if (file == null) return new ProjectEntry(null, default, false);
            DateTime modified = File.GetLastWriteTimeUtc(file);
            try
            {
                return new ProjectEntry(file, modified, ProjectConfig.Load(file).Strict);
            }
            catch (ProjectConfigException)
            {
                // The project's own commands report a broken kscript.json.
                return new ProjectEntry(file, modified, false);
            }
        }

        /// <summary>
        /// The type errors that stop a strict module, empty when there are none or no checker is installed. A
        /// module that isn't strict has none.
        /// </summary>
        public static IReadOnlyList<StrictProblem> Problems(Module module)
        {
            if (Checker == null || module.Source == null || !IsStrict(module)) return Array.Empty<StrictProblem>();
            string text = module.Source.Text;
            return Checked.GetOrAdd((module.Path, text), key => Checker(key.Path, key.Text) ?? Array.Empty<StrictProblem>());
        }

        /// <summary>Forgets what was checked, so the next load checks again (tests change the checker).</summary>
        public static void Forget()
        {
            Checked.Clear();
            Projects.Clear();
        }

        /// <summary>The message a strict script stops with: the first error, and how many more there are.</summary>
        public static string Describe(IReadOnlyList<StrictProblem> problems)
        {
            StrictProblem first = problems[0];
            string more = problems.Count == 1 ? string.Empty
                : problems.Count == 2 ? " There is 1 more type error; kscript check lists them all."
                : $" There are {problems.Count - 1} more type errors; kscript check lists them all.";
            return $"This script is strict, so it doesn't run with a type error. {first.Message} ({first.Code}){more}";
        }
    }
}

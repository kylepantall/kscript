using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        /// <summary>
        /// "Import models/post.kscript" for a type this file names but doesn't import, when the project declares
        /// it in a file of its own (types/, models/ or errors/). When this file already imports that file with an
        /// alias (<c>import "../types/note-color.kscript" as colours</c>), the fix writes <c>colours.NoteColor</c> at
        /// <paramref name="span"/> instead of importing the file a second time. Empty when no such file is found.
        /// </summary>
        private IReadOnlyList<QuickFix> ImportTypeFixes(string name, TextSpan span = default)
        {
            var fixes = new List<QuickFix>();
            foreach (string path in DeclaringFiles(name))
            {
                if (ImportAlias.For(result.Symbols, path) is Symbol alias)
                {
                    if (span.Length > 0) fixes.Add(new QuickFix($"Change to {alias.Name}.{name}", new TextChange(span, alias.Name + "." + name)));
                    continue;
                }
                string relative = DeclarationMove.Relative(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(result.Path)), path);
                TextChange import = DeclarationMove.ImportChange(result.Markup, relative);
                if (import != null) fixes.Add(new QuickFix($"Import {ProjectRelative(path)}", import));
            }
            return fixes;
        }

        /// <summary>
        /// The words that say where a type this file names but can't see is declared: " NoteColor is declared in
        /// types/note-color.kscript. Import it." (or "Write colours.NoteColor." when an alias already imports that
        /// file). Null when the project declares no such type in a file of its own.
        /// </summary>
        private string DeclaredElsewhere(string name)
        {
            string path = DeclaringFiles(name).FirstOrDefault();
            if (path == null) return null;
            return ImportAlias.For(result.Symbols, path) is Symbol alias
                ? $" {name} is in {ProjectRelative(path)}, which is imported as {alias.Name}: write {alias.Name}.{name}."
                : $" {name} is declared in {ProjectRelative(path)}. Import it to use it here.";
        }

        /// <summary>
        /// "Import lib/puzzle-input.kscript" for a constant this file uses but doesn't import, when another script in the
        /// project declares it at its top level. When this file already imports that script with an alias, the fix
        /// writes <c>alias.puzzle_input</c> at <paramref name="span"/> (the name after the $) instead.
        /// </summary>
        private IReadOnlyList<QuickFix> ImportConstantFixes(string name, TextSpan span)
        {
            var fixes = new List<QuickFix>();
            foreach (string path in ConstantFiles(name))
            {
                if (ImportAlias.For(result.Symbols, path) is Symbol alias)
                {
                    fixes.Add(new QuickFix($"Change to ${alias.Name}.{name}", new TextChange(span, alias.Name + "." + name)));
                    continue;
                }
                string relative = DeclarationMove.Relative(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(result.Path)), path);
                TextChange import = DeclarationMove.ImportChange(result.Markup, relative);
                if (import != null) fixes.Add(new QuickFix($"Import {ProjectRelative(path)}", import));
            }
            return fixes;
        }

        /// <summary>" puzzle_input is declared in lib/puzzle-input.kscript. Import it to use it here." (or the alias to write it with).</summary>
        private string ConstantDeclaredElsewhere(string name)
        {
            string path = ConstantFiles(name).FirstOrDefault();
            if (path == null) return string.Empty;
            return ImportAlias.For(result.Symbols, path) is Symbol alias
                ? $" {name} is in {ProjectRelative(path)}, which is imported as {alias.Name}: write ${alias.Name}.{name}."
                : $" {name} is declared in {ProjectRelative(path)}. Import it to use it here.";
        }

        /// <summary>The project's scripts, other than this one, that declare a constant called <paramref name="name"/>.</summary>
        private List<string> ConstantFiles(string name)
        {
            if (result.Path == null || !IsCode || string.IsNullOrEmpty(name)) return new List<string>();
            ProjectFor(out string projectDir);
            if (projectDir == null) return new List<string>();
            return ProjectConstants.Find(files, projectDir, System.IO.Path.GetFullPath(result.Path), name).Select(c => c.Path).Distinct(StringComparer.Ordinal).ToList();
        }

        /// <summary>The project files (types/, models/, errors/, then other scripts) that declare <paramref name="name"/>, other than this one.</summary>
        private List<string> DeclaringFiles(string name)
        {
            if (result.Path == null || !IsCode || string.IsNullOrEmpty(name) || !(char.IsLetter(name[0]) || name[0] == '_')) return new List<string>();
            KScript.Projects.ProjectConfig config = ProjectFor(out string projectDir);
            if (projectDir == null) return new List<string>();
            string self = System.IO.Path.GetFullPath(result.Path);
            return ProjectDeclarations.Find(files, projectDir, config, name).Select(d => System.IO.Path.GetFullPath(d.Path)).Where(p => p != self).Distinct(StringComparer.Ordinal).ToList();
        }
    }
}

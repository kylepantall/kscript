using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        /// <summary>
        /// "Import models/post.kscript" for a type this file names but doesn't import, when the project declares
        /// it in a file of its own (types/, models/ or errors/). Empty when no such file is found.
        /// </summary>
        private IReadOnlyList<QuickFix> ImportTypeFixes(string name)
        {
            if (result.Path == null || !IsCode || string.IsNullOrEmpty(name) || !char.IsUpper(name[0])) return Array.Empty<QuickFix>();
            KScript.Projects.ProjectConfig config = ProjectFor(out string projectDir);
            if (projectDir == null) return Array.Empty<QuickFix>();
            string self = System.IO.Path.GetFullPath(result.Path);
            string here = System.IO.Path.GetDirectoryName(self);
            var fixes = new List<QuickFix>();
            foreach ((_, string path) in ProjectDeclarations.Find(files, projectDir, config, name))
            {
                if (path == self) continue;
                string relative = DeclarationMove.Relative(here, path);
                TextChange import = DeclarationMove.ImportChange(result.Markup, relative);
                if (import != null) fixes.Add(new QuickFix($"Import {ProjectRelative(path)}", import));
            }
            return fixes;
        }
    }
}

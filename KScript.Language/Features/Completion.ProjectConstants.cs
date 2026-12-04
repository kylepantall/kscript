using KScript.Language.Analysis;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    public sealed partial class LanguageService
    {
        /// <summary>
        /// The constants other scripts in the project declare that this file can't see yet: typing <c>puz</c> or
        /// <c>$puz</c> offers <c>$puzzle_input</c> from lib/puzzle-input.kscript, and picking it adds
        /// <c>import "lib/puzzle-input.kscript"</c>. A file this one already imports is left out: what it gives is
        /// offered already (or, imported with an alias, as <c>alias.name</c>).
        /// </summary>
        private List<CompletionItem> ProjectConstantCompletions(DocumentAnalysis analysis, int offset, TextSpan replace, bool withSigil)
        {
            var items = new List<CompletionItem>();
            if (analysis.Path == null || analysis.Kind != DocumentKind.Script || analysis.Markup.Syntax != SourceSyntax.Code) return items;
            string self = Path.GetFullPath(analysis.Path);
            string here = Path.GetDirectoryName(self);
            string root = ProjectRoot(here);
            var constants = (List<(string Name, string Path)>)analysis.ProjectScans.GetOrAdd("constants|" + root, _ =>
                Files.FileExists(Path.Combine(root, KScript.Projects.ProjectConfig.FileName))
                    ? ProjectConstants.Find(Files, root, self).DistinctBy(c => c.Name).ToList()
                    : null);
            if (constants == null) return items;
            var visible = analysis.ScopeAt(offset).VisibleAt(offset).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
            var imported = Imports(analysis.Markup, here).ToHashSet(StringComparer.Ordinal);
            foreach ((string name, string path) in constants)
            {
                if (visible.Contains(name) || imported.Contains(path) || ImportAlias.For(analysis.Symbols, path) != null) continue;
                string relative = DeclarationMove.Relative(here, path);
                TextChange import = DeclarationMove.ImportChange(analysis.Markup, relative);
                if (import == null || replace.Contains(import.Span.Start)) continue;
                items.Add(new CompletionItem
                {
                    Label = withSigil ? "$" + name : name,
                    Kind = CompletionKind.Constant,
                    Detail = $"const (import \"{relative}\")",
                    Documentation = $"A constant declared in {DeclarationMove.Relative(root, path)}. Picking it imports that file.",
                    InsertText = withSigil ? "$" + name : name,
                    ReplaceSpan = replace,
                    FilterText = name,
                    SortText = "4" + name,
                    AdditionalEdits = new[] { import },
                });
            }
            return items;
        }
    }
}

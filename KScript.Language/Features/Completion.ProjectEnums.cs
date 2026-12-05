using System.Text.RegularExpressions;
using KScript.Language.Analysis;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    public sealed partial class LanguageService
    {
        private static readonly Regex EnumBody = new(@"\benum\s+(?<name>[A-Za-z_]\w*)\s*\{(?<body>[^}]*)\}", RegexOptions.CultureInvariant);

        /// <summary>
        /// <c>NoteColor.‸</c> where this file can't see NoteColor but the project declares it as an enum in a file of its
        /// own: its words. Picking one imports that file, or, when the file is already imported with an alias, writes
        /// <c>colours.NoteColor</c> in place of the name. Null when the project has no such enum.
        /// </summary>
        private List<CompletionItem> ProjectEnumMembers(DocumentAnalysis analysis, string name, TextSpan nameSpan, TextSpan replace)
        {
            if (analysis.Path == null || analysis.Markup.Syntax != SourceSyntax.Code) return null;
            string self = Path.GetFullPath(analysis.Path);
            string here = Path.GetDirectoryName(self);
            string root = ProjectRoot(here);
            string configPath = Path.Combine(root, KScript.Projects.ProjectConfig.FileName);
            if (!Files.FileExists(configPath)) return null;
            KScript.Projects.ProjectConfig config = null;
            try { config = Files.ReadText(configPath) is string json ? KScript.Projects.ProjectConfig.Parse(json, configPath) : null; }
            catch (KScript.Projects.ProjectConfigException) { }
            foreach ((_, string path) in ProjectDeclarations.Find(Files, root, config, name))
            {
                if (path == self || Files.ReadText(path) is not string text) continue;
                Match m = EnumBody.Matches(text).FirstOrDefault(x => x.Groups["name"].Value == name);
                if (m == null) continue;
                List<string> words = EnumWords(m.Groups["body"].Value);
                if (words.Count == 0) continue;
                TextChange edit = ImportAlias.For(analysis.Symbols, path) is Symbol alias
                    ? new TextChange(nameSpan, alias.Name + "." + name)
                    : DeclarationMove.ImportChange(analysis.Markup, DeclarationMove.Relative(here, path));
                if (edit == null) continue;
                return words.Select((w, i) => new CompletionItem
                {
                    Label = w,
                    Kind = CompletionKind.Value,
                    Detail = $"{name} (import \"{DeclarationMove.Relative(here, path)}\")",
                    ReplaceSpan = replace,
                    SortText = i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture),
                    AdditionalEdits = new[] { edit },
                }).ToList();
            }
            return null;
        }

        /// <summary>The words of an enum's body, without its comments: <c>yellow, pink, /// doc\n blue</c> gives yellow, pink, blue.</summary>
        private static List<string> EnumWords(string body)
        {
            string plain = Regex.Replace(body, @"//[^\n]*", string.Empty);
            return plain.Split(new[] { ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(w => w.Trim().Split('=')[0].Trim()).Where(w => Regex.IsMatch(w, @"^[A-Za-z_]\w*$")).Distinct(StringComparer.Ordinal).ToList();
        }
    }
}

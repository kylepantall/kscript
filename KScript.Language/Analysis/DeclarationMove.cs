using System.Text.RegularExpressions;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// Moving a declaration to a file of its own (<c>types/draft.kscript</c>) and importing that file where the
    /// declaration was: the fix for one type per file and for a type that only a component can see. Code files only.
    /// </summary>
    internal static class DeclarationMove
    {
        /// <summary>The file a declaration goes in, by what it is: models/, errors/ or types/ (or kscript.json's paths).</summary>
        internal static string Folder(MarkupElement e) =>
            e.Name is "model" or "Model" or "KScript.Model" ? "models" : e.Name == "error" ? "errors" : "types";

        /// <summary>
        /// A fix that moves <paramref name="declaration"/> out of the file at <paramref name="sourcePath"/> into
        /// <paramref name="target"/>. When the source is the document the fix is offered in, its edits are the fix's
        /// own; otherwise they are an edit of that file. Null for an XML file.
        /// </summary>
        internal static QuickFix Fix(string title, string sourcePath, SourceText source, MarkupDocument markup, MarkupElement declaration,
            string target, bool sourceIsCurrent, IEnumerable<TextChange> currentChanges = null)
        {
            if (markup.Syntax != SourceSyntax.Code || sourcePath == null || target == null) return null;
            string name = declaration.GetAttributeValue("name")?.Trim().TrimStart('$');
            if (string.IsNullOrEmpty(name)) return null;
            string text = source.Text;

            // The declaration with the doc comment above it, and the blank line after it.
            int start = LineStart(text, declaration.Span.Start);
            while (start > 0)
            {
                int previous = LineStart(text, start - 1);
                if (!text.AsSpan(previous, start - previous).TrimStart().StartsWith("///")) break;
                start = previous;
            }
            int end = declaration.Span.End;
            while (end < text.Length && text[end] is ' ' or '\t') end++;
            if (end < text.Length && text[end] == '\r') end++;
            if (end < text.Length && text[end] == '\n') end++;
            int blank = end;
            while (blank < text.Length && text[blank] is ' ' or '\t' or '\r') blank++;
            if (blank < text.Length && text[blank] == '\n' && (start == 0 || IsBlankLineBefore(text, start))) end = blank + 1;

            int bodyStart = start;
            // At the end of the file, the blank lines before it go too.
            if (end >= text.Length || text.AsSpan(end).Trim().Length == 0)
            {
                end = text.Length;
                while (start > 0 && IsBlankLineBefore(text, start)) start = LineStart(text, start - 1);
            }
            string body = Dedent(text.Substring(bodyStart, declaration.Span.End - bodyStart), Indentation(text, bodyStart));
            string sourceDir = Path.GetDirectoryName(Path.GetFullPath(sourcePath));
            string targetDir = Path.GetDirectoryName(Path.GetFullPath(target));

            // The new file imports what this one does. The editor drops those it doesn't use.
            var imports = new List<string>();
            foreach (MarkupElement import in markup.RootElements.FirstOrDefault()?.ChildElements.Where(c => c.Name == "import") ?? Enumerable.Empty<MarkupElement>())
            {
                if (import.GetAttributeValue("package")?.Trim() is string package) imports.Add("import " + package);
                else if (import.GetAttributeValue("path")?.Trim() is string relative && !relative.Contains('{'))
                {
                    string full = Path.GetFullPath(Path.Combine(sourceDir, relative));
                    if (full == Path.GetFullPath(target)) continue;
                    // The import as written (with its as or names), pointing from the new file's folder.
                    string written = text.Substring(import.Span.Start, import.Span.Length).Trim();
                    imports.Add(written.Replace("\"" + relative + "\"", "\"" + Relative(targetDir, full) + "\""));
                }
            }
            string contents = (imports.Count > 0 ? string.Join("\n", imports.Distinct()) + "\n\n" : string.Empty) + body.TrimEnd() + "\n";

            var edits = new List<TextChange> { new TextChange(TextSpan.FromBounds(start, end), string.Empty) };
            // The file the declaration leaves imports the new one when it still uses the name.
            string rest = text.Substring(0, start) + text.Substring(end);
            if (Regex.IsMatch(rest, $@"(?<![\w$@.]){Regex.Escape(name)}\b"))
            {
                TextChange import = ImportChange(markup, Relative(sourceDir, target));
                if (import != null) edits.Add(import);
            }

            var files = new List<FileChange> { FileChange.Create(Path.GetFullPath(target), contents) };
            if (!sourceIsCurrent) files.Add(FileChange.Edit(Path.GetFullPath(sourcePath), edits.ToArray()));
            var changes = sourceIsCurrent ? edits.Concat(currentChanges ?? Enumerable.Empty<TextChange>()) : currentChanges ?? Enumerable.Empty<TextChange>();
            return new QuickFix(title, changes.ToArray()) { Files = files, Moves = name };
        }

        /// <summary>The edit that imports a file by its path from a code file: after the last import, or at the top.</summary>
        internal static TextChange ImportChange(MarkupDocument markup, string relative)
        {
            if (markup.Syntax != SourceSyntax.Code) return null;
            MarkupElement last = markup.RootElements.FirstOrDefault()?.ChildElements.LastOrDefault(c => c.Name == "import");
            return last != null
                ? new TextChange(new TextSpan(last.Span.End, 0), $"\nimport \"{relative}\"")
                : new TextChange(new TextSpan(0, 0), $"import \"{relative}\"\n\n");
        }

        /// <summary>A path from one folder to a file, with forward slashes, as an import writes it.</summary>
        internal static string Relative(string fromDirectory, string file) => Path.GetRelativePath(fromDirectory, file).Replace('\\', '/');

        private static int LineStart(string text, int offset)
        {
            int i = Math.Min(offset, text.Length);
            while (i > 0 && text[i - 1] != '\n') i--;
            return i;
        }

        private static bool IsBlankLineBefore(string text, int lineStart)
        {
            int previous = LineStart(text, lineStart - 1);
            return text.AsSpan(previous, lineStart - previous).Trim().Length == 0;
        }

        private static string Indentation(string text, int lineStart)
        {
            int i = lineStart;
            while (i < text.Length && text[i] is ' ' or '\t') i++;
            return text.Substring(lineStart, i - lineStart);
        }

        private static string Dedent(string block, string indent)
        {
            if (indent.Length == 0) return block;
            return string.Join("\n", block.Split('\n').Select(line => line.StartsWith(indent, StringComparison.Ordinal) ? line.Substring(indent.Length) : line.TrimStart()));
        }
    }
}

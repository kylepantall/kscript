using KScript.Projects;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// Applies the fixes the consistency rules offer, for <c>kscript check --fix</c>. Only rules whose fix is the one
    /// right spelling are applied (quotes round text, arrays for lists, true/false, bare names...); rules that need a
    /// decision, such as an unused function, are left to the person.
    /// </summary>
    public static class Fixer
    {
        /// <summary>The rules whose first fix is always safe to apply.</summary>
        public static readonly IReadOnlySet<string> Rules = new HashSet<string>(StringComparer.Ordinal)
        {
            DiagnosticCodes.PreferArrayList,
            DiagnosticCodes.QuoteText,
            DiagnosticCodes.BareDeclaration,
            DiagnosticCodes.BoolWords,
            DiagnosticCodes.OneSpelling,
            DiagnosticCodes.TypeForm,
            DiagnosticCodes.DurationUnit,
            DiagnosticCodes.BareStringInterpolation,
            DiagnosticCodes.PlainTextQuotes,
        };

        /// <summary>
        /// How the fix for a renamed element or argument starts (<c>to:</c> is now <c>into:</c>). The old name is an
        /// error, not a style, but its fix is a plain rename and always safe, so it is applied too.
        /// </summary>
        internal const string RenameTitle = "Rename to ";

        private static bool IsRename(Diagnostic d) =>
            (d.Code is DiagnosticCodes.RetiredElement or DiagnosticCodes.RetiredAttribute && d.Fixes[0].Title.StartsWith(RenameTitle, StringComparison.Ordinal))
            || (d.Code == DiagnosticCodes.InvalidAttributeValue && d.Fixes[0].Title == CodeInBracesTitle)
            || (d.Code == DiagnosticCodes.UnknownMethod && d.Message.Contains(RetiredMethodText, StringComparison.Ordinal));

        /// <summary>
        /// What the error for a method that was renamed says (<c>->json()</c> is <c>->convert(from: json)</c>). Where
        /// it carries a fix, the fix writes the new spelling with the same arguments, so it is applied like a rename.
        /// </summary>
        internal const string RetiredMethodText = "is no longer part of KScript";

        /// <summary>The fix for code written in double quotes (<c>on_click: "$count += 1"</c>): the same code, in braces.</summary>
        internal const string CodeInBracesTitle = "Write it in braces";

        /// <summary>The text with every safe fix applied, and how many were. Runs until nothing more changes.</summary>
        public static (string Text, int Fixed) Apply(string text, string path, ProjectConfig config = null, Func<Diagnostic, bool> also = null)
        {
            int total = 0;
            for (int pass = 0; pass < 8; pass++)
            {
                DocumentAnalysis analysis = Analyzer.Analyze(text, path);
                List<Diagnostic> diagnostics = analysis.Diagnostics.ToList();
                // A rule the project turned off is not fixed either.
                LintRules.Apply(diagnostics, config, path);
                var changes = new List<TextChange>();
                foreach (Diagnostic d in diagnostics.OrderBy(d => d.Span.Start))
                {
                    if (d.Fixes == null || d.Fixes.Count == 0 || !(Rules.Contains(d.Code) || IsRename(d) || also?.Invoke(d) == true))
                    {
                        continue;
                    }
                    IReadOnlyList<TextChange> edits = d.Fixes[0].Changes;
                    if (edits.Any(c => changes.Any(o => c.Span.Start < o.Span.End && o.Span.Start < c.Span.End)))
                    {
                        // Overlaps a fix already taken: the next pass picks it up.
                        continue;
                    }
                    changes.AddRange(edits);
                    total++;
                }
                if (changes.Count == 0)
                {
                    break;
                }
                var sb = new System.Text.StringBuilder(text);
                foreach (TextChange c in changes.OrderByDescending(c => c.Span.Start))
                {
                    sb.Remove(c.Span.Start, c.Span.Length);
                    sb.Insert(c.Span.Start, c.NewText);
                }
                text = sb.ToString();
            }
            return (text, total);
        }
    
        /// <summary>
        /// Writes a record's own fields with a dot inside its methods (<c>$title</c> is <c>.title</c>), and nothing else.
        /// A script converted from XML, where methods read fields as <c>$title</c>, gets the .kscript spelling.
        /// </summary>
        public static string OwnFields(string text, string path)
        {
            for (int pass = 0; pass < 4; pass++)
            {
                var changes = new List<TextChange>();
                foreach (Diagnostic d in Analyzer.Analyze(text, path).Diagnostics.Where(d => d.Code == DiagnosticCodes.OneSpelling && d.Fixes is { Count: > 0 }
                    && (d.Fixes[0].Title.StartsWith(Analyzer.OwnFieldFixTitle, StringComparison.Ordinal) || d.Fixes[0].Title.StartsWith(Analyzer.OwnFieldInLoopFixTitle, StringComparison.Ordinal))).OrderBy(d => d.Span.Start))
                {
                    IReadOnlyList<TextChange> edits = d.Fixes[0].Changes;
                    if (edits.Any(c => changes.Any(o => c.Span.Start < o.Span.End && o.Span.Start < c.Span.End))) continue;
                    changes.AddRange(edits);
                }
                if (changes.Count == 0) break;
                var sb = new System.Text.StringBuilder(text);
                foreach (TextChange c in changes.OrderByDescending(c => c.Span.Start))
                {
                    sb.Remove(c.Span.Start, c.Span.Length);
                    sb.Insert(c.Span.Start, c.NewText);
                }
                text = sb.ToString();
            }
            return text;
        }
}
}

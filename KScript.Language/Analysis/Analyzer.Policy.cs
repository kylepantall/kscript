using KScript.Syntax;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        /// <summary>
        /// One mistake, one report, as TypeScript and Go editors do: what follows from a mistake already reported isn't
        /// reported again. Runs once every check has reported.
        /// </summary>
        private void OneReportPerMistake()
        {
            // A statement the parser already said is half written isn't also missing its arguments: "write a condition
            // after if" says it, not "if needs the 'test' argument" as well.
            var unreadable = result.Diagnostics.Where(d => d.Code == DiagnosticCodes.MarkupSyntax).Select(d => d.Span.Start).ToHashSet();
            result.Diagnostics.RemoveAll(d => d.Code == DiagnosticCodes.MissingAttribute && unreadable.Contains(d.Span.Start));

            // A syntax error that shares its place with a more specific error says less: ->length is "use ->count()",
            // not also "methods are called with parentheses".
            var specific = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && !IsSyntaxCode(d.Code))
                .Select(d => (d.Span.Start, d.Span.Length)).ToHashSet();
            result.Diagnostics.RemoveAll(d => IsSyntaxCode(d.Code) && specific.Contains((d.Span.Start, d.Span.Length)));

            // An import that isn't there leaves the names it declares unknown: the import's own error is the one to fix.
            if (brokenImport)
            {
                result.Diagnostics.RemoveAll(d => d.Code != DiagnosticCodes.UndefinedVariable && IsUnknownName(d));
            }

            // While a line can't be read, what looks unused may only be unread: fix the line first. And a misspelt type
            // or function leaves the import that declares it looking unused. (A misspelt variable keeps its unused
            // warning: $note never used beside $nite not defined points at the typo.)
            if (result.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error && IsSyntaxCode(d.Code)))
                result.Diagnostics.RemoveAll(d => DiagnosticCodes.IsUnnecessary(d.Code));
            else if (result.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.UndefinedVariable && IsUnknownName(d)))
                result.Diagnostics.RemoveAll(d => d.Code == DiagnosticCodes.UnusedImport);
        }

        private static bool IsUnknownName(Diagnostic d) =>
            d.Code is DiagnosticCodes.UndefinedVariable or DiagnosticCodes.UndefinedFunction or DiagnosticCodes.UnknownCommand
            || d.Code == DiagnosticCodes.InvalidAttributeValue && d.Message.StartsWith("Unknown type '", StringComparison.Ordinal);

        private static bool IsSyntaxCode(string code) => code is not null && code.StartsWith("KS2", StringComparison.Ordinal);
    }
}

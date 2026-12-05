using KScript.Runtime;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// The checker a strict script is held to when it loads (<see cref="StrictTypes.Checker"/>): the editor's own
    /// analysis, so the run refuses exactly the type errors <c>kscript check</c> and the editor report.
    /// </summary>
    public static class StrictChecker
    {
        /// <summary>Makes every interpreter in this process check strict scripts before they run.</summary>
        public static void Install() => StrictTypes.Checker = Check;

        /// <summary>The type errors that stop a strict script, in the order they appear in it.</summary>
        public static IReadOnlyList<StrictProblem> Check(string path, string text)
        {
            DocumentAnalysis analysis = Analyzer.Analyze(text, path);
            if (!analysis.IsStrict) return Array.Empty<StrictProblem>();
            return analysis.Diagnostics
                .Where(d => d.Strict && d.Severity == DiagnosticSeverity.Error)
                .OrderBy(d => d.Span.Start)
                .Select(d => new StrictProblem(d.Span.Start, d.Code, d.Message))
                .ToList();
        }
    }
}

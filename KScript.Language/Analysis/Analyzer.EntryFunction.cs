using System.Text.RegularExpressions;

using KScript.Projects;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    // The entry function: fn main (or app.main_function in kscript.json) declared at a script's top level runs by itself
    // once the script's top-level code has, when the script is the one being run. Nothing calls it, so it is never
    // unused; it takes the script's arguments or nothing; and a top-level call to it would run it twice.
    public sealed partial class Analyzer
    {
        private string entryFunctionName;

        /// <summary>The entry function's name for this file: the nearest kscript.json's app.main_function, else main.</summary>
        private string EntryFunctionName()
        {
            if (entryFunctionName != null) return entryFunctionName;
            for (string dir = directory; dir != null; dir = System.IO.Path.GetDirectoryName(dir))
            {
                string manifest = System.IO.Path.Combine(dir, ProjectConfig.FileName);
                if (files.ReadText(manifest) is not string json) continue;
                try
                {
                    return entryFunctionName = EntryScript.FunctionName(ProjectConfig.Parse(json, manifest, files.FileExists, files.ReadText));
                }
                catch (ProjectConfigException)
                {
                    break;
                }
            }
            return entryFunctionName = EntryScript.DefaultFunction;
        }

        /// <summary>True for the script's entry function: a top-level fn with the entry name, in a script that can be run (not a test file).</summary>
        private bool IsEntryFunction(Symbol fn) =>
            Kind == DocumentKind.Script && fn.Kind == SymbolKind.Function && fn.SourcePath == null
            && fn.DeclaringElement is { Name: "fn" } e && e.Parent == result.Markup.RootElements.FirstOrDefault()
            && !TestSettings.IsTestFileName(result.Path) && fn.Name == EntryFunctionName();

        private static readonly Regex LambdaStart = new Regex(@"\bfn\s*\(", RegexOptions.Compiled);

        private void CheckEntryFunction()
        {
            Symbol entry = result.Symbols.FirstOrDefault(IsEntryFunction);
            if (entry == null) return;
            MarkupElement root = result.Markup.RootElements.FirstOrDefault();

            // main gets $args or nothing: a second parameter would have nothing to fill it.
            if (KScript.Runtime.Parameter.ParseList(entry.DeclaringElement.GetAttributeValue("params"), out string error) is { } parameters
                && error == null && parameters.Count(p => !p.HasDefault) > 1)
            {
                Report(entry.DeclarationSpan, DiagnosticSeverity.Error, DiagnosticCodes.ArgumentCount, EntryScript.TooManyParameters(entry.Name));
            }

            // @main() in the script's own top-level code: it runs there, then again by itself.
            foreach (SymbolReference use in uses[entry])
            {
                if (root?.ChildElements.FirstOrDefault(c => c.Span.Contains(use.Span.Start)) is not MarkupElement statement
                    || statement.Name is "fn" or "type" or "model" or "enum" or "extend" or "test")
                {
                    continue;
                }
                // Inside a fn(...) => ... the call waits until something calls the lambda.
                string before = source.Text.Substring(statement.Span.Start, use.Span.Start - statement.Span.Start);
                if (LambdaStart.IsMatch(before)) continue;
                Report(use.Span, DiagnosticSeverity.Warning, DiagnosticCodes.EntryFunctionCalled, EntryScript.CalledAtTopLevel(entry.Name),
                    statement.Name is "do" or "call" ? new[] { RemoveElementFix(statement, $"Remove the call to {entry.Name}") } : null);
            }
        }
    }
}

using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// The entry function: <c>fn main</c> at a script's top level runs by itself once the script's top-level code has,
    /// so the editor never fades it as unused (KS6002), reports a main that wants more than the script's arguments
    /// (KS5004), and warns where the top-level code calls it too (KS5019), with a fix that removes the call. Each case
    /// runs with every spacing a person might type between the tokens.
    /// </summary>
    public static class EntryFunctionScenarios
    {
        private const string File = "entry.kscript";

        private static EditorScenario Script(string id, string text, EditorCheck check) => new EditorScenario(id, File, null, text, check);

        /// <summary>No space, one space, several spaces and a tab, written where <c>{s}</c> is.</summary>
        private static readonly (string Name, string Text)[] Spacings = { ("none", ""), ("one", " "), ("many", "   "), ("tab", "\t") };

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string spacing, string s) in Spacings)
            {
                // main is never unused, however it is written.
                yield return Script($"entry-main-not-unused-{spacing}", $"fn main‸{s}(){s}{{\n  echo 'hi'\n}}\n", DoesNotReport(DiagnosticCodes.UnusedFunction));
                yield return Script($"entry-main-args-not-unused-{spacing}", $"fn main‸{s}({s}args{s}:{s}list{s}){s}{{\n  echo $args->count()\n}}\n", DoesNotReport(DiagnosticCodes.UnusedFunction));
                yield return Script($"entry-main-short-not-unused-{spacing}", $"fn main‸{s}(){s}=>{s}echo 'hi'\n", DoesNotReport(DiagnosticCodes.UnusedFunction));
                yield return Script($"entry-main-returns-int-{spacing}", $"fn main‸{s}(){s}:{s}int{s}{{\n  return 2\n}}\n", ReportsNothing());

                // Any other name is still checked.
                yield return Script($"entry-other-name-unused-{spacing}", $"fn start‸{s}(){s}{{\n  echo 'hi'\n}}\n",
                    Reports(DiagnosticCodes.UnusedFunction, DiagnosticSeverity.Warning, "The function start is never called."));

                // main gets the script's arguments or nothing.
                yield return Script($"entry-two-parameters-{spacing}", $"fn main‸{s}(first: string,{s}second: string){s}{{\n  echo $first + $second\n}}\n",
                    Reports(DiagnosticCodes.ArgumentCount, DiagnosticSeverity.Error, "it can take one parameter at most: the script's arguments, as in fn main(args: list)."));
                yield return Script($"entry-second-parameter-default-{spacing}", $"fn main‸{s}(args: list,{s}greeting: string = 'hi'){s}{{\n  echo $greeting + $args->count()\n}}\n",
                    DoesNotReport(DiagnosticCodes.ArgumentCount));

                // A top-level call runs main twice.
                yield return Script($"entry-called-at-top-{spacing}", $"fn main() {{\n  echo 'hi'\n}}\n@main‸({s})\n",
                    Expect.All(Reports(DiagnosticCodes.EntryFunctionCalled, DiagnosticSeverity.Warning, "main runs by itself once the script's top-level code has run, so calling it here runs it twice."),
                        Offers("Remove the call to main")));
                yield return Script($"entry-called-in-echo-{spacing}", $"fn main(): int {{\n  return 1\n}}\necho{s}@main‸({s})\n",
                    Reports(DiagnosticCodes.EntryFunctionCalled, DiagnosticSeverity.Warning));

                // A call that waits for something else to make it is fine.
                yield return Script($"entry-called-in-function-{spacing}", $"fn main() {{\n  echo 'hi'\n}}\n\n/// Runs main again.\n/// @public\nfn again() {{\n  @main‸({s})\n}}\n",
                    DoesNotReport(DiagnosticCodes.EntryFunctionCalled));
                yield return Script($"entry-called-in-lambda-{spacing}", $"fn main() {{\n  echo 'hi'\n}}\n$later = fn({s}){s}=>{s}@main‸()\necho $later\n",
                    DoesNotReport(DiagnosticCodes.EntryFunctionCalled));
            }

            // Only the top level: a fn main inside another function is an ordinary local function.
            yield return Script("entry-nested-main-is-not-entry", "/// Has a helper.\n/// @public\nfn outer() {\n  fn main‸() => 1\n}\n",
                Reports(DiagnosticCodes.UnusedFunction, DiagnosticSeverity.Warning, "The function main is never called."));
            yield return Script("entry-fix-removes-call", "fn main() {\n  echo 'hi'\n}\n@main‸()\n", FixWrites("Remove the call to main", string.Empty));
        }
    }
}

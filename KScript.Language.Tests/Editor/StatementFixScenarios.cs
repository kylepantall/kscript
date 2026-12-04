using KScript.Syntax;
using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// Two statements the website's translations tripped over, checked as VS Code shows them at every caret and with
    /// every spacing: a /// doc comment above a const describes it (it was an error, "let has no argument
    /// 'description'"), and locale(set: 'fr') inside an XML &lt;do&gt; is the locale statement, as the same line is in a
    /// .kscript file (it was read as the @locale() command, "Commands start with @").
    /// </summary>
    public static class StatementFixScenarios
    {
        private const string Script = "lib/sizes.kscript";
        private const string Page = "views/language.html";
        private const string XmlScript = "lib/language.ks.xml";

        /// <summary>The ways the space around = and inside ( ) and after : is written.</summary>
        public static readonly (string Name, string Before, string After)[] Spacings =
        {
            ("none", "", ""),
            ("one", " ", " "),
            ("many", "   ", "   "),
            ("tab", "\t", "\t"),
            ("mixed", " \t", "  "),
        };

        private static EditorScenario In(string file, string id, string text, EditorCheck check) => new EditorScenario(id, file, null, text, check);

        private static string PageWith(string statement, string first, string shown) => first + "<do>" + statement + "</do>\n<p>{ " + shown + " }</p>\n";

        private static string XmlWith(string statement, string first, string shown) => "<kscript>\n  " + first + "<do>" + statement + "</do>\n  <echo>{ " + shown + " }</echo>\n</kscript>\n";

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string spacing, string before, string after) in Spacings)
            {
                string id = "statement-fix-" + spacing;
                string set = before + "=" + after;

                // A /// comment above a const is its description: no error, and hover shows it where it is declared and read.
                string constant = $"/// The largest upload, in megabytes.\nconst $max_size{set}10\necho $max_size\n";
                yield return In(Script, $"{id}-const-doc-clean", constant.Replace("const $max_size", "const $max_si‸ze"), ReportsNothing());
                yield return In(Script, $"{id}-const-doc-hover-declaration", constant.Replace("const $max_size", "const $max_si‸ze"), Hovers("The largest upload, in megabytes."));
                yield return In(Script, $"{id}-const-doc-hover-read", constant.Replace("echo $max_size", "echo $max_si‸ze"), Hovers("The largest upload, in megabytes."));
                yield return In(Script, $"{id}-const-doc-definition", constant.Replace("echo $max_size", "echo $max_si‸ze"), Defines(Script, 2));
                yield return In(Script, $"{id}-const-doc-suggested", $"/// The largest upload, in megabytes.\nconst $max_size{set}10\necho $‸\n", ShowsAfterTyping("$", "max_size"));
                yield return In(Script, $"{id}-const-doc-typed", $"/// How many tries.\nconst $tries: int{set}3\necho $tri‸es\n",
                    Expect.All(ReportsNothing(), Hovers("How many tries."), Hovers("int")));
                yield return In(Script, $"{id}-const-doc-still-const", $"/// How many tries.\nconst $tries{set}3\n$tri‸es{set}4\n", Reports(DiagnosticCodes.AssignConst));

                // locale(set: ...) in a <do> is the locale statement, in a page and in an XML script.
                string call = $"locale({before}set:{after}'fr'{before})";
                string from = $"locale({before}from:{after}['de',{after}'fr']{before})";
                foreach ((string where, string file, Func<string, string, string, string> form) in new (string, string, Func<string, string, string, string>)[] { ("page", Page, PageWith), ("xml", XmlScript, XmlWith) })
                {
                    string wrap(string statement) => form(statement, string.Empty, "@locale()");
                    string at = $"{id}-locale-{where}";
                    yield return In(file, $"{at}-set-clean", wrap(call.Replace("locale(", "loc‸ale(")), Expect.All(ReportsNothing(), DoesNotReport(DiagnosticCodes.UnknownCommand)));
                    yield return In(file, $"{at}-from-clean", wrap(from.Replace("locale(", "loc‸ale(")), Expect.All(ReportsNothing(), DoesNotReport(DiagnosticCodes.UnknownCommand)));
                    yield return In(file, $"{at}-variable-clean", form($"loc‸ale({before}set:{after}$code{before})", "<let name=\"code\" value=\"'fr'\" />\n", "@locale()"), ReportsNothing());
                    yield return In(file, $"{at}-hover", wrap(call.Replace("locale(", "loc‸ale(")), Hovers("Changes the current locale"));
                    yield return In(file, $"{at}-hover-argument", wrap(call.Replace("set:", "s‸et:")), Hovers("The locale, such as fr or en-GB."));
                    yield return In(file, $"{at}-misspelt", wrap(call.Replace("set:", "s‸ett:")),
                        Expect.All(Reports(DiagnosticCodes.UnknownAttribute, message: "Did you mean 'set'?"), DoesNotReport(DiagnosticCodes.UnknownCommand)));
                    // Its arguments are suggested as a .kscript line suggests them, leaving out the ones written.
                    yield return In(file, $"{at}-arguments-after-bracket", wrap($"locale({before}‸)"), before.Length == 0 ? ShowsOnly("(", "set", "from") : ShowsOnly(" ", "set", "from"));
                    yield return In(file, $"{at}-arguments-typed", wrap($"locale({before}se‸)"), Completes("set"));
                    yield return In(file, $"{at}-arguments-after-comma", wrap($"locale({before}set:{after}'fr',{after}‸)"), after.Length == 0 ? ShowsOnly(",", "from") : ShowsOnly(" ", "from"));
                    yield return In(file, $"{at}-arguments-enter", wrap("locale(‸)"), EnterWrites("(", "set", "set: '$1'"));
                    // A function the script declares with the name is that function, which a <do> calls with @.
                    yield return In(file, $"{at}-own-function", form($"loc‸ale({before}1{before})", "<fn name=\"locale\" params=\"n\"><return value=\"$n\" /></fn>\n", "1"),
                        Expect.All(Reports(DiagnosticCodes.UnknownCommand, message: "Call functions with @: @locale(...)."), DoesNotReport(DiagnosticCodes.UnknownAttribute)));
                    yield return In(file, $"{at}-tokens", wrap(call.Replace("locale(", "loc‸ale(")), TokensDoNotOverlap());
                    // The command keeps its @ and still reads the locale.
                    yield return In(file, $"{at}-command-clean", form($"$lang{set}@loc‸ale()", "<let name=\"lang\" value=\"''\" />\n", "$lang"), ReportsNothing());
                }
            }
        }
    }
}

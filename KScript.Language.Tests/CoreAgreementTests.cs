using System.Globalization;

using KScript.Language.Analysis;
using KScript.Runtime;
using KScript.Syntax.Text;

using static KScript.Language.Tests.AnalyzerCoverageTests;

namespace KScript.Language.Tests
{
    /// <summary>
    /// Each rule has one reader in the core, and every consumer (the runtime, the editor's checks, the converter, the ORM)
    /// calls it. These tests hold the consumers to that: for each way of writing something, they all read the same thing.
    /// </summary>
    public class CoreAgreementTests
    {
        private static string Run(string body)
        {
            var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
            new Interpreter(KScriptHost.ForText(output, string.Empty), options: new InterpreterOptions { Timeout = TimeSpan.FromSeconds(20) })
                .RunText("<kscript>" + body + "</kscript>", null);
            return output.ToString().Replace("\r\n", "\n").TrimEnd('\n');
        }

        public static TheoryData<string> EnumSpellings => new TheoryData<string>
        {
            "small, medium, large",
            "[small, medium, large]",
            "[ small,medium , large ]",
            "small,medium,large",
            "['small', 'medium', 'large']",
        };

        [Theory]
        [MemberData(nameof(EnumSpellings))]
        public void An_enum_has_the_same_values_in_the_runtime_and_the_editor(string values)
        {
            string body = $"<enum name=\"Size\" values=\"{values}\" /><echo>{{ Size->keys()->join(',') }}</echo>";
            string runtime = Run(body);
            DocumentAnalysis analysis = Check(body);
            Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Symbol size = analysis.Symbols.First(s => s.Name == "Size");
            Assert.Equal("small,medium,large", runtime);
            Assert.Equal(runtime, string.Join(",", size.EnumValues));
        }

        [Theory]
        [InlineData("a, 2b", "'2b' can't be an enum value")]
        [InlineData("[a, A]", "'A' is listed twice.")]
        [InlineData("[a, b-c]", "'b-c' can't be an enum value")]
        public void A_bad_enum_value_is_the_same_error_in_the_runtime_and_the_editor(string values, string message)
        {
            string body = $"<enum name=\"E\" values=\"{values}\" /><echo>{{ E }}</echo>";
            KScriptException error = Assert.Throws<KScriptException>(() => Run(body));
            Assert.Contains(message, error.Message);
            Assert.Contains(Check(body).Diagnostics, d => d.Code == DiagnosticCodes.InvalidAttributeValue && d.Message == EnumValues.Check(values).First(v => v.Problem != null).Problem.Xml);
        }

        [Theory]
        [InlineData("[email, [team, slug]]", "email|team,slug")]
        [InlineData("email, [team, slug]", "email|team,slug")]
        [InlineData("[[team, slug], email]", "team,slug|email")]
        [InlineData("['email', ['team', 'slug']]", "email|team,slug")]
        [InlineData("[ email ]", "email")]
        [InlineData("", "")]
        public void Name_groups_read_nested_arrays(string text, string expected)
        {
            Assert.Equal(expected, string.Join("|", NameList.Groups(text).Select(g => string.Join(",", g.Select(n => n.Name)))));
            // Each group's names are the names the flat reader sees, so the editor's column checks and the ORM agree.
            Assert.Equal(NameList.Names(text), NameList.Groups(text).SelectMany(g => g.Select(n => n.Name)).ToList());
        }

        [Fact]
        public void The_converter_keeps_every_enum_value()
        {
            var doc = KScript.Syntax.Markup.MarkupParser.Parse("<kscript><enum name=\"Size\" values=\"[small, medium, large]\" /></kscript>", KScript.Syntax.Markup.DocumentKind.Script);
            string code = KScript.Syntax.Markup.ScriptConverter.ToCode(doc).Text;
            Assert.Contains("enum Size { small, medium, large }", code);
        }

        [Theory]
        [InlineData("<let name=\"total\" value=\"1\" /><echo>{ $totla }</echo>", "total")]
        [InlineData("<let name=\"colour\" value=\"1\" /><echo>{ $COLUOR }</echo>", "colour")]
        [InlineData("<fn name=\"greet\" value=\"1\" /><echo>{ @gerte() }</echo>", null)]
        [InlineData("<fn name=\"greet\" value=\"1\" /><echo>{ @geret() }</echo>", "greet")]
        public void A_typo_gets_the_same_suggestion_in_the_runtime_and_the_editor(string body, string suggestion)
        {
            KScriptException error = Assert.Throws<KScriptException>(() => Run(body));
            Diagnostic d = Assert.Single(Check(body).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            if (suggestion == null)
            {
                Assert.DoesNotContain("Did you mean", error.Message);
                Assert.DoesNotContain("Did you mean", d.Message);
                return;
            }
            Assert.Contains($"Did you mean {suggestion}", error.Message.Replace("$", string.Empty).Replace("@", string.Empty));
            Assert.Contains($"Did you mean {suggestion}", d.Message.Replace("$", string.Empty).Replace("@", string.Empty));
        }

        [Fact]
        public void The_picker_counts_a_swap_as_one_edit_and_ignores_case()
        {
            Assert.Equal("echo", Spelling.Closest("ehco", new[] { "echo", "each" }));
            Assert.Equal("Large", Spelling.Closest("LARGE", new[] { "Large" }));
            Assert.Null(Spelling.Closest("echo", new[] { "echo" }));
            Assert.Null(Spelling.Closest("abc", new[] { "xyz" }));
        }

        public static TheoryData<string> Names => new TheoryData<string>
        {
            "HeroBanner", "hero-banner", "hero_banner", "about us", "FAQPage", "Step2Form", "maxTokens", "HTTPQuery", "userID", "_privateThing", "OrderStatus",
        };

        [Theory]
        [MemberData(nameof(Names))]
        public void Every_case_conversion_is_the_core_one(string name)
        {
            // kscript make, the conventions engine, the naming check's quick fix and the file rename all spell a name alike.
            Assert.Equal(NameCase.Snake(name), KScript.Runtime.Conventions.ToSnakeCase(name));
            Assert.Equal(NameCase.Pascal(name), KScript.Runtime.Conventions.ToPascalCase(name));
            Assert.Equal(NameCase.Snake(name), Analyzer.ToSnakeCase(name));
            Assert.Equal(NameCase.Pascal(name), Analyzer.ToPascalCase(name));
            Assert.Equal(NameCase.Kebab(name), KScript.Scaffolding.StubNames.Kebab(name));
            Assert.Equal(NameCase.Snake(name).TrimStart('_'), KScript.Scaffolding.StubNames.Snake(name).TrimStart('_'));
            Assert.Equal(NameCase.Pascal(name), KScript.Scaffolding.StubNames.Pascal(name));
        }

        [Theory]
        [InlineData("yes", true)]
        [InlineData("y", true)]
        [InlineData("true", true)]
        [InlineData("1", true)]
        [InlineData("on", true)]
        [InlineData("no", false)]
        [InlineData("n", false)]
        [InlineData("false", false)]
        [InlineData("0", false)]
        [InlineData("off", false)]
        public void Every_yes_no_word_reads_the_same_everywhere(string word, bool yes)
        {
            Assert.Equal(yes, FlagText.Read(word));
            Assert.True(KScript.Syntax.Markup.CodeArguments.IsBoolWord(word));
            // The converter writes an optional field from the same reader.
            var doc = KScript.Syntax.Markup.MarkupParser.Parse($"<kscript><type name=\"T\"><field name=\"a\" type=\"int\" optional=\"{word}\" /></type></kscript>", KScript.Syntax.Markup.DocumentKind.Script);
            string code = KScript.Syntax.Markup.ScriptConverter.ToCode(doc).Text;
            Assert.Contains(yes ? "a?: int" : "a: int", code);
        }
    }
}

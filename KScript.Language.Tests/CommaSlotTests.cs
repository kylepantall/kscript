using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Tests
{
    /// <summary>
    /// Kyle's rule (30 November 2026): in every comma-separated list, a comma with nothing before it (<c>f(, a)</c>,
    /// <c>[a,, b]</c>, <c>[,,, id]</c>) is an error with a fix that removes it, as is a trailing comma before <c>)</c> on
    /// the same line. One wording (<see cref="Commas"/>) whichever parser reads the list.
    /// </summary>
    public class CommaSlotTests
    {
        private static readonly LanguageService Service = new LanguageService(files: new MemoryFiles());

        private static string Migration(string step) =>
            "import KScript.Data\n\nMigration {\n  CreateTable(name: 't') {\n    Field(name: 'id', type: int, key, auto)\n    Field(name: 'owner', type: string)\n    " + step + "\n  }\n}\n";

        public static IEnumerable<object[]> EmptySlots() => new[]
        {
            new object[] { "element arguments", Migration("Field(name: 'links', type: json,, optional)") },
            new object[] { "element arguments, a run", Migration("Field(name: 'links', type: json,,,, optional)") },
            new object[] { "element arguments, first", Migration("Field(, name: 'links', type: json)") },
            new object[] { "a list of names", Migration("Index(columns: [,,, id])") },
            new object[] { "a list of names, between", Migration("Index(columns: [id,, owner])") },
            new object[] { "a model option's names", "import KScript.Data\n\nmodel P(hidden: [,a]) {\n  a: string\n}\n" },
            new object[] { "an array", "$x = [1,, 2]\necho $x" },
            new object[] { "an array, first", "$x = [, 1]\necho $x" },
            new object[] { "a map", "$x = { a: 1,, b: 2 }\necho $x" },
            new object[] { "call arguments", "echo 'a'->pad(5,, ' ')" },
            new object[] { "lambda parameters", "$x = fn(a,, b) => $a\necho $x" },
            new object[] { "function parameters", "fn f(a,, b) => $a\necho @f(1, 2)" },
            new object[] { "enum words", "enum Size { s,, m }\necho Size.s" },
            new object[] { "match patterns", "$x = match 1 { 1,, 2 => 'a', _ => 'b' }\necho $x" },
        };

        [Theory]
        [MemberData(nameof(EmptySlots))]
        public void ACommaWithNothingBeforeItIsAnErrorWithAFix(string construct, string text)
        {
            DocumentAnalysis analysis = Service.Analyze(text, Path.Combine(Path.GetTempPath(), "kscript-commas", "main.kscript"));
            List<Diagnostic> commas = analysis.Diagnostics.Where(d => d.Message == Commas.Empty).ToList();
            Assert.True(commas.Count > 0, $"{construct}: no error, got {string.Join("; ", analysis.Diagnostics.Select(d => d.Message))}");
            Assert.All(commas, d =>
            {
                Assert.Equal(DiagnosticSeverity.Error, d.Severity);
                Assert.Equal(",", text.Substring(d.Span.Start, d.Span.Length));
                Assert.Equal(Commas.RemoveFix, Assert.Single(d.Fixes).Title);
            });
            // Removing every extra comma leaves the list clean.
            string fixedText = text;
            foreach (Diagnostic d in commas.OrderByDescending(d => d.Span.Start)) fixedText = fixedText.Remove(d.Span.Start, d.Span.Length);
            DocumentAnalysis after = Service.Analyze(fixedText, Path.Combine(Path.GetTempPath(), "kscript-commas", "main.kscript"));
            Assert.DoesNotContain(after.Diagnostics, d => d.Message == Commas.Empty);
        }

        [Fact]
        public void AWrappedListMayEndWithAComma()
        {
            DocumentAnalysis analysis = Service.Analyze(Migration("Field(\n      name: 'links',\n      type: json,\n    )"), Path.Combine(Path.GetTempPath(), "kscript-commas", "main.kscript"));
            Assert.DoesNotContain(analysis.Diagnostics, d => d.Message is Commas.Empty or Commas.Trailing);
            Assert.DoesNotContain(Service.Analyze("fn f(\n  a,\n  b,\n) => $a\necho @f(1, 2)", Path.Combine(Path.GetTempPath(), "kscript-commas", "main.kscript")).Diagnostics, d => d.Message == Commas.Empty);
        }

        [Theory]
        [InlineData("Index(columns: \"\")")]
        [InlineData("Index(columns: '')")]
        [InlineData("Index(columns: [])")]
        public void AListOfNamesTheElementNeedsCannotBeEmpty(string step)
        {
            Assert.Contains(Service.Analyze(Migration(step), Path.Combine(Path.GetTempPath(), "kscript-commas", "main.kscript")).Diagnostics,
                d => d.Severity == DiagnosticSeverity.Error && d.Message.StartsWith("columns needs at least one name", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData("Index(columns: 'owner, id')", "[owner, id]")]
        [InlineData("Index(columns: \"owner, id\")", "[owner, id]")]
        public void AListOfNamesIsAnArray(string step, string array)
        {
            Diagnostic d = Assert.Single(Service.Analyze(Migration(step), Path.Combine(Path.GetTempPath(), "kscript-commas", "main.kscript")).Diagnostics,
                d => d.Code == DiagnosticCodes.PreferArrayList);
            Assert.Equal("Write " + array, d.Fixes[0].Title);
        }

        [Fact]
        public void NamesInAListAreBare()
        {
            string text = Migration("Index(columns: [owner, 'id'])");
            Diagnostic d = Assert.Single(Service.Analyze(text, Path.Combine(Path.GetTempPath(), "kscript-commas", "main.kscript")).Diagnostics,
                d => d.Code == DiagnosticCodes.OneSpelling);
            Assert.Equal("'id'", text.Substring(d.Span.Start, d.Span.Length));
            Assert.Equal("Write id", d.Fixes[0].Title);
        }

        [Fact]
        public void AnArgumentWithNoValueIsAnErrorOnItsName()
        {
            string text = Migration("Field(name: 'links', type: json, optional: )");
            Diagnostic d = Assert.Single(Service.Analyze(text, Path.Combine(Path.GetTempPath(), "kscript-commas", "main.kscript")).Diagnostics,
                d => d.Message.StartsWith("Write a value for optional", StringComparison.Ordinal));
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Equal("optional", text.Substring(d.Span.Start, d.Span.Length));
        }

        [Theory]
        [InlineData("Field(name: 'links', type: json, auto)", true)]
        [InlineData("Field(name: 'n', type: int, auto)", true)]
        [InlineData("Field(name: 'n', type: int, key, auto)", false)]
        public void AutoNumbersOnlyAnIntKey(string field, bool error)
        {
            string text = "import KScript.Data\n\nMigration {\n  CreateTable(name: 't') {\n    " + field + "\n  }\n}\n";
            bool reported = Service.Analyze(text, Path.Combine(Path.GetTempPath(), "kscript-commas", "main.kscript")).Diagnostics
                .Any(d => d.Severity == DiagnosticSeverity.Error && d.Message == "auto numbers the rows of an int key: type: int, key, auto.");
            Assert.Equal(error, reported);
        }

        [Fact]
        public void AnEnumColumnNeedsValues()
        {
            Assert.Contains(Service.Analyze(Migration("Field(name: 'x', type: enum, values: [])"), Path.Combine(Path.GetTempPath(), "kscript-commas", "main.kscript")).Diagnostics,
                d => d.Severity == DiagnosticSeverity.Error && d.Message == "An enum column needs its values: values: [member, admin].");
        }
    }
}

using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Syntax;
using KScript.Syntax.Markup;

namespace KScript.Language.Tests
{
    /// <summary>Built-in options typed with the type forms: a job's unique_by: Self.fields[], Resource only: (index|show|...)[].</summary>
    public class BuiltInFieldTypeTests
    {
        private static readonly LanguageService Service = new LanguageService();

        private static DocumentAnalysis Analyze(string source) =>
            Analyzer.Analyze(source, Path.Combine(AnalyzerCoverageTests.Folder, "jobs.kscript"), EmptyFileSystem.Instance);

        private static List<CompletionItem> Complete(string textWithCaret)
        {
            (string text, int offset) = TestHelpers.WithCaret(textWithCaret);
            return Service.GetCompletions(Service.Analyze(text, "test.kscript"), offset, null);
        }

        private const string Job = "import KScript.Queue\n\njob ShipOrder(unique_for: 1h, unique_by: [{0}]) {{\n  order_id: int\n  courier: string\n\n  fn handle() {{\n    echo $order_id\n  }}\n}}\n";

        [Fact]
        public void A_jobs_unique_by_names_its_fields()
        {
            DocumentAnalysis analysis = Analyze(string.Format(Job, "order_id, courier"));
            Assert.DoesNotContain(analysis.Diagnostics, d => d.Code == DiagnosticCodes.UnknownColumn);
            Assert.Contains(analysis.NamedColumns, c => c.Name == "courier");
        }

        [Fact]
        public void A_misspelt_unique_by_field_is_an_error_with_a_fix()
        {
            Diagnostic d = Assert.Single(Analyze(string.Format(Job, "ordr_id")).Diagnostics, d => d.Code == DiagnosticCodes.UnknownColumn);
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Contains("ShipOrder has no field 'ordr_id'. Did you mean order_id?", d.Message);
        }

        [Fact]
        public void A_jobs_unique_by_completes_its_fields()
        {
            List<CompletionItem> items = Complete(string.Format(Job, "order_id, ‸"));
            Assert.Contains(items, i => i.Label == "courier");
            Assert.DoesNotContain(items, i => i.Label == "order_id");
        }

        private const string Routes = "import KScript.Http\n\nfn index() => []\nfn show(id) => id\n\nRoutes {{\n  Resource(path: /people, to: @index, only: [{0}])\n}}\n";

        [Fact]
        public void A_resource_only_takes_action_words()
        {
            DocumentAnalysis ok = Analyze(string.Format(Routes, "index, show"));
            Assert.DoesNotContain(ok.Diagnostics, d => d.Code == DiagnosticCodes.InvalidAttributeValue);
            Diagnostic d = Assert.Single(Analyze(string.Format(Routes, "index, shwo")).Diagnostics, d => d.Code == DiagnosticCodes.InvalidAttributeValue);
            Assert.Contains("'shwo' isn't a valid only. Use index, store, show, update, destroy.", d.Message);
            Assert.Equal("show", Assert.Single(d.Fixes).Changes.Single().NewText);
        }
    

        private const string Post = "type Post {\n  title: string\n  views: int\n}\n$p = Post({ title: 'Hi', views: 3 })\n";

        [Theory]
        [InlineData("echo $p->pick([titel])", "titel")]
        [InlineData("echo $p->omit(['veiws'])", "veiws")]
        [InlineData("echo [$p]->pluck(veiws)", "veiws")]
        [InlineData("echo [$p]->pluck([title, viewz])", "viewz")]
        public void Methods_typed_Self_fields_check_the_receivers_fields(string call, string wrong)
        {
            Diagnostic d = Assert.Single(Analyze(Post + call).Diagnostics, d => d.Code == DiagnosticCodes.UnknownColumn);
            Assert.Contains($"Post has no field '{wrong}'.", d.Message);
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        }

        [Theory]
        [InlineData("echo $p->pick([title, views])")]
        [InlineData("echo [$p]->pluck(title)")]
        [InlineData("$m = { a: 1 }\necho $m->pick(['zz'])")]
        public void Known_fields_and_plain_maps_are_fine(string call) =>
            Assert.DoesNotContain(Analyze(Post + call).Diagnostics, d => d.Code == DiagnosticCodes.UnknownColumn || d.Severity == DiagnosticSeverity.Error);
    }
}

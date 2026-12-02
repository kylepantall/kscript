using KScript.Language.Analysis;
using KScript.Language.Features;
using static KScript.Language.Tests.TestHelpers;

namespace KScript.Language.Tests
{
    /// <summary>A field's default is a value of its type: completion offers only what the type allows, and anything else is an error.</summary>
    public class FieldDefaultChoiceTests
    {
        private static readonly LanguageService Service = new LanguageService();
        private const string Head = """
            import KScript.Data
            enum NoteColor { yellow, pink, blue }
            type NoteFile { name: string; size: int }
            """ + "\n";

        private static List<CompletionItem> Completions(string fields)
        {
            (string text, int offset) = WithCaret(Head + "model Note {\n  " + fields + "\n}\n");
            return Service.GetCompletions(Analyze(text, "note.kscript"), offset).ToList();
        }

        [Theory]
        [InlineData("$color: NoteColor = ‸")]
        [InlineData("$color: NoteColor = ye‸")]
        [InlineData("$color: NoteColor = '‸'")]
        [InlineData("$color: NoteColor? = ‸")]
        public void EnumDefaultsOfferOnlyTheEnumWords(string field)
        {
            var items = Completions("$title: string = ''\n  " + field);
            Assert.Equal(new[] { "yellow", "pink", "blue" }, items.Select(i => i.Label).Where(l => l is "yellow" or "pink" or "blue"));
            Assert.DoesNotContain(items, i => i.Label.StartsWith('$'));
        }

        [Theory]
        [InlineData("$size: small|large = ‸", new[] { "small", "large" })]
        [InlineData("$pinned: bool = ‸", new[] { "true", "false" })]
        public void OtherLimitedTypesOfferTheirValues(string field, string[] expected)
        {
            var items = Completions(field);
            Assert.All(expected, e => Assert.Contains(items, i => i.Label == e));
            Assert.DoesNotContain(items, i => i.Label.StartsWith('$'));
        }

        [Fact]
        public void ARecordItemInAListDefaultOffersTheItemsKeys()
        {
            var items = Completions("$title: string = ''\n  $files: NoteFile[] = [{‸}]");
            Assert.Contains(items, i => i.Label.StartsWith("name"));
            Assert.Contains(items, i => i.Label.StartsWith("size"));
            Assert.DoesNotContain(items, i => i.Label.StartsWith('$'));
        }

        [Theory]
        [InlineData("$color: NoteColor = 'r'", "'r' isn't a NoteColor")]
        [InlineData("$color: NoteColor = r", "'r' isn't a NoteColor")]
        [InlineData("$size: small|large = huge", "'huge' isn't one of these words")]
        [InlineData("$count: int = 'abc'", "must be an int")]
        [InlineData("$owner: email = 'nope'", "isn't an email")]
        [InlineData("$files: NoteFile[] = [{ nme: 'a' }]", "nme")]
        [InlineData("$files: NoteFile[] = [{ size: 'big' }]", "size")]
        public void DefaultsTheTypeCantHoldAreErrors(string field, string expected)
        {
            DocumentAnalysis analysis = Analyze(Head + "model Note {\n  " + field + "\n}\n", "note.kscript");
            Assert.Contains(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains(expected));
        }

        [Theory]
        [InlineData("$color: NoteColor = 'yellow'")]
        [InlineData("$color: NoteColor = yellow")]
        [InlineData("$color: NoteColor = NoteColor.yellow")]
        [InlineData("$size: small|large = 'large'")]
        [InlineData("$size: small|large = large")]
        [InlineData("$files: NoteFile[] = [{ name: 'a', size: 2 }]")]
        public void DefaultsTheTypeHoldsAreFine(string field)
        {
            DocumentAnalysis analysis = Analyze(Head + "model Note {\n  " + field + "\n}\n", "note.kscript");
            Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        }

        [Fact]
        public void KeysAlreadyWrittenArentOfferedAgain()
        {
            var items = Completions("$file: NoteFile = { name: 'a', ‸ }");
            Assert.Equal(new[] { "size:" }, items.Where(i => i.Kind == CompletionKind.Field).Select(i => i.Label));
            Assert.Equal("size: ", items.Single(i => i.Label == "size:").InsertText);
        }

        [Fact]
        public void AFieldDefaultDoesntSeeTheOtherFields()
        {
            DocumentAnalysis analysis = Analyze(Head + "model Note {\n  title: string = ''\n  body: string = $title\n}\n", "note.kscript");
            Assert.Contains(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("$title"));
        }

        [Fact]
        public void AnEnumFromAnotherFileIsCheckedAndOffered()
        {
            string folder = AnalyzerCoverageTests.Folder;
            var files = new AnalyzerCoverageTests.Files(("types/note-color.kscript", "/// The paper colours.\nenum NoteColor { yellow, pink, blue }\n"));
            const string model = "import KScript.Data\nimport \"../types/note-color.kscript\"\n\n/// A note.\nmodel BoardNote {\n  title: string = ''\n  color: NoteColor = ";
            DocumentAnalysis bad = Analyzer.Analyze(model + "'r'\n}\n", Path.Combine(folder, "models", "board-note.kscript"), files);
            Diagnostic error = Assert.Single(bad.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Contains("'r' isn't a NoteColor", error.Message);
            Assert.DoesNotContain(bad.Diagnostics, d => d.Code == DiagnosticCodes.ModelDrift);

            (string text, int offset) = WithCaret(model + "‸\n}\n");
            var items = Service.GetCompletions(Analyzer.Analyze(text, Path.Combine(folder, "models", "board-note.kscript"), files), offset);
            Assert.Equal(new[] { "yellow", "pink", "blue" }, items.Where(i => i.Kind == CompletionKind.Value).Select(i => i.Label));
            Assert.DoesNotContain(items, i => i.Label.StartsWith('$'));
        }

        [Fact]
        public void AnEnumMemberMustBeOneOfItsWords()
        {
            DocumentAnalysis analysis = Analyze(Head + "model Note {\n  color: NoteColor = NoteColor.purple\n}\n", "note.kscript");
            Assert.Contains(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("NoteColor has no 'purple'"));
        }
    }
}

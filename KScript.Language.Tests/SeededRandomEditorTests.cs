using KScript.Language.Features;

namespace KScript.Language.Tests
{
    /// <summary>The editor offers @random_generator and its methods where KScript.Math is imported.</summary>
    public class SeededRandomEditorTests
    {
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "kscript-seeded-random-editor");

        private static readonly LanguageService Service = new LanguageService(files: new MemoryFiles());

        private static List<string> Complete(string textWithCaret)
        {
            (string text, int offset) = TestHelpers.WithCaret(textWithCaret);
            return Service.GetCompletions(Service.Analyze(text, Path.Combine(Folder, "main.kscript")), offset).Select(i => i.Label).ToList();
        }

        [Fact]
        public void The_command_is_offered_after_an_at()
        {
            Assert.Contains("random_generator", Complete("import KScript.Math\n$x = @‸"));
        }

        [Fact]
        public void A_generator_offers_its_methods_and_not_texts()
        {
            List<string> methods = Complete("import KScript.Math\n$r = @random_generator('a'->sha256())\n$x = $r->‸");
            foreach (string method in new[] { "next", "float", "int", "pick", "shuffle" }) Assert.Contains(method, methods);
            Assert.DoesNotContain("upper", methods);
            Assert.DoesNotContain("next", Complete("import KScript.Math\n$r = 'text'\n$x = $r->‸"));
        }
    }
}

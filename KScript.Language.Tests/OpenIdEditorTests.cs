using KScript.Language.Features;

namespace KScript.Language.Tests
{
    /// <summary>The editor offers signing in with another site's account (@openid_start and the rest) where KScript.Auth is imported.</summary>
    public class OpenIdEditorTests
    {
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "kscript-openid-editor");

        private static readonly LanguageService Service = new LanguageService(files: new MemoryFiles());

        private static readonly string[] Commands = { "openid_start", "openid_finish", "openid_logout_url", "openid_notice", "openid_question" };

        private static List<CompletionItem> Complete(string textWithCaret)
        {
            (string text, int offset) = TestHelpers.WithCaret(textWithCaret);
            return Service.GetCompletions(Service.Analyze(text, Path.Combine(Folder, "main.kscript")), offset).ToList();
        }

        [Fact]
        public void The_sign_in_commands_are_offered_after_an_at()
        {
            List<string> labels = Complete("import KScript.Auth\n$x = @‸").Select(i => i.Label).ToList();
            foreach (string command in Commands) Assert.Contains(command, labels);
        }

        [Fact]
        public void They_are_not_offered_as_session_methods()
        {
            List<string> methods = Complete("import KScript.Auth\n$x = $session->‸").Select(i => i.Label).ToList();
            Assert.Contains("pull", methods);
            foreach (string command in Commands) Assert.DoesNotContain(command, methods);
        }

        [Fact]
        public void Accepting_one_writes_the_call()
        {
            CompletionItem start = Assert.Single(Complete("import KScript.Auth\n$x = @openid_st‸"), i => i.Label == "openid_start");
            Assert.StartsWith("openid_start", start.InsertText ?? start.Label);
        }

        [Fact]
        public void The_finished_sign_in_is_not_typed_as_text()
        {
            List<string> methods = Complete("import KScript.Auth\n$result = @openid_finish()\n$x = $result->‸").Select(i => i.Label).ToList();
            Assert.DoesNotContain("upper", methods);
        }
    }
}

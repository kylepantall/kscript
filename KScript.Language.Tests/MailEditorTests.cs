using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Syntax;

namespace KScript.Language.Tests
{
    /// <summary>The editor offers KScript.Mail's @send_mail and @fake_mail, email verification and the verified middleware where they work.</summary>
    public class MailEditorTests
    {
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "kscript-mail-editor");

        private static readonly LanguageService Service = new LanguageService(files: new MemoryFiles());

        private static List<string> Complete(string textWithCaret)
        {
            (string text, int offset) = TestHelpers.WithCaret(textWithCaret);
            return Service.GetCompletions(Service.Analyze(text, Path.Combine(Folder, "main.kscript")), offset).Select(i => i.Label).ToList();
        }

        private static List<string> Problems(string text) =>
            Service.Analyze(text, Path.Combine(Folder, "main.kscript")).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message).ToList();

        [Fact]
        public void Send_mail_and_fake_mail_come_with_the_import()
        {
            // Without the import, picking @send_mail adds it too.
            (string bare, int at) = TestHelpers.WithCaret("$x = @‸");
            CompletionItem send = Service.GetCompletions(Service.Analyze(bare, Path.Combine(Folder, "main.kscript")), at).Single(i => i.Label.TrimStart('@') == "send_mail");
            Assert.Contains(send.AdditionalEdits, e => e.NewText.Contains("import KScript.Mail", StringComparison.Ordinal));
            List<string> commands = Complete("import KScript.Mail\n$x = @‸");
            Assert.Contains("send_mail", commands);
            Assert.Contains("fake_mail", commands);
        }

        [Fact]
        public void A_fake_mailer_offers_its_checks()
        {
            List<string> methods = Complete("import KScript.Mail\n$mail = @fake_mail()\n$x = $mail->‸");
            foreach (string method in new[] { "sent", "queued", "has_sent", "count", "count_of", "clear" }) Assert.Contains(method, methods);
            Assert.DoesNotContain("lock", methods);
        }

        [Fact]
        public void Send_mail_takes_one_body_and_queue_as_a_flag()
        {
            Assert.Empty(Problems("import KScript.Mail\n@send_mail(to: 'a@example.com', subject: 'Hi', text: 'Hello', queue)\n"));
            Assert.Contains(Problems("import KScript.Mail\n@send_mail(to: 'a@example.com', subject: 'Hi', text: 'Hello', html: '<p>Hello</p>')\n"), m => m.Contains("html:", StringComparison.Ordinal));
            List<string> named = Complete("import KScript.Mail\n@send_mail(to: 'a@example.com', subject: 'Hi', text: 'Hello', ‸)");
            Assert.Contains("queue", named);
            Assert.Contains("attachments:", named);
        }

        [Fact]
        public void Verification_and_the_verified_middleware_are_offered()
        {
            List<string> auth = Complete("import KScript.Auth\n$x = @‸");
            Assert.Contains("verification_token", auth);
            Assert.Contains("verify_email", auth);
            Assert.Contains("verified", Complete("import KScript.Http\n\nRoutes {\n  Get(path: \"/x\", redirect: \"/\", middleware: ‸)\n}"));
        }
    }
}

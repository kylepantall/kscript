using KScript.Language.Features;

namespace KScript.Language.Tests
{
    /// <summary>The editor offers signed links, encryption, rate limits, cache locks and the session's pull and clear where they work.</summary>
    public class SecurityEditorTests
    {
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "kscript-security-editor");

        private static readonly LanguageService Service = new LanguageService(files: new MemoryFiles());

        private static List<string> Complete(string textWithCaret)
        {
            (string text, int offset) = TestHelpers.WithCaret(textWithCaret);
            return Service.GetCompletions(Service.Analyze(text, Path.Combine(Folder, "main.kscript")), offset).Select(i => i.Label).ToList();
        }

        [Fact]
        public void Rate_limits_offer_their_methods()
        {
            List<string> methods = Complete("import KScript.Cache\nl = @rate_limit('k', limit: 5, per: 1m)\nx = $l->‸");
            foreach (string method in new[] { "attempt", "available_in", "clear", "hit", "is_limited", "remaining" }) Assert.Contains(method, methods);
            Assert.DoesNotContain("lock", methods);
            Assert.DoesNotContain("rate_limit", Complete("x = @‸"));
            Assert.Contains("rate_limit", Complete("import KScript.Cache\nx = @‸"));
        }

        [Fact]
        public void Caches_offer_lock_and_pull_and_sessions_offer_pull_and_clear()
        {
            List<string> cache = Complete("import KScript.Cache\nx = $cache->‸");
            Assert.Contains("lock", cache);
            Assert.Contains("pull", cache);
            List<string> session = Complete("import KScript.Auth\nx = $session->‸");
            Assert.Contains("pull", session);
            Assert.Contains("clear", session);
        }

        [Fact]
        public void Signed_links_and_encryption_are_offered()
        {
            Assert.Contains("encrypt", Complete("x = @‸"));
            Assert.Contains("decrypt", Complete("x = @‸"));
            Assert.Contains("signed_url", Complete("import KScript.Http\nx = @‸"));
            Assert.DoesNotContain("signed_url", Complete("x = @‸"));
            Assert.Contains("has_valid_signature", Complete("import KScript.Http\n\nRoutes {\n  Get(path: \"/x\") {\n    return $request.‸\n  }\n}"));
            Assert.Contains("signed", Complete("import KScript.Http\n\nRoutes {\n  Get(path: \"/x\", redirect: \"/\", middleware: ‸)\n}"));
        }
    }
}

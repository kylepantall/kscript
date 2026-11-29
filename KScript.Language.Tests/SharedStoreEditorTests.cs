using KScript.Language.Features;

namespace KScript.Language.Tests
{
    /// <summary>The editor offers the database cache store and accepts throttle:user.</summary>
    public class SharedStoreEditorTests
    {
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "kscript-shared-store-editor");

        private static readonly LanguageService Service = new LanguageService(files: new MemoryFiles());

        private static List<string> Complete(string textWithCaret)
        {
            (string text, int offset) = TestHelpers.WithCaret(textWithCaret);
            return Service.GetCompletions(Service.Analyze(text, Path.Combine(Folder, "main.kscript")), offset).Select(i => i.Label).ToList();
        }

        [Fact]
        public void The_cache_command_offers_the_database_store()
        {
            List<string> stores = Complete("import KScript.Cache\nx = @cache(‸)");
            foreach (string store in new[] { "memory", "file", "database" }) Assert.Contains(store, stores);
        }

        [Fact]
        public void Database_caches_and_per_user_throttles_check_clean()
        {
            Assert.Empty(Service.Analyze("import KScript.Cache\nshared = @cache(database, name: 'shared')\necho $shared->get('x')\n", Path.Combine(Folder, "main.kscript")).Diagnostics);
            Assert.Empty(Service.Analyze("import KScript.Http\n\nRoutes {\n  Get(path: \"/x\", redirect: \"/\", middleware: throttle:30:user)\n}\n", Path.Combine(Folder, "routes.kscript")).Diagnostics);
        }
    }
}

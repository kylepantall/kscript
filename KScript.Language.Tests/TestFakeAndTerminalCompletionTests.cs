using KScript.Language.Analysis;
using KScript.Language.Features;

using static KScript.Language.Tests.TestHelpers;

namespace KScript.Language.Tests
{
    /// <summary>
    /// expect's close_to, within and has checks, @fake_llm and its prompts, and the terminal's progress bar and
    /// multiple menus are offered where they are written, and stay out of places they don't belong.
    /// </summary>
    public class TestFakeAndTerminalCompletionTests
    {
        private static readonly LanguageService Service = new LanguageService(files: EmptyFileSystem.Instance);

        private static List<CompletionItem> Complete(string marked, string file)
        {
            (string text, int offset) = WithCaret(marked);
            return Service.GetCompletions(Service.Analyze(text, file), offset);
        }

        private static List<string> Labels(string marked, string file) => Complete(marked, file).Select(i => i.Label).ToList();

        [Theory]
        [InlineData("test(name: \"t\") {\n  expect(0.1 + 0.2, ‸)\n}\n", "a.test.kscript")]
        [InlineData("<test name=\"t\">\n  <expect value=\"0.1 + 0.2\" ‸ />\n</test>", "a.test.ks.xml")]
        public void Expect_offers_close_to_within_and_has(string code, string file)
        {
            List<string> offered = Labels(code, file).Select(l => l.TrimEnd(':', '=')).ToList();
            Assert.Contains("close_to", offered);
            Assert.Contains("within", offered);
            Assert.Contains("has", offered);
        }

        [Fact]
        public void Expect_checks_stay_out_of_other_calls()
        {
            List<string> offered = Labels("test(name: \"t\") {\n  echo @format_list(['a'], ‸)\n}\n", "a.test.kscript").Select(l => l.TrimEnd(':', '=')).ToList();
            Assert.DoesNotContain("close_to", offered);
            Assert.DoesNotContain("has", offered);
        }

        [Fact]
        public void A_fake_model_offers_its_prompts_and_count()
        {
            List<string> offered = Labels("import KScript.AI\n\nfake = @fake_llm(['Paris'])\necho $fake->‸", "main.kscript");
            Assert.Contains("prompts", offered);
            Assert.Contains("count", offered);
            Assert.DoesNotContain("ask", offered);
        }

        [Fact]
        public void A_progress_bar_offers_advance_and_its_fields()
        {
            const string start = "import KScript.Terminal\n\nprogress(into: bar, total: 3) \"Importing\"\n";
            Assert.Contains("advance", Labels(start + "$bar->‸", "main.kscript"));
            List<string> fields = Labels(start + "echo $bar.‸", "main.kscript");
            Assert.Contains("current", fields);
            Assert.Contains("total", fields);
            Assert.DoesNotContain("advance", Labels("import KScript.Terminal\n\nitems = [1]\necho $items->‸", "main.kscript"));
        }

        [Fact]
        public void A_menu_offers_multiple()
        {
            List<string> offered = Labels("import KScript.Terminal\n\nmenu(into: picks, options: ['a', 'b'], ‸) \"Pick\"", "main.kscript").Select(l => l.TrimEnd(':', '=')).ToList();
            Assert.Contains("multiple", offered);
        }

        [Theory]
        [InlineData("test(name: \"t\") {\n  expect(0.1 + 0.2, close_to: 0.3, within: 0.01)\n  expect({ a: 1, b: 2 }, has: { a: 1 })\n}\n", "a.test.kscript")]
        [InlineData("import KScript.AI\n\nfake = @fake_llm(fn(prompt) => $prompt)\necho $fake->prompts()\n", "main.kscript")]
        [InlineData("import KScript.Terminal\n\nprogress(into: bar, total: 3) \"Importing\"\n$bar->advance(2)\necho $bar.current\nmenu(into: picks, options: ['a', 'b'], multiple: true) \"Pick\"\necho $picks\n", "main.kscript")]
        public void The_new_checks_fakes_and_prompts_check_clean(string code, string file) => AssertClean(Analyze(code, file));
    }
}

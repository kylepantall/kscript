using KScript.Language.Analysis;
using KScript.Language.Features;

using static KScript.Language.Tests.TestHelpers;

namespace KScript.Language.Tests
{
    /// <summary>
    /// The text, list, map and date helpers are offered on the receivers that have them, their word choices are
    /// offered where they are passed, and none of them leaks onto another type.
    /// </summary>
    public class BuiltInHelperCompletionTests
    {
        private static readonly LanguageService Service = new LanguageService(files: EmptyFileSystem.Instance);

        private static List<CompletionItem> Complete(string marked, string file = "main.kscript")
        {
            (string text, int offset) = WithCaret(marked);
            return Service.GetCompletions(Service.Analyze(text, file), offset);
        }

        private static List<string> Labels(string marked, string file = "main.kscript") => Complete(marked, file).Select(i => i.Label).ToList();

        [Theory]
        [InlineData("name = 'Order Total'\necho $name->‸", "main.kscript")]
        [InlineData("<let name=\"name\" value=\"'Order Total'\" />\n<echo>{ $name->‸ }</echo>", "main.ks.xml")]
        public void Text_offers_its_case_hash_and_cutting_helpers(string code, string file)
        {
            List<string> offered = Labels(code, file);
            foreach (string name in new[] { "snake_case", "camel_case", "kebab_case", "pascal_case", "hmac", "sha1", "sha512", "before", "after_last", "last_index_of", "squish", "words", "wrap", "mask", "is_numeric" })
                Assert.Contains(name, offered);
            Assert.DoesNotContain("window", offered);
            Assert.DoesNotContain("map_keys", offered);
        }

        [Fact]
        public void Accepting_a_text_helper_inserts_its_call()
        {
            CompletionItem item = Assert.Single(Complete("name = 'a'\necho $name->snake_c‸"), i => i.Label == "snake_case");
            Assert.StartsWith("snake_case(", item.InsertText ?? item.Label + "(", StringComparison.Ordinal);
        }

        [Fact]
        public void Lists_offer_set_operations_and_windows_but_text_and_maps_do_not()
        {
            List<string> list = Labels("items = [1, 2]\necho $items->‸");
            foreach (string name in new[] { "difference", "intersect", "union", "count_by", "take_while", "skip_while", "window", "replace_at" })
                Assert.Contains(name, list);
            Assert.DoesNotContain("snake_case", list);
            List<string> map = Labels("stock = { apples: 3 }\necho $stock->‸");
            Assert.DoesNotContain("window", map);
            Assert.DoesNotContain("difference", map);
        }

        [Fact]
        public void Maps_offer_the_list_callbacks()
        {
            List<string> map = Labels("stock = { apples: 3 }\necho $stock->‸");
            foreach (string name in new[] { "reject", "any", "all", "find", "reduce", "map_keys", "sort_by" })
                Assert.Contains(name, map);
        }

        [Fact]
        public void An_hmac_algorithm_is_one_of_its_words()
        {
            List<CompletionItem> items = Complete("body = 'x'\necho $body->hmac('key', ‸)");
            Assert.Contains(items, i => i.Kind == CompletionKind.Value && i.Label == "sha512");
            Assert.Contains(items, i => i.Kind == CompletionKind.Value && i.Label == "sha1");
            Assert.DoesNotContain(items, i => i.Kind == CompletionKind.Value && i.Label == "md5");
        }

        [Theory]
        [InlineData("echo 'Hello'->contains('h', ignore_case: true)")]
        [InlineData("echo 'Hello'->replace('h', 'j', ignore_case: true)")]
        [InlineData("echo [1, 2]->difference([2], by: fn(n) => $n)")]
        [InlineData("echo { a: 1 }->map_keys(fn(key) => $key->upper())")]
        [InlineData("echo 'a b'->wrap(width: 10)")]
        [InlineData("echo 'x'->hmac('key', sha512)")]
        public void The_new_calls_check_clean(string code) => AssertClean(Analyze(code, "main.kscript"));
    }
}

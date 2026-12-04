using KScript.Language.Features;
using KScript.Syntax;

namespace KScript.Language.Tests
{
    /// <summary>An element that must sit inside another (an Item in a List) may be repeated or chosen by a loop or branch between them.</summary>
    public sealed class OwningParentTests
    {
        private readonly LanguageService service = new LanguageService();

        [Theory]
        [InlineData("for step in ['Whisk', 'Fry'] {\n    Item \"{$step}\"\n  }")]
        [InlineData("if true {\n    Item 'Whisk'\n  }")]
        [InlineData("if false {\n    Item 'Whisk'\n  } else {\n    Item 'Fry'\n  }")]
        public void An_item_in_a_loop_or_branch_inside_a_list_is_inside_the_list(string inside)
        {
            string text = "import KScript.Document\n\nDocument(title: 'Recipes', into: book) {\n  List(style: number) {\n  " + inside + "\n  }\n}\necho $book->convert(to: markdown)\n";
            var analysis = service.Analyze(text, Path.Combine(Path.GetTempPath(), "owning-parent.kscript"));
            Assert.DoesNotContain(analysis.Diagnostics, d => d.Code == DiagnosticCodes.MisplacedElement);
        }

        [Fact]
        public void An_item_in_a_loop_outside_any_list_is_still_reported()
        {
            string text = "import KScript.Document\n\nDocument(title: 'Recipes', into: book) {\n  for step in ['Whisk'] {\n    Item \"{$step}\"\n  }\n}\n";
            var analysis = service.Analyze(text, Path.Combine(Path.GetTempPath(), "owning-parent-out.kscript"));
            Assert.Contains(analysis.Diagnostics, d => d.Code == DiagnosticCodes.MisplacedElement && d.Message.Contains("'Item' only works inside List"));
        }
    }
}

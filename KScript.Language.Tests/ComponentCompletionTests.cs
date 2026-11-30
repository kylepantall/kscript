using KScript.Language.Features;

namespace KScript.Language.Tests
{
    /// <summary>Completion for components drawn as statements, their inputs, and the surface each render draws on.</summary>
    public sealed class ComponentCompletionTests : IDisposable
    {
        private readonly string folder = Path.Combine(Path.GetTempPath(), "kscript-component-completion-" + Guid.NewGuid().ToString("N"));
        private readonly LanguageService service = new LanguageService();

        public ComponentCompletionTests()
        {
            Directory.CreateDirectory(Path.Combine(folder, "components"));
            File.WriteAllText(Path.Combine(folder, "components", "note-card.kscript"), """
                import KScript.UI

                type NoteCard extends Component {
                  construct({ title: string, body: string = '' })

                  fn render() {
                    Box(padding: 8) {
                      Text "{$title}"
                      slot
                    }
                  }

                  fn render(terminal) {
                    echo "* {$title}"
                  }
                }

                """);
            File.WriteAllText(Path.Combine(folder, "components", "finding.kscript"), """
                import KScript.Document

                type Finding extends Component {
                  construct({ title: string })

                  fn render() {
                    Paragraph "{$title}"
                  }
                }

                """);
        }

        public void Dispose() => Directory.Delete(folder, recursive: true);

        private List<CompletionItem> At(string markup, string trigger = null, string file = "main.kscript")
        {
            var (text, offset) = TestHelpers.WithCaret(markup);
            string path = Path.Combine(folder, file);
            File.WriteAllText(path, text);
            return service.GetCompletions(service.Analyze(text, path), offset, trigger);
        }

        private const string Imports = "import KScript.UI\nimport KScript.Document\nimport \"components/note-card.kscript\"\nimport \"components/finding.kscript\"\n\n";

        [Fact]
        public void A_window_offers_the_components_that_render_there_with_their_inputs()
        {
            var items = At(Imports + "Window(title: \"Notes\") {\n  ‸\n}\n");
            var card = Assert.Single(items, i => i.Label == "NoteCard");
            Assert.Equal("NoteCard(title: ${1:title}) {\n\t$0\n}", card.InsertText);
            Assert.DoesNotContain(items, i => i.Label == "Finding");
            Assert.DoesNotContain(items, i => i.Label == "Section");
            Assert.Contains(items, i => i.Label == "Column");
        }

        [Fact]
        public void A_document_offers_its_components_and_elements_but_not_a_window_s()
        {
            var items = At(Imports + "Document(title: \"Report\") {\n  ‸\n}\n");
            Assert.Contains(items, i => i.Label == "Finding" && i.InsertText == "Finding(title: ${1:title})");
            Assert.Contains(items, i => i.Label == "Section");
            Assert.DoesNotContain(items, i => i.Label == "NoteCard");
            Assert.DoesNotContain(items, i => i.Label == "Column");
        }

        [Fact]
        public void A_script_offers_the_components_with_a_terminal_render()
        {
            var items = At(Imports + "‸\n");
            Assert.Contains(items, i => i.Label == "NoteCard");
            Assert.DoesNotContain(items, i => i.Label == "Finding");
        }

        [Fact]
        public void A_window_render_does_not_offer_document_elements()
        {
            var items = At("import KScript.UI\nimport KScript.Document\n\ntype Card extends Component {\n  fn render(window) {\n    ‸\n  }\n}\n", file: "components/card.kscript");
            Assert.DoesNotContain(items, i => i.Label == "Section");
            Assert.Contains(items, i => i.Label == "Column");
            var plain = At("import KScript.UI\nimport KScript.Document\n\nfn part() {\n  ‸\n}\n");
            Assert.Contains(plain, i => i.Label == "Section");
        }

        [Fact]
        public void A_component_statement_completes_its_inputs()
        {
            var items = At(Imports + "Window(title: \"Notes\") {\n  NoteCard(‸)\n}\n", "(");
            Assert.Contains(items, i => i.Label == "title" && i.InsertText == "title: $1");
            Assert.Contains(items, i => i.Label == "body" && i.Detail == "input");
            Assert.Contains(items, i => i.Label == "id");
            var after = At(Imports + "Window(title: \"Notes\") {\n  NoteCard(title: 'Milk', ‸)\n}\n", ",");
            Assert.DoesNotContain(after, i => i.Label == "title");
            Assert.Contains(after, i => i.Label == "body");
        }

        [Fact]
        public void Fn_render_completes_the_surfaces()
        {
            var items = At("type Card extends Component {\n  fn render(‸\n}\n", "(", "components/card.kscript");
            Assert.Equal(new[] { "window", "terminal", "document" }, items.Select(i => i.Label));
            Assert.Empty(At("fn render(‸\n", "("));
        }
    }
}

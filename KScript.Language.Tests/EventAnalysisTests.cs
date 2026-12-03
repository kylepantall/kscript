using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Tests
{
    /// <summary>event Name { } and listener for Event { } (KScript.Queue) in the parser, the checker and the converter.</summary>
    public sealed class EventAnalysisTests : IDisposable
    {
        private readonly string folder = Path.Combine(Path.GetTempPath(), "kscript-events-" + Guid.NewGuid().ToString("N"));
        private readonly LanguageService service = new LanguageService();

        public EventAnalysisTests()
        {
            Directory.CreateDirectory(Path.Combine(folder, "events"));
            Directory.CreateDirectory(Path.Combine(folder, "listeners"));
            File.WriteAllText(Path.Combine(folder, "kscript.json"), "{ \"name\": \"shop\" }");
            File.WriteAllText(Path.Combine(folder, "events", "orders.kscript"), Events);
        }

        public void Dispose() => Directory.Delete(folder, recursive: true);

        private const string Events = """
            import KScript.Queue

            /// An order went through.
            event OrderPlaced {
              order_id: int
              total: number
            }

            """;

        private const string Listener = """
            import KScript.Queue
            import "../events/orders.kscript"

            /// What happens after an order.
            listener for OrderPlaced {
              fn log_order(event: OrderPlaced) {
                log "Order {$event.order_id} placed"
              }
            }

            job SendReceipt(listens_to: OrderPlaced) {
              order_id: int

              fn handle() {
                log "Receipt {.order_id}"
              }
            }

            """;

        private DocumentAnalysis Check(string name, string text)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, text);
            return service.Analyze(text, path);
        }

        private static string Messages(DocumentAnalysis a) => string.Join("\n", a.Diagnostics.Select(d => d.Code + " " + d.Message));

        [Fact]
        public void An_event_and_its_listeners_check_clean()
        {
            Assert.Equal(string.Empty, Messages(Check("events/orders.kscript", Events)));
            Assert.Equal(string.Empty, Messages(Check("listeners/orders.kscript", Listener)));
            Assert.Equal(string.Empty, Messages(Check("main.kscript", "import KScript.Queue\nimport \"events/orders.kscript\"\n\necho @dispatch_event(OrderPlaced(order_id: 7, total: 2))\n")));
        }

        [Fact]
        public void A_variable_called_event_or_listener_is_still_a_variable()
        {
            Assert.Equal(string.Empty, Messages(Check("plain.kscript", "$event = 3\n$listener = $event + 1\necho $listener\n")));
            MarkupDocument doc = MarkupParser.Parse(new SourceText("listener forty = 1\n"), MarkupParser.KindFromPath("a.kscript"), "a.kscript");
            Assert.DoesNotContain(doc.DescendantElements(), e => e.Name == "listener" && e.GetAttribute("for") != null);
        }

        [Fact]
        public void The_listener_is_checked_as_it_would_run()
        {
            string messages = Messages(Check("broken.kscript", """
                import KScript.Queue
                import "events/orders.kscript"

                listener for Nope {
                }

                listener for OrderPlaced {
                  fn a(event: OrderPlaced, more: int) {
                  }
                  fn b(event: OrderPlaced) {
                  }
                  fn b(event: OrderPlaced) {
                  }
                  echo "no"
                }

                job Late(listens_to: Gone) {
                  fn handle() {
                  }
                }

                """));
            Assert.Contains("There's no event called Nope.", messages);
            Assert.Contains("There's no event called Gone.", messages);
            Assert.Contains("A listener takes the event and nothing else: fn a(event: OrderPlaced).", messages);
            Assert.Contains("The OrderPlaced listener has 'b' twice. Keep one.", messages);
            Assert.Contains("listener for OrderPlaced { } holds fn listeners only, not echo.", messages);
        }

        [Fact]
        public void It_converts_to_xml_and_back()
        {
            string source = Events + "listener for OrderPlaced {\n  fn log_order(event: OrderPlaced) => $event.order_id\n}\n";
            string xml = ScriptConverter.Convert(source, "orders.kscript").Text;
            Assert.Contains("<event name=\"OrderPlaced\" description=\"An order went through.\">", xml);
            Assert.Contains("<listener for=\"OrderPlaced\">", xml);
            string back = ScriptConverter.Convert(xml, "orders.ks.xml").Text;
            Assert.Contains("/// An order went through.\nevent OrderPlaced {\n  order_id: int\n  total: number\n}", back);
            Assert.Contains("listener for OrderPlaced {\n  fn log_order(event: OrderPlaced) => $event.order_id\n}", back);
        }
    }
}

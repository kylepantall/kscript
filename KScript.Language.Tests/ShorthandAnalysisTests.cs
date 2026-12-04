using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Syntax;

namespace KScript.Language.Tests
{
    /// <summary>A handler's optional named shorthands (toggle:, call:, increment:, set:, add:, remove:) in the checker.</summary>
    public sealed class ShorthandAnalysisTests : IDisposable
    {
        private readonly string folder = Path.Combine(Path.GetTempPath(), "kscript-shorthands-" + Guid.NewGuid().ToString("N"));
        private readonly LanguageService service = new LanguageService();

        public ShorthandAnalysisTests() => Directory.CreateDirectory(Path.Combine(folder, "_components"));

        public void Dispose() => Directory.Delete(folder, recursive: true);

        private const string Board = """
            import KScript.Web

            type TagBoard extends Component {
              open: bool = false
              count: int = 0
              tab: string = 'all'
              draft: string = ''
              tags: string[] = []

              fn save(note: string) {
                .draft = $note
              }

              fn clear() {
                .draft = ''
              }

              fn render() => ```html
              <p>{$open} {$count} {$tab} {$draft} {$tags->join(', ')}</p>
              HANDLERS
              ```
            }
            """;

        private DocumentAnalysis Check(string handlers)
        {
            string text = Board.Replace("HANDLERS", handlers.Replace("\n", "\n  "));
            string path = Path.Combine(folder, "_components", "tag-board.kscript");
            File.WriteAllText(path, text);
            return TestHelpers.WithoutUnused(service.Analyze(text, path));
        }

        private static string Messages(DocumentAnalysis a) => string.Join("\n", a.Diagnostics.Select(d => d.Code + " " + d.Message));

        [Fact]
        public void Every_action_checks_clean_on_a_field_of_its_type()
        {
            TestHelpers.AssertClean(Check("""
                <button @on-click(toggle: $open)>a</button>
                <button @on-click(call: $clear)>b</button>
                <button @on-click(call: $save, with: ['hi'])>c</button>
                <button @on-click(increment: $count)>d</button>
                <button @on-click(increment: $count, by: 5)>e</button>
                <button @on-click(decrement: $count, by: 2)>f</button>
                <button @on-click(set: $tab, to: 'notes')>g</button>
                <button @on-click(add: $draft, to: $tags, set: $draft, to: '')>h</button>
                <button @on-click(remove: 'x', from: $tags)>i</button>
                <button @on-click(toggle: $open, increment: $count)>j</button>
                <button on-click="toggle: $open">k</button>
                """));
        }

        [Theory]
        [InlineData("toggle: $tab", "KS5005 toggle: works on a bool field, and $tab is string.")]
        [InlineData("increment: $tab", "KS5005 increment: works on a number field, and $tab is string.")]
        [InlineData("add: 'x', to: $tab", "KS5005 add: works on a list field, and $tab is string.")]
        [InlineData("set: $tab", "KS2003 set: needs to: as well.")]
        [InlineData("toggle: $open, by: 2", "KS2003 by: goes straight after increment: or decrement:, and only once.")]
        [InlineData("increment: $count, by: 2, by: 3", "KS2003 by: goes straight after increment: or decrement:, and only once.")]
        [InlineData("explode: $open", "KS2003 A handler has no 'explode:' shorthand. It takes toggle:, call:, increment:")]
        [InlineData("toggle: $open, count += 1", "Shorthands and statements can't be mixed in one handler.")]
        [InlineData("call: $tab", "KS5005 call: needs a function or one of the component's methods, and $tab is string.")]
        [InlineData("toggle: $nope", "$nope is not defined")]
        [InlineData("call: $nope", "$nope is not defined")]
        [InlineData("call: $save, with: [$nope]", "$nope is not defined")]
        public void A_mistake_in_a_shorthand_is_reported(string handler, string message)
        {
            Assert.Contains(message, Messages(Check($"<button @on-click({handler})>x</button>")));
        }

        [Fact]
        public void Modifiers_options_and_conditions_check_clean()
        {
            TestHelpers.AssertClean(Check("""
                <button @on-click(reset: $draft, confirm: 'Clear it?', once)>a</button>
                <button @on-click(cycle: $tab, through: ['all', 'open'], self)>b</button>
                <input @on-keydown(call: $clear, key: [ctrl, s], prevent)>
                <input @on-input(set: $tab, to: 'x', debounce: 300ms, throttle: 1s, disable)>
                <input @bind($draft, on: blur, trim, debounce: 200ms)>
                <input @bind($count, as: int)>
                <p @show($open)>c</p>
                <button @live-disable(while: $draft == '')>d</button>
                """));
        }

        [Theory]
        [InlineData("confirm: 'Sure?'", "KS2003 confirm: changes when an action runs, and this handler has no action.")]
        [InlineData("toggle: $open, once, once", "once: is given twice.")]
        [InlineData("toggle: $open, once: yes", "once is a yes/no option: write once on its own, or not once.")]
        [InlineData("toggle: $open, key: [ctrl]", "key: needs a key as well as ctrl, alt, shift or meta")]
        [InlineData("toggle: $open, key: banana", "key: takes a key name")]
        [InlineData("cycle: $tab, through: 'all'", "KS5005")]
        [InlineData("explode: $open", "confirm:, key:")]
        public void A_mistake_in_a_modifier_is_reported(string handler, string message)
        {
            Assert.Contains(message, Messages(Check($"<button @on-click({handler})>x</button>")));
        }

        [Theory]
        [InlineData("<input @bind($draft, on: later)>", "on: takes input, change, blur or action.")]
        [InlineData("<input @bind($draft, wait: 2)>", "@bind has no 'wait:' option.")]
        [InlineData("<input @bind($draft, trim: 1)>", "trim is a yes/no option: write trim on its own, or not trim.")]
        [InlineData("<input @bind($draft, as: int, as: int)>", "as: is given twice.")]
        public void A_mistake_in_a_binding_is_reported(string tag, string message)
        {
            Assert.Contains(message, Messages(Check(tag)));
        }

        [Theory]
        [InlineData("<button @on-click(toggle: $open, once{0}true)>x</button>", "once", "once")]
        [InlineData("<button @on-click(toggle: $open, prevent{0}false)>x</button>", "prevent", "not prevent")]
        [InlineData("<button @on-click(self{0}true, toggle: $open)>x</button>", "self", "self")]
        [InlineData("<input @bind($draft, trim{0}true)>", "trim", "trim")]
        [InlineData("<span @drag(copy{0}true, value: $draft)>x</span>", "copy", "copy")]
        [InlineData("<span @drag(front{0}false)>x</span>", "front", "not front")]
        public void A_yes_no_option_given_by_name_is_written_as_a_flag(string tag, string name, string flag)
        {
            foreach (string spacing in new[] { ":", ": ", ":   ", ":\t" })
            {
                string written = string.Format(tag, spacing);
                DocumentAnalysis analysis = Check(written);
                Diagnostic warning = Assert.Single(analysis.Diagnostics, d => d.Code == DiagnosticCodes.FlagValue);
                Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
                Assert.Contains($"'{name}' is a yes/no option, so write it as a flag: {flag}.", warning.Message);
                QuickFix fix = Assert.Single(warning.Fixes);
                Assert.Equal("Write " + flag, fix.Title);
                Assert.Equal(flag, Assert.Single(fix.Changes).NewText);
            }
        }

        [Fact]
        public void Flags_check_clean_in_any_place_and_with_not()
        {
            TestHelpers.AssertClean(Check("""
                <button @on-click(once, toggle: $open)>a</button>
                <button @on-click(toggle: $open, not once, prevent)>b</button>
                <input @bind($draft, not trim, on: blur)>
                <span @drag(copy, value: $draft, not front)>c</span>
                """));
        }

        [Theory]
        [InlineData("<button @on-click(toggle: $open, confirm)>x</button>", "confirm isn't a yes/no option, so it needs a value: confirm: 'Delete this note?'.")]
        [InlineData("<button @on-click(toggle: $open, debounce)>x</button>", "debounce isn't a yes/no option, so it needs a value: debounce: 300ms.")]
        [InlineData("<button @on-click(toggle: $open, save)>x</button>", "save isn't a yes/no option, so it needs a value: save: $note.")]
        [InlineData("<button @on-click(toggle: $open, sideways)>x</button>", "A handler has no 'sideways' flag. Its yes/no modifiers are prevent, once, self, disable.")]
        [InlineData("<input @bind($draft, on)>", "on isn't a yes/no option, so it needs a value: on: input.")]
        [InlineData("<input @bind($draft, debounce)>", "debounce isn't a yes/no option, so it needs a value: debounce: 300ms.")]
        [InlineData("<span @drag(scroll)>x</span>", "scroll isn't a yes/no option, so it needs a value: scroll: '.board'.")]
        public void A_bare_word_for_an_option_that_takes_a_value_is_reported(string tag, string message)
        {
            Assert.Contains(message, Messages(Check(tag)));
        }

        [Fact]
        public void A_misspelt_action_offers_the_right_name()
        {
            string text = Board.Replace("HANDLERS", "<button @on-click(incremnt: $count)>x</button>");
            DocumentAnalysis analysis = Check("<button @on-click(incremnt: $count)>x</button>");
            Diagnostic problem = Assert.Single(analysis.Diagnostics);
            Assert.Equal("incremnt", text.Substring(problem.Span.Start, problem.Span.Length));
            Assert.Equal("Change to increment", Assert.Single(problem.Fixes).Title);
        }

        [Fact]
        public void A_field_a_shorthand_changes_counts_as_written()
        {
            // count is only ever changed by the handler, so it isn't reported as never changed or unused.
            DocumentAnalysis analysis = Check("<button @on-click(increment: $count)>x</button>");
            Assert.DoesNotContain(analysis.Diagnostics, d => d.Message.Contains("count", StringComparison.Ordinal));
        }
    

        [Fact]
        public void Class_switches_check_clean_in_both_forms()
        {
            TestHelpers.AssertClean(Check("""
                <li class="item" @class(open: $open, 'is-busy': $count > 3)>a</li>
                <li @class({ $open: ['open', 'wide'], [$open, $count > 1]: 'both', $open or $count > 9: 'any' })>b</li>
                <li @class({ $open: $tab })>c</li>
                """));
        }

        [Theory]
        [InlineData("<li @class(open: $tab)>x</li>", "KS5005 @class: $tab must be true or false (or a list of them), and it is string.")]
        [InlineData("<li @class({ [$open, $tab]: 'x' })>x</li>", "KS5005 @class: [$open, $tab] must be true or false (or a list of them), and it is string.")]
        [InlineData("<li @class({ $open: 'not a class' })>x</li>", "KS3006 @class: 'not a class' isn't a class name.")]
        [InlineData("<li @class(open)>x</li>", "KS3006 @class: Each entry is a class and a condition, such as done: $todo.done.")]
        [InlineData("<li @class({ $nope: 'x' })>x</li>", "$nope is not defined")]
        public void A_mistake_in_a_class_switch_is_reported(string tag, string message)
        {
            Assert.Contains(message, Messages(Check(tag)));
        }
    

        private (List<CompletionItem> Items, HoverResult Hover) At(string handlers)
        {
            (string text, int offset) = TestHelpers.WithCaret(Board.Replace("HANDLERS", handlers));
            string path = Path.Combine(folder, "_components", "tag-board.kscript");
            File.WriteAllText(path, text);
            DocumentAnalysis analysis = service.Analyze(text, path);
            return (service.GetCompletions(analysis, offset), service.GetHover(analysis, offset));
        }

        [Fact]
        public void Completion_offers_the_shorthands_and_the_companion_that_goes_next()
        {
            List<string> start = At("<button @on-click(\u2038)>x</button>").Items.Select(i => i.Label).ToList();
            Assert.Contains("toggle:", start);
            Assert.Contains("increment:", start);

            List<string> next = At("<button @on-click(increment: $count, \u2038)>x</button>").Items.Select(i => i.Label).ToList();
            Assert.Equal("by:", next[0]);
            Assert.Contains("toggle:", next);
            Assert.DoesNotContain("open", next);

            Assert.Equal("to:", At("<button @on-click(set: $tab, t\u2038)>x</button>").Items[0].Label);
            Assert.DoesNotContain(At("<button @on-click(count += 1, \u2038)>x</button>").Items, i => i.Label == "toggle:");
        }

        [Fact]
        public void Completion_lists_only_the_fields_an_action_takes()
        {
            Assert.Equal(new[] { "$open" }, At("<button @on-click(toggle: \u2038)>x</button>").Items.Select(i => i.Label));
            Assert.Equal(new[] { "$count" }, At("<button @on-click(increment: $\u2038)>x</button>").Items.Select(i => i.Label));
            Assert.Equal(new[] { "$tags" }, At("<button @on-click(add: $draft, to: \u2038)>x</button>").Items.Select(i => i.Label));
            Assert.Equal("$count", Assert.Single(At("<button @on-click(toggle: $open, decrement: $co\u2038)>x</button>").Items).InsertText);
        }

        [Fact]
        public void Completion_offers_each_modifier_once_and_hover_explains_it()
        {
            List<CompletionItem> items = At("<button @on-click(toggle: $open, \u2038)>x</button>").Items;
            Assert.Contains(items, i => i.Label == "confirm:" && i.Detail == "modifier");
            Assert.Contains(items, i => i.Label == "reset:");
            List<string> later = At("<button @on-click(toggle: $open, confirm: 'Sure?', \u2038)>x</button>").Items.Select(i => i.Label).ToList();
            Assert.DoesNotContain("confirm:", later);
            Assert.Contains("debounce:", later);
            Assert.Contains("(handler modifier)", At("<button @on-click(toggle: $open, conf\u2038irm: 'Sure?')>x</button>").Hover.Markdown);
        }

        [Fact]
        public void Hover_on_a_shorthand_shows_what_it_stands_for()
        {
            HoverResult hover = At("<button @on-click(add: $draft, t\u2038o: $tags)>x</button>").Hover;
            Assert.Contains("**add:** (handler shorthand)", hover.Markdown);
            Assert.Contains("Same as `$tags = $tags->push($draft)`.", hover.Markdown);
            Assert.Contains("Same as `$open = not $open`", At("<button @on-click(tog\u2038gle: $open)>x</button>").Hover.Markdown);
            Assert.DoesNotContain("Same as", At("<button @on-click(ca\u2038ll: $clear)>x</button>").Hover.Markdown);
        }
    }
}

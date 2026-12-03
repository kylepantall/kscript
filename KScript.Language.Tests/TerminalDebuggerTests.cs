using KScript.Debugging;
using KScript.Runtime;

namespace KScript.Language.Tests
{
    /// <summary>
    /// kscript --debug: the debugger in the terminal, driven by typed commands, with checks on what it prints (where it
    /// paused, the lines around it, variables, the call stack and breakpoints) and on the script's own output.
    /// </summary>
    public sealed class TerminalDebuggerTests : IDisposable
    {
        private readonly string folder = Path.Combine(Path.GetTempPath(), "kscript-tdebug-" + Guid.NewGuid().ToString("N"));

        public TerminalDebuggerTests() => Directory.CreateDirectory(folder);

        public void Dispose()
        {
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }

        private const string Basket = """
            fn line_total(price: number, quantity: int) {
              $total = $price * $quantity
              return $total
            }

            $prices = [2.5, 4]
            $basket_total = 0
            for price in $prices {
              $basket_total += @line_total($price, quantity: 2)
            }
            echo "Basket: {$basket_total}"
            """;

        private string Script(string name, string text)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, text.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
            return path;
        }

        /// <summary>Runs <paramref name="path"/> in the terminal debugger with <paramref name="commands"/> typed in. Returns what the terminal showed.</summary>
        private static (string Shown, Exception Stopped) Debug(string path, string commands, params string[] breaks)
        {
            var terminal = new StringWriter { NewLine = "\n" };
            var session = new DebugSession();
            _ = new TerminalDebugger(session, path, breaks, new StringReader(commands), terminal);
            Exception stopped = null;
            try
            {
                new Interpreter(new KScriptHost(terminal), options: new InterpreterOptions { Debugger = session }).RunFile(path);
            }
            catch (Exception ex)
            {
                stopped = ex;
            }
            return (terminal.ToString(), stopped);
        }

        [Fact]
        public void Pauses_before_the_first_line_and_steps_over_a_line_at_a_time()
        {
            string path = Script("basket.kscript", Basket);
            var (shown, stopped) = Debug(path, "n\nv\nc\n");

            Assert.Null(stopped);
            Assert.Contains("Paused before the first line in basket.kscript:6\n  4 │ }\n  5 │ \n→ 6 │ $prices = [2.5, 4]\n  7 │ $basket_total = 0\n  8 │ for price in $prices {\n", shown);
            Assert.Contains("Paused in basket.kscript:7\n", shown);
            Assert.Contains("Globals\n  $prices = [2.5, 4]  list\n", shown);
            Assert.EndsWith("Basket: 13\n", shown);
        }

        [Fact]
        public void Steps_into_a_function_shows_its_locals_and_steps_out_again()
        {
            string path = Script("basket.kscript", Basket);
            var (shown, _) = Debug(path, "s\nv\nn\np $total * 2\nw\no\nq\n", "9");

            Assert.Contains("Paused at a breakpoint in basket.kscript:9\n", shown);
            Assert.Contains("Paused in line_total(), basket.kscript:2\n", shown);
            Assert.Contains("Locals\n  $price    = 2.5  number\n", shown);
            Assert.Contains("Paused in line_total(), basket.kscript:3\n", shown);
            Assert.Contains("debug> 10  number\n", shown);
            Assert.Contains("debug> → line_total(), basket.kscript:3\n  basket.kscript:9\n", shown);
            // Step out finishes line_total() and the line that called it: the next stop is the loop's second pass.
            Assert.Matches("Paused in basket.kscript:9\n(.*\n)*.*q", shown + "q");
        }

        [Fact]
        public void Enter_repeats_the_last_step_and_quit_stops_the_script()
        {
            string path = Script("basket.kscript", Basket);
            var (shown, stopped) = Debug(path, "n\n\nq\n");

            Assert.Contains("Paused in basket.kscript:7\n", shown);
            Assert.Contains("Paused in basket.kscript:8\n", shown);
            Assert.DoesNotContain("Basket:", shown);
            Assert.True(stopped is OperationCanceledException or KScriptException { Type: "Cancelled" }, stopped?.ToString());
        }

        [Fact]
        public void Breakpoints_are_added_listed_moved_to_a_statement_and_removed()
        {
            string path = Script("basket.kscript", Basket);
            var (shown, stopped) = Debug(path, "b\nb 5\nb\nb 40\nb nine\nd 6\nd 6\nc\n");

            Assert.Null(stopped);
            Assert.Contains("debug> No breakpoints. b 12 adds one at line 12.\n", shown);
            // Line 5 is blank, so the breakpoint moves to line 6, the next statement.
            Assert.Contains("debug> Breakpoint at line 6.\n", shown);
            Assert.Contains("debug>   basket.kscript:6\n", shown);
            Assert.Contains("debug> No statement starts on or after line 40 of basket.kscript.\n", shown);
            Assert.Contains("debug> 'nine' isn't a line.", shown);
            Assert.Contains("debug> Removed the breakpoint at line 6.\n", shown);
            Assert.Contains("debug> There is no breakpoint at 6. b lists them.\n", shown);
        }

        [Fact]
        public void A_break_in_another_script_pauses_there()
        {
            Script("maths.kscript", "fn double(n: int) {\n  $twice = $n * 2\n  return $twice\n}");
            string path = Script("main.kscript", "import \"maths.kscript\"\n$answer = @double(21)\necho $answer");
            var (shown, _) = Debug(path, "v\nc\n", Path.Combine(folder, "maths.kscript") + ":2");

            Assert.Contains("Paused at a breakpoint in double(), maths.kscript:2\n", shown);
            Assert.Contains("  $n = 21  number\n", shown);
            Assert.EndsWith("42\n", shown);
        }

        [Fact]
        public void Pauses_on_an_error_with_its_message()
        {
            string path = Script("share.kscript", "$people = 0\nif $people == 0 {\n  throw Validation \"Nobody to share with.\"\n}");
            var (shown, stopped) = Debug(path, "p $people\nc\n", "3");

            Assert.Contains("Paused on an error in share.kscript:3\n  Nobody to share with.\n", shown);
            Assert.Contains("debug> 0  number\n", shown);
            Assert.IsType<KScriptException>(stopped);
        }

        [Fact]
        public void Help_lists_the_commands_and_a_mistake_says_how_to_find_them()
        {
            string path = Script("basket.kscript", Basket);
            var (shown, _) = Debug(path, "h\nfly\np\np $missing\nl\nc\n");

            foreach (var (keys, _) in TerminalDebugger.Commands) Assert.Contains("  " + keys, shown);
            Assert.Contains("debug> There is no command 'fly'. Type h for the commands.\n", shown);
            Assert.Contains("debug> What should it print? For example: p $total\n", shown);
            Assert.Contains("$missing", shown.Substring(shown.IndexOf("debug> What should", StringComparison.Ordinal)));
        }

        [Fact]
        public void When_input_ends_the_script_runs_to_the_end()
        {
            string path = Script("basket.kscript", Basket);
            var (shown, stopped) = Debug(path, string.Empty);

            Assert.Null(stopped);
            Assert.EndsWith("Basket: 13\n", shown);
        }

        [Fact]
        public void A_break_that_isnt_a_line_is_refused_before_the_script_runs()
        {
            string path = Script("basket.kscript", Basket);
            var error = Assert.Throws<KScriptException>(() => new TerminalDebugger(new DebugSession(), path, new[] { "missing.kscript:3" }, TextReader.Null, TextWriter.Null));
            Assert.Contains("There is no script at", error.Message);
        }
    }
}

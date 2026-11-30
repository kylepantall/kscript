using System.Text;

using KScript.Metadata;
using KScript.Output;
using KScript.Runtime;

using A = KScript.Metadata.AttributeInfo;
using K = KScript.Metadata.AttributeKind;

namespace KScript.Terminal
{
    /// <summary>
    /// KScript.Terminal: asking questions and printing nicely in a terminal. &lt;input&gt;, &lt;picker&gt;,
    /// &lt;menu&gt;, &lt;confirm&gt;, &lt;clear&gt;, &lt;pause&gt;, colours, <c>&lt;echo format="markdown"&gt;</c>, and the
    /// kscript CLI's own output style: &lt;info&gt;, &lt;success&gt;, &lt;warn&gt;, &lt;alert&gt;, &lt;heading&gt;,
    /// &lt;detail&gt;, &lt;bullets&gt;, &lt;task&gt; and &lt;table&gt;.
    /// </summary>
    public sealed class TerminalPackage : KScriptPackage
    {
        public override string Name => "KScript.Terminal";

        public override string Description => "Prompts, menus, colours, Markdown, and artisan-style labels, tasks and tables for terminal scripts.";

        protected override void Register(PackageBuilder p)
        {
            p.Element(new ElementInfo("input", "Asks for a line of input and stores it. The element text is the prompt. With `type`, the answer is converted and asked again until it fits.", ContentKind.Template,
                new A("into", K.DeclareVariable, "The variable that receives the answer.", true),
                new A("type", K.Enum, "Convert the answer: string (the default), int, number, bool, email, handle, uuid or password. A password is never echoed back.") { Type = "'string'|'int'|'number'|'float'|'bool'|'email'|'handle'|'uuid'|'password'" },
                new A("default", K.Expression, "The value used when the answer is empty (or input has ended)."),
                new A("secret", K.Bool, "true hides what is typed. type=\"password\" hides it too and keeps the answer as a password."),
                new A("error", K.Template, "What to say when the answer doesn't fit the type."))
            {
                Context = ElementContext.Script,
                HtmlWins = true,
                Example = "<input into=\"name\">What's your name? </input>\n<input into=\"age\" type=\"int\">Age: </input>",
            }, Input);

            p.Element(new ElementInfo("picker", "Asks for a file or folder path, and asks again until it exists.", ContentKind.Template,
                new A("into", K.DeclareVariable, "The variable that receives the path.", true),
                new A("type", K.Enum, "What to ask for: folder (the default) or file.") { Type = "folder|file" },
                new A("must_exist", K.Bool, "no accepts paths that don't exist yet."),
                new A("error", K.Template, "What to say when the path doesn't exist."))
            {
                Context = ElementContext.Script,
                Example = "<picker into=\"folder\">Which folder? </picker>",
            }, Picker);

            p.Element(new ElementInfo("menu", "Shows a numbered list and stores the chosen item. The element text is the title.", ContentKind.Template,
                new A("into", K.DeclareVariable, "The variable that receives the chosen item.", true),
                new A("options", K.Expression, "The choices: a list, or a map (the key is shown, the value is stored).", true),
                new A("at", K.DeclareVariable, "A variable for the chosen position, from 0 (a list of positions with multiple)."),
                new A("multiple", K.Bool, "true lets the answer pick several, such as 1, 3: the variable is then a list of the chosen items, in the menu's order."))
            {
                Context = ElementContext.Script,
                HtmlWins = true,
                Example = "<menu into=\"choice\" options=\"['Settings', 'Exit']\">What next?</menu>\n<menu into=\"toppings\" options=\"['Cheese', 'Ham', 'Olives']\" multiple=\"true\">Toppings?</menu>",
            }, Menu);

            p.Element(new ElementInfo("progress", "Shows a progress bar for work done in steps, and stores it: $bar->advance() moves it on. The element text is its label. At a terminal it is redrawn in place; piped output gets one line when it is done.", ContentKind.Template,
                new A("into", K.DeclareVariable, "The variable that receives the bar.", true),
                new A("total", K.Expression, "How many steps there are, such as $files->count().", true))
            {
                Context = ElementContext.Script,
                HtmlWins = true,
                DeclaresType = KType.ProgressBar,
                Example = "<let name=\"files\" value=\"['a.csv', 'b.csv', 'c.csv']\" />\n<progress into=\"bar\" total=\"$files->count()\">Importing</progress>\n<for each=\"file\" in=\"$files\">\n  <do>$bar->advance()</do>\n</for>",
            }, run =>
            {
                double total = Values.ToNumber(run.Eval("total"), run.Module.ArgumentHint("progress", "total"));
                if (total < 0 || double.IsNaN(total)) throw run.Error($"<progress> needs a total of 0 or more, not {Values.FormatNumber(total)}.", "total", ErrorTypes.Argument);
                run.Scope.Declare(run.VariableName("into"), new ProgressBar(run.Host, run.HasContent ? run.Text().Trim() : "Working", total));
                return null;
            });
            p.Method(KType.ProgressBar, "advance", "by?: number", "Moves the bar on by a number of steps (1 by default) and returns it. Reaching the total finishes the bar.", KType.ProgressBar,
                (t, c) => ((ProgressBar)t).TryCallMethod(c, "advance", out object r) ? r : null);
            p.Field(KType.ProgressBar, "current", KType.Number, "How many steps are done.");
            p.Field(KType.ProgressBar, "total", KType.Number, "How many steps there are.");
            p.Field(KType.ProgressBar, "label", KType.String, "The bar's label.");

            p.Element(new ElementInfo("confirm", "Asks a yes/no question and stores true or false.", ContentKind.Template,
                new A("into", K.DeclareVariable, "The variable that receives the answer.", true),
                new A("default", K.Bool, "The answer when nothing is typed."))
            {
                Context = ElementContext.Script,
                Example = "<confirm into=\"sure\">Delete the files?</confirm>",
            }, Confirm);

            p.Element(new ElementInfo("clear", "Clears the terminal.", ContentKind.Empty)
            {
                Context = ElementContext.Script,
                Example = "<clear />\n<echo>A fresh screen</echo>",
            }, run =>
            {
                if (run.Host.IsInteractive)
                {
                    try { run.Host.ClearScreen(); }
                    catch (IOException) { run.Host.Write("\u001b[2J\u001b[H"); }
                }
                return null;
            });

            p.Element(new ElementInfo("pause", "Waits for a key press (or Enter when input is piped). The element text is the prompt.", ContentKind.Template)
            {
                Context = ElementContext.Script,
                Example = "<pause>Press any key to continue...</pause>",
            }, run =>
            {
                string prompt = run.HasContent ? run.Text() : "Press any key to continue...";
                run.Host.Write(prompt);
                if (run.Host.IsInteractive)
                {
                    try { run.Host.ReadKey(); }
                    catch (InvalidOperationException) { run.Host.ReadLine(); }
                }
                else
                {
                    run.Host.ReadLine();
                }
                run.Host.WriteLine(string.Empty);
                return null;
            });

            p.Command("color", "text, color", "Text in a colour: red, green, yellow, blue, magenta, cyan, white, gray (or a bright_ one). Plain text when the output isn't a terminal.", KType.String,
                c => Ansi.Style(c.Host, c.Str(0), Ansi.Colour(c.Str(1)) ?? throw c.Error($"Unknown colour '{c.Str(1)}'. Use one of: {string.Join(", ", Ansi.ColourNames)}.", ErrorTypes.Argument)),
                "<echo>{ @color('Done', 'green') }</echo>");
            p.Command("bold", "text", "Bold text.", KType.String, c => Ansi.Style(c.Host, c.Str(0), "1"));
            p.Command("dim", "text", "Dimmed text.", KType.String, c => Ansi.Style(c.Host, c.Str(0), "2"));
            p.Command("italic", "text", "Italic text.", KType.String, c => Ansi.Style(c.Host, c.Str(0), "3"));
            p.Command("underline", "text", "Underlined text.", KType.String, c => Ansi.Style(c.Host, c.Str(0), "4"));
            p.Command("terminal_width", "", "The width of the terminal in characters (80 when it isn't a terminal).", KType.Number, c =>
            {
                try { return c.Host.IsInteractive ? (double)c.Host.TerminalWidth : 80d; }
                catch (IOException) { return 80d; }
            });

            p.Command("is_terminal", "", "True when a person is at a terminal, false when input or output is redirected (a pipe, a file, a test). Use it to skip animations and prompts.", KType.Bool,
                c => c.Host.IsInteractive, "<if @is_terminal()><clear /></if>");

            RegisterOutput(p);

            p.EchoFormat("markdown", (text, interpreter) => TerminalMarkdown.Render(text, Ansi.Enabled(interpreter.Host)));
            RegisterExamples(p);
        }

        /// <summary>
        /// The kscript command line's own output style (KScript.Output.CliOutput), for scripts: INFO / DONE / WARN / ERROR
        /// labels, headings, dotted details, tasks, bullet lists and tables. Coloured only at a terminal.
        /// </summary>
        private static void RegisterOutput(PackageBuilder p)
        {
            void Label(string name, string label, string code, string description) =>
                p.Element(new ElementInfo(name, description, ContentKind.Template)
                {
                    Context = ElementContext.Script,
                    Example = $"<{name}>Saved [report.pdf].</{name}>",
                }, run =>
                {
                    Write(run, o => o.Label(label, code, run.Text()));
                    return null;
                });
            Label("info", "INFO", CliOutput.InfoCode, "Prints the text after a blue INFO label, as kscript's own commands do. [Bracketed] parts are shown bold.");
            Label("success", "DONE", CliOutput.DoneCode, "Prints the text after a green DONE label.");
            Label("warn", "WARN", CliOutput.WarnCode, "Prints the text after a yellow WARN label.");

            p.Element(new ElementInfo("alert", "Prints the text after a label: type is info (the default), success, warn or error. Errors go to stderr.", ContentKind.Template,
                new A("type", K.Enum, "The label: info, success, warn or error.") { Type = "info|success|warn|error" })
            {
                Context = ElementContext.Script,
                Example = "<alert type=\"error\">The file [data.csv] is empty.</alert>",
            }, run =>
            {
                string type = run.Raw("type")?.Trim().ToLowerInvariant() ?? "info";
                string text = run.Text();
                // type is checked against its values before this runs.
                switch (type)
                {
                    case "success": Write(run, o => o.Success(text)); break;
                    case "warn": Write(run, o => o.Warn(text)); break;
                    case "error": Write(run, o => o.Error(text), error: true); break;
                    default: Write(run, o => o.Info(text)); break;
                }
                return null;
            });

            p.Element(new ElementInfo("heading", "Prints a heading in bold yellow, like the sections of kscript --help.", ContentKind.Template)
            {
                Context = ElementContext.Script,
                Example = "<heading>Settings:</heading>",
            }, run =>
            {
                Write(run, o => o.Heading(run.Text()));
                return null;
            });

            p.Element(new ElementInfo("detail", "Prints a name, a line of dots and a value: \"  Version ........ 1.2\". The text is the value.", ContentKind.Template,
                new A("name", K.Template, "The name on the left.", true))
            {
                Context = ElementContext.Script,
                Example = "<detail name=\"Total\">{ 1 + 2 }</detail>",
            }, run =>
            {
                Write(run, o => o.TwoColumn(run.Template("name"), run.Text()));
                return null;
            });

            p.Element(new ElementInfo("bullets", "Prints each item of a list on its own line, after a ⇂.", ContentKind.Empty,
                new A("items", K.Expression, "The list.", true))
            {
                Context = ElementContext.Script,
                Example = "<bullets items=\"['routes/web.kscript', 'views/home.html']\" />",
            }, run =>
            {
                object items = run.Eval("items");
                if (items is not List<object> list) throw run.Error($"items needs a list, but got {Values.Describe(items)}.", "items", ErrorTypes.Type);
                Write(run, o => o.Bullets(list.Select(Values.ToStr)));
                return null;
            });

            p.Element(new ElementInfo("task", "Runs what's inside, then prints \"  name ........ 12ms DONE\" (or FAIL, when it throws: the error goes on to be caught as usual).", ContentKind.Statements,
                new A("name", K.Template, "What the task does, such as Copying files.", true))
            {
                Context = ElementContext.Script,
                Example = "<task name=\"Adding up\">\n  <let name=\"total\" value=\"1 + 2\" />\n</task>",
            }, run =>
            {
                string name = run.Template("name");
                var clock = System.Diagnostics.Stopwatch.StartNew();
                bool ok = false;
                try
                {
                    run.RunChildren();
                    ok = true;
                }
                finally
                {
                    Write(run, o => o.TaskLine(name, ok, clock.Elapsed));
                }
                return null;
            });

            p.Element(new ElementInfo("table", "Prints a list of maps (or of lists) as a table with borders, like kscript queue status. It takes the same rows, columns, align and header as a document's Table.", ContentKind.Empty,
                new A("rows", K.Expression, "The rows: a list of maps (each a row), or a list of lists (the first is the heading row).", true),
                new A("columns", K.Expression, "Which values of each map to show, in order: a list of keys ['name', 'age'], or a map from heading to key { Name: 'name' }. Defaults to the first row's keys.") { Type = "rows.item.fields[]" },
                new A("align", K.Expression, "left, center or right for each column, such as ['left', 'right']. Numbers line up right by default."),
                new A("header", K.Bool, "false: no heading row."))
            {
                Context = ElementContext.Script,
                Example = "<table rows=\"[{ name: 'Joan', age: 82 }, { name: 'Sam', age: 9 }]\" columns=\"{ Name: 'name', Age: 'age' }\" />",
            }, run =>
            {
                TableArguments table = TableArguments.Read(run.Eval("rows"), run.Has("columns") ? run.Eval("columns") : null, run.Has("align") ? run.Eval("align") : null,
                    run.Flag("header", true), (message, argument) => run.Error(message, argument, ErrorTypes.Argument));
                List<CliAlign> align = Enumerable.Range(0, table.ColumnCount)
                    .Select(i => table.AlignOf(i) switch { "right" => CliAlign.Right, "center" => CliAlign.Center, _ => CliAlign.Left }).ToList();
                Write(run, o => o.Table(table.Headings, table.Cells.Select(row => (IReadOnlyList<string>)row.Select(v => v == null ? string.Empty : Values.ToStr(v)).ToList()), align));
                return null;
            });
        }

        /// <summary>Writes styled output through the host (so &lt;capture&gt; and tests see it), coloured when the host may.</summary>
        private static void Write(ElementRun run, Action<CliOutput> write, bool error = false)
        {
            var text = new StringWriter { NewLine = run.Host.Out.NewLine };
            int? width = null; // COLUMNS, or 80, when the host isn't a terminal
            if (run.Host.IsInteractive)
            {
                try { width = run.Host.TerminalWidth; } catch (IOException) { }
            }
            write(new CliOutput(text, run.Host.UseColour, width));
            if (error) run.Host.Error.Write(text.ToString());
            else run.Host.Write(text.ToString());
        }

        /// <summary>Usage examples, shown in hover and run by kscript docs.</summary>
        private static void RegisterExamples(PackageBuilder p)
        {
            p.Examples(("progress_bar->advance", "<progress into=\"bar\" total=\"10\">Copying</progress>\n<do>$bar->advance(4)</do>\n<do>$bar->advance(6)</do>"));
            p.Examples(
                ("@bold", "@bold('Important')"),
                ("@dim", "@dim('(optional)')"),
                ("@italic", "@italic('emphasis')"),
                ("@underline", "@underline('a link')"),
                ("@terminal_width", "@terminal_width()"));
        }

        private static string Prompt(ElementRun run)
        {
            string prompt = run.HasContent ? run.Text() : string.Empty;
            if (prompt.Length > 0 && !char.IsWhiteSpace(prompt[^1]) && !prompt.EndsWith(":", StringComparison.Ordinal) && !prompt.EndsWith("?", StringComparison.Ordinal)) return prompt;
            return prompt.Length > 0 && !char.IsWhiteSpace(prompt[^1]) ? prompt + " " : prompt;
        }

        private static string Read(ElementRun run, bool secret)
        {
            if (secret && run.Host.IsInteractive)
            {
                var sb = new StringBuilder();
                while (true)
                {
                    ConsoleKeyInfo key = run.Host.ReadKey();
                    if (key.Key == ConsoleKey.Enter) break;
                    if (key.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
                    if (!char.IsControl(key.KeyChar)) sb.Append(key.KeyChar);
                }
                run.Host.WriteLine(string.Empty);
                return sb.ToString();
            }
            string line = run.Host.ReadLine();
            if (!run.Host.IsInteractive && line != null && run.Host.Out != TextWriter.Null) run.Host.WriteLine(string.Empty);
            return line;
        }

        private static bool? Input(ElementRun run)
        {
            string name = run.VariableName("into");
            string type = run.Raw("type")?.Trim().ToLowerInvariant() ?? "string";
            bool secret = run.Flag("secret") || type == SemanticTypes.Password;
            string prompt = Prompt(run);
            bool hasDefault = run.Has("default");
            for (int attempt = 0; ; attempt++)
            {
                run.Host.Write(prompt);
                string answer = Read(run, secret);
                object value;
                if (answer == null || answer.Length == 0 && hasDefault)
                {
                    if (!hasDefault) throw run.Error($"<input into=\"{name}\"> reached the end of the input with no answer. Give it a default=\"...\".", null, ErrorTypes.Input);
                    run.Scope.Declare(name, run.Eval("default"));
                    return null;
                }

                if (SemanticTypes.IsSemantic(type))
                {
                    // An email, handle, uuid or password: tidied as the type does, or asked again with the reason.
                    if (SemanticTypes.TryConvert(type, type == SemanticTypes.Password ? answer : answer.Trim(), out value, out string reason))
                    {
                        run.Scope.Declare(name, value);
                        return null;
                    }
                    if (attempt >= 100) throw run.Error($"No valid {type} after 100 tries.", null, ErrorTypes.Input);
                    run.Host.WriteLine(run.Template("error") ?? $"That isn't {(type == SemanticTypes.Email ? "an" : "a")} {type}: {reason}. Try again.");
                    continue;
                }
                try
                {
                    value = Values.ConvertTo(answer, type == "float" ? "number" : type, "The answer");
                    run.Scope.Declare(name, value);
                    return null;
                }
                catch (KScriptException) when (attempt < 100)
                {
                    run.Host.WriteLine(run.Template("error") ?? $"Please enter {(type == "int" ? "a whole number" : type == "bool" ? "yes or no" : "a number")}.");
                }
            }
        }

        private static bool? Picker(ElementRun run)
        {
            string name = run.VariableName("into");
            bool file = (run.Raw("type")?.Trim() ?? "folder") == "file";
            bool mustExist = run.Flag("must_exist", true);
            string prompt = Prompt(run);
            for (int attempt = 0; attempt < 100; attempt++)
            {
                run.Host.Write(prompt);
                string answer = Read(run, false) ?? throw run.Error($"<picker into=\"{name}\"> reached the end of the input with no answer.", null, ErrorTypes.Input);
                string path = answer.Trim().Trim('"');
                if (path.StartsWith("~", StringComparison.Ordinal)) path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path.Substring(1);
                if (path.Length > 0) path = Path.GetFullPath(Path.Combine(run.Host.WorkingDirectory, path));
                if (path.Length > 0 && (!mustExist || (file ? File.Exists(path) : Directory.Exists(path))))
                {
                    run.Scope.Declare(name, path);
                    return null;
                }
                run.Host.WriteLine(run.Template("error") ?? $"There is no {(file ? "file" : "folder")} at '{answer.Trim()}'. Try again.");
            }
            throw run.Error("No valid path after 100 tries.", null, ErrorTypes.Input);
        }

        private static bool? Menu(ElementRun run)
        {
            string name = run.VariableName("into");
            bool multiple = run.Flag("multiple", false);
            object options = run.Eval("options");
            List<(string Label, object Value)> choices = options switch
            {
                List<object> list => list.Select(x => (x is Dictionary<string, object> m && m.TryGetValue("label", out object l) ? Values.ToStr(l) : Values.ToStr(x), x)).ToList(),
                Dictionary<string, object> map => map.Select(kv => (kv.Key, kv.Value)).ToList(),
                _ => throw run.Error($"options needs a list or a map, but got {Values.Describe(options)}.", "options", ErrorTypes.Type),
            };
            if (choices.Count == 0) throw run.Error("The menu has no options.", "options", ErrorTypes.Argument);

            string title = run.HasContent ? run.Text() : null;
            for (int attempt = 0; attempt < 100; attempt++)
            {
                if (title != null) run.Host.WriteLine(title);
                for (int i = 0; i < choices.Count; i++) run.Host.WriteLine($"  {i + 1}. {choices[i].Label}");
                run.Host.Write(multiple ? "Choose any, such as 1, 3 > " : "> ");
                string answer = Read(run, false) ?? throw run.Error($"<menu into=\"{name}\"> reached the end of the input with no answer.", null, ErrorTypes.Input);
                answer = answer.Trim();
                if (multiple)
                {
                    List<int> picked = Picks(answer, choices.Select(c => c.Label).ToList());
                    if (picked != null)
                    {
                        run.Scope.Declare(name, picked.Select(i => choices[i].Value).ToList());
                        if (run.Has("at")) run.Scope.Declare(run.VariableName("at"), picked.Select(i => (object)(double)i).ToList());
                        return null;
                    }
                    run.Host.WriteLine($"Please choose numbers from 1 to {choices.Count}, such as 1, 3.");
                    continue;
                }
                int index = -1;
                if (int.TryParse(answer, out int n) && n >= 1 && n <= choices.Count) index = n - 1;
                else index = choices.FindIndex(c => string.Equals(c.Label, answer, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    run.Scope.Declare(name, choices[index].Value);
                    if (run.Has("at")) run.Scope.Declare(run.VariableName("at"), (double)index);
                    return null;
                }
                run.Host.WriteLine($"Please choose a number from 1 to {choices.Count}.");
            }
            throw run.Error("No valid choice after 100 tries.", null, ErrorTypes.Input);
        }

        /// <summary>The positions an answer to a multiple menu picks ("1, 3", "1 3" or labels), in the menu's order, or null when one isn't a choice. An empty answer picks none.</summary>
        private static List<int> Picks(string answer, List<string> labels)
        {
            var picked = new SortedSet<int>();
            foreach (string part in answer.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int index = int.TryParse(part, out int n) && n >= 1 && n <= labels.Count ? n - 1 : labels.FindIndex(l => string.Equals(l, part, StringComparison.OrdinalIgnoreCase));
                if (index < 0) return null;
                picked.Add(index);
            }
            return picked.ToList();
        }

        private static bool? Confirm(ElementRun run)
        {
            string name = run.VariableName("into");
            bool? fallback = run.Has("default") ? run.Flag("default") : null;
            string hint = fallback == true ? "[Y/n]" : fallback == false ? "[y/N]" : "[y/n]";
            string prompt = run.HasContent ? run.Text() : "Are you sure?";
            for (int attempt = 0; attempt < 100; attempt++)
            {
                run.Host.Write($"{prompt} {hint} ");
                string answer = Read(run, false);
                if (answer == null)
                {
                    if (fallback == null) throw run.Error($"<confirm into=\"{name}\"> reached the end of the input with no answer.", null, ErrorTypes.Input);
                    run.Scope.Declare(name, fallback.Value);
                    return null;
                }
                if (answer.Trim().Length == 0 && fallback != null)
                {
                    run.Scope.Declare(name, fallback.Value);
                    return null;
                }
                if (Values.ParseBool(answer) is bool b && answer.Trim().Length > 0)
                {
                    run.Scope.Declare(name, b);
                    return null;
                }
                run.Host.WriteLine("Please answer y or n.");
            }
            throw run.Error("No valid answer after 100 tries.", null, ErrorTypes.Input);
        }
    }

    /// <summary>ANSI colours and styles, used only when the output is an interactive terminal (and NO_COLOR isn't set).</summary>
    public static class Ansi
    {
        private static readonly Dictionary<string, string> Colours = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["black"] = "30", ["red"] = "31", ["green"] = "32", ["yellow"] = "33", ["blue"] = "34", ["magenta"] = "35", ["cyan"] = "36", ["white"] = "37",
            ["gray"] = "90", ["grey"] = "90", ["bright_red"] = "91", ["bright_green"] = "92", ["bright_yellow"] = "93", ["bright_blue"] = "94",
            ["bright_magenta"] = "95", ["bright_cyan"] = "96", ["bright_white"] = "97",
        };

        public static IEnumerable<string> ColourNames => Colours.Keys;

        public static string Colour(string name) => Colours.TryGetValue((name ?? string.Empty).Trim(), out string code) ? code : null;

        public static bool Enabled(KScriptHost host) => host.UseColour;

        public static string Style(KScriptHost host, string text, string code) => Enabled(host) ? Wrap(text, code) : text;

        public static string Wrap(string text, string code) => $"\u001b[{code}m{text}\u001b[0m";
    }
}

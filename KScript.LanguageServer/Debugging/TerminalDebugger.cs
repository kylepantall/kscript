using KScript.Output;
using KScript.Runtime;
using KScript.Runtime.Debugging;

namespace KScript.Debugging
{
    /// <summary>
    /// kscript --debug: the debugger in the terminal. It pauses the script before its first statement (or at each
    /// --break line), shows where it is with the lines around it, and reads a command: step over, into or out, carry
    /// on, print a variable or an expression, list the variables, show the call stack, or add and remove breakpoints.
    /// The stepping itself is <see cref="DebugSession"/>'s, the same as in the editor.
    /// </summary>
    public sealed class TerminalDebugger
    {
        private readonly DebugSession session;
        private readonly TextReader input;
        private readonly TextWriter output;
        private readonly string script;
        private readonly bool colour;
        private readonly Dictionary<string, SortedSet<int>> breakpoints = new Dictionary<string, SortedSet<int>>(StringComparer.Ordinal);
        private string lastCommand = "next";

        /// <summary>
        /// Attaches a terminal to <paramref name="session"/> for <paramref name="script"/>. <paramref name="breaks"/> are
        /// --break values: a line of the script (<c>12</c>) or a line of another one (<c>lib/cart.kscript:4</c>). With
        /// none, the script pauses before its first statement.
        /// </summary>
        public TerminalDebugger(DebugSession session, string script, IEnumerable<string> breaks, TextReader input, TextWriter output, bool colour = false)
        {
            this.session = session;
            this.script = Path.GetFullPath(script);
            this.input = input;
            this.output = output;
            this.colour = colour;
            foreach (string place in breaks ?? Enumerable.Empty<string>())
            {
                if (!TryAddBreakpoint(place, out string problem)) throw new KScriptException(problem, ErrorTypes.Argument);
            }
            if (breakpoints.Count == 0) session.StopOnEntry();
            session.Stopped += Paused;
            session.Logged += message => output.WriteLine(message);
        }

        /// <summary>The commands, as help lists them.</summary>
        public static readonly IReadOnlyList<(string Keys, string Does)> Commands = new[]
        {
            ("n, next (or Enter)", "Run this line and pause on the next one. A function it calls runs whole."),
            ("s, step", "Step into the function this line calls, or to the next line."),
            ("o, out", "Run to the end of this function and pause on the line after the call."),
            ("c, continue", "Run until the next breakpoint, or the end."),
            ("p, print <expression>", "Print a variable or work out an expression here: p $total, p $items->count()."),
            ("v, vars", "List the variables this line sees: locals, then the script's globals."),
            ("w, where", "Show the call stack: each function the script is inside."),
            ("l, list", "Show the lines around this one again."),
            ("b, break <line>", "Add a breakpoint at a line of this script, or file:line. On its own, list them."),
            ("d, delete <line>", "Remove a breakpoint."),
            ("q, quit", "Stop the script here."),
            ("h, help", "Show these commands."),
        };

        private void Paused(StopReason reason, string text)
        {
            output.Flush();
            DebugFrame frame = session.Frames.FirstOrDefault();
            if (frame == null) return;
            string why = reason switch
            {
                StopReason.Entry => "before the first line",
                StopReason.Breakpoint => "at a breakpoint",
                StopReason.Exception => "on an error",
                StopReason.Pause => "where it had got to",
                _ => null,
            };
            output.WriteLine();
            output.WriteLine(Style("1;36", $"Paused {(why != null ? why + " " : string.Empty)}in {Where(frame)}"));
            if (reason == StopReason.Exception && text != null) output.WriteLine(Style("31", "  " + text));
            List(frame);
            if (reason == StopReason.Entry) output.WriteLine(Style("2", "  Type h for the commands, n to run a line."));
            while (true)
            {
                output.Write(Style("1", "debug> "));
                output.Flush();
                string line = input.ReadLine();
                if (line == null)
                {
                    // No more input (the terminal closed, or input came from a file that ended): run the rest.
                    session.Resume(ResumeMode.Continue);
                    return;
                }
                if (Run(line.Trim(), frame)) return;
            }
        }

        /// <summary>Does one command. True when the script goes on.</summary>
        private bool Run(string line, DebugFrame frame)
        {
            if (line.Length == 0) line = lastCommand;
            int space = line.IndexOf(' ');
            string word = (space < 0 ? line : line.Substring(0, space)).ToLowerInvariant();
            string rest = space < 0 ? string.Empty : line.Substring(space + 1).Trim();
            switch (word)
            {
                case "n" or "next":
                    return Go(ResumeMode.StepOver, line);
                case "s" or "step":
                    return Go(ResumeMode.StepIn, line);
                case "o" or "out":
                    return Go(ResumeMode.StepOut, line);
                case "c" or "continue":
                    return Go(ResumeMode.Continue, line);
                case "q" or "quit":
                    session.End();
                    return true;
                case "p" or "print":
                    Print(frame, rest);
                    return false;
                case "v" or "vars":
                    Variables(frame);
                    return false;
                case "w" or "where":
                    foreach (DebugFrame f in session.Frames) output.WriteLine((ReferenceEquals(f, frame) ? "→ " : "  ") + Where(f));
                    return false;
                case "l" or "list":
                    List(frame);
                    return false;
                case "b" or "break":
                    if (rest.Length == 0) ListBreakpoints();
                    else if (TryAddBreakpoint(rest, out string at, out string problem)) output.WriteLine($"Breakpoint at {at}.");
                    else output.WriteLine(problem);
                    return false;
                case "d" or "delete":
                    output.WriteLine(RemoveBreakpoint(rest) ? $"Removed the breakpoint at {Describe(rest)}." : $"There is no breakpoint at {rest}. b lists them.");
                    return false;
                case "h" or "help" or "?":
                    int width = Commands.Max(c => c.Keys.Length);
                    foreach (var (keys, does) in Commands) output.WriteLine("  " + keys.PadRight(width + 2) + does);
                    return false;
                default:
                    output.WriteLine($"There is no command '{word}'. Type h for the commands.");
                    return false;
            }
        }

        private bool Go(ResumeMode mode, string line)
        {
            lastCommand = line;
            session.Resume(mode);
            return true;
        }

        private void Print(DebugFrame frame, string expression)
        {
            if (expression.Length == 0)
            {
                output.WriteLine("What should it print? For example: p $total");
                return;
            }
            try
            {
                object value = session.Evaluate(frame, expression);
                output.WriteLine(DebugVariables.Preview(value) + Style("2", "  " + DebugVariables.TypeName(value)));
            }
            catch (KScriptException ex)
            {
                output.WriteLine(Style("31", ex.Message));
            }
            catch (ControlSignal)
            {
                output.WriteLine(Style("31", "That can't run here: return, break and continue only work in the script."));
            }
        }

        private void Variables(DebugFrame frame)
        {
            bool any = false;
            foreach (var (name, reference) in session.Variables.ScopesOf(frame))
            {
                if (name == "Built-in") continue;
                IReadOnlyList<DebugVariable> rows = session.Variables.Get(reference);
                if (rows.Count == 0) continue;
                any = true;
                output.WriteLine(Style("1", name));
                int width = rows.Max(r => r.Name.Length);
                foreach (DebugVariable row in rows) output.WriteLine("  " + row.Name.PadRight(width) + " = " + row.Value + Style("2", "  " + row.Type));
            }
            if (!any) output.WriteLine("No variables yet.");
        }

        /// <summary>The frame's line, with two lines either side and an arrow at the one about to run.</summary>
        private void List(DebugFrame frame)
        {
            string[] lines = frame.Module.Source.Text.Split('\n');
            int at = frame.Line;
            int first = Math.Max(1, at - 2), last = Math.Min(lines.Length, at + 2);
            int width = last.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
            SortedSet<int> marked = frame.Module.Path != null && breakpoints.TryGetValue(frame.Module.Path, out var set) ? set : null;
            for (int n = first; n <= last; n++)
            {
                string mark = n == at ? "→" : marked?.Contains(n) == true ? "●" : " ";
                string text = lines[n - 1].TrimEnd('\r');
                string row = $"{mark} {n.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(width)} │ {text}";
                output.WriteLine(n == at ? Style("1", row) : Style("2", row));
            }
        }

        private void ListBreakpoints()
        {
            if (breakpoints.Values.All(s => s.Count == 0))
            {
                output.WriteLine("No breakpoints. b 12 adds one at line 12.");
                return;
            }
            foreach (var (file, lines) in breakpoints)
            {
                foreach (int line in lines) output.WriteLine($"  {Path.GetFileName(file)}:{line}");
            }
        }

        /// <summary>Adds a breakpoint, moved down to the first line with a statement as in the editor. <paramref name="problem"/> says why it couldn't be.</summary>
        private bool TryAddBreakpoint(string place, out string problem) => TryAddBreakpoint(place, out _, out problem);

        private bool TryAddBreakpoint(string place, out string at, out string problem)
        {
            at = null;
            if (!TryRead(place, out string file, out int line, out problem)) return false;
            SortedSet<int> lines = breakpoints.TryGetValue(file, out var set) ? set : new SortedSet<int>();
            // The new one goes last, so the last one placed says where it landed.
            IReadOnlyList<LineBreakpoint> placed = session.SetBreakpoints(file, lines.Where(l => l != line).Append(line).Select(l => new LineBreakpoint(l)));
            int landed = placed[placed.Count - 1].Line;
            if (landed <= 0)
            {
                session.SetBreakpoints(file, lines.Select(l => new LineBreakpoint(l)));
                problem = $"No statement starts on or after line {line} of {Path.GetFileName(file)}.";
                return false;
            }
            lines.Add(landed);
            breakpoints[file] = lines;
            at = file == script ? $"line {landed}" : $"{Path.GetFileName(file)}:{landed}";
            return true;
        }

        private bool RemoveBreakpoint(string place)
        {
            if (!TryRead(place, out string file, out int line, out _) || !breakpoints.TryGetValue(file, out var lines) || !lines.Remove(line)) return false;
            session.SetBreakpoints(file, lines.Select(l => new LineBreakpoint(l)));
            return true;
        }

        /// <summary>Reads <c>12</c> (a line of the script) or <c>lib/cart.kscript:4</c>.</summary>
        private bool TryRead(string place, out string file, out int line, out string problem)
        {
            file = script;
            line = 0;
            problem = null;
            string text = place.Trim();
            int colon = text.LastIndexOf(':');
            if (colon > 0)
            {
                file = Path.GetFullPath(text.Substring(0, colon));
                text = text.Substring(colon + 1);
            }
            if (!int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out line) || line < 1)
            {
                problem = $"'{place}' isn't a line. Write a line number, such as 12, or file:line, such as lib/cart.kscript:4.";
                return false;
            }
            if (!File.Exists(file))
            {
                problem = $"There is no script at {Path.GetRelativePath(WorkingFolder.Current, file)}.";
                return false;
            }
            return true;
        }

        private string Describe(string place) => place.Contains(':') ? place.Trim() : $"line {place.Trim()}";

        private static string Where(DebugFrame frame) =>
            (frame.Depth == 0 ? string.Empty : frame.Name + "(), ") + $"{(frame.Module.Path != null ? Path.GetFileName(frame.Module.Path) : frame.Module.DisplayName)}:{frame.Line}";

        private string Style(string code, string text) => colour ? $"\u001b[{code}m{text}\u001b[0m" : text;
    }
}

using System.Runtime.CompilerServices;
using KScript.Runtime;
using KScript.Runtime.Debugging;
using KScript.Syntax.Markup;

namespace KScript.Debugging
{
    /// <summary>Why the script paused, as the Debug Adapter Protocol names it.</summary>
    public enum StopReason
    {
        Entry,
        Step,
        Breakpoint,
        Exception,
        Pause,
    }

    /// <summary>How the script goes on after a pause.</summary>
    public enum ResumeMode
    {
        /// <summary>Run until a breakpoint or an error.</summary>
        Continue,

        /// <summary>Stop at the next statement, inside a function the current one calls if it calls one.</summary>
        StepIn,

        /// <summary>Stop at the next statement in this function (or the caller, when it ends), running calls whole.</summary>
        StepOver,

        /// <summary>Run until this function returns, then stop at the caller's next statement.</summary>
        StepOut,
    }

    /// <summary>A breakpoint on one line, with what the editor gave for it.</summary>
    public sealed record LineBreakpoint(int Line, string Condition = null, string LogMessage = null, string HitCondition = null)
    {
        internal int Hits { get; set; }
    }

    /// <summary>
    /// The stepping half of kscript debug, free of any protocol: breakpoints, stepping and pausing for one run of a
    /// script. The script calls <see cref="Statement"/> before each statement (on its own thread); when it should stop
    /// there, the session raises <see cref="Stopped"/> and holds the script until <see cref="Resume"/>.
    /// <code>
    /// var session = new DebugSession();
    /// session.SetBreakpoints("/work/greet.kscript", new[] { new LineBreakpoint(4) });
    /// session.Stopped += (reason, text) => { ...show session.Frames..., then session.Resume(ResumeMode.StepOver); };
    /// new Interpreter(host, options: new InterpreterOptions { Debugger = session }).RunFile("/work/greet.kscript");
    /// </code>
    /// </summary>
    public sealed class DebugSession : ScriptDebugger
    {
        private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        private readonly object gate = new object();
        private readonly Dictionary<string, Dictionary<int, LineBreakpoint>> breakpoints = new Dictionary<string, Dictionary<int, LineBreakpoint>>(PathComparer);

        // Where each frame last arrived on a new line: a statement inside that one, on the same line, is the same step.
        private readonly ConditionalWeakTable<DebugFrame, MarkupElement> lineStarts = new ConditionalWeakTable<DebugFrame, MarkupElement>();

        private ResumeMode mode = ResumeMode.Continue;
        private int stepDepth;
        private bool pauseRequested;
        private bool stopOnEntry;
        private bool paused;
        private bool ended;
        private long resumes;

        // Set on the script's thread while a breakpoint condition or log message is worked out, so the statements
        // that runs aren't stepped through.
        [ThreadStatic]
        private static bool evaluating;

        /// <summary>The script stopped: why, and the error's message for <see cref="StopReason.Exception"/>.</summary>
        public event Action<StopReason, string> Stopped;

        /// <summary>A log point's message, already filled in.</summary>
        public event Action<string> Logged;

        /// <summary>True to stop where an error is thrown (the editor's "Errors" box under Breakpoints).</summary>
        public bool StopOnErrors { get; set; } = true;

        /// <summary>The interpreter running the script, once it has run a statement.</summary>
        public Interpreter Interpreter { get; private set; }

        /// <summary>The error the script is paused on, or null when it paused for another reason.</summary>
        public KScriptException PausedOn { get; private set; }

        /// <summary>The call stack at the last stop, innermost first; empty while the script runs.</summary>
        public IReadOnlyList<DebugFrame> Frames { get; private set; } = Array.Empty<DebugFrame>();

        /// <summary>The variables of the frames in <see cref="Frames"/>. Their references last until the script goes on.</summary>
        public DebugVariables Variables { get; } = new DebugVariables();

        /// <summary>Stops before the script's first statement (launch.json's stopOnEntry).</summary>
        public void StopOnEntry()
        {
            lock (gate) stopOnEntry = true;
        }

        /// <summary>Replaces the breakpoints of one file. Returns them as they will be hit: each moved to the first line with a statement.</summary>
        public IReadOnlyList<LineBreakpoint> SetBreakpoints(string path, IEnumerable<LineBreakpoint> lines)
        {
            HashSet<int> statementLines = StatementLines.Of(path);
            var placed = new List<LineBreakpoint>();
            var byLine = new Dictionary<int, LineBreakpoint>();
            foreach (LineBreakpoint wanted in lines)
            {
                int line = statementLines == null ? wanted.Line : statementLines.Where(l => l >= wanted.Line).DefaultIfEmpty(-1).Min();
                LineBreakpoint breakpoint = wanted with { Line = line };
                placed.Add(breakpoint);
                if (line > 0) byLine[line] = breakpoint;
            }
            lock (gate) breakpoints[Path.GetFullPath(path)] = byLine;
            return placed;
        }

        /// <summary>Lets a paused script go on.</summary>
        public void Resume(ResumeMode how)
        {
            lock (gate)
            {
                if (!paused) return;
                mode = how;
                stepDepth = Frames.Count;
                paused = false;
                resumes++;
                Frames = Array.Empty<DebugFrame>();
                Variables.Clear();
                Monitor.PulseAll(gate);
            }
        }

        /// <summary>Stops the script at its next statement.</summary>
        public void Pause()
        {
            lock (gate) pauseRequested = true;
        }

        /// <summary>Ends the session: a paused script is let go and runs no further statements.</summary>
        public void End()
        {
            lock (gate)
            {
                ended = true;
                paused = false;
                Monitor.PulseAll(gate);
            }
        }

        /// <summary>True when the session has ended (<see cref="End"/>): the script stops at its next statement.</summary>
        public bool HasEnded
        {
            get
            {
                lock (gate) return ended;
            }
        }

        public override void Statement(Interpreter interpreter, DebugStack stack)
        {
            if (evaluating) return;
            Interpreter = interpreter;
            DebugFrame top = stack.Top;
            if (lineStarts.TryGetValue(top, out MarkupElement lineStart) && SameStep(lineStart, top)) return;
            lineStarts.AddOrUpdate(top, top.Statement);

            StopReason? reason;
            lock (gate)
            {
                if (ended) throw new OperationCanceledException("The debugger stopped the script.");
                int depth = stack.Count;
                reason = stopOnEntry ? StopReason.Entry
                    : pauseRequested ? StopReason.Pause
                    : mode == ResumeMode.StepIn
                        || (mode == ResumeMode.StepOver && depth <= stepDepth)
                        || (mode == ResumeMode.StepOut && depth < stepDepth) ? StopReason.Step
                    : null;
            }
            if (reason == null && Hit(interpreter, top)) reason = StopReason.Breakpoint;
            if (reason != null) Stop(stack, reason.Value, null, null);
        }

        public override void Thrown(Interpreter interpreter, DebugStack stack, KScriptException error)
        {
            if (evaluating || !StopOnErrors || error.Type == ErrorTypes.Cancelled) return;
            Interpreter = interpreter;
            Stop(stack, StopReason.Exception, error.Message, error);
        }

        /// <summary>
        /// True when <paramref name="frame"/>'s statement is part of the step that started at <paramref name="lineStart"/>:
        /// a statement inside it on the same line, such as the <c>echo</c> of <c>if $ready { echo 'go' }</c>.
        /// </summary>
        private static bool SameStep(MarkupElement lineStart, DebugFrame frame)
        {
            if (ReferenceEquals(lineStart, frame.Statement)) return false;
            if (frame.Module.PositionOf(lineStart.Span.Start).Line != frame.Line) return false;
            for (MarkupNode n = frame.Statement.Parent; n != null; n = n.Parent)
            {
                if (ReferenceEquals(n, lineStart)) return true;
            }
            return false;
        }

        /// <summary>True when a breakpoint on the frame's line should stop the script: its condition holds and its hit count is reached. A log point logs instead.</summary>
        private bool Hit(Interpreter interpreter, DebugFrame frame)
        {
            if (frame.Module.Path == null) return false;
            LineBreakpoint breakpoint;
            lock (gate)
            {
                if (!breakpoints.TryGetValue(frame.Module.Path, out var lines) || !lines.TryGetValue(frame.Line, out breakpoint)) return false;
            }
            if (breakpoint.Condition is { Length: > 0 } condition && !Values.Truthy(Quietly(() => DebugVariables.Evaluate(interpreter, frame, condition), fallback: true)))
                return false;
            breakpoint.Hits++;
            if (breakpoint.HitCondition is { Length: > 0 } hits && !HitCountReached(hits, breakpoint.Hits)) return false;
            if (breakpoint.LogMessage is string message)
            {
                Logged?.Invoke(Quietly(() => DebugVariables.FillIn(interpreter, frame, message), fallback: message));
                return false;
            }
            return true;
        }

        /// <summary>
        /// Works out <paramref name="expression"/> with <paramref name="frame"/>'s variables, on the script's thread while
        /// it is paused, without stepping through or stopping in what the expression runs. Mistakes are thrown.
        /// </summary>
        public object Evaluate(DebugFrame frame, string expression)
        {
            bool was = evaluating;
            evaluating = true;
            try
            {
                return DebugVariables.Evaluate(Interpreter, frame, expression);
            }
            finally
            {
                evaluating = was;
            }
        }

        /// <summary>The hit count box: "3" or ">= 3" stops from the third time on, "> 3", "== 3" and "% 3" as written.</summary>
        internal static bool HitCountReached(string condition, int hits)
        {
            string text = condition.Trim();
            string op = new[] { ">=", "==", ">", "%", "=" }.FirstOrDefault(o => text.StartsWith(o, StringComparison.Ordinal)) ?? ">=";
            if (!int.TryParse(text.StartsWith(op, StringComparison.Ordinal) ? text.Substring(op.Length).Trim() : text, out int n)) return true;
            return op switch
            {
                ">" => hits > n,
                "==" or "=" => hits == n,
                "%" => n > 0 && hits % n == 0,
                _ => hits >= n,
            };
        }

        /// <summary>Works out a condition or message on the script's thread without stepping through what it runs. A mistake in it gives <paramref name="fallback"/>.</summary>
        private static T Quietly<T>(Func<T> work, T fallback)
        {
            evaluating = true;
            try
            {
                return work();
            }
            catch (Exception ex) when (ex is KScriptException or ControlSignal)
            {
                return fallback;
            }
            finally
            {
                evaluating = false;
            }
        }

        private void Stop(DebugStack stack, StopReason reason, string text, KScriptException error)
        {
            lock (gate)
            {
                if (ended) return;
                PausedOn = error;
                stopOnEntry = false;
                pauseRequested = false;
                paused = true;
                Frames = stack.Frames;
            }
            Stopped?.Invoke(reason, text);
            lock (gate)
            {
                long resumed = resumes;
                while (paused && !ended && resumes == resumed) Monitor.Wait(gate);
                if (ended) throw new OperationCanceledException("The debugger stopped the script.");
            }
        }
    }
}

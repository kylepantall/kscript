using KScript.Syntax.Markup;

namespace KScript.Runtime.Debugging
{
    /// <summary>
    /// A step debugger, set as <see cref="InterpreterOptions.Debugger"/>. The interpreter tells it about each statement
    /// before the statement runs, on the thread that runs the script, so it can pause the script there (by not
    /// returning) while an editor shows the call stack and the variables. kscript debug's Debug Adapter Protocol server
    /// is one.
    /// </summary>
    public abstract class ScriptDebugger
    {
        /// <summary>
        /// A statement is about to run: <paramref name="stack"/>'s <see cref="DebugStack.Top"/> frame is at it. Return
        /// to let it run; block to pause the script.
        /// </summary>
        public abstract void Statement(Interpreter interpreter, DebugStack stack);

        /// <summary>
        /// An error was thrown by the statement <paramref name="stack"/>'s top frame is at, before anything catches it.
        /// Called once for each error, while the frames it came through are still there.
        /// </summary>
        public virtual void Thrown(Interpreter interpreter, DebugStack stack, KScriptException error)
        {
        }
    }

    /// <summary>One call on the stack of a script being debugged: the script's own top level, a function or a method.</summary>
    public sealed class DebugFrame
    {
        internal DebugFrame(string name, Module module, MarkupElement statement, int depth)
        {
            Name = name;
            Module = module;
            Statement = statement;
            Depth = depth;
        }

        /// <summary>What the frame is: the script's file name for its top level, else the function's name.</summary>
        public string Name { get; }

        /// <summary>The script the frame's statement is in.</summary>
        public Module Module { get; private set; }

        /// <summary>The statement running (or about to run) in this frame. For a caller's frame, the call it is waiting on.</summary>
        public MarkupElement Statement { get; private set; }

        /// <summary>The variables the statement sees. Null until the frame's first statement.</summary>
        public Scope Scope { get; private set; }

        /// <summary>0 for the script's top level, 1 for a function it calls, and so on.</summary>
        public int Depth { get; }

        /// <summary>The 1-based line of <see cref="Statement"/>.</summary>
        public int Line => Position.Line;

        /// <summary>The 1-based column of <see cref="Statement"/>.</summary>
        public int Column => Position.Column;

        private (int Line, int Column) Position => Statement == null || Module == null ? (0, 0) : Module.PositionOf(Statement.Span.Start);

        internal void At(Module module, MarkupElement statement, Scope scope)
        {
            Module = module;
            Statement = statement;
            Scope = scope;
        }
    }

    /// <summary>The calls a debugged script is inside, its top level first.</summary>
    public sealed class DebugStack
    {
        private readonly List<DebugFrame> frames = new List<DebugFrame>();

        internal DebugStack(Module module)
        {
            frames.Add(new DebugFrame(module.DisplayName, module, null, 0));
        }

        /// <summary>The innermost call: the one running now.</summary>
        public DebugFrame Top
        {
            get
            {
                lock (frames) return frames[frames.Count - 1];
            }
        }

        /// <summary>How many calls deep the script is: 1 at its top level.</summary>
        public int Count
        {
            get
            {
                lock (frames) return frames.Count;
            }
        }

        /// <summary>Every frame, innermost first (the order editors show them in).</summary>
        public IReadOnlyList<DebugFrame> Frames
        {
            get
            {
                lock (frames) return Enumerable.Reverse(frames).ToList();
            }
        }

        /// <summary>The error last passed to <see cref="ScriptDebugger.Thrown"/>, so one error is reported once.</summary>
        internal KScriptException LastThrown { get; set; }

        /// <summary>A frame for a call of <paramref name="fn"/>, or null for a function that has no statements to step through.</summary>
        internal DebugFrame Enter(ICallable fn)
        {
            (string name, Module module, MarkupElement start) = fn switch
            {
                UserFunction user when user.ValueExpression == null => (user.Name, user.Module, user.Element),
                Lambda lambda when lambda.BlockBody is MarkupElement body => ("fn", lambda.Context.Module, body),
                _ => (null, null, null),
            };
            if (name == null) return null;
            lock (frames)
            {
                var frame = new DebugFrame(name, module, start, frames.Count);
                frames.Add(frame);
                return frame;
            }
        }

        internal void Leave(DebugFrame frame)
        {
            lock (frames) frames.Remove(frame);
        }
    }
}

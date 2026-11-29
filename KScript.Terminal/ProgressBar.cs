using KScript.Metadata;
using KScript.Output;
using KScript.Runtime;

namespace KScript.Terminal
{
    /// <summary>
    /// What <c>progress(total: 10, into: bar) "Importing"</c> gives: a bar that <c>$bar-&gt;advance()</c> moves on. At a
    /// terminal it is redrawn in place; piped output and tests get one line when it is done, like a task's.
    /// </summary>
    public sealed class ProgressBar : IKObject
    {
        private const int BarWidth = 24;
        private readonly KScriptHost host;
        private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        private bool finished;

        internal ProgressBar(KScriptHost host, string label, double total)
        {
            this.host = host;
            Label = label;
            Total = total;
            Draw();
        }

        public string Label { get; }
        public double Total { get; }
        public double Current { get; private set; }

        public string TypeName => KType.ProgressBar;

        public string ToText() => $"{Label} {Values.FormatNumber(Current)}/{Values.FormatNumber(Total)}";

        private bool Live => host.IsInteractive;

        /// <summary>Moves the bar on by a number of steps (1 by default). Reaching the total finishes it.</summary>
        internal ProgressBar Advance(double by)
        {
            if (finished) return this;
            Current = Math.Min(Total, Math.Max(0, Current + by));
            Draw();
            return this;
        }

        private void Draw()
        {
            bool done = Current >= Total;
            if (Live)
            {
                double fraction = Total <= 0 ? 1 : Current / Total;
                int filled = (int)Math.Round(fraction * BarWidth);
                string bar = new string('█', filled) + new string('░', BarWidth - filled);
                host.Write($"\r\u001b[2K  {Label} {bar} {fraction * 100:0}% {Values.FormatNumber(Current)}/{Values.FormatNumber(Total)}");
                if (done) host.Write("\r\u001b[2K");
            }
            if (!done) return;
            finished = true;
            var text = new StringWriter { NewLine = host.Out.NewLine };
            int? width = null;
            if (host.IsInteractive)
            {
                try { width = host.TerminalWidth; } catch (IOException) { }
            }
            new CliOutput(text, host.UseColour, width).TaskLine($"{Label} ({Values.FormatNumber(Total)})", true, clock.Elapsed);
            host.Write(text.ToString());
        }

        public bool TryGetMember(string name, out object value)
        {
            value = name switch
            {
                "current" => Current,
                "total" => Total,
                "label" => Label,
                _ => null,
            };
            return value != null;
        }

        public bool TryCallMethod(CallContext call, string name, out object result)
        {
            if (name == "advance")
            {
                result = Advance(call.Num(0, 1));
                return true;
            }
            result = null;
            return false;
        }
    }
}

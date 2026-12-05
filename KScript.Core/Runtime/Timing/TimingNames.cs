using System;

namespace KScript.Runtime.Timing
{
    /// <summary>How kscript --timings names what it times, as people write it: <c>-&gt;split</c>, <c>@read_file</c>, <c>total</c>.</summary>
    internal static class TimingNames
    {
        internal static readonly Func<UserFunction, (string, string)> Function = fn => (fn.Name, Where(fn.Module, fn.Element.Span.Start));

        internal static readonly Func<Lambda, (string, string)> Lambda = fn =>
        {
            Module module = fn.Context.Module;
            int? at = fn.Context.ToSource(fn.Node.Span.Start);
            return ("fn", module == null ? null : Where(module, at ?? 0));
        };

        internal static readonly Func<MethodDefinition, (string, string)> Method = m =>
            ((m.Receiver == null || m.Receiver == KScript.Metadata.KType.Any ? string.Empty : m.Receiver) + "->" + m.Name, null);

        internal static readonly Func<CommandDefinition, (string, string)> Command = c => ("@" + c.Name, null);

        // A .kscript file's plain lines (assignments and calls) run as a do element; "statements" says what they are.
        internal static readonly Func<ElementDefinition, (string, string)> Element = e => (e.Name == "do" ? "statements" : e.Name, null);

        /// <summary>file.kscript:12, the 1-based line of an offset in a script.</summary>
        internal static string Where(Module module, int offset)
        {
            if (module?.Source == null) return module?.DisplayName;
            try
            {
                return module.DisplayName + ":" + module.PositionOf(offset).Line;
            }
            catch (ArgumentException)
            {
                return module.DisplayName;
            }
        }
    }
}

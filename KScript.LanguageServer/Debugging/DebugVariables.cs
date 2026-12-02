using System.Globalization;
using System.Text.RegularExpressions;
using KScript.Runtime;
using KScript.Runtime.Debugging;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Debugging
{
    /// <summary>One row of the Variables view: a name, its value as text, its type, and a reference to open it by (0 when it has nothing inside).</summary>
    public sealed record DebugVariable(string Name, string Value, string Type, int Reference);

    /// <summary>
    /// The Variables view while a script is paused. Each scope (Locals, Globals, Built-in) and each list, map or
    /// record shown gets a number the editor asks for its rows by. The numbers last until the script goes on.
    /// </summary>
    public sealed class DebugVariables
    {
        private readonly object gate = new object();
        private readonly Dictionary<int, Func<IReadOnlyList<DebugVariable>>> children = new Dictionary<int, Func<IReadOnlyList<DebugVariable>>>();

        /// <summary>How many items or fields a list, map or record shows when opened, so a huge one doesn't freeze the editor.</summary>
        public const int MaxChildren = 500;

        private static readonly Regex BareName = new Regex(@"^\$?([A-Za-z_][A-Za-z0-9_]*)$", RegexOptions.Compiled);

        internal void Clear()
        {
            lock (gate) children.Clear();
        }

        /// <summary>The scopes of a frame: its own variables (Locals), the script's (Globals) and those packages give every script (Built-in).</summary>
        public IReadOnlyList<(string Name, int Reference)> ScopesOf(DebugFrame frame)
        {
            if (frame.Scope == null) return Array.Empty<(string, int)>();
            Scope globals = frame.Module.Globals;
            var builtIn = new HashSet<string>(frame.Module.PackageVariableNames, StringComparer.Ordinal);
            var scopes = new List<(string, int)>();
            if (!ReferenceEquals(frame.Scope, globals)) scopes.Add(("Locals", Add(() => Locals(frame.Scope, globals))));
            if (globals != null)
            {
                scopes.Add(("Globals", Add(() => Rows(globals.OwnVariables.Where(v => !builtIn.Contains(v.Key) && v.Value is not (UserFunction or IDeclaredType))))));
                if (globals.OwnVariables.Any(v => builtIn.Contains(v.Key)))
                    scopes.Add(("Built-in", Add(() => Rows(globals.OwnVariables.Where(v => builtIn.Contains(v.Key))))));
            }
            return scopes;
        }

        /// <summary>The rows behind a reference from <see cref="ScopesOf"/> or a row, or none when the script has gone on since.</summary>
        public IReadOnlyList<DebugVariable> Get(int reference)
        {
            Func<IReadOnlyList<DebugVariable>> rows;
            lock (gate)
            {
                if (!children.TryGetValue(reference, out rows)) return Array.Empty<DebugVariable>();
            }
            return rows();
        }

        /// <summary>A row for a value worked out in the Debug Console or a watch.</summary>
        public DebugVariable Row(string name, object value) => new DebugVariable(name, Preview(value), TypeName(value), ReferenceFor(value));

        /// <summary>A value's type as the Variables view shows it: a record's own type, such as Point, else number, list, map and so on.</summary>
        public static string TypeName(object value) => Values.Unwrap(value) is Record record ? record.Type.Name : Values.TypeOf(value);

        /// <summary>
        /// Works out an expression in a frame, as the Debug Console, a watch or a hover does. A bare name (<c>total</c> or
        /// <c>$total</c>) is read straight from the frame's variables.
        /// </summary>
        public static object Evaluate(Interpreter interpreter, DebugFrame frame, string expression)
        {
            string text = expression.Trim();
            if (frame.Scope == null) throw new KScriptException("The script hasn't started this function yet.", ErrorTypes.Name);
            if (BareName.Match(text) is { Success: true } bare && frame.Scope.TryGet(bare.Groups[1].Value, out object value)) return value;
            return interpreter.EvaluateText(DecodedText.Plain(text, 0), frame.Scope, frame.Module);
        }

        /// <summary>A log point's message with each <c>{expression}</c> worked out in the frame.</summary>
        public static string FillIn(Interpreter interpreter, DebugFrame frame, string message) =>
            Regex.Replace(message, @"\{([^{}]+)\}", m => Values.ToStr(Evaluate(interpreter, frame, m.Groups[1].Value)));

        // A function's own variables, then its blocks' and closures', innermost first, up to the script's globals.
        private IReadOnlyList<DebugVariable> Locals(Scope scope, Scope globals)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var rows = new List<KeyValuePair<string, object>>();
            for (Scope s = scope; s != null && !ReferenceEquals(s, globals); s = s.Parent)
            {
                foreach (var v in s.OwnVariables)
                {
                    if (seen.Add(v.Key)) rows.Add(v);
                }
            }
            return Rows(rows);
        }

        private IReadOnlyList<DebugVariable> Rows(IEnumerable<KeyValuePair<string, object>> variables) =>
            variables.Select(v => Row("$" + v.Key, v.Value)).ToList();

        private int Add(Func<IReadOnlyList<DebugVariable>> rows)
        {
            lock (gate)
            {
                int reference = children.Count + 1;
                children[reference] = rows;
                return reference;
            }
        }

        /// <summary>A reference to open a list, map or record by, or 0 for a value with nothing inside.</summary>
        private int ReferenceFor(object value) => Values.Unwrap(value) switch
        {
            List<object> { Count: > 0 } list => Add(() => list.Take(MaxChildren).Select((item, i) => Row($"[{i}]", item)).ToList()),
            Dictionary<string, object> { Count: > 0 } map => Add(() => map.Take(MaxChildren).Select(entry => Row(entry.Key, entry.Value)).ToList()),
            _ => 0,
        };

        /// <summary>A value as the Variables view shows it: text quoted, a list or map with its first few items, a record with its type's name.</summary>
        public static string Preview(object value, int depth = 0)
        {
            object v = Values.Unwrap(value);
            switch (v)
            {
                case null:
                    return "null";
                case string s:
                    return "'" + (s.Length > 200 ? s.Substring(0, 200) + "…" : s).Replace("\n", "\\n", StringComparison.Ordinal) + "'";
                case List<object> list:
                    if (depth > 0) return $"[…{list.Count}]";
                    return "[" + string.Join(", ", list.Take(5).Select(item => Preview(item, depth + 1))) + (list.Count > 5 ? $", … ({list.Count} items)" : string.Empty) + "]";
                case Record record:
                    return record.Type.Name + " " + Fields(record, depth);
                case Dictionary<string, object> map:
                    return Fields(map, depth);
                case UserFunction fn:
                    return $"fn {fn.Name}({string.Join(", ", fn.Parameters.Select(p => p.Name))})";
                case ICallable fn:
                    return fn.ToString();
                default:
                    return Values.ToStr(v);
            }
        }

        private static string Fields(Dictionary<string, object> map, int depth)
        {
            if (map.Count == 0) return "{}";
            if (depth > 0) return "{…}";
            return "{ " + string.Join(", ", map.Take(5).Select(entry => entry.Key + ": " + Preview(entry.Value, depth + 1))) + (map.Count > 5 ? ", …" : string.Empty) + " }";
        }
    }

    /// <summary>The lines of a script a breakpoint can stop on: those where a statement starts.</summary>
    internal static class StatementLines
    {
        // Declarations, and the parts of one, aren't statements: the debugger never stops on them.
        private static readonly HashSet<string> NotStatements = new HashSet<string>(StringComparer.Ordinal) { "import", "else", "fn", "catch", "type", "enum", "error", "extend", "model" };

        /// <summary>The 1-based lines, or null when the file can't be read (the breakpoints then stay where they were put).</summary>
        public static HashSet<int> Of(string path)
        {
            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
            var source = new SourceText(text);
            MarkupDocument document = MarkupParser.Parse(source, DocumentKind.Script, path);
            var lines = new HashSet<int>();
            IEnumerable<MarkupElement> elements = document.DescendantElements().Concat(document.FunctionBlocks.Values.SelectMany(Inside));
            foreach (MarkupElement e in elements)
            {
                if (e.Parent is not MarkupElement parent || NotStatements.Contains(e.Name)) continue;
                if (parent.Name is "type" or "enum" or "error" or "extend" or "model") continue;
                lines.Add(source.GetPosition(e.Span.Start).Line + 1);
            }
            return lines;
        }

        private static IEnumerable<MarkupElement> Inside(MarkupElement block)
        {
            foreach (MarkupElement child in block.Children.OfType<MarkupElement>())
            {
                yield return child;
                foreach (MarkupElement nested in Inside(child)) yield return nested;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

using KScript.Output;

namespace KScript.Runtime.Timing
{
    /// <summary>The file formats kscript --timings can write, picked by the file's name.</summary>
    public enum TimingFormat
    {
        /// <summary>KScript's own summary: phases, totals by name and the slowest single spans (any other .json name).</summary>
        Json,
        /// <summary>Chrome's trace event format (name.trace.json): opens in Perfetto (ui.perfetto.dev) or chrome://tracing.</summary>
        ChromeTrace,
        /// <summary>speedscope's format (name.speedscope.json): opens at www.speedscope.app.</summary>
        Speedscope,
    }

    /// <summary>
    /// What kscript --timings shows and writes from a <see cref="TimingRecorder"/>: a summary in the terminal, and a
    /// file in one of the <see cref="TimingFormat"/>s for a closer look.
    /// </summary>
    public static class TimingReport
    {
        /// <summary>How many names each table of the summary lists.</summary>
        public const int SummaryRows = 15;

        /// <summary>How many of the slowest single spans the JSON file lists.</summary>
        public const int SlowestInFile = 100;

        /// <summary>The format a file name asks for, or null (with why in <paramref name="problem"/>) when it is not a .json file.</summary>
        public static TimingFormat? FormatOf(string path, out string problem)
        {
            problem = null;
            string name = Path.GetFileName(path ?? string.Empty).ToLowerInvariant();
            if (name.EndsWith(".trace.json", StringComparison.Ordinal)) return TimingFormat.ChromeTrace;
            if (name.EndsWith(".speedscope.json", StringComparison.Ordinal)) return TimingFormat.Speedscope;
            if (name.EndsWith(".json", StringComparison.Ordinal) && name.Length > 5) return TimingFormat.Json;
            problem = $"--timings writes a .json file, such as timings.json (a summary), timings.trace.json (for Perfetto or chrome://tracing) or timings.speedscope.json (for speedscope), not '{path}'.";
            return null;
        }

        /// <summary>A time as the summary shows it: 840 µs, 12.4 ms, 2.31 s.</summary>
        public static string Format(TimeSpan time)
        {
            double ms = time.TotalMilliseconds;
            if (ms < 1) return (ms * 1000).ToString("0", CultureInfo.InvariantCulture) + " µs";
            if (ms < 1000) return ms.ToString(ms < 10 ? "0.00" : "0.0", CultureInfo.InvariantCulture) + " ms";
            return (ms / 1000).ToString("0.00", CultureInfo.InvariantCulture) + " s";
        }

        private static string Kind(TimingKind kind) => kind.ToString().ToLowerInvariant();

        private static string Count(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

        // The phases in the order a run goes through them; any other phase comes after.
        private static readonly string[] PhaseOrder = { "start kscript", "native types", "packages", "read", "parse", "imports", "check", "analyse", "lint", "run" };

        private static bool IsCall(TimingKind kind) => kind is not (TimingKind.Phase or TimingKind.Script);

        /// <summary>
        /// Prints the summary: the time in all, each phase, the names that took the most time of their own, and the
        /// slowest single calls.
        /// </summary>
        public static void WriteSummary(TextWriter writer, TimingRecorder recorder, string exported = null)
        {
            var output = new CliOutput(writer);
            TimeSpan wall = recorder.Elapsed;
            IReadOnlyList<TimingTotal> totals = recorder.Totals();
            output.NewLine();
            output.Heading($"Timings ({Format(wall)} in all)");

            List<TimingTotal> phases = totals.Where(t => t.Kind == TimingKind.Phase)
                .OrderBy(t => Array.IndexOf(PhaseOrder, t.Name) is int i && i >= 0 ? i : PhaseOrder.Length).ThenBy(t => t.Name, StringComparer.Ordinal).ToList();
            var phaseRows = phases.Select(p => (p.Name, p.Count, p.Total)).ToList();
            if (phaseRows.Count > 0)
            {
                output.Table(new[] { "Phase", "Times", "Time", "Share" },
                    phaseRows.Select(p => (IReadOnlyList<string>)new[] { p.Name, Count(p.Count), Format(p.Total), Share(p.Total, wall) }),
                    new[] { CliAlign.Left, CliAlign.Right, CliAlign.Right, CliAlign.Right });
            }

            List<TimingTotal> calls = totals.Where(t => IsCall(t.Kind)).OrderByDescending(t => t.Self).ThenBy(t => t.Name, StringComparer.Ordinal).Take(SummaryRows).ToList();
            if (calls.Count > 0)
            {
                output.NewLine();
                output.Line(output.Style.Bold("Most time of their own") + output.Style.Gray("  (own: not counting the calls they made)"));
                output.Table(new[] { "Kind", "Name", "Calls", "Total", "Own", "Average", "Longest" },
                    calls.Select(c => (IReadOnlyList<string>)new[] { Kind(c.Kind), Label(c.Name, c.Where), Count(c.Count), Format(c.Total), Format(c.Self), Format(c.Average), Format(c.Max) }),
                    new[] { CliAlign.Left, CliAlign.Left, CliAlign.Right, CliAlign.Right, CliAlign.Right, CliAlign.Right, CliAlign.Right });
            }

            List<TimingEvent> slowest = Slowest(recorder, 10);
            if (slowest.Count > 0)
            {
                output.NewLine();
                output.Line(output.Style.Bold("Slowest single calls"));
                output.Table(new[] { "Kind", "Name", "Time", "At" },
                    slowest.Select(e => (IReadOnlyList<string>)new[] { Kind(e.Key.Kind), Label(e.Key.Name, e.Key.Where ?? Short(e.Detail)), Format(TimingRecorder.ToTime(e.Duration)), Format(TimingRecorder.ToTime(e.Start)) }),
                    new[] { CliAlign.Left, CliAlign.Left, CliAlign.Right, CliAlign.Right });
            }

            if (recorder.Dropped > 0)
                output.Comment($"  The trace keeps the first {Count(recorder.EventLimit)} calls; {Count(recorder.Dropped)} more are in the totals only.");
            if (exported != null) output.TwoColumn("Saved", exported);
            output.NewLine();
        }

        private static string Label(string name, string where) => where == null ? name : $"{name} {where}";

        private static string Short(string detail) => detail == null ? null : detail.Contains(Path.DirectorySeparatorChar) || detail.Contains('/') ? Path.GetFileName(detail) : detail;

        private static string Share(TimeSpan part, TimeSpan whole) =>
            whole.Ticks <= 0 ? "-" : (part.Ticks * 100.0 / whole.Ticks).ToString("0.0", CultureInfo.InvariantCulture) + "%";

        /// <summary>
        /// The longest single calls, tests, files and requests (not phases or whole scripts), longest first. A recursive
        /// call inside another of the same name is left out: the outer one already holds its time.
        /// </summary>
        public static List<TimingEvent> Slowest(TimingRecorder recorder, int count) => recorder.Threads()
            .SelectMany(t => t.Events)
            .Where(e => IsCall(e.Key.Kind) && e.Outermost)
            .OrderByDescending(e => e.Duration).ThenBy(e => e.Start)
            .Take(count)
            .ToList();

        /// <summary>Writes the file in the format its name asks for.</summary>
        public static void Write(string path, TimingRecorder recorder, IReadOnlyList<string> command)
        {
            TimingFormat format = FormatOf(path, out string problem) ?? throw new ArgumentException(problem);
            string folder = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            using var stream = File.Create(path);
            using var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = format == TimingFormat.Json, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            switch (format)
            {
                case TimingFormat.ChromeTrace: WriteChromeTrace(json, recorder, command); break;
                case TimingFormat.Speedscope: WriteSpeedscope(json, recorder, command); break;
                default: WriteJson(json, recorder, command); break;
            }
        }

        private static double Ms(TimeSpan time) => Math.Round(time.TotalMilliseconds, 3);

        private static double Ms(long stopwatchTicks) => Math.Round(TimingRecorder.ToMicroseconds(stopwatchTicks) / 1000, 3);

        private static void WriteJson(Utf8JsonWriter json, TimingRecorder recorder, IReadOnlyList<string> command)
        {
            IReadOnlyList<TimingTotal> totals = recorder.Totals();
            json.WriteStartObject();
            json.WriteNumber("version", 1);
            json.WriteString("kscript", KScriptVersion);
            json.WriteString("command", string.Join(" ", command ?? Array.Empty<string>()));
            json.WriteString("started", recorder.Started.ToString("o", CultureInfo.InvariantCulture));
            json.WriteNumber("wall_ms", Ms(recorder.Elapsed));
            json.WriteStartArray("phases");
            foreach (TimingTotal t in totals.Where(t => t.Kind == TimingKind.Phase))
            {
                json.WriteStartObject();
                json.WriteString("name", t.Name);
                json.WriteNumber("count", t.Count);
                json.WriteNumber("total_ms", Ms(t.Total));
                json.WriteNumber("self_ms", Ms(t.Self));
                json.WriteNumber("max_ms", Ms(t.Max));
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartArray("calls");
            foreach (TimingTotal t in totals.Where(t => IsCall(t.Kind)).OrderByDescending(t => t.Self))
            {
                json.WriteStartObject();
                json.WriteString("kind", Kind(t.Kind));
                json.WriteString("name", t.Name);
                if (t.Where != null) json.WriteString("where", t.Where);
                json.WriteNumber("count", t.Count);
                json.WriteNumber("total_ms", Ms(t.Total));
                json.WriteNumber("self_ms", Ms(t.Self));
                json.WriteNumber("average_ms", Ms(t.Average));
                json.WriteNumber("max_ms", Ms(t.Max));
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartArray("slowest");
            foreach (TimingEvent e in Slowest(recorder, SlowestInFile))
            {
                json.WriteStartObject();
                json.WriteString("kind", Kind(e.Key.Kind));
                json.WriteString("name", e.Key.Name);
                if (e.Key.Where != null) json.WriteString("where", e.Key.Where);
                if (e.Detail != null) json.WriteString("detail", e.Detail);
                json.WriteNumber("thread", e.Thread);
                json.WriteNumber("start_ms", Ms(e.Start));
                json.WriteNumber("duration_ms", Ms(e.Duration));
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteNumber("dropped_events", recorder.Dropped);
            json.WriteEndObject();
        }

        private static string EventName(TimingEvent e) => e.Key.Where == null ? e.Key.Name : e.Key.Name + " " + e.Key.Where;

        private static void WriteChromeTrace(Utf8JsonWriter json, TimingRecorder recorder, IReadOnlyList<string> command)
        {
            json.WriteStartObject();
            json.WriteString("displayTimeUnit", "ms");
            json.WriteStartArray("traceEvents");
            json.WriteStartObject();
            json.WriteString("name", "process_name");
            json.WriteString("ph", "M");
            json.WriteNumber("pid", 1);
            json.WriteStartObject("args");
            json.WriteString("name", "kscript " + string.Join(" ", command ?? Array.Empty<string>()));
            json.WriteEndObject();
            json.WriteEndObject();
            foreach (var (thread, name, events) in recorder.Threads())
            {
                json.WriteStartObject();
                json.WriteString("name", "thread_name");
                json.WriteString("ph", "M");
                json.WriteNumber("pid", 1);
                json.WriteNumber("tid", thread);
                json.WriteStartObject("args");
                json.WriteString("name", name ?? (thread == 1 ? "main" : "thread " + thread));
                json.WriteEndObject();
                json.WriteEndObject();
                int id = 0;
                foreach (TimingEvent e in events)
                {
                    if (thread == TimingRecorder.DetachedThread)
                    {
                        // Requests overlap, so each is an async span (b, then e) with an id of its own.
                        id++;
                        WriteAsync(json, e, "b", id, e.Start);
                        WriteAsync(json, e, "e", id, e.Start + e.Duration);
                        continue;
                    }
                    json.WriteStartObject();
                    json.WriteString("name", EventName(e));
                    json.WriteString("cat", Kind(e.Key.Kind));
                    json.WriteString("ph", "X");
                    json.WriteNumber("ts", Math.Round(TimingRecorder.ToMicroseconds(e.Start), 3));
                    json.WriteNumber("dur", Math.Round(TimingRecorder.ToMicroseconds(e.Duration), 3));
                    json.WriteNumber("pid", 1);
                    json.WriteNumber("tid", thread);
                    if (e.Detail != null)
                    {
                        json.WriteStartObject("args");
                        json.WriteString("detail", e.Detail);
                        json.WriteEndObject();
                    }
                    json.WriteEndObject();
                }
            }
            json.WriteEndArray();
            json.WriteStartObject("otherData");
            json.WriteString("kscript", KScriptVersion);
            json.WriteNumber("dropped_events", recorder.Dropped);
            json.WriteEndObject();
            json.WriteEndObject();
        }

        private static void WriteAsync(Utf8JsonWriter json, TimingEvent e, string phase, int id, long at)
        {
            json.WriteStartObject();
            json.WriteString("name", EventName(e));
            json.WriteString("cat", Kind(e.Key.Kind));
            json.WriteString("ph", phase);
            json.WriteNumber("id", id);
            json.WriteNumber("ts", Math.Round(TimingRecorder.ToMicroseconds(at), 3));
            json.WriteNumber("pid", 1);
            json.WriteNumber("tid", TimingRecorder.DetachedThread);
            if (phase == "b" && e.Detail != null)
            {
                json.WriteStartObject("args");
                json.WriteString("detail", e.Detail);
                json.WriteEndObject();
            }
            json.WriteEndObject();
        }

        private static void WriteSpeedscope(Utf8JsonWriter json, TimingRecorder recorder, IReadOnlyList<string> command)
        {
            var frames = new Dictionary<string, int>(StringComparer.Ordinal);
            var frameList = new List<(string Name, string File, int? Line)>();
            int Frame(TimingEvent e)
            {
                string name = e.Key.Kind == TimingKind.Phase && e.Detail != null ? e.Key.Name + " " + Short(e.Detail) : EventName(e);
                if (frames.TryGetValue(name, out int index)) return index;
                string file = null;
                int? line = null;
                if (e.Key.Where is string where && where.LastIndexOf(':') is int colon && colon > 0 && int.TryParse(where[(colon + 1)..], out int l))
                {
                    file = where[..colon];
                    line = l;
                }
                frames[name] = frameList.Count;
                frameList.Add((name, file, line));
                return frameList.Count - 1;
            }

            // Each thread is one evented profile: spans open (O) and close (C) in order, children inside their parents.
            var profiles = new List<(string Name, long End, List<(char Type, int Frame, long At)> Events)>();
            // Requests overlap one another, which an evented profile can't show: the Chrome trace has them.
            foreach (var (thread, name, events) in recorder.Threads().Where(t => t.Thread != TimingRecorder.DetachedThread))
            {
                var list = new List<(char, int, long)>();
                var stack = new Stack<(int Frame, long End)>();
                long last = 0;
                foreach (TimingEvent e in events)
                {
                    long start = e.Start, end = e.Start + e.Duration;
                    while (stack.Count > 0 && stack.Peek().End <= start)
                    {
                        var done = stack.Pop();
                        list.Add(('C', done.Frame, last = Math.Max(last, done.End)));
                    }
                    // A span that outlasts its parent (work that moved threads) is cut to fit inside it.
                    if (stack.Count > 0 && end > stack.Peek().End) end = stack.Peek().End;
                    int frame = Frame(e);
                    start = Math.Max(start, last);
                    list.Add(('O', frame, last = start));
                    stack.Push((frame, Math.Max(end, start)));
                }
                while (stack.Count > 0)
                {
                    var done = stack.Pop();
                    list.Add(('C', done.Frame, last = Math.Max(last, done.End)));
                }
                if (list.Count > 0) profiles.Add((name ?? (thread == 1 ? "main" : "thread " + thread), last, list));
            }

            json.WriteStartObject();
            json.WriteString("$schema", "https://www.speedscope.app/file-format-schema.json");
            json.WriteString("name", "kscript " + string.Join(" ", command ?? Array.Empty<string>()));
            json.WriteString("exporter", "kscript " + KScriptVersion);
            json.WriteNumber("activeProfileIndex", 0);
            json.WriteStartObject("shared");
            json.WriteStartArray("frames");
            foreach (var (name, file, line) in frameList)
            {
                json.WriteStartObject();
                json.WriteString("name", name);
                if (file != null) json.WriteString("file", file);
                if (line != null) json.WriteNumber("line", line.Value);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteStartArray("profiles");
            foreach (var (name, end, events) in profiles)
            {
                json.WriteStartObject();
                json.WriteString("type", "evented");
                json.WriteString("name", name);
                json.WriteString("unit", "microseconds");
                json.WriteNumber("startValue", 0);
                json.WriteNumber("endValue", Math.Round(TimingRecorder.ToMicroseconds(end), 3));
                json.WriteStartArray("events");
                foreach (var (type, frame, at) in events)
                {
                    json.WriteStartObject();
                    json.WriteString("type", type.ToString());
                    json.WriteNumber("frame", frame);
                    json.WriteNumber("at", Math.Round(TimingRecorder.ToMicroseconds(at), 3));
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }

        /// <summary>The version of kscript the files name (set by the command line).</summary>
        public static string KScriptVersion { get; set; } = "dev";
    }
}

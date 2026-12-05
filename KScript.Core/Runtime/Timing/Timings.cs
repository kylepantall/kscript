using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

namespace KScript.Runtime.Timing
{
    /// <summary>What a timed span is: a phase of start-up, a call, or a unit of work a command runs.</summary>
    public enum TimingKind
    {
        /// <summary>A step every run goes through: start kscript, packages, read, parse, check, imports, run.</summary>
        Phase,
        /// <summary>A whole script running (its top-level statements), with the calls it makes inside it.</summary>
        Script,
        /// <summary>A function declared in KScript (<c>fn total(...)</c>), a type's method or an extension method.</summary>
        Function,
        /// <summary>A lambda: <c>fn(x) =&gt; ...</c>.</summary>
        Lambda,
        /// <summary>A built-in method: <c>$text-&gt;split(',')</c>.</summary>
        Method,
        /// <summary>A built-in command: <c>@read_file('a.txt')</c>.</summary>
        Command,
        /// <summary>A statement that runs a package's element: <c>echo</c>, <c>each</c>, <c>Window</c>.</summary>
        Element,
        /// <summary>One test in kscript test.</summary>
        Test,
        /// <summary>One file in kscript check.</summary>
        File,
        /// <summary>One request kscript serve answered.</summary>
        Request,
    }

    /// <summary>
    /// Where the interpreter reports what it times. Off (null <see cref="Recorder"/>) unless <c>kscript --timings</c>
    /// turned it on: then every hook is one read of a static field and a null check, so a normal run pays nothing
    /// that shows. Hooks are written <c>var timing = Timings.Recorder?.Enter(...); try { ... } finally { timing?.Leave(); }</c>.
    /// </summary>
    public static class Timings
    {
        /// <summary>The recorder for this process, or null when timings are off.</summary>
        public static TimingRecorder Recorder;

        /// <summary>Starts a span when timings are on; null (and nothing done) when they are off.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TimingFrame Enter(TimingKind kind, string name, string detail = null, string where = null) => Recorder?.Enter(kind, name, detail, where);

        /// <summary>Starts a phase span (<see cref="TimingKind.Phase"/>) when timings are on.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TimingFrame Phase(string name, string detail = null) => Recorder?.Enter(TimingKind.Phase, name, detail);
    }

    /// <summary>One span that has started and not yet ended. <see cref="Leave"/> ends it (once).</summary>
    public sealed class TimingFrame
    {
        internal TimingRecorder Recorder;
        internal TimingKey Key;
        internal string Detail;
        internal long Start;
        internal long Children;
        internal TimingFrame Parent;
        internal bool Outermost;
        internal bool Done;

        /// <summary>Ends the span: its time goes to its totals, and to its caller's time spent in calls.</summary>
        public void Leave() => Recorder.Leave(this);
    }

    /// <summary>A name a span is counted under: its kind, its name, and where it was declared (for KScript functions).</summary>
    public sealed class TimingKey
    {
        internal TimingKey(int id, TimingKind kind, string name, string where)
        {
            Id = id;
            Kind = kind;
            Name = name;
            Where = where;
        }

        public int Id { get; }
        public TimingKind Kind { get; }
        public string Name { get; }

        /// <summary>Where it was declared, such as cart.kscript:12, for a KScript function; else null.</summary>
        public string Where { get; }

        // Totals, changed with Interlocked so spans on several threads (a server's requests) add up.
        internal long Count;
        internal long Total;
        internal long Self;
        internal long Max;
        // How many spans of this key are open on each thread: a recursive call's time is already in the outermost one.
        internal readonly ThreadLocal<int> Open = new ThreadLocal<int>();
    }

    /// <summary>One finished span, for the trace files and the slowest single operations.</summary>
    public readonly struct TimingEvent
    {
        public TimingEvent(TimingKey key, string detail, int thread, long start, long duration, bool outermost = true)
        {
            Outermost = outermost;
            Key = key;
            Detail = detail;
            Thread = thread;
            Start = start;
            Duration = duration;
        }

        public TimingKey Key { get; }
        public string Detail { get; }
        public int Thread { get; }
        /// <summary>Stopwatch ticks since the process started.</summary>
        public long Start { get; }
        public long Duration { get; }

        /// <summary>False for a call inside another call of the same name (recursion): its time is in that call's already.</summary>
        public bool Outermost { get; }
    }

    /// <summary>The totals for one name, as <see cref="TimingRecorder.Totals"/> gives them.</summary>
    public sealed record TimingTotal(TimingKind Kind, string Name, string Where, long Count, TimeSpan Total, TimeSpan Self, TimeSpan Max)
    {
        public TimeSpan Average => Count == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(Total.Ticks / Count);
    }

    /// <summary>
    /// Records spans for kscript --timings: how long each phase, call, test, file or request took, how often each ran,
    /// and the time each spent in itself rather than in the calls it made (self time). Safe to use from several
    /// threads: each thread keeps its own stack of open spans.
    /// </summary>
    public sealed class TimingRecorder
    {
        /// <summary>
        /// The most spans kept one by one for a trace file. Past it, the totals still count every span, and the
        /// trace says how many were left out.
        /// </summary>
        public const int DefaultEventLimit = 1_000_000;

        private readonly ConcurrentDictionary<(TimingKind, string, string), TimingKey> keys = new ConcurrentDictionary<(TimingKind, string, string), TimingKey>();
        private readonly ConditionalWeakTable<object, TimingKey> bySource = new ConditionalWeakTable<object, TimingKey>();
        private readonly ConcurrentQueue<EventList> lists = new ConcurrentQueue<EventList>();
        private readonly ThreadLocal<EventList> threadEvents;
        private readonly ThreadLocal<TimingFrame> open = new ThreadLocal<TimingFrame>();
        private readonly Lazy<EventList> detachedEvents;
        private int nextKey;
        private int nextThread;
        private long kept;
        private long dropped;

        private sealed class EventList
        {
            public int Thread;
            public string ThreadName;
            public readonly List<TimingEvent> Events = new List<TimingEvent>();
        }

        /// <param name="startedAt">When the process started (for the first phase, start kscript); null to begin now.</param>
        /// <param name="eventLimit">The most spans kept for a trace file.</param>
        public TimingRecorder(DateTime? startedAt = null, int eventLimit = DefaultEventLimit)
        {
            EventLimit = eventLimit;
            threadEvents = new ThreadLocal<EventList>(() =>
            {
                var list = new EventList { Thread = Interlocked.Increment(ref nextThread), ThreadName = Thread.CurrentThread.Name };
                lists.Enqueue(list);
                return list;
            });
            detachedEvents = new Lazy<EventList>(() =>
            {
                var list = new EventList { Thread = DetachedThread, ThreadName = "requests" };
                lists.Enqueue(list);
                return list;
            });
            long now = Stopwatch.GetTimestamp();
            Started = DateTime.UtcNow;
            // Everything is timed from when the process started, so the time .NET took to start shows as a phase.
            long before = startedAt is DateTime at && at.ToUniversalTime() < Started
                ? Math.Min((long)((Started - at.ToUniversalTime()).TotalSeconds * Stopwatch.Frequency), Stopwatch.Frequency * 60)
                : 0;
            Origin = now - before;
            if (before > 0) Add(Key(TimingKind.Phase, "start kscript"), null, 0, before, before, outermost: true);
            if (startedAt != null) Started -= TimeSpan.FromSeconds(before / (double)Stopwatch.Frequency);
        }

        /// <summary>The thread number of <see cref="Detached"/> spans, which may overlap one another.</summary>
        public const int DetachedThread = 0;

        /// <summary>When the run started, in UTC.</summary>
        public DateTime Started { get; }

        /// <summary>The Stopwatch timestamp that is time 0 of every span.</summary>
        public long Origin { get; }

        public int EventLimit { get; }

        /// <summary>How many spans were not kept one by one because there were more than <see cref="EventLimit"/>.</summary>
        public long Dropped => Interlocked.Read(ref dropped);

        /// <summary>How long since time 0, now.</summary>
        public TimeSpan Elapsed => ToTime(Stopwatch.GetTimestamp() - Origin);

        /// <summary>Ticks of <see cref="Stopwatch"/> as a time.</summary>
        public static TimeSpan ToTime(long stopwatchTicks) => TimeSpan.FromTicks((long)(stopwatchTicks * (TimeSpan.TicksPerSecond / (double)Stopwatch.Frequency)));

        /// <summary>Microseconds, for the trace formats.</summary>
        public static double ToMicroseconds(long stopwatchTicks) => stopwatchTicks * 1_000_000.0 / Stopwatch.Frequency;

        internal TimingKey Key(TimingKind kind, string name, string where = null) =>
            keys.GetOrAdd((kind, name ?? "?", where), k => new TimingKey(Interlocked.Increment(ref nextKey), k.Item1, k.Item2, k.Item3));

        /// <summary>Starts a span on this thread. End it with <see cref="TimingFrame.Leave"/> on the same thread.</summary>
        /// <param name="detail">What this one span was about (the file a parse read, a request's path), for the trace.</param>
        /// <param name="where">Where it was written, such as cart.test.kscript:12; spans of one name in two places count apart.</param>
        public TimingFrame Enter(TimingKind kind, string name, string detail = null, string where = null) => Enter(Key(kind, name, where), detail);

        /// <summary>
        /// Starts a span for a function, method or command: <paramref name="source"/> is what is called (its definition),
        /// and <paramref name="describe"/> names it the first time, so later calls cost one lookup.
        /// </summary>
        /// <param name="same">What stays the same from call to call when <paramref name="source"/> doesn't (a lambda's code,
        /// where each evaluation makes a new lambda); null to use <paramref name="source"/>.</param>
        public TimingFrame EnterCall<T>(TimingKind kind, T source, Func<T, (string Name, string Where)> describe, object same = null) where T : class
        {
            object lookup = same ?? source;
            if (!bySource.TryGetValue(lookup, out TimingKey key))
            {
                (string name, string where) = describe(source);
                key = Key(kind, name, where);
                bySource.AddOrUpdate(lookup, key);
            }
            return Enter(key, null);
        }

        private TimingFrame Enter(TimingKey key, string detail)
        {
            int depth = key.Open.Value;
            key.Open.Value = depth + 1;
            var frame = new TimingFrame { Recorder = this, Key = key, Detail = detail, Parent = open.Value, Outermost = depth == 0 };
            open.Value = frame;
            frame.Start = Stopwatch.GetTimestamp();
            return frame;
        }

        internal void Leave(TimingFrame frame)
        {
            long end = Stopwatch.GetTimestamp();
            if (frame.Done) return;
            frame.Done = true;
            long duration = end - frame.Start;
            frame.Key.Open.Value = Math.Max(0, frame.Key.Open.Value - 1);
            // Spans end in the order they started; one left open by an error that skipped its Leave is closed with it.
            // A span ended on another thread than it started on (work that moved threads) leaves this thread's stack alone.
            TimingFrame top = open.Value;
            if (top != frame && OnStack(top, frame))
            {
                for (; top != frame; top = top.Parent)
                {
                    top.Done = true;
                    top.Key.Open.Value = Math.Max(0, top.Key.Open.Value - 1);
                }
            }
            if (top == frame) open.Value = frame.Parent;
            if (frame.Parent != null) frame.Parent.Children += duration;
            Add(frame.Key, frame.Detail, frame.Start - Origin, duration, Math.Max(0, duration - frame.Children), frame.Outermost);
        }

        private static bool OnStack(TimingFrame top, TimingFrame frame)
        {
            for (; top != null; top = top.Parent)
                if (top == frame) return true;
            return false;
        }

        /// <summary>A timestamp to give <see cref="Detached"/> when the work ends.</summary>
        public static long Now() => Stopwatch.GetTimestamp();

        /// <summary>
        /// Records work that began at <paramref name="startedAt"/> (from <see cref="Now"/>) and has just ended, outside
        /// any thread's stack: a server's requests overlap and move between threads, so each is a span of its own.
        /// </summary>
        public void Detached(TimingKind kind, string name, string detail, long startedAt)
        {
            long duration = Stopwatch.GetTimestamp() - startedAt;
            Add(Key(kind, name), detail, startedAt - Origin, duration, duration, outermost: true, detached: true);
        }

        private void Add(TimingKey key, string detail, long start, long duration, long self, bool outermost, bool detached = false)
        {
            Interlocked.Increment(ref key.Count);
            if (outermost) Interlocked.Add(ref key.Total, duration);
            Interlocked.Add(ref key.Self, self);
            long max;
            while (duration > (max = Interlocked.Read(ref key.Max)) && Interlocked.CompareExchange(ref key.Max, duration, max) != max) { }
            if (Interlocked.Increment(ref kept) > EventLimit)
            {
                Interlocked.Increment(ref dropped);
                return;
            }
            EventList list = detached ? detachedEvents.Value : threadEvents.Value;
            lock (list) list.Events.Add(new TimingEvent(key, detail, list.Thread, start, duration, outermost));
        }

        /// <summary>The totals for every name, most time first.</summary>
        public IReadOnlyList<TimingTotal> Totals() => keys.Values
            .Where(k => Interlocked.Read(ref k.Count) > 0)
            .Select(k => new TimingTotal(k.Kind, k.Name, k.Where, Interlocked.Read(ref k.Count), ToTime(Interlocked.Read(ref k.Total)), ToTime(Interlocked.Read(ref k.Self)), ToTime(Interlocked.Read(ref k.Max))))
            .OrderByDescending(t => t.Total).ThenBy(t => t.Name, StringComparer.Ordinal)
            .ToList();

        /// <summary>Every span kept, by thread, each thread's in the order they started.</summary>
        public IReadOnlyList<(int Thread, string Name, IReadOnlyList<TimingEvent> Events)> Threads() => lists
            .OrderBy(l => l.Thread)
            .Select(l =>
            {
                List<TimingEvent> copy;
                lock (l) copy = l.Events.ToList();
                // A parent starts before (or with) its children and lasts longer, so it comes first.
                copy.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.Duration.CompareTo(a.Duration));
                return (l.Thread, l.ThreadName, (IReadOnlyList<TimingEvent>)copy);
            })
            .ToList();
    }
}

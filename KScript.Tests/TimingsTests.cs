using System.Text.Json;

using KScript.Runtime.Timing;

namespace KScript.Tests;

/// <summary>kscript --timings: the recorder, the summary, the three file formats, and that it costs nothing when off.</summary>
public sealed class TimingsTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("kscript-timings").FullName;
    private readonly TextWriter stdout = Console.Out;
    private readonly TextWriter stderr = Console.Error;

    public void Dispose()
    {
        Timings.Recorder = null;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        Directory.Delete(dir, true);
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private (int Code, string Out, string Err) Kscript(params string[] args)
    {
        var o = new StringWriter { NewLine = "\n" };
        var e = new StringWriter { NewLine = "\n" };
        Console.SetOut(o);
        Console.SetError(e);
        try
        {
            int code = new CommandLine().Run(args);
            return (code, o.ToString(), e.ToString());
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    // A function that calls itself, a built-in method, a lambda and a command: one of each kind of call.
    private const string Fibonacci = """
        fn fib(n: int) {
          if $n < 2 {
            return $n
          }
          return @fib($n - 1) + @fib($n - 2)
        }

        $words = 'the quick brown fox'->split(' ')
        $long = $words->filter(fn(word) => $word->count() > 3)
        echo @fib(12)
        echo $long->join(', ')
        echo @max(3, 7)
        """;

    [Fact]
    public void The_flag_is_read_before_a_script_and_anywhere_after_a_command()
    {
        var bare = CommandLine.TakeGlobalOptions(new[] { "--timings", "app.kscript" });
        Assert.True(bare.Timings);
        Assert.Null(bare.TimingsFile);
        Assert.Equal(new[] { "app.kscript" }, bare.Rest);

        // The next word is the file only when it is a .json file.
        var file = CommandLine.TakeGlobalOptions(new[] { "--timings", "out/run.trace.json", "app.kscript" });
        Assert.Equal("out/run.trace.json", file.TimingsFile);
        Assert.Equal(new[] { "app.kscript" }, file.Rest);

        var equals = CommandLine.TakeGlobalOptions(new[] { "test", "--all", "--timings=tests.speedscope.json" });
        Assert.True(equals.Timings);
        Assert.Equal("tests.speedscope.json", equals.TimingsFile);
        Assert.Equal(new[] { "test", "--all" }, equals.Rest);

        // After the script, --timings is the script's own argument.
        var script = CommandLine.TakeGlobalOptions(new[] { "app.kscript", "--timings" });
        Assert.False(script.Timings);
        Assert.Equal(new[] { "app.kscript", "--timings" }, script.Rest);

        var wrong = Assert.Throws<ArgumentException>(() => CommandLine.TakeGlobalOptions(new[] { "--timings=report.txt", "app.kscript" }));
        Assert.Contains("--timings writes a .json file", wrong.Message);
        Assert.Contains("timings.trace.json", wrong.Message);
        var empty = Kscript("--timings=", "app.kscript");
        Assert.Equal(ExitCodes.Usage, empty.Code);
        Assert.Contains("--timings writes a .json file", empty.Err);
    }

    [Fact]
    public void A_run_shows_its_phases_and_calls_on_stderr_and_leaves_stdout_alone()
    {
        string path = Write("fib.kscript", Fibonacci);
        var plain = Kscript(path);
        var (code, output, error) = Kscript("--timings", path);
        Assert.True(code == 0, error);
        Assert.Equal(plain.Out, output);
        Assert.Equal("144\nquick, brown\n7\n", output);

        Assert.Contains("Timings (", error);
        foreach (string phase in new[] { "start kscript", "read", "parse", "imports", "check", "run" })
            Assert.Contains($"│ {phase} ", error);
        Assert.Contains("fib fib.kscript:1", error);
        Assert.Contains("string->split", error);
        Assert.Contains("list->filter", error);
        Assert.Contains("fn fib.kscript:9", error);
        Assert.Contains("@max", error);
        Assert.Contains("Most time of their own", error);
        Assert.Contains("Slowest single calls", error);
        Assert.DoesNotContain("Saved", error);
        // Off again once the command is done: the next run records nothing.
        Assert.Null(Timings.Recorder);
        Assert.DoesNotContain("Timings (", plain.Err);
    }

    [Fact]
    public void The_json_file_counts_every_call_and_counts_recursion_once()
    {
        string path = Write("fib.kscript", Fibonacci);
        string file = Path.Combine(dir, "out", "timings.json");
        var (code, _, error) = Kscript($"--timings={file}", path);
        Assert.True(code == 0, error);
        Assert.Contains("Saved", error);
        Assert.Contains("timings.json", error);

        using var json = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement root = json.RootElement;
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.True(root.GetProperty("wall_ms").GetDouble() > 0);
        Assert.Contains("fib.kscript", root.GetProperty("command").GetString());
        Assert.Contains(root.GetProperty("phases").EnumerateArray(), p => p.GetProperty("name").GetString() == "parse");

        JsonElement fib = root.GetProperty("calls").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "fib");
        Assert.Equal("function", fib.GetProperty("kind").GetString());
        Assert.Equal("fib.kscript:1", fib.GetProperty("where").GetString());
        // fib(12) makes 465 calls in all.
        Assert.Equal(465, fib.GetProperty("count").GetInt32());
        // Its total is the outermost call's time, not every nested call's time added up again.
        Assert.True(fib.GetProperty("total_ms").GetDouble() <= root.GetProperty("wall_ms").GetDouble());
        Assert.True(fib.GetProperty("self_ms").GetDouble() <= fib.GetProperty("total_ms").GetDouble() + 0.01);

        JsonElement split = root.GetProperty("calls").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "string->split");
        Assert.Equal("method", split.GetProperty("kind").GetString());
        Assert.Equal(1, split.GetProperty("count").GetInt32());
        Assert.False(split.TryGetProperty("where", out _));

        JsonElement[] slowest = root.GetProperty("slowest").EnumerateArray().ToArray();
        Assert.NotEmpty(slowest);
        double[] durations = slowest.Select(s => s.GetProperty("duration_ms").GetDouble()).ToArray();
        Assert.Equal(durations.OrderByDescending(d => d), durations);
        Assert.Equal(0, root.GetProperty("dropped_events").GetInt32());
    }

    [Fact]
    public void The_chrome_trace_has_a_complete_event_for_each_span()
    {
        string path = Write("fib.kscript", Fibonacci);
        string file = Path.Combine(dir, "run.trace.json");
        var (code, _, error) = Kscript("--timings", file, path);
        Assert.True(code == 0, error);

        using var json = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement[] events = json.RootElement.GetProperty("traceEvents").EnumerateArray().ToArray();
        Assert.Contains(events, e => e.GetProperty("ph").GetString() == "M" && e.GetProperty("name").GetString() == "process_name");
        JsonElement[] complete = events.Where(e => e.GetProperty("ph").GetString() == "X").ToArray();
        Assert.Equal(465, complete.Count(e => e.GetProperty("name").GetString() == "fib fib.kscript:1"));
        Assert.Contains(complete, e => e.GetProperty("cat").GetString() == "phase" && e.GetProperty("name").GetString() == "parse"
            && e.GetProperty("args").GetProperty("detail").GetString() == path);
        Assert.All(complete, e => Assert.True(e.GetProperty("dur").GetDouble() >= 0));
    }

    [Fact]
    public void The_speedscope_file_opens_and_closes_each_frame_in_order()
    {
        string path = Write("fib.kscript", Fibonacci);
        string file = Path.Combine(dir, "run.speedscope.json");
        var (code, _, error) = Kscript("--timings", file, path);
        Assert.True(code == 0, error);

        using var json = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement root = json.RootElement;
        Assert.Equal("https://www.speedscope.app/file-format-schema.json", root.GetProperty("$schema").GetString());
        JsonElement[] frames = root.GetProperty("shared").GetProperty("frames").EnumerateArray().ToArray();
        JsonElement fib = frames.Single(f => f.GetProperty("name").GetString() == "fib fib.kscript:1");
        Assert.Equal("fib.kscript", fib.GetProperty("file").GetString());
        Assert.Equal(1, fib.GetProperty("line").GetInt32());

        foreach (JsonElement profile in root.GetProperty("profiles").EnumerateArray())
        {
            Assert.Equal("evented", profile.GetProperty("type").GetString());
            var open = new Stack<int>();
            double last = 0;
            foreach (JsonElement e in profile.GetProperty("events").EnumerateArray())
            {
                double at = e.GetProperty("at").GetDouble();
                Assert.True(at >= last, "events go forward in time");
                last = at;
                int frame = e.GetProperty("frame").GetInt32();
                if (e.GetProperty("type").GetString() == "O") open.Push(frame);
                else Assert.Equal(open.Pop(), frame);
            }
            Assert.Empty(open);
            Assert.True(profile.GetProperty("endValue").GetDouble() >= last);
        }
    }

    [Fact]
    public void Tests_and_checked_files_are_timed_one_by_one()
    {
        string tests = Write("shop/cart.test.kscript", """
            fn total(prices: list) {
              return $prices->sum()
            }

            test(name: 'adds up the prices') {
              expect(@total([1, 2, 3]), equals: 6)
            }
            """);
        var test = Kscript("test", tests, "--timings");
        Assert.True(test.Code == 0, test.Out + test.Err);
        Assert.True(test.Err.Contains("adds up the prices cart.test.kscript:5"), test.Err);
        Assert.Contains("total cart.test.kscript:1", test.Err);

        var check = Kscript("check", "--timings", tests);
        Assert.True(check.Code == 0, check.Out + check.Err);
        Assert.Contains("│ analyse ", check.Err);
        Assert.Contains("│ lint ", check.Err);
        Assert.Contains("│ file ", check.Err);
        Assert.Contains("cart.test.kscript", check.Err);
    }

    [Fact]
    public void A_file_that_cannot_be_saved_is_reported_and_the_summary_still_shows()
    {
        string path = Write("hi.kscript", "echo 'hi'\n");
        // A folder where the file should go.
        Directory.CreateDirectory(Path.Combine(dir, "taken.json"));
        var (code, output, error) = Kscript("--timings", Path.Combine(dir, "taken.json"), path);
        Assert.Equal(0, code);
        Assert.Equal("hi\n", output);
        Assert.Contains("Could not save the timings to", error);
        Assert.Contains("Timings (", error);
    }

    [Fact]
    public void Help_lists_the_flag()
    {
        var (code, output, _) = Kscript("--help");
        Assert.Equal(0, code);
        Assert.Contains("--timings [file.json]", output);
    }

    [Fact]
    public void Self_time_leaves_out_the_calls_a_span_made()
    {
        var recorder = new TimingRecorder();
        TimingFrame outer = recorder.Enter(TimingKind.Function, "outer");
        Thread.Sleep(5);
        TimingFrame inner = recorder.Enter(TimingKind.Method, "list->sort");
        Thread.Sleep(20);
        inner.Leave();
        outer.Leave();
        // Leaving twice changes nothing.
        outer.Leave();

        TimingTotal o = recorder.Totals().Single(t => t.Name == "outer");
        TimingTotal i = recorder.Totals().Single(t => t.Name == "list->sort");
        Assert.Equal(1, o.Count);
        // A sleep can run long on a busy machine, so own time is checked against the measured times, not the clock:
        // it is the whole time less the call made.
        Assert.True((o.Total - i.Total - o.Self).Duration() < TimeSpan.FromMilliseconds(1), o.Self.ToString());
        Assert.True(o.Self < o.Total, o.Self.ToString());
        Assert.True(i.Self >= TimeSpan.FromMilliseconds(15), i.Self.ToString());
        Assert.Equal(i.Total, i.Max);
        Assert.Equal(i.Total, i.Average);
    }

    [Fact]
    public void A_span_left_open_by_an_error_is_closed_with_its_caller()
    {
        var recorder = new TimingRecorder();
        TimingFrame outer = recorder.Enter(TimingKind.Function, "outer");
        recorder.Enter(TimingKind.Function, "skipped");
        outer.Leave();
        // The next span starts at the top again, not inside the one that was never left.
        TimingFrame next = recorder.Enter(TimingKind.Function, "next");
        next.Leave();
        Assert.Equal(new[] { 1, 1 }, recorder.Threads().Single().Events.Where(e => e.Key.Name is "outer" or "next").Select(e => e.Thread).ToArray());
        Assert.DoesNotContain(recorder.Totals(), t => t.Name == "skipped");
        Assert.Equal(1, recorder.Totals().Single(t => t.Name == "next").Count);
    }

    [Fact]
    public async Task A_span_that_ends_on_another_thread_leaves_that_threads_stack_alone()
    {
        var recorder = new TimingRecorder();
        TimingFrame moved = recorder.Enter(TimingKind.Function, "moved");
        TimingFrame other = null;
        await Task.Run(() =>
        {
            other = recorder.Enter(TimingKind.Function, "other");
            moved.Leave();
            other.Leave();
        });
        Assert.Equal(1, recorder.Totals().Single(t => t.Name == "moved").Count);
        Assert.Equal(1, recorder.Totals().Single(t => t.Name == "other").Count);
    }

    [Fact]
    public void Requests_overlap_as_async_spans_in_the_chrome_trace_and_stay_out_of_speedscope()
    {
        var recorder = new TimingRecorder();
        long first = TimingRecorder.Now();
        long second = TimingRecorder.Now();
        recorder.Detached(TimingKind.Request, "GET /", "200", first);
        recorder.Detached(TimingKind.Request, "GET /about", "404", second);
        string trace = Path.Combine(dir, "serve.trace.json");
        TimingReport.Write(trace, recorder, new[] { "serve" });
        using var json = JsonDocument.Parse(File.ReadAllText(trace));
        JsonElement[] events = json.RootElement.GetProperty("traceEvents").EnumerateArray().ToArray();
        Assert.Equal(2, events.Count(e => e.GetProperty("ph").GetString() == "b"));
        Assert.Equal(2, events.Count(e => e.GetProperty("ph").GetString() == "e"));
        Assert.Contains(events, e => e.GetProperty("ph").GetString() == "M" && e.GetProperty("args").GetProperty("name").GetString() == "requests");
        Assert.Contains(events, e => e.GetProperty("ph").GetString() == "b" && e.GetProperty("args").GetProperty("detail").GetString() == "404");

        string speedscope = Path.Combine(dir, "serve.speedscope.json");
        TimingReport.Write(speedscope, recorder, new[] { "serve" });
        using var profile = JsonDocument.Parse(File.ReadAllText(speedscope));
        Assert.Empty(profile.RootElement.GetProperty("profiles").EnumerateArray());

        var summary = new StringWriter();
        TimingReport.WriteSummary(summary, recorder);
        Assert.Contains("request", summary.ToString());
        Assert.Contains("GET /about", summary.ToString());
    }

    [Fact]
    public void Past_the_event_limit_the_totals_still_count_every_span()
    {
        var recorder = new TimingRecorder(eventLimit: 3);
        for (int i = 0; i < 10; i++) recorder.Enter(TimingKind.Command, "@upper").Leave();
        Assert.Equal(10, recorder.Totals().Single().Count);
        Assert.Equal(3, recorder.Threads().Single().Events.Count);
        Assert.Equal(7, recorder.Dropped);
        var summary = new StringWriter();
        TimingReport.WriteSummary(summary, recorder);
        Assert.Contains("The trace keeps the first 3 calls; 7 more are in the totals only.", summary.ToString());
    }

    [Fact]
    public void The_time_before_kscript_started_is_the_first_phase()
    {
        var recorder = new TimingRecorder(DateTime.Now - TimeSpan.FromMilliseconds(250));
        TimingTotal start = recorder.Totals().Single();
        Assert.Equal("start kscript", start.Name);
        Assert.InRange(start.Total.TotalMilliseconds, 200, 2000);
        Assert.True(recorder.Elapsed >= start.Total);

        // A start time in the future (a clock that moved) is left out.
        Assert.Empty(new TimingRecorder(DateTime.Now.AddMinutes(5)).Totals());
    }

    [Fact]
    public void Times_read_in_the_unit_that_suits_them()
    {
        Assert.Equal("840 µs", TimingReport.Format(TimeSpan.FromMicroseconds(840)));
        Assert.Equal("4.25 ms", TimingReport.Format(TimeSpan.FromMicroseconds(4250)));
        Assert.Equal("12.4 ms", TimingReport.Format(TimeSpan.FromMicroseconds(12400)));
        Assert.Equal("2.31 s", TimingReport.Format(TimeSpan.FromMilliseconds(2310)));
        Assert.Equal(TimingFormat.Json, TimingReport.FormatOf("timings.json", out _));
        Assert.Equal(TimingFormat.ChromeTrace, TimingReport.FormatOf("Run.TRACE.json", out _));
        Assert.Equal(TimingFormat.Speedscope, TimingReport.FormatOf("a/b.speedscope.json", out _));
        Assert.Null(TimingReport.FormatOf(".json", out string problem));
        Assert.NotNull(problem);
    }

    [Fact]
    public void Off_the_hooks_record_nothing()
    {
        Assert.Null(Timings.Recorder);
        Assert.Null(Timings.Enter(TimingKind.Test, "a test"));
        Assert.Null(Timings.Phase("parse"));
        string path = Write("fib.kscript", Fibonacci);
        Assert.Equal(0, Kscript(path).Code);
        Assert.Null(Timings.Recorder);
    }
}

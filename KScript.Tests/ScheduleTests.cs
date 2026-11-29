using System.Globalization;

using KScript.Projects;
using KScript.Queueing;
using KScript.Runtime;

namespace KScript.Tests;

/// <summary>KScript.Queue's schedule: the schedule file's tasks, when they are due, without_overlapping and kscript schedule.</summary>
public sealed class ScheduleTests : StorageFixture
{
    private readonly string app = "sched" + Guid.NewGuid().ToString("N").Substring(0, 8);
    private readonly StringWriter said = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
    private DateTime now = new DateTime(2026, 11, 23, 3, 0, 0, DateTimeKind.Utc);

    public ScheduleTests()
    {
        QueueRuntime.Clock = () => now;
        QueueContext.ForgetProjects();
        FileOf("kscript.json", "{ \"name\": \"" + app + "\" }");
        FileOf("jobs/prune.kscript", """
            import KScript.Queue

            job PruneSessions(queue: "maintenance") {
              fn handle() {
                echo "pruned"
              }
            }
            """);
        FileOf("schedule.kscript", """
            import KScript.Queue
            import "jobs/prune.kscript"

            fn tidy() {
              echo "tidied"
            }

            Schedule {
              Task(cron: '0 3 * * *', job: PruneSessions(), without_overlapping: true)
              Task(every: 15m, run: @tidy, name: 'tidy-up')
              Task(cron: '@hourly', run: @tidy, name: 'hourly', without_overlapping: true, description: 'Runs on the hour.')
            }
            """);
    }

    protected override void OnDispose()
    {
        QueueRuntime.Clock = () => DateTime.UtcNow;
        QueueContext.ForgetProjects();
        MemoryQueueDriver.ResetAll();
    }

    private Scheduler Scheduler(StringWriter output) =>
        ScheduleCommand.For(Project, null, null, output, new StringWriter(), () => new KScriptHost(said, said, new StringReader(string.Empty)));

    private (int Code, string Out, string Error) Cli(params string[] args)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var error = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        int code = ScheduleCommand.Run(args, output, error, CancellationToken.None, Project, host: () => new KScriptHost(said, said, new StringReader(string.Empty)));
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public void Tasks_are_due_by_their_cron_or_every_time()
    {
        var (tasks, _) = Scheduler(new StringWriter()).Load();
        Assert.Equal(new[] { "PruneSessions", "tidy-up", "hourly" }, tasks.Select(t => t.Name));
        var at3 = new DateTime(2026, 11, 23, 3, 0, 30);
        Assert.Equal(new[] { true, true, true }, tasks.Select(t => t.IsDue(at3)));
        var at315 = new DateTime(2026, 11, 23, 3, 15, 0);
        Assert.Equal(new[] { false, true, false }, tasks.Select(t => t.IsDue(at315)));
        Assert.False(tasks[1].IsDue(new DateTime(2026, 11, 23, 3, 7, 0)));
        Assert.Equal(new DateTime(2026, 11, 23, 3, 30, 0), tasks[1].Next(at315));
        Assert.Equal(new DateTime(2026, 11, 24, 3, 0, 0), tasks[0].Next(at3));
    }

    [Fact]
    public void Running_the_schedule_dispatches_jobs_and_calls_functions()
    {
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        Assert.Equal(0, Scheduler(output).RunDue(new DateTime(2026, 11, 23, 3, 0, 10)));
        string text = output.ToString();
        Assert.Contains("PruneSessions", text);
        Assert.Contains("-> file/maintenance", text);
        Assert.Contains("tidy-up", text);
        Assert.Equal("tidied\ntidied\n", said.ToString());

        IQueueDriver driver = new QueueContext(ProjectConfig.FindAndLoad(Project), Project, null).Driver(null);
        Assert.Single(driver.Waiting("maintenance"));

        // without_overlapping: the job dispatched last time hasn't been worked, so this minute's is skipped.
        var again = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        Scheduler(again).RunDue(new DateTime(2026, 11, 24, 3, 0, 0));
        Assert.Contains("SKIP", again.ToString());
        Assert.Single(driver.Waiting("maintenance"));

        // Once a worker has run it, the next one goes out.
        new Worker(new QueueContext(ProjectConfig.FindAndLoad(Project), Project, null), new WorkerOptions { StopWhenEmpty = true, Queues = new List<string> { "maintenance" }, Host = () => new KScriptHost(said, said, new StringReader(string.Empty)) }, new StringWriter()).Run(CancellationToken.None);
        Assert.Contains("pruned", said.ToString());
        Scheduler(new StringWriter()).RunDue(new DateTime(2026, 11, 25, 3, 0, 0));
        Assert.Single(driver.Waiting("maintenance"));
    }

    [Fact]
    public void A_function_task_is_skipped_while_its_last_run_holds_the_lock()
    {
        IQueueDriver driver = new QueueContext(ProjectConfig.FindAndLoad(Project), Project, null).Driver(null);
        Assert.True(driver.Lock("schedule:hourly", now.AddHours(1), now));
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        Scheduler(output).RunDue(new DateTime(2026, 11, 23, 5, 0, 0));
        Assert.Contains("SKIP", output.ToString());
        Assert.Contains("hourly", output.ToString());
        driver.Unlock("schedule:hourly");
        var free = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        Scheduler(free).RunDue(new DateTime(2026, 11, 23, 5, 0, 0));
        Assert.DoesNotContain("SKIP", free.ToString());
        Assert.True(driver.Lock("schedule:hourly", now.AddHours(1), now));
    }

    [Fact]
    public void The_schedule_command_lists_runs_one_task_and_explains_mistakes()
    {
        var list = Cli("list");
        Assert.Equal(0, list.Code);
        Assert.Contains("tidy-up", list.Out);
        Assert.Contains("every 15m", list.Out);
        Assert.Contains("job PruneSessions(), without overlapping", list.Out);

        var one = Cli("run", "--task", "tidy-up");
        Assert.Equal(0, one.Code);
        Assert.Equal("tidied\n", said.ToString());
        Assert.Contains("no task called nope", Cli("run", "--task", "nope").Error);
        Assert.Equal(ExitCodes.Usage, Cli("go").Code);
        Assert.Equal(ExitCodes.Usage, Cli("list", "--task", "x").Code);

        FileOf("bad.kscript", "import KScript.Queue\n\nSchedule {\n  Task(every: 90s, run: @nowhere)\n}\n");
        Assert.Contains("whole number of minutes", Cli("list", "--file", "bad.kscript").Error);
        FileOf("bad.kscript", "import KScript.Queue\n\nSchedule {\n  Task(every: 5m)\n}\n");
        Assert.Contains("needs one of job", Cli("list", "--file", "bad.kscript").Error);
        FileOf("bad.kscript", "import KScript.Queue\n\nSchedule {\n  Task(run: @x)\n}\n");
        Assert.Contains("needs one of cron", Cli("list", "--file", "bad.kscript").Error);

        File.Delete(Path.Combine(Project, "schedule.kscript"));
        var none = Cli("list");
        Assert.Equal(ExitCodes.Usage, none.Code);
        Assert.Contains("no schedule file", none.Error);
    }

    [Fact]
    public async Task The_scheduler_works_every_minute_until_stopped()
    {
        FileOf("kscript.json", "{ \"name\": \"" + app + "\", \"queue\": { \"default\": \"sync\" } }");
        QueueContext.ForgetProjects();
        DateTime clock = new DateTime(2026, 11, 23, 3, 14, 59, 900);
        using var stop = new CancellationTokenSource();
        var scheduler = Scheduler(new StringWriter());
        var work = Task.Run(() => scheduler.Work(stop.Token, () => clock));
        SpinWait.SpinUntil(() => false, 300);
        clock = new DateTime(2026, 11, 23, 3, 15, 0, 100);
        Assert.True(SpinWait.SpinUntil(() => said.ToString().Contains("tidied"), 5000), said.ToString());
        stop.Cancel();
        await work.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("tidied\n", said.ToString());
    }
}

using System.Globalization;

using KScript.Projects;
using KScript.Queueing;
using KScript.Runtime;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Tests;

/// <summary>
/// KScript.Queue: jobs, dispatch, the drivers, the worker and kscript queue. Each test has its own project (with its
/// own app name, so memory queues never carry over), its own app folders and a clock it moves by hand.
/// </summary>
public sealed class QueueTests : StorageFixture
{
    private DateTime now = new DateTime(2026, 11, 21, 9, 0, 0, DateTimeKind.Utc);
    private readonly string app = "queue" + Guid.NewGuid().ToString("N").Substring(0, 8);
    private readonly StringWriter jobOutput = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };

    public QueueTests()
    {
        jobWriter = TextWriter.Synchronized(jobOutput);
        QueueRuntime.Clock = () => now;
        QueueContext.ForgetProjects();
        if (DataFixture.Server != null) DatabaseServer.Reset(DataFixture.Server);
        UseProject("{ \"name\": \"" + app + "\" }");
        FileOf("jobs/welcome.kscript", WelcomeJob);
    }

    protected override void OnDispose()
    {
        KScript.Data.Database.CloseAll();
        DatabaseQueueDriver.ForgetTables();
        if (DataFixture.Server != null) Environment.SetEnvironmentVariable("DATABASE_URL", null);
        QueueRuntime.Clock = () => DateTime.UtcNow;
        QueueContext.ForgetProjects();
        MemoryQueueDriver.ResetAll();
    }

    private const string WelcomeJob = """
        /// Says welcome.
        job Welcome(queue: "mail", tries: 3, backoff: [10s, 1m], timeout: 5s) {
          user_id: int
          email: email
          name?: string

          fn handle() {
            echo "Welcome {$name ?? 'there'} <{$email}> #{$user_id} attempt {$job.attempt} of {$job.tries} on {$job.queue}"
            if $user_id == 13 {
              throw Validation "unlucky"
            }
          }

          fn failed(err) {
            echo "Gave up on {$user_id}: {$err.type}: {$err.message} ({$err.cause.type})"
          }
        }
        """;

    private void UseProject(string json)
    {
        FileOf("kscript.json", json);
        QueueContext.ForgetProjects();
    }

    private void Later(double seconds) => now = now.AddSeconds(seconds);

    /// <summary>
    /// Saves a file of the project. job and dispatch are statements of KScript.Queue, so a .kscript file here gets
    /// the import a script that uses jobs starts with, unless it already names the package.
    /// </summary>
    private new void FileOf(string name, string text) =>
        base.FileOf(name, name.EndsWith(".kscript", StringComparison.Ordinal) && !text.Contains("KScript.Queue", StringComparison.Ordinal) ? "import KScript.Queue\n" + text : text);

    /// <summary>Runs an XML script body, with the import of KScript.Queue that its job and dispatch elements need.</summary>
    private new string Run(string body, string file = "notes.ks.xml", Action<KScriptHost> setup = null, ConfigOptions config = null) =>
        base.Run(body.Contains("KScript.Queue", StringComparison.Ordinal) ? body : "<import package=\"KScript.Queue\" />" + body, file, setup, config);

    /// <summary>Runs a .kscript script saved in the project folder.</summary>
    private string Code(string code, string file = "main.kscript", Action<KScriptHost> setup = null)
    {
        FileOf(file, code);
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var host = KScriptHost.ForText(output);
        host.WorkingDirectory = Project;
        setup?.Invoke(host);
        new Interpreter(host).RunFile(Path.Combine(Project, file));
        return output.ToString();
    }

    private KScriptException CodeFails(string code, Action<KScriptHost> setup = null) => Assert.Throws<KScriptException>(() => Code(code, setup: setup));

    private QueueContext Context(string environment = null)
    {
        QueueContext.ForgetProjects();
        return new QueueContext(ProjectConfig.FindAndLoad(Project), Project, environment);
    }

    private IQueueDriver Driver(string connection = null) => Context().Driver(connection);

    /// <summary>Runs a worker until the queues are empty; returns its log.</summary>
    private string Work(string connection = null, int concurrency = 1, params string[] queues)
    {
        var log = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var options = new WorkerOptions
        {
            Connection = connection,
            StopWhenEmpty = true,
            Concurrency = concurrency,
            Queues = queues.ToList(),
            Host = () => JobHost(),
        };
        new Worker(Context(), options, log).Run(CancellationToken.None);
        return log.ToString();
    }

    /// <summary>
    /// A host for one job attempt. Every host shares one synchronized writer: a wrapper per host would give each
    /// worker thread its own lock, and threads writing to the StringWriter at once lose output.
    /// </summary>
    private KScriptHost JobHost()
    {
        return new KScriptHost(jobWriter, jobWriter, new StringReader(string.Empty));
    }

    private readonly TextWriter jobWriter;

    private string JobOutput()
    {
        string text = jobOutput.ToString();
        jobOutput.GetStringBuilder().Clear();
        return text;
    }

    private (int Code, string Out, string Error) Cli(params string[] args)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var error = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        int code = args.Length > 0 && args[0] == "worker"
            ? QueueCommand.RunWorker(args.Skip(1).ToArray(), output, error, CancellationToken.None, Project, host: () => JobHost())
            : QueueCommand.RunQueue(args, output, error, Project);
        return (code, output.ToString(), error.ToString());
    }

    // ---- declaring and running jobs ------------------------------------------------------------------------------

    [Fact]
    public void RunRunsTheHandleHereWithTheFieldsAsVariables()
    {
        string output = Code("""
            import "jobs/welcome.kscript"
            Welcome(user_id: 1, email: 'joan@example.com', name: 'Joan')->run()
            $job = Welcome(user_id: 2, email: 'ann@example.com')
            echo "{$job.user_id} {$job.email} {$job.job} {$job.fields.user_id} {$job->type()}"
            echo "{$job}"
            """);
        Assert.Equal("Welcome Joan <joan@example.com> #1 attempt 1 of 3 on mail\n2 ann@example.com Welcome 2 job\nWelcome(user_id: 2, email: ann@example.com, name: null)\n", output);
    }

    [Fact]
    public void JobsAreDeclaredInXmlToo()
    {
        string output = Run("""
            <job name="Hello" fields="who: string" tries="2" backoff="exponential" timeout="30s" retry_until="1h" unique_for="5m" unique_by="[who]" retry_on="[Timeout, Network]" fail_on="Validation">
              <fn name="handle"><echo>Hello { $who } { $this.who }</echo></fn>
            </job>
            <do>Hello(who: 'Joan')->run()</do>
            <echo>{ Hello.name } { Hello.queue } { Hello.tries } { Hello.timeout } { Hello.fields } { Hello }</echo>
            """, setup: h => h.WorkingDirectory = Project);
        Assert.Equal("Hello Joan Joan\nHello default 2 30 who Hello\n", output);
    }

    [Theory]
    [InlineData("<job name=\"lower\"><fn name=\"handle\" /></job>", "start with a capital letter")]
    [InlineData("<job name=\"NoHandle\" fields=\"a: int\" />", "needs a handle function")]
    [InlineData("<job name=\"Extra\"><fn name=\"handle\" /><fn name=\"helper\" /></job>", "three functions, handle, failed and middleware")]
    [InlineData("<job name=\"Pw\" fields=\"pw: password\"><fn name=\"handle\" /></job>", "saved to disk")]
    [InlineData("<job name=\"T\" tries=\"0\"><fn name=\"handle\" /></job>", "tries should be a whole number")]
    [InlineData("<job name=\"T\" timeout=\"soon\"><fn name=\"handle\" /></job>", "timeout should be a length of time")]
    [InlineData("<job name=\"T\" timeout=\"0\"><fn name=\"handle\" /></job>", "more than 0 seconds")]
    [InlineData("<job name=\"T\" backoff=\"[]\"><fn name=\"handle\" /></job>", "backoff needs a time")]
    [InlineData("<job name=\"T\" queue=\"''\"><fn name=\"handle\" /></job>", "queue can't be empty")]
    [InlineData("<job name=\"T\" retry_on=\"[]\"><fn name=\"handle\" /></job>", "needs error types")]
    [InlineData("<job name=\"T\" fields=\"a: int\" unique_for=\"1m\" unique_by=\"b\"><fn name=\"handle\" /></job>", "isn't a field")]
    [InlineData("<job name=\"T\" fields=\"a: int\"><fn name=\"handle\" /></job><do>T(1)</do>", "takes its fields by name")]
    [InlineData("<job name=\"T\" fields=\"a: int\"><fn name=\"handle\" /></job><do>T(a: 'x')</do>", "T's fields")]
    [InlineData("<dispatch value=\"1\" />", "->dispatch()")]
    [InlineData("<import package=\"KScript.Queue\" /><do>@chain([1])</do>", "isn't a job")]
    [InlineData("<import package=\"KScript.Queue\" /><do>@chain([])</do>", "at least one job")]
    public void BadJobsSayWhatIsWrong(string body, string message) =>
        Assert.Contains(message, Assert.Throws<KScriptException>(() => Run(body, setup: h => h.WorkingDirectory = Project)).Message);

    [Fact]
    public void AJobWithoutAFileCanRunButNotBeQueued()
    {
        var output = new StringWriter();
        var host = KScriptHost.ForText(output);
        host.WorkingDirectory = Project;
        var error = Assert.Throws<KScriptException>(() => new Interpreter(host).RunText(
            "<kscript><import package=\"KScript.Queue\" /><job name=\"Hi\"><fn name=\"handle\"><echo>hi</echo></fn></job><do>Hi()->run()</do><do>Hi()->dispatch()</do></kscript>"));
        Assert.Contains("isn't declared in a file", error.Message);
        Assert.Equal("hi\n", output.ToString().Replace("\r\n", "\n"));
    }

    // ---- dispatch and the file driver ------------------------------------------------------------------------------

    [Fact]
    public void DispatchQueuesJobsInFilesAndTheWorkerRunsThem()
    {
        string output = Code("""
            import "jobs/welcome.kscript"
            $q = Welcome(user_id: 2, email: 'ann@example.com')->dispatch()
            echo "{$q.job} {$q.queue} {$q.connection}"
            Welcome(user_id: 3, email: 'bo@example.com', name: 'Bo')->dispatch()
            """);
        Assert.Equal("Welcome mail file\n", output);
        IQueueDriver driver = Driver();
        List<QueuedJob> waiting = driver.Waiting("mail");
        Assert.Equal(new[] { 2.0, 3.0 }, waiting.Select(j => (double)j.Fields["user_id"]));
        Assert.Equal("jobs/welcome.kscript", waiting[0].File);
        Assert.True(Directory.Exists(Path.Combine(AppFolder(app, "data"), "queue", "file", "queues", "mail")));

        string log = Work();
        Assert.Contains("Welcome #", log);
        Assert.Matches(@" \.+ \d+ms DONE", log);
        Assert.Equal("Welcome there <ann@example.com> #2 attempt 1 of 3 on mail\nWelcome Bo <bo@example.com> #3 attempt 1 of 3 on mail\n", JobOutput());
        Assert.Empty(driver.Waiting(null));
        Assert.Empty(driver.Running());
    }

    [Fact]
    public void FailedAttemptsRetryAfterTheirBackoffThenFailForGood()
    {
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 13, email: 'x@example.com')->dispatch()");
        Assert.Contains("Validation: unlucky (retrying in 10s", Work(null, 1, "mail"));
        Assert.Equal(string.Empty, Work(null, 1, "mail"));
        Later(10);
        Assert.Contains("retrying in 60s", Work(null, 1, "mail"));
        Later(60);
        string log = Work(null, 1, "mail");
        Assert.Contains("failed: Validation: unlucky", log);
        string output = JobOutput();
        Assert.Contains("attempt 3 of 3", output);
        Assert.EndsWith("Gave up on 13: JobFailed: Welcome failed: unlucky (Validation)\n", output);

        List<QueuedJob> failed = Driver().Failed();
        QueuedJob job = Assert.Single(failed);
        Assert.Equal(3, job.Attempts);
        Assert.Equal("Validation", job.LastError["type"]);
        Assert.Equal(now, job.FailedAt);

        Assert.True(Driver().Retry(job.Id));
        Assert.False(Driver().Retry(job.Id));
        Assert.Equal(0, Driver().Waiting("mail")[0].Attempts);
        Assert.Equal(1, Driver().Clear("mail"));
    }

    [Fact]
    public void RetryOnAndFailOnChooseWhichErrorsRetry()
    {
        FileOf("jobs/picky.kscript", """
            error Flaky extends Network {
            }

            job Picky(retry_on: [Network], fail_on: [NotFound], tries: 5, backoff: 1s) {
              kind: string

              fn handle() {
                match $kind {
                  'flaky' => throw Flaky "try again"
                  'missing' => throw NotFound "gone"
                  _ => throw Validation "bad"
                }
              }
            }
            """);
        Code("import \"jobs/picky.kscript\"\nPicky(kind: 'flaky')->dispatch()\nPicky(kind: 'missing')->dispatch()\nPicky(kind: 'other')->dispatch()");
        string log = Work();
        Assert.Contains("Flaky: try again (retrying in 1s", log);
        Assert.Contains("failed: NotFound: gone", log);
        Assert.Contains("failed: Validation: bad", log);
        Assert.Equal(2, Driver().Failed().Count);
    }

    [Fact]
    public void ReleaseAndFailInAHandle()
    {
        FileOf("jobs/poll.kscript", """
            job Poll(tries: 2) {
              n: int

              fn handle() {
                if $n == 1 {
                  @release_job(after: 30s)
                }
                if $n == 2 {
                  @fail_job(Validation(message: 'no good'))
                }
                if $n == 3 {
                  @fail_job('plain')
                }
                if $n == 4 {
                  @fail_job()
                }
                @release_job()
              }
            }
            """);
        Code("import \"jobs/poll.kscript\"\nfor n in [1, 2, 3, 4] {\n  Poll(n: $n)->dispatch()\n}");
        string log = Work();
        Assert.Contains("released, back in 30s", log);
        Assert.Contains("failed: Validation: no good", log);
        Assert.Contains("failed: JobFailed: plain", log);
        Assert.Contains("failed: JobFailed: The job failed.", log);
        QueuedJob released = Assert.Single(Driver().Waiting(null));
        Assert.Equal(0, released.Attempts);
        Assert.Equal(now.AddSeconds(30), released.AvailableAt);

        // Run here, a release just ends the run and a fail throws.
        Assert.Equal(string.Empty, Code("import \"jobs/poll.kscript\"\nPoll(n: 1)->run()"));
        Assert.Equal("no good", CodeFails("import \"jobs/poll.kscript\"\nPoll(n: 2)->run()").Message);
        // Anywhere else they are ordinary errors, which a script can catch.
        Assert.Contains("@release_job() only works inside a job's handle", CodeFails("import KScript.Queue\n@release_job()").Message);
        Assert.Equal("Context\n", Code("import KScript.Queue\ntry {\n  @fail_job('x')\n} catch err {\n  echo $err.type\n}"));
    }

    [Fact]
    public void ATimeoutStopsTheAttempt()
    {
        FileOf("jobs/slow.kscript", """
            job Slow(timeout: 0.2s, tries: 1) {
              fn handle() {
                $n = 0
                while true {
                  $n = $n + 1
                }
              }
            }
            """);
        Code("import \"jobs/slow.kscript\"\nSlow()->dispatch()");
        Assert.Contains("failed: JobTimeout: Slow ran for more than 0.2s, its timeout.", Work());
        Assert.Equal("JobTimeout", Driver().Failed()[0].LastError["type"]);
    }

    [Fact]
    public void DelaysAndDatesHoldJobsBack()
    {
        string output = Code("""
            import "jobs/welcome.kscript"
            $a = Welcome(user_id: 1, email: 'a@example.com')->dispatch(delay: 10m, queue: 'later')
            $b = Welcome(user_id: 2, email: 'b@example.com')->dispatch(at: '2026-11-21T10:00:00Z'->to_date(), queue: 'later')
            $c = Welcome(user_id: 3, email: 'c@example.com')->dispatch(delay: 30, queue: 'later', connection: 'memory')
            $d = Welcome(user_id: 4, email: 'd@example.com')->dispatch(at: '2000-01-01', queue: 'later')
            echo "{$a.available_at->format('HH:mm')} {$b.available_at->format('HH:mm')} {$c.connection} {$d.available_at->format('HH:mm')}"
            """);
        Assert.Equal("09:10 10:00 memory 09:00\n", output);
        Assert.Contains("#", Work(null, 1, "later"));
        Assert.Equal(2, Driver().Waiting("later").Count);
        Later(600);
        Work(null, 1, "later");
        Assert.Single(Driver().Waiting("later"));
        Assert.Single(Driver("memory").Waiting("later"));
        Assert.Contains("has no parameter named 'soon'", CodeFails("import \"jobs/welcome.kscript\"\nWelcome(user_id: 1, email: 'a@example.com')->dispatch(soon: 1)").Message);
        Assert.Contains("The 'at' argument needs a date, but this is a number.", CodeFails("import \"jobs/welcome.kscript\"\nWelcome(user_id: 1, email: 'a@example.com')->dispatch(at: 5)").Message);
        Assert.Contains("'delay' of ->dispatch() needs a duration", CodeFails("import \"jobs/welcome.kscript\"\nWelcome(user_id: 1, email: 'a@example.com')->dispatch(delay: 'soon')").Message);
    }

    [Fact]
    public void DispatchTakesOptionsAndReturnsWhatWasQueued()
    {
        string output = Run("""
            <import path="jobs/welcome.kscript" />
            <import package="KScript.Queue" />
            <let name="queued" value="Welcome(user_id: 1, email: 'a@example.com')->dispatch(delay: 1m, queue: 'q1', connection: 'file')" />
            <do>@chain([Welcome(user_id: 2, email: 'b@example.com')])->dispatch(at: '2026-11-21T09:30:00Z'->to_date())</do>
            <echo>{ $queued.queue } { $queued.available_at->format('HH:mm') }</echo>
            """, file: "main.ks.xml", setup: h => h.WorkingDirectory = Project);
        Assert.Equal("q1 09:01\n", output);
        Assert.Contains("needs a date, but this is a number", Assert.Throws<KScriptException>(() => Run("<import path=\"jobs/welcome.kscript\" /><do>Welcome(user_id: 1, email: 'a@example.com')->dispatch(at: 5)</do>", file: "main.ks.xml")).Message);
    }

    [Fact]
    public void ChainsRunInOrderAndStopAtAFailure()
    {
        FileOf("jobs/step.kscript", """
            job Step(tries: 1) {
              n: int

              fn handle() {
                echo "step {$n}"
                if $n == 2 {
                  throw Validation "stop"
                }
              }
            }
            """);
        string output = Code("""
            import KScript.Queue
            import "jobs/step.kscript"
            $c = @chain([Step(n: 1), Step(n: 2), Step(n: 3)])
            echo "{$c->count()} {$c}"
            $c->dispatch(queue: 'steps')
            """);
        Assert.Equal("3 chain [Step, Step, Step]\n", output);
        Assert.Equal(2, Driver().Waiting("steps")[0].Chain.Count);
        Work(null, 1, "steps");
        Assert.Equal("step 1\nstep 2\n", JobOutput());
        Assert.Single(Driver().Failed());

        Assert.Equal("step 1\nstep 3\n", Code("import KScript.Queue\nimport \"jobs/step.kscript\"\n@chain([Step(n: 1), Step(n: 3)])->run()"));
    }

    [Fact]
    public void AnExitOrAnInternalErrorInAHandleFailsTheJobNotTheWorker()
    {
        FileOf("jobs/stops.kscript", """
            job Stops(tries: 1) {
              how: string

              fn handle() {
                if $how == 'exit' {
                  exit 4
                }
                if $how == 'done' {
                  exit
                }
                if $how == 'break' {
                  break
                }
                echo "ran {$how}"
              }
            }
            """);
        Code("import \"jobs/stops.kscript\"\nfor how in ['exit', 'done', 'break', 'fine'] {\n  Stops(how: $how)->dispatch()\n}");
        string log = Work();
        IQueueDriver driver = Driver();
        Assert.Contains("failed: Cancelled: Stops stopped with exit code 4.", log);
        Assert.Contains("failed: Syntax:", log);
        Assert.Equal("ran fine\n", JobOutput());
        Assert.Equal(2, driver.Failed().Count);
        Assert.Empty(driver.Running());
        Assert.Empty(driver.Waiting(null));
    }

    [Fact]
    public void ClearingAQueueFreesItsUniqueJobs()
    {
        FileOf("jobs/sync.kscript", "job SyncUser(unique_for: 10m) {\n  user_id: int\n\n  fn handle() {\n    echo \"sync {$user_id}\"\n  }\n}");
        const string dispatch = "import \"jobs/sync.kscript\"\n$q = SyncUser(user_id: 1)->dispatch()\necho \"{$q == null}\"";
        foreach (string connection in new[] { "file", "memory", "database" })
        {
            UseProject("{ \"name\": \"" + app + "\", \"queue\": { \"default\": \"" + connection + "\" } }");
            Assert.Equal("false\n", Code(dispatch));
            Assert.Equal("true\n", Code(dispatch));
            Assert.Equal(1, Driver().Clear(null));
            Assert.Equal("false\n", Code(dispatch));
            Assert.Equal(1, Driver().Clear("default"));
            Assert.Equal("false\n", Code(dispatch));
        }
    }

    [Fact]
    public void DispatchRefusesAnEmptyQueueName()
    {
        Assert.Contains("->dispatch() needs 'queue' as nonempty text", CodeFails("import \"jobs/welcome.kscript\"\nWelcome(user_id: 1, email: 'a@example.com')->dispatch(queue: ' ')").Message);
    }

    [Fact]
    public void UniqueJobsAreQueuedOnce()
    {
        FileOf("jobs/sync.kscript", """
            job SyncUser(unique_for: 10m, unique_by: [user_id]) {
              user_id: int
              note?: string

              fn handle() {
                echo "sync {$user_id}"
              }
            }
            """);
        const string dispatch = "import \"jobs/sync.kscript\"\n$q = SyncUser(user_id: 1, note: 'x')->dispatch()\necho \"{$q == null}\"";
        Assert.Equal("False\n", Code(dispatch).Replace("false", "False"));
        Assert.Equal("True\n", Code(dispatch.Replace("'x'", "'y'")).Replace("true", "True"));
        Work();
        Assert.Equal("False\n", Code(dispatch).Replace("false", "False"));
        Later(3600);
        Assert.Equal("False\n", Code(dispatch).Replace("false", "False"));

        UseProject("{ \"name\": \"" + app + "\", \"queue\": { \"default\": \"memory\" } }");
        Assert.Equal("False\n", Code(dispatch).Replace("false", "False"));
        Assert.Equal("True\n", Code(dispatch).Replace("true", "True"));
        Work("memory");
        Assert.Equal("False\n", Code(dispatch).Replace("false", "False"));
    }

    [Fact]
    public void TheMemoryDriverKeepsJobsInThisProcess()
    {
        UseProject("{ \"name\": \"" + app + "\", \"queue\": { \"default\": \"fast\", \"connections\": { \"fast\": { \"driver\": \"memory\" } } } }");
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 13, email: 'x@example.com')->dispatch()\nWelcome(user_id: 5, email: 'y@example.com')->dispatch()");
        IQueueDriver driver = Driver();
        Assert.Equal("memory", driver.Kind);
        Assert.Equal(2, driver.Waiting("mail").Count);
        Work(null, 2, "mail");
        Later(10);
        Work(null, 1, "mail");
        Later(60);
        Work(null, 1, "mail");
        QueuedJob failed = Assert.Single(driver.Failed());
        Assert.Equal(1, driver.Prune(now.AddSeconds(1)));
        Assert.False(driver.Forget(failed.Id));

        // A worker that stops mid-job loses its lease, and the job waits again.
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 6, email: 'z@example.com')->dispatch()");
        QueuedJob taken = driver.Reserve(new[] { "mail" }, now);
        Assert.Empty(driver.Waiting("mail"));
        Assert.Single(driver.Running());
        Later(36);
        Assert.Equal(taken.Id, driver.Reserve(new[] { "mail" }, now).Id);
        Assert.Equal(2, driver.Running()[0].Attempts);
    }

    [Fact]
    public void TheFileDriverRecoversLostJobsAndSkipsBrokenFiles()
    {
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 6, email: 'z@example.com')->dispatch()");
        var driver = (FileQueueDriver)Driver();
        QueuedJob taken = driver.Reserve(new[] { "mail" }, now);
        Assert.Single(driver.Running());
        Assert.Null(driver.Reserve(new[] { "mail" }, now));
        Later(36);
        QueuedJob again = driver.Reserve(new[] { "mail" }, now);
        Assert.Equal(taken.Id, again.Id);
        Assert.Equal(2, again.Attempts);
        driver.Fail(again);
        Assert.True(driver.Forget(again.Id));
        Assert.False(driver.Forget(again.Id));

        string folder = Path.Combine(driver.Folder, "queues", "mail");
        File.WriteAllText(Path.Combine(folder, "20260101000000000-broken.json"), "not json");
        Assert.Null(driver.Reserve(new[] { "mail" }, now));
        Assert.True(File.Exists(Path.Combine(driver.Folder, "failed", "unreadable-broken.json")));
        Assert.Equal(0, driver.Clear("missing"));
        Assert.Equal(0, driver.Prune(now));
    }

    [Fact]
    public void AClaimedJobIsLeftAloneUntilItsClaimIsStale()
    {
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 6, email: 'z@example.com')->dispatch()");
        var driver = (FileQueueDriver)Driver();
        string id = driver.Waiting("mail")[0].Id;
        string claim = Path.Combine(driver.Folder, "running", id + ".claim");
        Directory.CreateDirectory(Path.GetDirectoryName(claim));
        File.WriteAllText(claim, string.Empty);
        Assert.Null(driver.Reserve(new[] { "mail" }, now));
        File.SetLastWriteTimeUtc(claim, DateTime.UtcNow.AddMinutes(-10));
        QueuedJob job = driver.Reserve(new[] { "mail" }, now);
        Assert.Equal(id, job.Id);
        driver.Complete(job);
        Assert.False(File.Exists(claim));
    }

    [Fact]
    public void TheFileDriverLocksUniqueKeys()
    {
        var driver = new FileQueueDriver("x", Path.Combine(Root, "locks"));
        Assert.True(driver.Lock("k", now.AddMinutes(1), now));
        Assert.False(driver.Lock("k", now.AddMinutes(1), now));
        Assert.True(driver.Lock("k", now.AddMinutes(5), now.AddMinutes(2)));
        driver.Unlock("k");
        driver.Unlock("k");
        Assert.True(driver.Lock("k", now.AddMinutes(1), now));
    }

    [Fact]
    public void SeveralWorkersShareAQueue()
    {
        FileOf("jobs/count.kscript", "job Count {\n  n: int\n\n  fn handle() {\n    echo \"n{$n}\"\n  }\n}");
        Code("import \"jobs/count.kscript\"\nfor n in 0..20 {\n  Count(n: $n)->dispatch()\n}");
        Work(null, 4);
        // Threads can interleave a line and its line break (\r\n on Windows), so count the jobs' words, not lines.
        string output = JobOutput();
        List<string> ran = System.Text.RegularExpressions.Regex.Matches(output, @"n\d+").Select(m => m.Value).ToList();
        Assert.True(ran.Count == 20 && ran.Distinct().Count() == 20, output);
        IQueueDriver driver = Driver();
        Assert.Empty(driver.Waiting(null));
        Assert.Empty(driver.Running());
        Assert.Empty(driver.Failed());
    }

    [Fact]
    public void WorkerLimitsStopIt()
    {
        FileOf("jobs/count.kscript", "job Count {\n  n: int\n\n  fn handle() {\n    echo \"n{$n}\"\n  }\n}");
        Code("import \"jobs/count.kscript\"\nfor n in 0..5 {\n  Count(n: $n)->dispatch()\n}");
        var options = new WorkerOptions { MaxJobs = 2, Sleep = 0.01, Host = () => JobHost() };
        var worker = new Worker(Context(), options, null);
        worker.Run(CancellationToken.None);
        Assert.Equal(2, worker.Processed);
        Assert.Equal(3, Driver().Waiting(null).Count);

        new Worker(Context(), new WorkerOptions { Once = true, Host = () => JobHost() }, null).Run(CancellationToken.None);
        Assert.Equal(2, Driver().Waiting(null).Count);

        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var forever = new Worker(Context(), new WorkerOptions { Sleep = 0.01, Host = () => JobHost() }, null);
        forever.Run(stop.Token);
        Assert.Equal(2, forever.Processed);

        var timed = new Worker(Context(), new WorkerOptions { MaxTime = 0.05, Sleep = 0.01 }, null);
        timed.Run(CancellationToken.None);
        Assert.Equal(0, timed.Processed);
    }

    [Fact]
    public void AJobWhoseFileOrDeclarationIsGoneFails()
    {
        FileOf("jobs/gone.kscript", "job Gone {\n  fn handle() {\n  }\n}");
        Code("import \"jobs/welcome.kscript\"\nimport \"jobs/gone.kscript\"\nWelcome(user_id: 1, email: 'a@example.com')->dispatch()\nGone()->dispatch()");
        IQueueDriver driver = Driver();
        QueuedJob first = driver.Reserve(new[] { "mail" }, now);
        first.Fields["email"] = "not an email";
        driver.Release(first);
        string bad = Work(null, 1, "mail");
        Assert.Contains("needs an email", bad);

        File.Delete(Path.Combine(Project, "jobs/gone.kscript"));
        Assert.Contains("isn't there any more", Work());

        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 1, email: 'a@example.com')->dispatch()");
        FileOf("jobs/welcome.kscript", "job Other {\n  fn handle() {\n  }\n}");
        Assert.Contains("doesn't declare a job called Welcome", Work(null, 1, "mail"));
    }

    [Fact]
    public void TheSyncConnectionRunsJobsAsTheyAreDispatched()
    {
        UseProject("{ \"name\": \"" + app + "\", \"queue\": { \"default\": \"sync\" } }");
        Assert.Equal("Welcome there <a@example.com> #1 attempt 1 of 3 on mail\nnull\n",
            Code("import \"jobs/welcome.kscript\"\n$q = Welcome(user_id: 1, email: 'a@example.com')->dispatch()\necho \"{$q ?? 'null'}\""));
        Assert.Equal("unlucky", CodeFails("import \"jobs/welcome.kscript\"\nWelcome(user_id: 13, email: 'a@example.com')->dispatch()").Message);
        Assert.Contains("nothing for a worker to do", Assert.Throws<KScriptException>(() => Work()).Message);
        Assert.Contains("no queue to look at", Cli("status").Error);
    }

    [Fact]
    public void TestRunsUseSyncUnlessTheProjectSaysOtherwise()
    {
        void Testing(KScriptHost h) => h.Items[QueueRuntime.TestSessionKey] = new object();
        Assert.StartsWith("Welcome", Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 1, email: 'a@example.com')->dispatch()", setup: Testing));
        UseProject("{ \"name\": \"" + app + "\", \"queue\": { \"env\": { \"test\": { \"default\": \"memory\" } } } }");
        Assert.Equal(string.Empty, Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 1, email: 'a@example.com')->dispatch()", setup: Testing));
        Assert.Single(Driver("memory").Waiting(null));
        Assert.Equal("memory", Context("test").DefaultConnection);
        Assert.Equal("file", Context("production").DefaultConnection);
    }

    [Fact]
    public void FakeQueuesRecordDispatchesForTests()
    {
        string output = Code("""
            import KScript.Queue
            import "jobs/welcome.kscript"
            $q = @fake_queue()
            Welcome(user_id: 1, email: 'a@example.com')->dispatch()
            Welcome(user_id: 2, email: 'b@example.com')->dispatch(delay: 1m, queue: 'later', connection: 'x')
            @chain([Welcome(user_id: 3, email: 'c@example.com')])->dispatch()
            echo "{$q->count()} {$q->count_of(Welcome)} {$q->count_of('Other')} {$q->pushed(Welcome)[1].user_id} {$q->dispatches()[1].queue} {$q->dispatches()[1].connection} {$q->dispatches()[1].delay} {$q}"
            echo "{$q->run_all()} ran, {$q->count()} left, {$q->clear()}"
            """);
        Assert.Equal("3 3 0 2 later x 60 fake queue (3 pushed)\nWelcome there <a@example.com> #1 attempt 1 of 3 on mail\nWelcome there <b@example.com> #2 attempt 1 of 3 on mail\nWelcome there <c@example.com> #3 attempt 1 of 3 on mail\n3 ran, 0 left, 0\n", output);
        Assert.Empty(Driver().Waiting(null));
        Assert.Contains("pushed() takes a job type", CodeFails("import KScript.Queue\n$q = @fake_queue()\n$q->pushed(5)").Message);
        Assert.Contains("10,000 jobs", CodeFails("""
            import KScript.Queue
            job Again {
              fn handle() {
                Again()->dispatch()
              }
            }
            $q = @fake_queue()
            Again()->dispatch()
            $q->run_all()
            """).Message);
    }

    [Fact]
    public void QueueHandlesLookAtAQueue()
    {
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 13, email: 'a@example.com')->dispatch()\nWelcome(user_id: 2, email: 'b@example.com')->dispatch()");
        Work(null, 1, "mail");
        Later(10);
        Work(null, 1, "mail");
        Later(60);
        Work(null, 1, "mail");
        string id = Driver().Failed()[0].Id;
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 4, email: 'c@example.com')->dispatch()");
        string output = Code($$"""
            import KScript.Queue
            $q = @queue('mail')
            echo "{$q.name} {$q.connection} {$q} {$q->size()} {$q->waiting()[0].fields.user_id} {$q->failed()[0].error.type}"
            echo "{$q->retry('{{id}}')} {$q->size()} {$q->clear()} {$q->size()} {@queue()->size()} {@queue('x', 'sync')->size()}"
            """);
        Assert.Equal("mail file queue 'mail' on file 1 4 Validation\ntrue 2 2 0 0 0\n", output);
        Assert.Contains("can't", CodeFails("import KScript.Queue\n@queue('mail')->clear()", setup: h => h.CanWriteFiles = false).Message);
    }

    [Fact]
    public void JobValuesAnswerOnlyWhatTheyHave()
    {
        string output = Code("""
            import KScript.Queue
            import "jobs/welcome.kscript"
            $c = @chain([Welcome(user_id: 1, email: 'a@example.com')])
            echo "{Welcome.description} {Welcome.connection ?? 'none'} {$c.jobs[0].user_id}"
            """);
        Assert.Equal("Says welcome. none 1\n", output);
        Assert.Contains("nope", CodeFails("import \"jobs/welcome.kscript\"\necho Welcome.nope").Message);
        Assert.Contains("nope", CodeFails("import \"jobs/welcome.kscript\"\nWelcome->nope()").Message);
        Assert.Contains("nope", CodeFails("import \"jobs/welcome.kscript\"\n$x = Welcome(user_id: 1, email: 'a@example.com')\n$x->nope()").Message);
        Assert.Contains("nope", CodeFails("import \"jobs/welcome.kscript\"\n$x = Welcome(user_id: 1, email: 'a@example.com')\necho $x.nope").Message);
        Assert.Contains("nope", CodeFails("import KScript.Queue\nimport \"jobs/welcome.kscript\"\n$x = @chain([Welcome(user_id: 1, email: 'a@example.com')])\necho $x.nope").Message);
        Assert.Contains("nope", CodeFails("import KScript.Queue\nimport \"jobs/welcome.kscript\"\n$x = @chain([Welcome(user_id: 1, email: 'a@example.com')])\n$x->nope()").Message);
        Assert.Contains("nope", CodeFails("import KScript.Queue\n$x = @fake_queue()\n$x->nope()").Message);
        Assert.Contains("nope", CodeFails("import KScript.Queue\n$x = @queue()\necho $x.nope").Message);
        Assert.Contains("nope", CodeFails("import KScript.Queue\n$x = @queue()\n$x->nope()").Message);

        var host = KScriptHost.ForText(new StringWriter());
        host.WorkingDirectory = Project;
        var interpreter = new Interpreter(host);
        Module module = interpreter.Load(Path.Combine(Project, "jobs/welcome.kscript"));
        interpreter.Run(module);
        JobType type = Assert.IsType<JobType>(module.Exports["Welcome"]);
        Assert.Equal("Welcome", type.ToString());
        Assert.Equal("job_type", type.TypeName);
        JobValue job = type.Make(interpreter, new Dictionary<string, object> { ["user_id"] = 1.0, ["email"] = "a@example.com" });
        Assert.Equal("Welcome(user_id: 1, email: a@example.com, name: null)", job.ToString());
        Assert.Equal("2h", Durations.Describe(7200));
        Assert.Equal("3d", Durations.Describe(3 * 86400));
        Assert.Equal("0.5s", Durations.Describe(0.5));
    }

    [Fact]
    public void TheMemoryDriverClearsAndRetries()
    {
        UseProject("{ \"name\": \"" + app + "\", \"queue\": { \"default\": \"memory\" } }");
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 13, email: 'x@example.com')->dispatch()\nWelcome(user_id: 1, email: 'y@example.com')->dispatch()");
        IQueueDriver driver = Driver();
        QueuedJob job = driver.Reserve(new[] { "mail" }, now);
        driver.Fail(job);
        Assert.Equal(new List<string> { "mail" }, driver.QueueNames());
        Assert.True(driver.Retry(job.Id));
        Assert.False(driver.Retry(job.Id));
        Assert.Equal(2, driver.Clear(null));
        Assert.Empty(driver.QueueNames());
    }

    [Fact]
    public void FileJobsAnotherWorkerIsRecoveringAreLeftAlone()
    {
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 6, email: 'z@example.com')->dispatch()");
        var driver = (FileQueueDriver)Driver();
        QueuedJob taken = driver.Reserve(new[] { "mail" }, now);
        string running = Path.Combine(driver.Folder, "running", taken.Id + ".json");
        File.WriteAllText(running + ".recovering", "taken");
        Later(600);
        Assert.Null(driver.Reserve(new[] { "mail" }, now));
        Assert.Single(driver.Running());

        QueuedJob lost = driver.Running()[0];
        lost.FailedAt = now;
        driver.Fail(lost);
        Assert.Equal(0, driver.Prune(now.AddSeconds(-1)));
        Assert.Equal(1, driver.Prune(now.AddSeconds(1)));
    }

    [Fact]
    public void StatusCountsRunningAndFailedJobs()
    {
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 1, email: 'a@example.com')->dispatch()\nWelcome(user_id: 2, email: 'b@example.com')->dispatch()");
        IQueueDriver driver = Driver();
        driver.Reserve(new[] { "mail" }, now);
        driver.Fail(driver.Reserve(new[] { "mail" }, now));
        Assert.Matches(@"│ mail +│ +0 │ +0 │ +1 │ +1 │", Cli("status").Out);
    }

    [Fact]
    public void AFailedHookThatThrowsIsReported()
    {
        FileOf("jobs/bad.kscript", "job Bad(tries: 1) {\n  fn handle() {\n    throw Validation \"no\"\n  }\n\n  fn failed(err) {\n    throw Error \"worse\"\n  }\n}");
        Code("import \"jobs/bad.kscript\"\nBad()->dispatch()");
        Assert.Contains("failed: Validation: no", Work());
        Assert.Contains("Bad's fn failed() stopped with an error", JobOutput());
    }

    [Fact]
    public void ImportingAJobThatIsntThereSaysWhatScriptsExport() =>
        Assert.Contains("<error>s, <model>s and <job>s", Assert.Throws<KScriptException>(() => Run("<import path=\"jobs/welcome.kscript\" names=\"Nope\" />", setup: h => h.WorkingDirectory = Project)).Message);

    [Fact]
    public void ABrokenKscriptJsonMeansTheDefaults()
    {
        FileOf("kscript.json", "{ broken");
        QueueContext.ForgetProjects();
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 6, email: 'z@example.com')->dispatch()");
        Assert.Single(new QueueContext(null, Project, null).Driver(null).Waiting(null));
    }

    // ---- kscript worker and kscript queue -----------------------------------------------------------------------------

    [Fact]
    public void TheQueueCommandShowsAndFixesTheQueues()
    {
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 13, email: 'a@example.com')->dispatch()\nWelcome(user_id: 2, email: 'b@example.com')->dispatch(delay: 5m)");
        IQueueDriver statusDriver = Driver();
        QueuedJob busy = statusDriver.Reserve(new[] { "mail" }, now);
        statusDriver.Release(busy);
        var status = Cli("status", "--project", Project);
        Assert.Equal(0, status.Code);
        Assert.Matches(@"Connection \.+ file \(file\)", status.Out);
        Assert.Matches(@"│ mail +│ +1 │ +1 │ +0 │ +0 │", status.Out);
        Assert.Contains("\"waiting\": 1", Cli("status", "--output", "json").Out);
        var list = Cli("list", "mail");
        Assert.Contains("now", list.Out);
        Assert.Contains("in 5m", list.Out);
        Assert.Contains("\"user_id\":13", list.Out);
        Assert.Contains("\"job\": \"Welcome\"", Cli("list", "--output", "json").Out);
        Assert.Equal("   INFO  No jobs are waiting on [other].\n", Cli("list", "other").Out);
        Assert.Equal("   DONE  No failed jobs.\n", Cli("failed").Out);

        var worker = Cli("worker", "--queue", "mail", "--stop-when-empty");
        Assert.Equal(0, worker.Code);
        Assert.Contains("Ran 1 job.", worker.Out);
        Later(10);
        Assert.Equal(0, Cli("worker", "-q", "mail", "--once").Code);
        Later(60);
        var last = Cli("worker", "--queue", "mail", "--once", "--connection", "file");
        Assert.Equal(1, last.Code);
        Assert.Contains("Ran 1 job, 1 failed.", last.Out);

        var failed = Cli("failed");
        Assert.Contains("Validation: unlucky", failed.Out);
        Assert.Contains("3/3", failed.Out);
        Assert.Contains("\"failed_at\"", Cli("failed", "--output", "json").Out);
        string id = Driver().Failed()[0].Id;
        Assert.Equal("   DONE  1 failed job is back on its queue.\n", Cli("retry", id).Out);
        Assert.Contains("There is no failed job", Cli("retry", id).Error);
        Assert.Contains("needs a failed job's id", Cli("delete").Error);
        Later(400);
        Cli("worker", "--queue", "mail", "--stop-when-empty", "--sleep", "0");
        Later(10);
        Cli("worker", "--queue", "mail", "--stop-when-empty", "--max-jobs", "5", "--max-time", "1h", "--concurrency", "2", "--sleep", "1s");
        Later(60);
        Cli("worker", "--queue", "mail", "--stop-when-empty");
        Assert.Equal("   DONE  1 failed job deleted.\n", Cli("delete", "--all").Out);
        Assert.Contains("kscript queue delete", Cli("forget", "--all").Error);
        Assert.Equal("   DONE  0 failed jobs are back on their queues.\n", Cli("retry", "--all").Out);
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 2, email: 'b@example.com')->dispatch()");
        Assert.Equal("   DONE  Removed 1 waiting job from mail.\n", Cli("clear", "mail").Out);
        Assert.Equal("   DONE  Removed 0 waiting jobs.\n", Cli("clear").Out);
        Assert.Equal("   INFO  No jobs are waiting.\n", Cli("list").Out);
    }

    [Theory]
    [InlineData(new[] { "--connection" }, "--connection needs a name")]
    [InlineData(new[] { "--connection", "nope", "status" }, "There is no queue connection 'nope'")]
    [InlineData(new[] { "--project" }, "--project needs a folder")]
    [InlineData(new[] { "--output", "xml" }, "--output needs text or json")]
    [InlineData(new[] { "--bogus" }, "Unknown option '--bogus'")]
    [InlineData(new string[0], "Usage: kscript queue")]
    [InlineData(new[] { "dance" }, "Unknown queue command 'dance'")]
    public void TheQueueCommandRefusesBadArguments(string[] args, string message)
    {
        var result = Cli(args);
        Assert.Equal(2, result.Code);
        Assert.Contains(message, result.Error);
    }

    [Theory]
    [InlineData(new[] { "--connection" }, "--connection needs a name")]
    [InlineData(new[] { "--queue" }, "--queue needs queue names")]
    [InlineData(new[] { "--concurrency", "0" }, "--concurrency needs a number")]
    [InlineData(new[] { "--max-jobs", "x" }, "--max-jobs needs a number")]
    [InlineData(new[] { "--max-time", "x" }, "--max-time needs a time")]
    [InlineData(new[] { "--sleep", "x" }, "--sleep needs a time")]
    [InlineData(new[] { "--project" }, "--project needs a folder")]
    [InlineData(new[] { "--bogus" }, "Unknown option '--bogus'")]
    [InlineData(new[] { "--connection", "nope" }, "There is no queue connection 'nope'")]
    public void TheWorkerRefusesBadArguments(string[] args, string message)
    {
        var result = Cli(new[] { "worker" }.Concat(args).ToArray());
        Assert.Equal(2, result.Code);
        Assert.Contains(message, result.Error);
    }

    [Fact]
    public void TheWorkerSaysWhatItWorksAndStopsWhenAsked()
    {
        Assert.Contains("Usage: kscript worker", Cli("worker", "--help").Out);
        Assert.Contains("Usage: kscript queue", Cli("--help").Out);
        using (var quick = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
        {
            var said = new StringWriter(CultureInfo.InvariantCulture);
            QueueCommand.RunWorker(new[] { "--sleep", "0.01" }, said, new StringWriter(), quick.Token, Project);
            Assert.Contains("queues [every queue, default first]", said.ToString());
        }
        UseProject("{ \"name\": \"" + app + "\", \"queue\": { \"default\": \"memory\", \"queues\": [\"high\", \"default\"], \"worker\": { \"concurrency\": 2, \"sleep\": \"1s\" } } }");
        var output = new StringWriter(CultureInfo.InvariantCulture);
        var error = new StringWriter(CultureInfo.InvariantCulture);
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        Assert.Equal(0, QueueCommand.RunWorker(new[] { "--project", Project }, output, error, stop.Token));
        Assert.Contains("Processing jobs from the [memory] connection (memory), queues [high, default].", output.ToString());
        Assert.Contains("only holds jobs dispatched in this process", error.ToString());

        FileOf("kscript.json", "{ \"queue\": 5 }");
        Assert.Contains("queue should be an object", Cli("status").Error);
        FileOf("kscript.json", "{ broken");
        Assert.Equal(2, Cli("status").Code);
        Assert.Equal(2, Cli("worker").Code);
    }

    // ---- the database driver ------------------------------------------------------------------------------------

    private const string DatabaseProject = "\", \"queue\": { \"default\": \"database\" } }";

    private void UseDatabase(string extra = null) =>
        UseProject("{ \"name\": \"" + app + (extra ?? DatabaseProject));

    /// <summary>Runs SQL on the project's database, as a script's $db would.</summary>
    private List<Dictionary<string, object>> Sql(string sql, string connection = null, params object[] parameters)
    {
        var host = new KScriptHost(null) { WorkingDirectory = Project };
        return KScript.Data.Database.For(host, Project, connection).Rows(null, new KScript.Data.SqlStatement(sql, parameters));
    }

    [Fact]
    public void TheDatabaseDriverKeepsJobsInATable()
    {
        UseDatabase();
        string output = Code("""
            import "jobs/welcome.kscript"
            $q = Welcome(user_id: 2, email: 'ann@example.com')->dispatch()
            echo "{$q.connection}"
            Welcome(user_id: 3, email: 'bo@example.com', name: 'Bo')->dispatch()
            Welcome(user_id: 4, email: 'cy@example.com')->dispatch(delay: 5m)
            """);
        Assert.Equal("database\n", output);
        IQueueDriver driver = Driver();
        Assert.Equal("database", driver.Kind);
        Assert.Equal(new[] { 2.0, 3.0, 4.0 }, driver.Waiting("mail").Select(j => (double)j.Fields["user_id"]));
        Assert.Equal(new[] { "mail" }, driver.QueueNames());
        if (DataFixture.Server == null) Assert.True(File.Exists(Path.Combine(Project, "data", "app.sqlite")));
        Assert.Equal(3L, Sql("SELECT COUNT(*) AS n FROM kscript_jobs")[0]["n"]);

        string log = Work();
        Assert.Matches(@" \.+ \d+ms DONE", log);
        Assert.Equal("Welcome there <ann@example.com> #2 attempt 1 of 3 on mail\nWelcome Bo <bo@example.com> #3 attempt 1 of 3 on mail\n", JobOutput());
        Assert.Equal(new[] { 4.0 }, driver.Waiting(null).Select(j => (double)j.Fields["user_id"]));
        Later(300);
        Work();
        Assert.Contains("#4 attempt 1", JobOutput());
        Assert.Empty(driver.Waiting(null));
        Assert.Empty(driver.Running());
        Assert.Empty(driver.QueueNames());
    }

    [Fact]
    public void TheDatabaseDriverUsesTheTablesKScriptJsonNames()
    {
        UseDatabase("\", \"queue\": { \"default\": \"database\", \"connections\": { \"database\": { \"driver\": \"database\", \"tables\": { \"jobs\": \"app_jobs\", \"failed\": \"app_failed\", \"locks\": \"app_locks\" } } } } }");
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 2, email: 'ann@example.com')->dispatch()");
        Assert.Equal(1L, Sql("SELECT COUNT(*) AS n FROM app_jobs")[0]["n"]);
        Assert.Equal(0L, Sql("SELECT COUNT(*) AS n FROM app_failed")[0]["n"]);
        Assert.Equal(0L, Sql("SELECT COUNT(*) AS n FROM app_locks")[0]["n"]);
        Work();
        Assert.Contains("#2 attempt 1", JobOutput());
        Assert.Equal(0L, Sql("SELECT COUNT(*) AS n FROM app_jobs")[0]["n"]);
    }

    [Fact]
    public void WithoutAutoCreateTheTablesComeFromTheMigrations()
    {
        UseDatabase("\", \"queue\": { \"default\": \"database\", \"connections\": { \"database\": { \"driver\": \"database\", \"auto_create\": false } } } }");
        var error = Assert.Throws<KScriptException>(() => Driver().QueueNames());
        Assert.Equal("Config", error.Type);
        Assert.Contains("keeps its jobs in kscript_jobs, which isn't in the database yet. Run kscript db migrate.", error.Message);
    }

    [Theory]
    [InlineData("{ \"tables\": { \"jobs\": \"my jobs\" } }", "queue.connections.db.tables.jobs should be a table name")]
    [InlineData("{ \"tables\": { \"work\": \"w\" } }", "unknown setting 'queue.connections.db.tables.work' (expected jobs, failed, locks or batches)")]
    [InlineData("{ \"auto_create\": \"no\" }", "queue.connections.db.auto_create")]
    public void QueueTableSettingsAreChecked(string extra, string warning)
    {
        var config = ProjectConfig.Parse("{ \"queue\": { \"connections\": { \"db\": " + extra.Insert(1, " \"driver\": \"database\",") + " } } }", "kscript.json");
        Assert.Contains(config.Warnings, w => w.Contains(warning, StringComparison.Ordinal));
    }

    [Fact]
    public void DatabaseJobsRetryFailAndComeBack()
    {
        UseDatabase();
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 13, email: 'x@example.com')->dispatch()");
        Assert.Contains("Validation: unlucky (retrying in 10s", Work(null, 1, "mail"));
        Assert.Equal(string.Empty, Work(null, 1, "mail"));
        Later(10);
        Assert.Contains("retrying in 60s", Work(null, 1, "mail"));
        Later(60);
        Assert.Contains("failed: Validation: unlucky", Work(null, 1, "mail"));
        Assert.EndsWith("Gave up on 13: JobFailed: Welcome failed: unlucky (Validation)\n", JobOutput());

        IQueueDriver driver = Driver();
        QueuedJob job = Assert.Single(driver.Failed());
        Assert.Equal(3, job.Attempts);
        Assert.Equal("Validation", job.LastError["type"]);
        Assert.Equal(now, job.FailedAt);
        Assert.Empty(driver.Waiting(null));

        Assert.True(driver.Retry(job.Id));
        Assert.False(driver.Retry(job.Id));
        Assert.Empty(driver.Failed());
        Assert.Equal(0, driver.Waiting("mail")[0].Attempts);
        Assert.Equal(0, driver.Clear("other"));
        Assert.Equal(1, driver.Clear("mail"));

        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 13, email: 'x@example.com', name: 'X')->dispatch()");
        QueuedJob taken = driver.Reserve(new[] { "mail" }, now);
        taken.FailedAt = now;
        driver.Fail(taken);
        Assert.Equal(0, driver.Prune(now));
        Assert.Equal(1, driver.Prune(now.AddSeconds(1)));
        Assert.False(driver.Forget(taken.Id));
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 1, email: 'x@example.com')->dispatch()");
        driver.Fail(driver.Reserve(new[] { "mail" }, now));
        Assert.True(driver.Forget(Assert.Single(driver.Failed()).Id));
        Assert.Equal(0, driver.Clear(null));
    }

    [Fact]
    public void IdsMadeInTheSameMillisecondSortInTheOrderTheyWereMade()
    {
        var ids = Enumerable.Range(0, 2000).Select(_ => QueuedJob.NewId()).ToList();
        Assert.Equal(ids, ids.OrderBy(id => id, StringComparer.Ordinal).ToList());
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void ADatabaseJobWhoseWorkerStoppedRunsAgainAfterItsLease()
    {
        UseDatabase();
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 6, email: 'z@example.com')->dispatch()\nWelcome(user_id: 7, email: 'w@example.com')->dispatch()");
        IQueueDriver driver = Driver();
        QueuedJob taken = driver.Reserve(new[] { "other", "mail" }, now);
        Assert.Equal(6.0, taken.Fields["user_id"]);
        Assert.Single(driver.Running());
        Assert.Single(driver.Waiting("mail"));
        Assert.Equal(7.0, driver.Reserve(new[] { "mail" }, now).Fields["user_id"]);
        Assert.Null(driver.Reserve(new[] { "mail" }, now));
        Later(36);
        QueuedJob again = driver.Reserve(new[] { "mail" }, now);
        Assert.Equal(taken.Id, again.Id);
        Assert.Equal(2, again.Attempts);
        Assert.Equal(now.AddSeconds(35), again.ReservedUntil);
        driver.Release(again);
        Assert.Equal(new[] { taken.Id }, driver.Waiting("mail").Select(j => j.Id));
        Assert.Equal(2, driver.Waiting("mail")[0].Attempts);
    }

    [Fact]
    public void ARowThatIsntAJobIsMovedToTheFailedJobs()
    {
        UseDatabase();
        IQueueDriver driver = Driver();
        Assert.Empty(driver.Waiting(null));
        Sql("INSERT INTO kscript_jobs (id, queue, available_at, payload) VALUES ('broken', 'mail', 0, 'not json')");
        Assert.Empty(driver.Waiting(null));
        Assert.Null(driver.Reserve(new[] { "mail" }, now));
        Assert.Equal(0L, Sql("SELECT COUNT(*) AS n FROM kscript_jobs")[0]["n"]);
        Assert.Equal("not json", Sql("SELECT payload FROM kscript_failed_jobs WHERE id = 'broken'")[0]["payload"]);
        Assert.Empty(driver.Failed());
        Assert.False(driver.Retry("broken"));
        Assert.True(driver.Forget("broken"));
    }

    [Fact]
    public void TheDatabaseDriverLocksUniqueKeys()
    {
        UseDatabase();
        IQueueDriver driver = Driver();
        Assert.True(driver.Lock("k", now.AddMinutes(1), now));
        Assert.False(driver.Lock("k", now.AddMinutes(1), now));
        Assert.True(driver.Lock("k", now.AddMinutes(5), now.AddMinutes(2)));
        Assert.False(driver.Lock("k", now.AddMinutes(9), now.AddMinutes(3)));
        driver.Unlock("k");
        driver.Unlock("k");
        Assert.True(driver.Lock("k", now.AddMinutes(1), now));

        FileOf("jobs/sync.kscript", "job SyncUser(unique_for: \"10m\", unique_by: [user_id]) {\n  user_id: int\n\n  fn handle() {\n    echo \"sync {$user_id}\"\n  }\n}");
        const string dispatch = "import \"jobs/sync.kscript\"\n$q = SyncUser(user_id: 1)->dispatch()\necho \"{$q == null}\"";
        Assert.Equal("false\n", Code(dispatch).ToLowerInvariant());
        Assert.Equal("true\n", Code(dispatch).ToLowerInvariant());
        Work();
        Assert.Equal("false\n", Code(dispatch).ToLowerInvariant());
    }

    [Fact]
    public void SeveralWorkersShareADatabaseQueue()
    {
        UseDatabase();
        FileOf("jobs/count.kscript", "job Count {\n  n: int\n\n  fn handle() {\n    echo \"n{$n}\"\n  }\n}");
        Code("import \"jobs/count.kscript\"\nfor n in 0..20 {\n  Count(n: $n)->dispatch()\n}");
        Work(null, 4);
        string output = JobOutput();
        List<string> ran = System.Text.RegularExpressions.Regex.Matches(output, @"n\d+").Select(m => m.Value).ToList();
        Assert.True(ran.Count == 20 && ran.Distinct().Count() == 20, output);
        IQueueDriver driver = Driver();
        Assert.Empty(driver.Waiting(null));
        Assert.Empty(driver.Running());
        Assert.Empty(driver.Failed());
    }

    [Fact]
    public void ADatabaseQueueCanUseANamedDatabaseConnection()
    {
        UseDatabase("\", \"config\": { \"database\": { \"connections\": { \"jobs\": { \"url\": \"sqlite:data/jobs.sqlite\" } } } }, \"queue\": { \"default\": \"db\", \"connections\": { \"db\": { \"driver\": \"database\", \"connection\": \"jobs\" }, \"lost\": { \"driver\": \"database\", \"connection\": \"nope\" } } } }");
        Code("import \"jobs/welcome.kscript\"\nWelcome(user_id: 2, email: 'b@example.com')->dispatch()");
        Assert.True(File.Exists(Path.Combine(Project, "data", "jobs.sqlite")));
        Assert.False(File.Exists(Path.Combine(Project, "data", "app.sqlite")));
        var status = Cli("status");
        Assert.Equal(0, status.Code);
        Assert.Matches(@"Connection \.+ db \(database\)", status.Out);
        Assert.Matches(@"Database \.+ sqlite database 'jobs' \(", status.Out);
        Assert.Matches(@"│ mail +│ +1 │ +0 │ +0 │ +0 │", status.Out);
        Assert.Contains("There is no database connection called 'nope'", Cli("status", "--connection", "lost").Error);
        var worker = Cli("worker", "--stop-when-empty");
        Assert.Equal(0, worker.Code);
        Assert.Contains("Ran 1 job.", worker.Out);
    }

    [Fact]
    public void AWorkerWaitsOutABusyDatabase()
    {
        Assert.True(QueueRuntime.StoreBusy(new IOException("busy")));
        Assert.True(QueueRuntime.StoreBusy(new KScriptException("down", "Connection")));
        Assert.True(QueueRuntime.StoreBusy(new KScriptException("locked", "Query", new Microsoft.Data.Sqlite.SqliteException("database is locked", 5))));
        Assert.False(QueueRuntime.StoreBusy(new KScriptException("bad", "Validation")));
    }

    // ---- kscript.json -------------------------------------------------------------------------------------------------

    [Fact]
    public void QueueSettingsAreReadFromKscriptJson()
    {
        ProjectConfig config = ProjectConfig.Parse("""
            {
              "queue": {
                "default": "local",
                "connections": {
                  "local": { "driver": "file", "path": "storage/queue" },
                  "fast": { "driver": "Memory" },
                  "db": { "driver": "database", "connection": "main" },
                  "cache": { "driver": "redis", "url_env": "REDIS_URL" },
                  "lite": { "driver": "sqlite" },
                  "odd": { "driver": "carrier-pigeon" },
                  "none": { "path": "x" },
                  "bad": 5,
                  "extra": { "driver": "file", "colour": "red" }
                },
                "queues": ["high", "default"],
                "failed": { "keep": "3d", "other": 1 },
                "worker": { "concurrency": 3, "sleep": "2s", "other": 1 },
                "env": { "test": { "default": "fast", "other": 1 }, "bad": 1 },
                "surprise": true
              }
            }
            """, Path.Combine(Project, "kscript.json"));
        QueueSettings q = config.Queue;
        Assert.Equal("local", q.Default);
        Assert.Equal("storage/queue", q.Connections["local"].Path);
        Assert.Equal("memory", q.Connections["fast"].Driver);
        Assert.Equal("main", q.Connections["db"].Database);
        Assert.False(q.Connections.ContainsKey("cache"));
        Assert.False(q.Connections.ContainsKey("lite"));
        Assert.Equal(new[] { "high", "default" }, q.Queues);
        Assert.Equal(3 * 86400, q.FailedKeep);
        Assert.Equal(3, q.WorkerConcurrency);
        Assert.Equal(2, q.WorkerSleep);
        Assert.Equal("fast", q.DefaultFor("test"));
        Assert.Equal("local", q.DefaultFor(null));
        string warnings = string.Join("\n", config.Warnings);
        Assert.Contains("queue.connections.lite: use the database driver", warnings);
        Assert.Contains("the redis driver isn't available yet", warnings);
        Assert.Contains("there is no queue driver 'carrier-pigeon'", warnings);
        Assert.Contains("queue.connections.none needs a driver", warnings);
        Assert.Contains("queue.connections.bad should be an object", warnings);
        Assert.Contains("unknown setting 'queue.connections.extra.colour'", warnings);
        Assert.Contains("unknown setting 'queue.failed.other'", warnings);
        Assert.Contains("unknown setting 'queue.worker.other'", warnings);
        Assert.Contains("unknown setting 'queue.env.test.other'", warnings);
        Assert.Contains("queue.env.bad should be an object", warnings);
        Assert.Contains("unknown setting 'queue.surprise'", warnings);

        var context = new QueueContext(config, Project, null);
        Assert.Equal(Path.Combine(Project, "storage", "queue"), ((FileQueueDriver)context.Driver(null)).Folder);
        Assert.Equal("/elsewhere/job.kscript", context.StoredPath("/elsewhere/job.kscript"));

        ProjectConfig bad = ProjectConfig.Parse("{ \"queue\": { \"default\": \"missing\", \"queues\": [], \"worker\": { \"concurrency\": 0 } } }", Path.Combine(Project, "kscript.json"));
        string badWarnings = string.Join("\n", bad.Warnings);
        Assert.Contains("queue.default names the connection 'missing'", badWarnings);
        Assert.Contains("queue.queues should be a list", badWarnings);
        Assert.Contains("concurrency should be a whole number", badWarnings);
        Assert.Contains("Did you mean", Assert.Throws<KScriptException>(() => new QueueContext(null, Project, null).Connection("fil")).Message);
    }

    // ---- syntax ---------------------------------------------------------------------------------------------------

    [Fact]
    public void JobAndDispatchConvertBetweenFormats()
    {
        const string code = """
            /// Says hello.
            job Hello(queue: "mail", tries: 2) {
              who: string

              fn handle() {
                echo "Hello {$who}"
              }
            }

            Hello(who: 'Joan')->dispatch()
            Hello(who: 'Ann')->run()
            """;
        MarkupDocument doc = MarkupParser.Parse(new SourceText(code), DocumentKind.Script, "x.kscript");
        Assert.Empty(doc.Diagnostics);
        string xml = ScriptConverter.ToXml(doc).Text;
        Assert.Contains("<job name=\"Hello\" queue=\"mail\" tries=\"2\" description=\"Says hello.\">", xml);
        Assert.Contains("<do>Hello(who: 'Joan')->dispatch()</do>", xml);
        string back = ScriptConverter.ToCode(MarkupParser.Parse(new SourceText(xml), DocumentKind.Script, "x.ks.xml")).Text;
        Assert.Contains("job Hello(queue: 'mail', tries: 2) {", back);
        Assert.Contains("Hello(who: 'Joan')->dispatch()", back);
        Assert.Contains("Hello(who: 'Ann')->run()", back);

        // job(...) without a name stays an element.
        MarkupDocument generic = MarkupParser.Parse(new SourceText("job(name: X) {\n}\n"), DocumentKind.Script, "y.kscript");
        Assert.Equal(new[] { "job" }, generic.RootElements.First().ChildElements.Select(e => e.Name));
        Assert.Equal("job Bare\n", ScriptConverter.ToCode(MarkupParser.Parse(new SourceText("<kscript><job name=\"Bare\" /></kscript>"), DocumentKind.Script, "b.ks.xml")).Text);
        Assert.Contains("  <!-- note -->", ScriptConverter.ToXml(MarkupParser.Parse(new SourceText("job Noted {\n  // note\n  fn handle() {\n  }\n}\n"), DocumentKind.Script, "n.kscript")).Text);
        Assert.Contains("  // note\n", ScriptConverter.ToCode(MarkupParser.Parse(new SourceText("<kscript><job name=\"Noted\"><!-- note --><fn name=\"handle\" /></job></kscript>"), DocumentKind.Script, "n.ks.xml")).Text);
        MarkupDocument bare = MarkupParser.Parse(new SourceText("job Bare\n"), DocumentKind.Script, "b.kscript");
        Assert.Equal("Bare", bare.RootElements.First().ChildElements.Single().GetAttributeValue("name"));
        Assert.Contains("job Empty {\n  a: int\n}", ScriptConverter.ToCode(MarkupParser.Parse(new SourceText("<kscript><job name=\"Empty\" fields=\"a: int\" /></kscript>"), DocumentKind.Script, "z.ks.xml")).Text);
    }

    [Fact]
    public void Dispatch_takes_a_delay_or_a_time_not_both()
    {
        FileOf("jobs/poll.kscript", "job Poll {\n  n: int\n\n  fn handle() {\n    echo $n\n  }\n}\n");
        var error = CodeFails("import \"jobs/poll.kscript\"\nPoll(n: 1)->dispatch(delay: 5m, at: @now())");
        Assert.Equal(DispatchOptions.BothTimes, error.Message);
        Assert.Equal("Argument", error.Type);
        Assert.Empty(Driver().Waiting(null));
    }
    // ---- after commit, batches, middleware and the failed jobs -----------------------------------------------------

    private const string StepJobs = """
        job Step(tries: 1) {
          n: int

          fn handle() {
            if $n == 2 {
              @fail_job('bad row')
            }
            echo "step {$n} in batch {$job.batch_id != null}"
          }
        }

        job Report {
          what: string

          fn handle() {
            echo "report {$what}"
          }
        }
        """;

    [Fact]
    public void JobsDispatchedInATransactionWaitForItToCommit()
    {
        FileOf("jobs/steps.kscript", StepJobs);
        string output = Code("""
            import KScript.Data
            import "jobs/steps.kscript"
            $q = @fake_queue()
            fn inside() {
              Report(what: 'kept')->dispatch()
              echo "inside: {$q->count()}"
            }
            $db->transaction(@inside)
            echo "after commit: {$q->count()}"
            fn failing() {
              Report(what: 'dropped')->dispatch()
              throw Conflict "stop"
            }
            try {
              $db->transaction(@failing)
            } catch err {
              echo "rolled back: {$q->count()}"
            }
            fn now() {
              Report(what: 'now')->dispatch(not after_commit)
              echo "at once: {$q->count()}"
            }
            $db->transaction(@now)
            echo $q->pushed()->map(fn(j) => $j.what)
            """);
        Assert.Equal("inside: 0\nafter commit: 1\nrolled back: 1\nat once: 2\nkept, now\n", output);
    }

    [Fact]
    public void ASavepointThatRollsBackDropsOnlyItsOwnJobs()
    {
        UseProject("{ \"name\": \"" + app + "\", \"queue\": { \"default\": \"memory\" } }");
        FileOf("jobs/steps.kscript", StepJobs);
        Code("""
            import KScript.Data
            import "jobs/steps.kscript"
            fn inner() {
              Report(what: 'inner')->dispatch()
              throw Conflict "undo"
            }
            fn outer() {
              Report(what: 'outer')->dispatch()
              try {
                $db->transaction(@inner)
              } catch err {
              }
              echo "waiting inside: {@queue()->size()}"
            }
            $db->transaction(@outer)
            """);
        Assert.Equal(new[] { "outer" }, Driver().Waiting(null).Select(j => (string)j.Fields["what"]));
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("file")]
    [InlineData("database")]
    public void BatchesKeepTheirProgressAndDispatchThenCatchAndFinally(string connection)
    {
        UseProject("{ \"name\": \"" + app + "\", \"queue\": { \"default\": \"" + connection + "\" } }");
        FileOf("jobs/steps.kscript", StepJobs);
        string output = Code("""
            import "jobs/steps.kscript"
            $ok = @batch([Step(n: 1), Step(n: 3)])->then(Report(what: 'all done'))->finally(Report(what: 'finally'))->dispatch()
            $bad = @batch([Step(n: 1), Step(n: 2), Step(n: 4)])->then(Report(what: 'never'))->catch(Report(what: 'a step failed'))->finally(Report(what: 'bad finally'))->dispatch()
            echo "{$ok.total} {$ok.pending} {$ok.progress} {$ok.is_finished}"
            echo "{$ok.id}|{$bad.id}"
            """);
        string[] lines = output.Split('\n');
        Assert.Equal("2 2 0 false", lines[0]);
        string[] ids = lines[1].Split('|');
        Work();
        Work();
        string jobs = JobOutput();
        Assert.Contains("step 1 in batch true", jobs);
        Assert.Contains("report all done", jobs);
        Assert.Contains("report finally", jobs);
        Assert.Contains("report a step failed", jobs);
        Assert.Contains("report bad finally", jobs);
        Assert.DoesNotContain("never", jobs);
        Assert.Equal(1, jobs.Split("a step failed").Length - 1);

        string check = Code($$"""
            import KScript.Queue
            $ok = @queue()->batch('{{ids[0]}}')
            $bad = @queue()->batch('{{ids[1]}}')
            echo "{$ok.processed} {$ok.failed_count} {$ok.progress} {$ok.is_finished} {$ok.finished_at != null}"
            echo "{$bad.processed} {$bad.failed_count} {$bad.failed_ids->count()} {$bad.progress} {$bad.is_finished}"
            echo @queue()->batch('nope') ?? 'none'
            """, "check.kscript");
        Assert.Equal("2 0 100 true true\n3 1 1 100 true\nnone\n", check);
    }

    [Fact]
    public void ASyncBatchRunsNowAndItsCatchJobTakesTheFailure()
    {
        UseProject("{ \"name\": \"" + app + "\", \"queue\": { \"default\": \"sync\" } }");
        FileOf("jobs/steps.kscript", StepJobs);
        string output = Code("""
            import "jobs/steps.kscript"
            $b = @batch([Step(n: 1), Step(n: 2)])->then(Report(what: 'then'))->catch(Report(what: 'catch'))->finally(Report(what: 'finally'))->dispatch()
            echo "{$b.processed} of {$b.total}, {$b.failed_count} failed"
            try {
              @batch([Step(n: 2)])->dispatch()
            } catch err {
              echo "uncaught: {$err.message}"
            }
            """);
        Assert.Equal("step 1 in batch false\nreport catch\nreport finally\n2 of 2, 1 failed\nuncaught: bad row\n", output);
    }

    [Fact]
    public void WithoutOverlappingReleasesAJobWhoseKeyIsBusy()
    {
        UseProject("{ \"name\": \"" + app + "\", \"queue\": { \"default\": \"memory\" } }");
        FileOf("jobs/import.kscript", """
            job Import {
              user_id: int

              fn middleware() => [@without_overlapping("import-{$user_id}", release_after: 30s)]

              fn handle() {
                echo "import {$user_id}"
              }
            }
            """);
        Code("import \"jobs/import.kscript\"\nImport(user_id: 1)->dispatch()\nImport(user_id: 2)->dispatch()");
        IQueueDriver driver = Driver();
        // Someone else holds user 1's key: its job goes back for 30s, without using up a try; user 2's runs.
        Assert.True(driver.Lock("without_overlapping:Import:import-1", now.AddMinutes(5), now));
        string log = Work();
        Assert.Contains("RELEASED", log);
        Assert.Equal("import 2\n", JobOutput());
        QueuedJob waiting = Assert.Single(driver.Waiting(null));
        Assert.Equal(0, waiting.Attempts);
        Assert.Equal(now.AddSeconds(30), waiting.AvailableAt);
        driver.Unlock("without_overlapping:Import:import-1");
        Later(30);
        Work();
        Assert.Equal("import 1\n", JobOutput());
    }

    [Fact]
    public void RateLimitedLetsSoManyJobsStartInEachPeriod()
    {
        UseProject("{ \"name\": \"" + app + "\", \"queue\": { \"default\": \"memory\" } }");
        FileOf("jobs/send.kscript", """
            job Send {
              n: int

              fn middleware() => [@rate_limited('mail', limit: 2, per: 1m), fn(next) => $next()]

              fn handle() {
                echo "send {$n}"
              }
            }
            """);
        now = new DateTime(2026, 11, 21, 9, 0, 0, DateTimeKind.Utc);
        Code("import \"jobs/send.kscript\"\nfor n in [1, 2, 3] {\n  Send(n: $n)->dispatch()\n}");
        Work();
        Assert.Equal("send 1\nsend 2\n", JobOutput());
        QueuedJob later = Assert.Single(Driver().Waiting(null));
        Assert.Equal(now.AddMinutes(1), later.AvailableAt);
        Later(60);
        Work();
        Assert.Equal("send 3\n", JobOutput());
    }

    [Fact]
    public void MiddlewareThatIsNotAMiddlewareSaysSo()
    {
        UseProject("{ \"name\": \"" + app + "\", \"queue\": { \"default\": \"sync\" } }");
        var error = CodeFails("job Odd {\n  fn middleware() => [3]\n\n  fn handle() {\n    echo 'x'\n  }\n}\nOdd()->run()");
        Assert.Contains("should give a list of middleware", error.Message);
    }

    [Fact]
    public void AQueueCanRetryRemoveAndClearItsFailedJobs()
    {
        UseProject("{ \"name\": \"" + app + "\", \"queue\": { \"default\": \"memory\" } }");
        FileOf("jobs/steps.kscript", StepJobs);
        Code("import \"jobs/steps.kscript\"\nfor n in [2, 2, 2] {\n  Step(n: $n)->dispatch()\n}");
        Work();
        IQueueDriver driver = Driver();
        Assert.Equal(3, driver.Failed().Count);
        string id = driver.Failed()[0].Id;
        string output = Code($$"""
            import KScript.Queue
            $q = @queue()
            echo $q->remove('{{id}}')
            echo $q->remove('{{id}}')
            echo $q->retry(all)
            echo $q->size()
            """, "fix.kscript");
        Assert.Equal("true\nfalse\ntrue\n2\n", output);
        Work();
        Assert.Equal("2\n", Code("import KScript.Queue\necho @queue()->clear(failed)", "clear.kscript"));
        Assert.Empty(driver.Failed());
    }

    private const string OrderEvents = """
        /// An order went through.
        event OrderPlaced {
          order_id: int
          total: number
        }
        """;

    [Fact]
    public void AnEventReachesTheListenersInTheListenersFolderAndQueuesTheJobsThatListenToIt()
    {
        FileOf("events/orders.kscript", OrderEvents);
        FileOf("listeners/orders.kscript", """
            import "../events/orders.kscript"

            listener for OrderPlaced {
              fn log_order(event: OrderPlaced) {
                echo "Order {$event.order_id} placed"
              }

              fn thank(event: OrderPlaced) {
                echo "Thanks for spending {$event.total}"
              }
            }

            job SendReceipt(listens_to: OrderPlaced, queue: 'mail') {
              order_id: int
              copy: bool = false

              fn handle() {
                echo "Receipt for order {$order_id}"
              }
            }
            """);
        string output = Code("""
            import "events/orders.kscript"

            echo @dispatch_event(OrderPlaced(order_id: 7, total: 25))
            echo @dispatch_event(OrderPlaced(order_id: 8, total: 5))
            """);
        Assert.Equal("Order 7 placed\nThanks for spending 25\n3\nOrder 8 placed\nThanks for spending 5\n3\n", output);
        Assert.Equal(2, Driver().Waiting("mail").Count);
        Work(queues: "mail");
        Assert.Equal("Receipt for order 7\nReceipt for order 8\n", JobOutput());
    }

    [Fact]
    public void AnEventWithNoListenersReachesNoOneAndOnlyEventsCanBeDispatched()
    {
        Assert.Equal("0\n", Code(OrderEvents + "\necho @dispatch_event(OrderPlaced(order_id: 1, total: 2))\n"));
        Assert.Contains("takes an event", CodeFails("type Note {\n  text: string\n}\n@dispatch_event(Note(text: 'x'))\n").Message);
        Assert.Contains("isn't an event", CodeFails("type Note {\n  text: string\n}\nlistener for Note {\n  fn a(event: Note) {\n  }\n}\n").Message);
        Assert.Contains("takes the event and nothing else", CodeFails(OrderEvents + "\nlistener for OrderPlaced {\n  fn a(event: OrderPlaced, more: int) {\n  }\n}\n").Message);
        Assert.Contains("OrderPlaced has no 'email'", CodeFails(OrderEvents + "\njob Mail(listens_to: OrderPlaced) {\n  email: string\n\n  fn handle() {\n  }\n}\n").Message);
    }

    [Fact]
    public void AListenerThatThrowsStopsTheRestAndAQueuedListenerWaitsForTheCommit()
    {
        string output = Code(OrderEvents + "\n" + """
            import KScript.Data

            listener for OrderPlaced {
              fn first(event: OrderPlaced) {
                throw Conflict "Out of stock"
              }

              fn second(event: OrderPlaced) {
                echo 'never'
              }
            }

            try {
              @dispatch_event(OrderPlaced(order_id: 1, total: 2))
            } catch Conflict as err {
              echo $err.message
            }
            """);
        Assert.Equal("Out of stock\n", output);

        output = Code(OrderEvents + "\n" + """
            import KScript.Data

            job Receipt(listens_to: OrderPlaced) {
              order_id: int

              fn handle() {
              }
            }

            fn place(fake) {
              @dispatch_event(OrderPlaced(order_id: 1, total: 2))
              echo $fake->count_of(Receipt)
            }

            $fake = @fake_queue()
            $db->transaction(fn() => @place($fake))
            echo $fake->count_of(Receipt)
            """, "commit.kscript");
        Assert.Equal("0\n1\n", output);
    }
}

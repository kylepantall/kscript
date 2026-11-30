using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

using KScript.Metadata;
using KScript.Output;
using KScript.Runtime;

using A = KScript.Metadata.AttributeInfo;
using K = KScript.Metadata.AttributeKind;

namespace KScript.Queueing
{
    /// <summary>
    /// The schedule file's elements: <c>Schedule { Task(every: 5m, job: PruneSessions()) }</c>. Running the file
    /// collects its tasks; <see cref="Scheduler"/> runs the ones that are due.
    /// </summary>
    internal static class ScheduleElements
    {
        /// <summary>Where a run of the schedule file keeps the tasks it declares.</summary>
        public const string TasksKey = "KScript.Queue.schedule";

        public static void Register(KScriptPackage.PackageBuilder p)
        {
            p.Element(new ElementInfo("Schedule", "The schedule file (schedule.kscript): the tasks `kscript schedule work` runs at their times, each a <Task> with a cron schedule or an every: time, and a job to dispatch or a function to run.", ContentKind.Statements)
            {
                Context = ElementContext.Script,
                Example = "<Schedule>\n  <Task every=\"5m\" run=\"tidy\" />\n</Schedule>",
            }, run =>
            {
                run.Run(run.Element.Children, run.Scope);
                return null;
            });

            p.Element(new ElementInfo("Task", "A task of the schedule: when it runs (cron or every) and what it does (job, dispatched to its queue, or run, a function called by the scheduler). `Task(cron: '0 3 * * *', job: PruneSessions(), without_overlapping: true)`.", ContentKind.Empty,
                new A("cron", K.Text, "When it runs, as a cron schedule: '0 3 * * *' (03:00 every day), '*/15 9-17 * * mon-fri', @hourly, @daily.") { Type = "cron" },
                new A("every", K.Expression, "How often it runs instead, in whole minutes: 1m, 5m, 1h, 1d. Counted from midnight, so every: 15m runs at :00, :15, :30 and :45.") { Type = Duration.TypeName },
                new A("job", K.Expression, "A job to dispatch each time: `PruneSessions()` or `SendDigest(kind: 'daily')`. It is built when the task is due and goes on its queue for `kscript worker`."),
                new A("run", K.FunctionReference, "A function the scheduler calls each time, with no arguments: `@tidy` or `@reports.nightly`."),
                new A("name", K.Text, "The task's name in kscript schedule list and the scheduler's output. Defaults to the job's or the function's name."),
                new A("without_overlapping", K.Bool, "The task is skipped while its last run is still going (a dispatched job counts until a worker finishes it). Uses the queue's locks, so it holds across processes with a file or database connection."),
                new A("queue", K.Text, "The queue its job goes on, instead of the job's own."),
                new A("connection", K.Text, "The connection its job goes to, instead of the job's own."),
                new A("description", K.Text, "What the task is for, shown by kscript schedule list."))
            {
                Context = ElementContext.Script,
                MustBeInside = new[] { "Schedule" },
                Example = "<Schedule>\n  <Task cron=\"0 3 * * *\" run=\"tidy\" without_overlapping=\"true\" />\n</Schedule>",
            }, run =>
            {
                ScheduledTask task = Declare(run);
                if (run.Host.Items.TryGetValue(TasksKey, out object found) && found is List<ScheduledTask> tasks)
                {
                    if (tasks.Any(t => t.Name == task.Name))
                        throw run.Error($"Two tasks are called {task.Name}. Give one a name: Task(name: '{task.Name}-2', ...).", "name", ErrorTypes.Syntax);
                    tasks.Add(task);
                }
                return null;
            });
        }

        private static ScheduledTask Declare(ElementRun run)
        {
            var task = new ScheduledTask { Run = run };
            if (run.Has("cron") == run.Has("every"))
                throw run.Error("A task needs one of cron ('0 3 * * *') or every (5m), to say when it runs.", run.Has("cron") ? "every" : null, ErrorTypes.Syntax);
            if (run.Has("job") == run.Has("run"))
                throw run.Error("A task needs one of job (a job to dispatch, such as PruneSessions()) or run (a function to call, such as @tidy).", run.Has("job") ? "run" : null, ErrorTypes.Syntax);

            if (run.Raw("cron") is string cron)
            {
                var (value, reason) = new CronType().Parse(Durations.Unquote(cron).Trim());
                task.Cron = value as NativeText ?? throw run.Error(reason ?? $"'{cron}' isn't a cron schedule.", "cron", ErrorTypes.Syntax);
                task.When = task.Cron.Text;
            }
            else
            {
                double seconds = run.Seconds("every") ?? 0;
                if (seconds < 60 || seconds % 60 != 0)
                    throw run.Error($"every should be a whole number of minutes, such as 1m, 15m or 1h, not {Durations.Describe(seconds)}.", "every", ErrorTypes.Syntax);
                task.EveryMinutes = (long)(seconds / 60);
                task.When = "every " + Durations.Describe(seconds);
            }

            string what = run.Raw("job")?.Trim() ?? run.Raw("run").Trim().TrimStart('@');
            int paren = what.IndexOf('(');
            task.IsJob = run.Has("job");
            task.Name = run.Raw("name") is string name ? Durations.Unquote(name).Trim() : (paren > 0 ? what.Substring(0, paren) : what).Trim();
            task.WithoutOverlapping = run.Flag("without_overlapping");
            task.Queue = run.Raw("queue") is string queue ? Durations.Unquote(queue).Trim() : null;
            task.Connection = run.Raw("connection") is string connection ? Durations.Unquote(connection).Trim() : null;
            task.Description = run.Raw("description");
            if (!task.IsJob) task.Function = Function(run, run.Raw("run"));
            return task;
        }

        /// <summary>The function a task's run names: one in the schedule file, or a function of an imported script.</summary>
        private static ICallable Function(ElementRun run, string text)
        {
            string name = text.Trim().TrimStart('@');
            int dot = name.IndexOf('.');
            if (dot > 0)
            {
                string alias = name[..dot], member = name[(dot + 1)..];
                if (!run.Module.TryGetAlias(alias, out ImportNamespace ns))
                    throw run.Error($"Nothing is imported as '{alias}'. Import the script first: import \"tasks/{alias}.kscript\" as {alias}.", "run", ErrorTypes.Name);
                if (ns.TryGet(member, out object found) && found is ICallable fn) return fn;
                throw run.Error($"{ns.Display} has no function '{member}'.", "run", ErrorTypes.Name);
            }
            if (run.Scope.TryGet(name, out object value) && value is ICallable callable) return callable;
            throw run.Error($"There's no function called {name}. Declare it above the schedule (fn {name}() {{ ... }}) or import it.", "run", ErrorTypes.Name);
        }
    }

    /// <summary>One task of a schedule, as its file declared it.</summary>
    internal sealed class ScheduledTask
    {
        public string Name;
        public string When;
        public NativeText Cron;
        public long EveryMinutes;
        public bool IsJob;
        public ICallable Function;
        public bool WithoutOverlapping;
        public string Queue;
        public string Connection;
        public string Description;
        public ElementRun Run;

        /// <summary>The key of the lock without_overlapping holds.</summary>
        public string LockKey => "schedule:" + Name;

        /// <summary>True when the task runs in the minute that <paramref name="now"/> is in.</summary>
        public bool IsDue(DateTime now)
        {
            DateTime minute = Scheduler.Minute(now);
            if (Cron != null) return CronType.Next(Cron, minute.AddSeconds(-1)) == minute;
            return minute.Ticks / TimeSpan.TicksPerMinute % EveryMinutes == 0;
        }

        /// <summary>The next minute after <paramref name="now"/> that it runs in.</summary>
        public DateTime Next(DateTime now)
        {
            DateTime minute = Scheduler.Minute(now);
            if (Cron != null) return CronType.Next(Cron, minute);
            long minutes = minute.Ticks / TimeSpan.TicksPerMinute;
            return new DateTime((minutes / EveryMinutes + 1) * EveryMinutes * TimeSpan.TicksPerMinute, minute.Kind);
        }
    }

    /// <summary>What running one task did.</summary>
    internal enum TaskOutcome
    {
        Ran,
        Dispatched,
        Skipped,
        Failed,
    }

    /// <summary>
    /// Loads a project's schedule file and runs its due tasks: <c>kscript schedule run</c> once, <c>kscript schedule
    /// work</c> (and <c>kscript serve --with-scheduler</c>) at the start of every minute.
    /// </summary>
    internal sealed class Scheduler
    {
        /// <summary>The schedule files looked for, first found wins.</summary>
        public static readonly string[] Files = { "schedule.kscript", "schedule.ks.xml", "routes/schedule.kscript", "routes/schedule.ks.xml" };

        /// <summary>Locks for without_overlapping where there is no queue to hold them (the sync connection): this process only.</summary>
        private static readonly ConcurrentDictionary<string, bool> LocalLocks = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);

        private readonly QueueContext context;
        private readonly string file;
        private readonly TextWriter output;
        private readonly Func<KScriptHost> makeHost;

        public Scheduler(QueueContext context, string file, TextWriter output, Func<KScriptHost> makeHost = null)
        {
            this.context = context;
            this.file = file;
            this.output = output;
            this.makeHost = makeHost;
        }

        public string File => file;

        /// <summary>The schedule file of a project folder, or null when it has none.</summary>
        public static string Find(string directory) =>
            Files.Select(f => Path.Combine(directory, f.Replace('/', Path.DirectorySeparatorChar))).FirstOrDefault(System.IO.File.Exists);

        /// <summary>The start of the minute <paramref name="time"/> is in.</summary>
        public static DateTime Minute(DateTime time) => new DateTime(time.Ticks - time.Ticks % TimeSpan.TicksPerMinute, time.Kind);

        /// <summary>Runs the schedule file and returns its tasks, with the interpreter that holds them.</summary>
        public (List<ScheduledTask> Tasks, Interpreter Interpreter) Load()
        {
            KScriptHost host = makeHost?.Invoke() ?? KScriptHost.Console();
            host.WorkingDirectory = context.Directory ?? host.WorkingDirectory;
            host.Config = context.Project?.ConfigOptions(context.Environment);
            var options = new InterpreterOptions();
            if (context.Project != null) options.DefaultPackages.AddRange(context.Project.Packages);
            var interpreter = new Interpreter(host, options: options);
            var tasks = new List<ScheduledTask>();
            host.Items[ScheduleElements.TasksKey] = tasks;
            Module module = interpreter.Load(file);
            if (module.MainElementName != "Schedule")
                throw new KScriptException($"{Path.GetFileName(file)} should be a schedule: Schedule {{ Task(every: 5m, job: ...) }}, after import KScript.Queue.", ErrorTypes.Syntax);
            interpreter.Run(module);
            return (tasks, interpreter);
        }

        /// <summary>Runs the tasks due in the minute <paramref name="now"/> (local time) is in; returns how many failed.</summary>
        public int RunDue(DateTime now, string only = null)
        {
            var (tasks, interpreter) = Load();
            int failures = 0;
            var cli = new CliOutput(output);
            List<ScheduledTask> due = tasks.Where(t => only != null ? t.Name == only : t.IsDue(now)).ToList();
            if (only != null && due.Count == 0)
                throw new KScriptException($"The schedule has no task called {only}. Its tasks: {string.Join(", ", tasks.Select(t => t.Name))}.", ErrorTypes.Name);
            foreach (ScheduledTask task in due)
            {
                var clock = Stopwatch.StartNew();
                (TaskOutcome outcome, string note) = RunTask(interpreter, task);
                string text = $"{task.Name} {cli.Style.Gray("(" + task.When + ")")}" + (note != null ? " " + note : string.Empty);
                if (outcome == TaskOutcome.Skipped) cli.Label("SKIP", CliOutput.WarnCode, text);
                else cli.TaskLine(text, outcome != TaskOutcome.Failed, clock.Elapsed);
                if (outcome == TaskOutcome.Failed) failures++;
            }
            interpreter.Host.FlushLogs();
            return failures;
        }

        /// <summary>Runs one task: dispatches its job or calls its function. Errors are reported, not thrown.</summary>
        internal (TaskOutcome Outcome, string Note) RunTask(Interpreter interpreter, ScheduledTask task)
        {
            try
            {
                if (task.IsJob) return Dispatch(interpreter, task);
                return CallFunction(interpreter, task);
            }
            catch (KScriptException ex)
            {
                return (TaskOutcome.Failed, "- " + ex.Type + ": " + ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return (TaskOutcome.Failed, "- " + ex.Message);
            }
        }

        private (TaskOutcome, string) Dispatch(Interpreter interpreter, ScheduledTask task)
        {
            object value = task.Run.Eval("job");
            if (value is not JobValue job) throw new KScriptException($"The task {task.Name}'s job should be a job, such as PruneSessions(), not {Values.Describe(value)}.", ErrorTypes.Type);
            var options = new DispatchOptions { Queue = task.Queue, Connection = task.Connection };
            string connection = task.Connection ?? job.Type.Options.Connection;
            QueueContext queues = QueueContext.For(interpreter, task.Run.Module);
            bool fake = interpreter.Host.Items.ContainsKey(QueueRuntime.FakeKey);
            IQueueDriver driver = fake ? null : queues.Driver(connection);
            if (driver == null && !fake)
            {
                // sync: the job runs here, now, so the lock only has to last while it does.
                return Locally(task, () => Dispatcher.Dispatch(interpreter, task.Run.Module, new[] { job }, options), "ran here (sync)");
            }
            if (task.WithoutOverlapping)
            {
                options.LockKey = task.LockKey;
                options.LockUntil = QueueRuntime.Clock().AddHours(24);
            }
            object queued = Dispatcher.Dispatch(interpreter, task.Run.Module, new[] { job }, options);
            if (queued == null && driver != null) return (TaskOutcome.Skipped, "- its last job hasn't finished");
            string where = queued is Dictionary<string, object> map ? $"-> {Values.ToStr(map["connection"])}/{Values.ToStr(map["queue"])}" : null;
            return (TaskOutcome.Dispatched, where);
        }

        private (TaskOutcome, string) CallFunction(Interpreter interpreter, ScheduledTask task)
        {
            IQueueDriver driver = task.WithoutOverlapping ? QueueContext.For(interpreter, task.Run.Module).Driver(task.Connection) : null;
            if (driver == null) return Locally(task, () => interpreter.Call(task.Function, Array.Empty<object>(), null, task.Run.Scope, task.Run.Module), null);

            if (!driver.Lock(task.LockKey, QueueRuntime.Clock().AddHours(24), QueueRuntime.Clock())) return (TaskOutcome.Skipped, "- its last run hasn't finished");
            try
            {
                interpreter.Call(task.Function, Array.Empty<object>(), null, task.Run.Scope, task.Run.Module);
                return (TaskOutcome.Ran, null);
            }
            finally
            {
                driver.Unlock(task.LockKey);
            }
        }

        /// <summary>Runs a task's work in this process, holding an in-process lock for without_overlapping.</summary>
        private (TaskOutcome, string) Locally(ScheduledTask task, Func<object> work, string note)
        {
            string key = context.AppName + "/" + task.LockKey;
            if (task.WithoutOverlapping && !LocalLocks.TryAdd(key, true)) return (TaskOutcome.Skipped, "- its last run hasn't finished");
            try
            {
                work();
                return (TaskOutcome.Ran, note != null ? "- " + note : null);
            }
            finally
            {
                if (task.WithoutOverlapping) LocalLocks.TryRemove(key, out _);
            }
        }

        /// <summary>
        /// Runs the due tasks at the start of every minute until <paramref name="stop"/>. Each minute's run is its own
        /// background task, so a slow task never delays the next minute; without_overlapping keeps one from piling up.
        /// </summary>
        public void Work(CancellationToken stop, Func<DateTime> clock = null)
        {
            clock ??= () => DateTime.Now;
            var running = new List<Task>();
            DateTime last = Minute(clock()).AddMinutes(-1);
            while (!stop.IsCancellationRequested)
            {
                DateTime now = clock();
                DateTime minute = Minute(now);
                if (minute > last)
                {
                    last = minute;
                    running.RemoveAll(t => t.IsCompleted);
                    running.Add(Task.Run(() =>
                    {
                        try
                        {
                            RunDue(now);
                        }
                        catch (Exception ex)
                        {
                            // A schedule file with a mistake: say so each minute until it is fixed, and keep going.
                            ErrorReport.Write(output, ex);
                        }
                    }));
                }
                try
                {
                    Task.Delay(TimeSpan.FromSeconds(Math.Clamp(60 - now.Second - now.Millisecond / 1000.0, 0.05, 1)), stop).Wait(stop);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            Task.WaitAll(running.ToArray(), TimeSpan.FromSeconds(30));
        }

        /// <summary>The rows of kscript schedule list: name, when, what, next run.</summary>
        public List<IReadOnlyList<string>> Rows(DateTime now)
        {
            var (tasks, _) = Load();
            return tasks.Select(t => (IReadOnlyList<string>)new[]
            {
                t.Name,
                t.When,
                (t.IsJob ? "job " + t.Run.Raw("job").Trim() : "run " + t.Run.Raw("run").Trim()) + (t.WithoutOverlapping ? ", without overlapping" : string.Empty),
                t.Next(now).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            }).ToList();
        }
    }
}

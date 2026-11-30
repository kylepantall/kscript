using KScript.Output;
using KScript.Projects;
using KScript.Runtime;

namespace KScript.Queueing
{
    /// <summary>
    /// <c>kscript schedule run|work|list</c>: runs the tasks of the project's schedule file (schedule.kscript) that are
    /// due, keeps running them every minute, or lists them with their next run.
    /// </summary>
    public static class ScheduleCommand
    {
        public static string Usage => CliReference.Usage("schedule");

        public static int Run(string[] args, TextWriter output, TextWriter error, CancellationToken stop, string workingDirectory = null, string environment = null, Func<KScriptHost> host = null)
        {
            CliArgs given = CliReference.Parse("schedule", args);
            string Value(string name) => given.Value(name) is string v && v != "true" ? v : null;
            if (given.Has("help"))
            {
                output.WriteLine(Usage);
                output.WriteLine("run: runs the tasks due this minute (or one --task now). work: runs them at the start of every minute until Ctrl+C. list: shows each task and its next run.");
                return 0;
            }
            string problem = CliReference.OptionProblem("schedule", given) ?? given.Positional.Skip(1).Select(p => CliReference.UnknownOption("schedule", p)).FirstOrDefault();
            if (problem != null) return Fail(error, problem);
            string action = given.Positional.FirstOrDefault();
            string project = Value("project"), file = Value("file"), only = Value("task");
            if (given.Has("project") && project == null) return Fail(error, "--project needs a folder");
            if (given.Has("file") && file == null) return Fail(error, "--file needs a schedule file, e.g. --file schedule.kscript");
            if (given.Has("task") && only == null) return Fail(error, "--task needs a task's name, from kscript schedule list");
            if (action is not ("run" or "work" or "list"))
                return Fail(error, (action == null ? "Say what to do." : $"'{action}' isn't a schedule command.") + " " + Usage);
            if (only != null && action != "run") return Fail(error, "--task only goes with kscript schedule run.");

            string directory = Path.GetFullPath(project ?? workingDirectory ?? WorkingFolder.Current);
            Scheduler scheduler = For(directory, file, environment, output, error, host);
            if (scheduler == null) return ExitCodes.Usage;
            var cli = new CliOutput(output);
            try
            {
                switch (action)
                {
                    case "list":
                        List<IReadOnlyList<string>> rows = scheduler.Rows(DateTime.Now);
                        if (rows.Count == 0)
                        {
                            cli.Info($"{Path.GetFileName(scheduler.File)} has no tasks yet. Add one: Task(every: 5m, job: PruneSessions()).");
                            return 0;
                        }
                        cli.Table(new[] { "Task", "When", "Does", "Next run" }, rows);
                        return 0;
                    case "run":
                        return scheduler.RunDue(DateTime.Now, only) > 0 ? 1 : 0;
                    default:
                        cli.NewLine();
                        cli.Info($"Running the tasks of {Path.GetRelativePath(directory, scheduler.File)} at the start of every minute.\nCtrl+C stops it after the running tasks finish.");
                        cli.NewLine();
                        scheduler.Work(stop);
                        return 0;
                }
            }
            catch (KScriptException ex)
            {
                ErrorReport.Write(error, ex);
                return 1;
            }
        }

        /// <summary>The scheduler of a project folder, or null (with the reason written to error) when it has no schedule file.</summary>
        internal static Scheduler For(string directory, string file, string environment, TextWriter output, TextWriter error, Func<KScriptHost> host = null)
        {
            ProjectConfig config;
            try
            {
                config = ProjectConfig.FindAndLoad(directory);
            }
            catch (ProjectConfigException ex)
            {
                ErrorReport.Write(error, ex);
                return null;
            }
            string root = config?.FilePath != null ? Path.GetDirectoryName(config.FilePath) : directory;
            string path = file != null ? Path.GetFullPath(Path.Combine(directory, file)) : Scheduler.Find(root);
            if (path == null || !File.Exists(path))
            {
                Fail(error, file != null
                    ? $"There's no schedule file at {file}."
                    : $"There's no schedule file in {root}. Make one with kscript make schedule, or write schedule.kscript: Schedule {{ Task(every: 5m, job: PruneSessions()) }}.");
                return null;
            }
            environment ??= config?.ConfigOptions(null).Environment ?? System.Environment.GetEnvironmentVariable("KSCRIPT_ENV");
            return new Scheduler(new QueueContext(config, root, environment), path, output, host);
        }

        /// <summary>
        /// kscript serve --with-scheduler: the scheduler next to the server, on its own thread, until <paramref name="stop"/>.
        /// Quietly does nothing when the project has no schedule file.
        /// </summary>
        public static void RunBeside(string directory, string environment, TextWriter output, TextWriter error, CancellationToken stop)
        {
            Scheduler scheduler = For(directory, null, environment, output, error);
            scheduler?.Work(stop);
        }

        private static int Fail(TextWriter error, string message) => CliFail.Usage(error, message);
    }
}

using System.Collections.Concurrent;

using KScript.Runtime;

namespace KScript.Queueing
{
    /// <summary>
    /// Jobs a package does itself, rather than a <c>job</c> a script declares: KScript.Mail's queued sends. A package
    /// registers the work under a name; a queued one names the package where a script job names its file
    /// (<c>package:KScript.Mail</c>), so the worker loads the package and runs the work with the job's fields.
    /// </summary>
    public static class PackageJobs
    {
        /// <summary>What a queued package job keeps in place of its file.</summary>
        public const string FilePrefix = "package:";

        private static readonly ConcurrentDictionary<string, Action<Interpreter, Dictionary<string, object>>> Handlers =
            new ConcurrentDictionary<string, Action<Interpreter, Dictionary<string, object>>>(StringComparer.Ordinal);

        /// <summary>Registers the work a package's job does, given a fresh interpreter and the job's fields.</summary>
        public static void Register(string package, string job, Action<Interpreter, Dictionary<string, object>> work) =>
            Handlers[package + "/" + job] = work;

        /// <summary>True for a queued job a package does, rather than one declared in a file.</summary>
        public static bool IsPackageJob(QueuedJob job) => job.File != null && job.File.StartsWith(FilePrefix, StringComparison.Ordinal);

        /// <summary>
        /// Queues a package's job on the project's default connection, and returns what was queued (as a dispatch
        /// does), or null when the connection is sync and the work was done now.
        /// </summary>
        public static Dictionary<string, object> Dispatch(Interpreter interpreter, Module module, string package, string job, Dictionary<string, object> fields, string queue = null, int tries = 3)
        {
            QueueContext context = QueueContext.For(interpreter, module);
            IQueueDriver driver = context.Driver(null);
            if (driver == null)
            {
                Find(package, job)(interpreter, fields);
                return null;
            }
            DateTime now = QueueRuntime.Clock();
            var queued = new QueuedJob
            {
                Id = QueuedJob.NewId(),
                Job = job,
                File = FilePrefix + package,
                Queue = string.IsNullOrWhiteSpace(queue) ? "default" : queue.Trim(),
                Connection = driver.Name,
                Fields = Values.ParseJson(Values.ToJson(fields)) as Dictionary<string, object> ?? new Dictionary<string, object>(StringComparer.Ordinal),
                Tries = tries,
                DispatchedAt = now,
                AvailableAt = now,
            };
            driver.Push(queued);
            return Dispatcher.Describe(queued);
        }

        /// <summary>Runs a queued package job in the worker's interpreter: loads the package, then does its work.</summary>
        internal static void Run(Interpreter interpreter, QueuedJob job)
        {
            string package = job.File.Substring(FilePrefix.Length);
            if (!Handlers.ContainsKey(package + "/" + job.Job))
            {
                // A package registers its jobs when it is loaded.
                KScriptPackage loaded = interpreter.Packages.Get(package)
                    ?? throw new KScriptException($"{job.Job} needs {package}, which isn't installed.", ErrorTypes.Import);
                _ = loaded.Commands;
            }
            Find(package, job.Job)(interpreter, job.Fields);
        }

        private static Action<Interpreter, Dictionary<string, object>> Find(string package, string job) =>
            Handlers.TryGetValue(package + "/" + job, out var work) ? work
                : throw new KScriptException($"{package} has no job called {job}.", ErrorTypes.Name);
    }
}

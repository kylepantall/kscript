using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KScript.Projects
{
    /// <summary>
    /// A KScript project's settings, read from <c>kscript.json</c> in the project folder. <c>kscript serve</c>,
    /// <c>kscript check</c>, <c>kscript make</c> and the language server look for it in the folder they work on and
    /// its parents, so commands run from a subfolder still find it. Comments and trailing commas are allowed.
    /// <code>
    /// {
    ///   "name": "my-site",
    ///   "standard": "kscript:recommended",
    ///   "serve": { "root": ".", "port": 8080, "host": "localhost" },
    ///   "app": { "main": "app.kscript", "name": "My App", "icon": "icon.icns" },
    ///   "lint": {
    ///     "exclude": ["_templates", "drafts/**"],
    ///     "rules": { "KS3003": "off", "KS4*": "error" },
    ///     "warnings_as_errors": false
    ///   }
    /// }
    /// </code>
    /// </summary>
    /// <summary>
    /// The queue section of kscript.json (KScript.Queue): which connection jobs go to by default, the connections,
    /// the order a worker checks its queues in, how long failed jobs are kept, and the worker's defaults.
    /// <code>
    /// "queue": {
    ///   "default": "file",
    ///   "connections": { "file": { "driver": "file" }, "fast": { "driver": "memory" } },
    ///   "queues": ["high", "default", "low"],
    ///   "failed": { "keep": "7d" },
    ///   "worker": { "concurrency": 2, "sleep": "1s" },
    ///   "env": { "test": { "default": "sync" } }
    /// }
    /// </code>
    /// </summary>
    public sealed class QueueSettings
    {
        /// <summary>One connection: a driver and its options.</summary>
        public sealed class Connection
        {
            public string Name { get; set; }

            /// <summary>sync, memory, file or database (redis comes later).</summary>
            public string Driver { get; set; }

            /// <summary>For the file driver: the folder, relative to the project. Default: the app's data folder.</summary>
            public string Path { get; set; }

            /// <summary>For the database driver: the database connection's name (database.connections). Default: the default database.</summary>
            public string Database { get; set; }

            /// <summary>For the redis driver: the environment variable holding the URL.</summary>
            public string UrlEnv { get; set; }

            /// <summary>For the database driver: the table jobs wait in ("tables": { "jobs": ... }).</summary>
            public string JobsTable { get; set; } = DefaultJobsTable;

            /// <summary>For the database driver: the table failed jobs are kept in.</summary>
            public string FailedTable { get; set; } = DefaultFailedTable;

            /// <summary>For the database driver: the table unique jobs' locks are kept in.</summary>
            public string LocksTable { get; set; } = DefaultLocksTable;

            /// <summary>For the database driver: the table batches of jobs (@batch) keep their progress in.</summary>
            public string BatchesTable { get; set; } = DefaultBatchesTable;

            /// <summary>
            /// For the database driver: false when the project's migrations make the tables (kscript publish queue),
            /// so the driver doesn't make them the first time it is used.
            /// </summary>
            public bool AutoCreate { get; set; } = true;
        }

        public const string DefaultJobsTable = "kscript_jobs", DefaultFailedTable = "kscript_failed_jobs", DefaultLocksTable = "kscript_job_locks", DefaultBatchesTable = "kscript_job_batches";

        public static readonly string[] Drivers = { "sync", "memory", "file", "database" };

        /// <summary>The connection jobs use unless they name one.</summary>
        public string Default { get; set; } = "file";

        /// <summary>The default connection per environment: "env": { "test": { "default": "sync" } }.</summary>
        public Dictionary<string, string> DefaultByEnvironment { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The connections by name. sync, memory, file and database always exist with their own driver.</summary>
        public Dictionary<string, Connection> Connections { get; } = new Dictionary<string, Connection>(StringComparer.OrdinalIgnoreCase)
        {
            ["sync"] = new Connection { Name = "sync", Driver = "sync" },
            ["memory"] = new Connection { Name = "memory", Driver = "memory" },
            ["file"] = new Connection { Name = "file", Driver = "file" },
            ["database"] = new Connection { Name = "database", Driver = "database" },
        };

        /// <summary>
        /// The queues a worker checks, first to last, when it isn't given --queue. Unless queue.queues lists them
        /// (<see cref="QueuesListed"/>), a worker checks these and then every other queue that has jobs.
        /// </summary>
        public List<string> Queues { get; set; } = new List<string> { "default" };

        /// <summary>True when kscript.json lists queue.queues, so a worker checks only those.</summary>
        public bool QueuesListed { get; set; }

        /// <summary>How long failed jobs are kept, in seconds (7 days).</summary>
        public double FailedKeep { get; set; } = 7 * 86400;

        /// <summary>How many jobs a worker runs at once.</summary>
        public int WorkerConcurrency { get; set; } = 1;

        /// <summary>How long a worker waits, in seconds, when every queue is empty.</summary>
        public double WorkerSleep { get; set; } = 1;

        /// <summary>The default connection in an environment (KSCRIPT_ENV or --env), else <see cref="Default"/>.</summary>
        public string DefaultFor(string environment) =>
            environment != null && DefaultByEnvironment.TryGetValue(environment, out string name) ? name : Default;
    }
}

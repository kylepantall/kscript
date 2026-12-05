using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using KScript.Projects;
using KScript.Runtime;

namespace KScript
{
    class Program
    {
        internal static void ReportUnhandled(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception ex) ErrorReport.Write(Console.Error, ex);
        }

        static int Main(string[] args)
        {
            WorkingFolder.Remember();
            // An error on a thread of its own (a timer, a background task) ends the process: say why the KScript way.
            AppDomain.CurrentDomain.UnhandledException += ReportUnhandled;
            // A program built by kscript compile runs its own script and nothing else. This check comes first, and
            // Run is never reached, because a compiled program leaves out the assemblies Run uses (the command line,
            // the language server and the packages the script doesn't import).
            var commandLine = new CommandLine();
            if (CompiledApp.IsCompiled) return commandLine.RunCompiledSafely(CompiledApp.FindManifest(), args);
            // A project's kscript.json, KSCRIPT_USE or kscript version use can ask for another version of KScript:
            // that version's kscript runs the command instead.
            if (SwitchVersion(args) is int switched) return switched;
            InstallStrictChecker();
            return commandLine.Run(args);
        }

        /// <summary>
        /// Strict scripts are held to the editor's type checks before they run. Its own method, so a compiled program
        /// never loads KScript.Language.
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void InstallStrictChecker() => KScript.Language.Analysis.StrictChecker.Install();

        /// <summary>
        /// Runs the command with another version of KScript when one is asked for. Its own method, so a compiled program,
        /// which leaves KScript.Cli out and returns before this, never loads it when Main is compiled.
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static int? SwitchVersion(string[] args) => KScript.Updates.VersionSwitch.Run(args, Console.Error);
    }

    /// <summary>The kscript command: runs scripts and dispatches check, fmt, lsp, test, css, serve, docs, app, update, ide and make.</summary>
    internal sealed class CommandLine
    {
        private readonly TextWriter output, error;

        // Read Console.Out and Console.Error when they're used, not when this is made: setting Console.OutputEncoding
        // (Run does) replaces both writers, and colour is only on for the real console writer (CliStyle.Supports).
        public TextWriter Out { get => output ?? Console.Out; init => output = value; }
        public TextWriter Error { get => error ?? Console.Error; init => error = value; }

        /// <summary>Where kscript --debug reads its commands.</summary>
        public TextReader In { get => input ?? Console.In; init => input = value; }
        private readonly TextReader input;

        /// <summary>Where kscript lsp reads and writes the protocol.</summary>
        public Func<Stream> StandardInput { get; init; } = Console.OpenStandardInput;
        public Func<Stream> StandardOutput { get; init; } = Console.OpenStandardOutput;

        /// <summary>Stops kscript serve and running scripts, as Ctrl+C does.</summary>
        public System.Threading.CancellationToken Cancellation { get; init; }

        /// <summary>Shows why a packaged app's script failed, in a window.</summary>
        /// A lambda, not a method group, so KScript.UI only loads when an error is shown (compiled terminal programs leave it out).
        public Action<string, string> ShowError { get; init; } = (title, message) => KScript.UI.DesktopHost.ShowError(title, message);

        /// <summary>The first Ctrl+C stops the work cleanly (finally blocks run); a second one ends the process.</summary>
        internal static bool StopOnFirstCtrlC(System.Threading.CancellationTokenSource cancel)
        {
            if (cancel.IsCancellationRequested) return false;
            cancel.Cancel();
            return true;
        }

        void PrintUsage(TextWriter output) => CliReference.PrintUsage(output, KScript.Updates.SelfUpdater.CurrentVersion);

        /// <summary>
        /// While kscript serve runs, keeps what the project makes from its code (the agent docs and the other
        /// <see cref="KScript.Language.Outputs.ProjectOutputs"/>) up to date as files change. Does nothing when the
        /// project has none turned on. Its own method, so compiled sites (which leave KScript.Language out) never load it.
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        internal void WatchOutputs(string root, System.Threading.CancellationToken stop)
        {
            if (!Directory.Exists(root) || KScript.Language.Outputs.ProjectOutputs.Enabled(root).Count == 0) return;
            var watcher = new KScript.Language.Outputs.ProjectWatcher(root, null, line => Out.WriteLine($"Watch: {line}"));
            _ = watcher.RunAsync(stop);
        }

        /// <summary>The whole command line, for handing it over to the JIT runtime. Null in a compiled program.</summary>
        string[] handoverArgs;

        /// <summary>--jit (true) or --no-jit (false), else null.</summary>
        bool? JitFlag;

        /// <summary>
        /// Runs the whole command on the JIT runtime when this kscript has no JIT compiler and the command should (see
        /// <see cref="KScript.Updates.JitHandover"/>): its exit code, or null to run it here. Its own method, so a
        /// compiled program, which leaves KScript.Cli out and never calls it, never loads it.
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        int? HandOver(bool serve, string folder) =>
            KScript.Updates.JitHandover.Run(serve ? KScript.Updates.JitWork.Serve : KScript.Updates.JitWork.Script, JitFlag, folder, handoverArgs, Error);

        /// <summary>
        /// kscript serve [folder] [--port N] [--host H] [--with-docs]: serves KScript pages from a folder. In a project, the
        /// nearest kscript.json gives the defaults (serve.root, serve.port, serve.host, serve.docs); options on the
        /// command line win. --with-docs also serves the docs, with a page about the project, on localhost; compiled
        /// sites (<paramref name="allowDocs"/> false) and the production environment never do.
        /// </summary>
        int Serve(string[] args, bool allowDocs = true, bool watch = true)
        {
            string folder = null;
            int? port = null;
            string host = null;
            bool? withDocs = null;
            int? docsPort = null;
            bool withWorker = false;
            bool withScheduler = false;
            bool? withDocker = null;
            bool migrate = watch && Environment.GetEnvironmentVariable(DockerServe.MigrateSetting) == "1";
            bool liveReload = Environment.GetEnvironmentVariable(DockerServe.ReloadSetting) != "0";

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--port":
                    case "-p":
                        if (i + 1 >= args.Length || !int.TryParse(args[++i], out int p))
                        {
                            Error.WriteLine("--port needs a number, e.g. --port 8080");
                            return ExitCodes.Usage;
                        }
                        port = p;
                        break;
                    case "--host":
                        if (i + 1 >= args.Length)
                        {
                            Error.WriteLine("--host needs a value, e.g. --host 0.0.0.0");
                            return ExitCodes.Usage;
                        }
                        host = args[++i];
                        break;
                    case "--with-docs":
                        withDocs = true;
                        break;
                    case "--no-docs":
                        withDocs = false;
                        break;
                    case "--with-worker":
                        withWorker = true;
                        break;
                    case "--with-scheduler":
                        withScheduler = true;
                        break;
                    case "--no-reload":
                        liveReload = false;
                        break;
                    case "--migrate":
                        if (!watch)
                        {
                            Error.WriteLine("Apply migrations with kscript db migrate before starting a compiled site.");
                            return ExitCodes.Usage;
                        }
                        migrate = true;
                        break;
                    case "--docker":
                    case "--no-docker":
                        withDocker = args[i] == "--docker";
                        break;
                    case "--docs-port":
                        if (i + 1 >= args.Length || !int.TryParse(args[++i], out int dp) || dp < 1 || dp > 65535)
                        {
                            Error.WriteLine("--docs-port needs a number, e.g. --docs-port 4180");
                            return ExitCodes.Usage;
                        }
                        docsPort = dp;
                        withDocs ??= true;
                        break;
                    default:
                        if (args[i].StartsWith("-", StringComparison.Ordinal) && args[i].Length > 1)
                        {
                            Error.WriteLine(CliReference.UnknownOption("serve", args[i]));
                            return ExitCodes.Usage;
                        }
                        folder = args[i];
                        break;
                }
            }

            KScript.Projects.ProjectConfig project;
            try
            {
                project = KScript.Projects.ProjectConfig.FindAndLoad(folder ?? ".");
            }
            catch (KScript.Projects.ProjectConfigException ex)
            {
                ErrorReport.Write(Error, ex);
                return ExitCodes.Usage;
            }

            // A setting that is wrong in a way that matters (an unknown time zone, cookies for every site) stops the
            // server, as it fails kscript check, instead of serving with it.
            if (project != null && project.Errors.Count > 0)
            {
                foreach (string warning in project.Warnings) Error.WriteLine($"{project.FilePath}: {warning}");
                foreach (string problem in project.Errors) Error.WriteLine($"{project.FilePath}: {problem}");
                return ExitCodes.Usage;
            }

            string root = project?.Directory ?? Path.GetFullPath(folder ?? ".");
            string environment = project?.ConfigOptions(EnvironmentName).Environment ?? EnvironmentName ?? Environment.GetEnvironmentVariable("KSCRIPT_ENV");
            bool inDocker = DockerServe.IsContainer(Environment.GetEnvironmentVariable(DockerServe.ContainerMarker));
            bool subfolder = folder != null && project != null && !Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).Equals(
                root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            bool localOptions = port.HasValue || host != null || withDocs.HasValue || docsPort.HasValue || withWorker || withScheduler;
            var dockerSettings = project?.Serve.Docker ?? new DockerServeSettings();
            bool docker = watch && !inDocker && DockerServe.ShouldLaunch(root, dockerSettings, withDocker, environment, !subfolder && !localOptions);

            // The release kscript has no JIT compiler, so it hands the server to the JIT runtime, which says the rest.
            if (watch && !docker && handoverArgs != null && HandOver(serve: true, root) is int handedOver) return handedOver;

            if (project != null)
                foreach (string warning in project.Warnings) Error.WriteLine($"{project.FilePath}: {warning}");
            if (inDocker && DockerServe.StorageWarning(Environment.GetEnvironmentVariable) is string storageWarning) Error.WriteLine(storageWarning);
            if (docker)
            {
                if (subfolder)
                {
                    Error.WriteLine("Use the project folder with --docker. Set serve.root for the site served inside Docker.");
                    return ExitCodes.Usage;
                }
                if (localOptions)
                {
                    Error.WriteLine("Set Docker ports and the service command in Compose, or use --no-docker with local server options.");
                    return ExitCodes.Usage;
                }
                using var dockerStop = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
                ConsoleCancelEventHandler interrupt = (_, e) => e.Cancel = StopOnFirstCtrlC(dockerStop);
                Console.CancelKeyPress += interrupt;
                try
                {
                    return DockerServe.Run(root, dockerSettings, Error, dockerStop.Token, liveReload, environment);
                }
                finally
                {
                    Console.CancelKeyPress -= interrupt;
                }
            }

            if (project != null)
            {
                // `kscript serve` (or `kscript serve <project folder>`) serves the project's site root. A folder
                // inside the project is served as given, with the project's port and host.
                string given = folder == null ? null : Path.GetFullPath(folder);
                if (given == null || string.Equals(given.TrimEnd(Path.DirectorySeparatorChar), project.Directory, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
                    folder = project.SiteRoot;
                port ??= project.Serve.Port;
                host ??= project.Serve.Host;
                docsPort ??= project.Serve.DocsPort;
                withDocs ??= project.Serve.Docs;
            }

            // Checked here, for --port/--host and kscript.json alike, so a wrong value is explained before anything starts.
            // (--port 0 is allowed: the system picks a free port.)
            if (port is int wrongPort && (wrongPort < 0 || wrongPort > 65535))
            {
                Error.WriteLine($"{wrongPort} isn't a port. Use a number from 1 to 65535, e.g. --port 8080");
                return ExitCodes.Usage;
            }
            if (host != null && host != "localhost" && host != "*" && !System.Net.IPAddress.TryParse(host, out _))
            {
                Error.WriteLine($"'{host}' isn't an address this computer can listen on. Use localhost, an IP address such as 127.0.0.1, or 0.0.0.0 for every network, e.g. --host 0.0.0.0");
                return ExitCodes.Usage;
            }

            foreach (string warning in ServeWarnings.For(host, environment, inDocker, Environment.GetEnvironmentVariable)) Error.WriteLine(warning);

            if (migrate)
            {
                int code = RunStartupMigrations(root, environment);
                if (code != ExitCodes.Ok) return code;
            }

            // The docs (which run examples) are for working on the site: never for a compiled program or in production.
            bool production = string.Equals(environment, "production", StringComparison.OrdinalIgnoreCase);
            System.Threading.Tasks.Task docs = System.Threading.Tasks.Task.CompletedTask;
            using var stopDocs = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            if (withDocs == true)
            {
                if (!allowDocs)
                    withDocs = false;
                else if (production)
                    Error.WriteLine("Docs: not served in the production environment.");
                else if (Directory.Exists(folder ?? "."))
                    docs = ServeDocs(folder ?? ".", project, docsPort, port ?? 8080, stopDocs.Token);
            }

            // A worker in the server's process runs the jobs routes dispatch, even on the memory connection.
            System.Threading.Tasks.Task worker = System.Threading.Tasks.Task.CompletedTask;
            using var stopWorker = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            if (withWorker && allowDocs)
                worker = StartWorker(project?.Directory ?? Path.GetFullPath(folder ?? "."), stopWorker.Token);

            // The scheduler runs the schedule file's due tasks at the start of every minute while the server runs.
            System.Threading.Tasks.Task scheduler = System.Threading.Tasks.Task.CompletedTask;
            if (withScheduler && allowDocs)
                scheduler = StartScheduler(project?.Directory ?? Path.GetFullPath(folder ?? "."), stopWorker.Token);

            using var watching = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            try
            {
                if (watch && !inDocker) WatchOutputs(root, watching.Token);
                return KScript.Http.HttpServer.RunAsync(folder ?? ".", project, port ?? 8080, host ?? "localhost", Out, Cancellation,
                    liveReload: watch && liveReload && !production, production: production).GetAwaiter().GetResult();
            }
            catch (DirectoryNotFoundException ex)
            {
                ErrorReport.Write(Error, ex);
                return ExitCodes.Usage;
            }
            catch (FileNotFoundException ex)
            {
                ErrorReport.Write(Error, ex);
                return ExitCodes.Usage;
            }
            catch (IOException ex)
            {
                ErrorReport.Write(Error, "Could not start the server.", ex);
                return 1;
            }
            finally
            {
                stopDocs.Cancel();
                docs.GetAwaiter().GetResult();
                stopWorker.Cancel();
                worker.GetAwaiter().GetResult();
                scheduler.GetAwaiter().GetResult();
                watching.Cancel();
            }
        }

        /// <summary>The worker for kscript serve --with-worker, on its own thread until the server stops.</summary>
        System.Threading.Tasks.Task StartWorker(string directory, System.Threading.CancellationToken stop) =>
            System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                int code = KScript.Queueing.QueueCommand.RunWorker(Array.Empty<string>(), Out, Error, stop, directory, EnvironmentName);
                if (code != 0) Error.WriteLine("Worker: stopped.");
            }, System.Threading.Tasks.TaskCreationOptions.LongRunning);

        /// <summary>The scheduler for kscript serve --with-scheduler, on its own thread until the server stops.</summary>
        System.Threading.Tasks.Task StartScheduler(string directory, System.Threading.CancellationToken stop) =>
            System.Threading.Tasks.Task.Factory.StartNew(
                () => KScript.Queueing.ScheduleCommand.RunBeside(directory, EnvironmentName, Out, Error, stop),
                System.Threading.Tasks.TaskCreationOptions.LongRunning);

        /// <summary>
        /// Starts the docs for kscript serve --with-docs. A method of its own, so serving a compiled site (whose program
        /// leaves KScript.Docs out) never loads that assembly.
        /// </summary>
        // Compiled sites do not bundle KScript.Cli. The server can run without resolving it.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        int RunStartupMigrations(string root, string environment) =>
            KScript.Databases.DbCommand.Run(new[] { "migrate", "--force" }, Out, Error,
                workingDirectory: root, environment: environment, startup: true);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        System.Threading.Tasks.Task ServeDocs(string folder, KScript.Projects.ProjectConfig project, int? docsPort, int sitePort, System.Threading.CancellationToken stop) =>
            KScript.Docs.DocsCommand.ServeProjectAsync(folder, project, docsPort, sitePort, Out, Error, stop);

        /// <summary>The environment from --env, also set as KSCRIPT_ENV so pages and child scripts see it.</summary>
        string EnvironmentName;

        /// <summary>The options every command takes, read from the command line in one pass.</summary>
        /// <param name="Breaks">--break values, for kscript --debug: lines of the script, or file:line.</param>
        /// <param name="Timings">--timings: time the command and show where the time went.</param>
        /// <param name="TimingsFile">--timings file.json: also save the timings to this file.</param>
        /// <param name="Jit">--jit (true) or --no-jit (false), for kscript serve and scripts; null when neither is given.</param>
        internal sealed record GlobalOptions(string[] Rest, bool StackTrace, bool? Ansi, string Environment, bool Debug = false, IReadOnlyList<string> Breaks = null, bool Timings = false, string TimingsFile = null, bool? Jit = null);

        /// <summary>
        /// Takes --env name, --ansi, --no-ansi, --stack-trace, --timings [file.json], --debug, --break line, --jit and --no-jit out of the arguments. After one
        /// of kscript's own commands they are read anywhere; for a script (kscript app.kscript, or kscript run
        /// app.kscript) only before the script, because what follows it is the script's own arguments. --debug and
        /// --break run a script in the debugger, so they go with a script only.
        /// </summary>
        internal static GlobalOptions TakeGlobalOptions(string[] args)
        {
            var rest = new List<string>(args.Length);
            var breaks = new List<string>();
            bool stackTrace = false, debug = false, timings = false;
            string timingsFile = null;
            bool? ansi = null, jit = null;
            string environment = null;
            string ownCommand = null;
            bool open = true, command = false, run = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (open)
                {
                    if (a == "--stack-trace") { stackTrace = true; continue; }
                    if (a == "--debug") { debug = true; continue; }
                    if (a == "--timings" || a.StartsWith("--timings=", StringComparison.Ordinal))
                    {
                        // The file is optional: the next word is it only when it is a .json file (a script never is).
                        string value = a != "--timings" ? a.Substring(10)
                            : i + 1 < args.Length && args[i + 1].EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? args[++i] : null;
                        if (value != null && KScript.Runtime.Timing.TimingReport.FormatOf(value, out string problem) == null) throw new ArgumentException(problem);
                        timings = true;
                        timingsFile = value;
                        continue;
                    }
                    if (a == "--break" || a.StartsWith("--break=", StringComparison.Ordinal))
                    {
                        string value = a == "--break" ? (i + 1 < args.Length ? args[++i] : null) : a.Substring(8);
                        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("--break needs a line, e.g. --break 12, or file:line, e.g. --break lib/cart.kscript:4");
                        breaks.Add(value);
                        debug = true;
                        continue;
                    }
                    if (a == "--ansi" || a == "--no-ansi") { ansi = a == "--ansi"; continue; }
                    if (a == "--jit" || a == "--no-jit") { jit = a == "--jit"; continue; }
                    if (a == "--env" || a.StartsWith("--env=", StringComparison.Ordinal))
                    {
                        string value = a == "--env" ? (i + 1 < args.Length ? args[++i] : null) : a.Substring(6);
                        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("--env needs a name, e.g. --env staging");
                        environment = value;
                        continue;
                    }
                    if (!a.StartsWith("-", StringComparison.Ordinal))
                    {
                        if (run) open = false;
                        else if (!command)
                        {
                            command = true;
                            if (a == "run") run = true;
                            else if (a != "help" && a != "lsp" && a != "debug" && a != "mcp" && CliReference.Find(a) == null && !a.StartsWith("make:", StringComparison.Ordinal)) open = false;
                            else ownCommand = a;
                        }
                    }
                }
                rest.Add(a);
            }
            if (debug && ownCommand != null)
            {
                // --debug used to show the .NET stack trace behind an error; it now runs a script in the debugger.
                throw new ArgumentException($"--debug runs a script in the debugger, so it goes with kscript run or a script, not kscript {ownCommand}. "
                    + "For the .NET stack trace behind an error, --debug was renamed to --stack-trace.");
            }
            if (jit != null && ownCommand != null && ownCommand != "serve")
                throw new ArgumentException($"--{(jit == true ? "" : "no-")}jit goes with kscript serve or a script, not kscript {ownCommand}.");
            return new GlobalOptions(rest.ToArray(), stackTrace, ansi, environment, debug, breaks, timings, timingsFile, jit);
        }

        /// <summary>kscript openapi [folder] [--output json|yaml] [--out file]: the OpenAPI document made from a site's routes.</summary>
        int OpenApi(string[] args)
        {
            string output = null, folder = null;
            bool? yaml = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (CliFlags.Retired("openapi", args[i]) is string renamed)
                {
                    Error.WriteLine(renamed);
                    return ExitCodes.Usage;
                }
                switch (args[i])
                {
                    case "--output":
                        if (i + 1 >= args.Length || args[i + 1] is not ("json" or "yaml"))
                        {
                            Error.WriteLine("--output needs json or yaml, e.g. --output yaml");
                            return ExitCodes.Usage;
                        }
                        yaml = args[++i] == "yaml";
                        break;
                    case "--out":
                    case "-o":
                        if (i + 1 >= args.Length)
                        {
                            Error.WriteLine("--out needs a file name.");
                            return ExitCodes.Usage;
                        }
                        output = args[++i];
                        break;
                    default:
                        if (args[i].StartsWith("-", StringComparison.Ordinal))
                        {
                            Error.WriteLine(CliReference.UnknownOption("openapi", args[i]));
                            return ExitCodes.Usage;
                        }
                        folder = args[i];
                        break;
                }
            }
            if (output != null && Path.GetDirectoryName(Path.GetFullPath(output)) is string outFolder && !Directory.Exists(outFolder))
            {
                Error.WriteLine($"Could not write {output}: there is no folder at '{outFolder}'.");
                return ExitCodes.Usage;
            }
            yaml ??= output != null && (output.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || output.EndsWith(".yml", StringComparison.OrdinalIgnoreCase));
            if (!TryFindSite(ref folder, out KScript.Projects.ProjectConfig project)) return ExitCodes.Usage;
            return KScript.Http.HttpServer.WriteOpenApi(folder ?? ".", project, yaml.Value, output, Out, Error);
        }

        /// <summary>The site folder for a command given an optional folder: the project's site root when it names the project.</summary>
        bool TryFindSite(ref string folder, out KScript.Projects.ProjectConfig project)
        {
            project = null;
            try
            {
                project = KScript.Projects.ProjectConfig.FindAndLoad(folder ?? ".");
            }
            catch (KScript.Projects.ProjectConfigException ex)
            {
                ErrorReport.Write(Error, ex);
                return false;
            }
            string given = folder == null ? null : Path.GetFullPath(folder);
            if (project != null && (given == null || string.Equals(given.TrimEnd(Path.DirectorySeparatorChar), project.Directory, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)))
                folder = project.SiteRoot;
            if (!Directory.Exists(folder ?? "."))
            {
                Error.WriteLine($"Site folder not found: {folder}");
                return false;
            }
            return true;
        }

        /// <summary>kscript routes [folder]: the route table of a site (the project's site root by default).</summary>
        int Routes(string[] args)
        {
            string folder = null;
            string format = "text";
            bool verbose = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] is "-v" or "--verbose") verbose = true;
                else if (args[i] == "--output" || args[i].StartsWith("--output=", StringComparison.Ordinal))
                    format = args[i] == "--output" ? (++i < args.Length ? args[i] : null) : args[i][9..];
                else if (!args[i].StartsWith("-", StringComparison.Ordinal)) folder ??= args[i];
                else
                {
                    Error.WriteLine(CliReference.UnknownOption("routes", args[i]));
                    return ExitCodes.Usage;
                }
            }
            if (format is not ("text" or "json"))
            {
                Error.WriteLine("kscript routes --output needs text or json.");
                return ExitCodes.Usage;
            }
            KScript.Projects.ProjectConfig project;
            try
            {
                project = KScript.Projects.ProjectConfig.FindAndLoad(folder ?? ".");
            }
            catch (KScript.Projects.ProjectConfigException ex)
            {
                ErrorReport.Write(Error, ex);
                return ExitCodes.Usage;
            }
            string given = folder == null ? null : Path.GetFullPath(folder);
            if (project != null && (given == null || string.Equals(given.TrimEnd(Path.DirectorySeparatorChar), project.Directory, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)))
                folder = project.SiteRoot;
            if (!Directory.Exists(folder ?? "."))
            {
                Error.WriteLine($"Site folder not found: {folder}");
                return ExitCodes.Usage;
            }
            return KScript.Http.HttpServer.ListRoutes(folder ?? ".", project, Out, Error, verbose, json: format == "json");
        }

        /// <summary>
        /// Adds the outputs that live outside KScript.Language (the project's docs) to ProjectOutputs. Its own method,
        /// so compiled programs, which never call <see cref="Run"/> and leave KScript.Docs out, never load it.
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        internal static void AddProjectOutputs() => KScript.Language.Outputs.ProjectOutputs.Add(new KScript.Docs.ProjectDocsOutput());

        /// <summary>
        /// Runs a kscript command. Whatever goes wrong is shown as a KScript error, never as a .NET exception:
        /// --stack-trace (anywhere before the script, or KSCRIPT_STACK_TRACE=1) adds the .NET details.
        /// </summary>
        public int Run(string[] args)
        {
            handoverArgs = args;
            // @check_script() in tests asks the same checker kscript check uses.
            KScript.Testing.ScriptChecks.Checker = KScript.LanguageServer.ProjectChecker.ProblemsAsValues;
            GlobalOptions options;
            try
            {
                options = TakeGlobalOptions(args);
            }
            catch (ArgumentException ex)
            {
                ErrorReport.Write(Error, ex);
                return ExitCodes.Usage;
            }
            if (options.StackTrace) ErrorReport.StackTrace = true;
            JitFlag = options.Jit;
            KScript.Runtime.Timing.TimingRecorder timings = options.Timings ? StartTimings() : null;
            try
            {
                return RunCommand(options);
            }
            catch (Exception ex)
            {
                Out.Flush();
                ErrorReport.Write(Error, ex);
                return ErrorReport.ToKScript(ex).Type == ErrorReport.InternalType ? ExitCodes.Internal : ExitCodes.Failed;
            }
            finally
            {
                if (timings != null) FinishTimings(timings, options.TimingsFile, args);
            }
        }

        /// <summary>
        /// kscript --timings: turns the recorder on for this command. Time is counted from when the process started, so
        /// the time .NET took to start kscript shows as the first phase.
        /// </summary>
        static KScript.Runtime.Timing.TimingRecorder StartTimings()
        {
            DateTime? started = null;
            try
            {
                started = System.Diagnostics.Process.GetCurrentProcess().StartTime;
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
            {
                // Some systems don't say when a process started: the timings then start now.
            }
            var recorder = new KScript.Runtime.Timing.TimingRecorder(started);
            KScript.Runtime.Timing.TimingReport.KScriptVersion = KScript.Updates.SelfUpdater.CurrentVersion;
            KScript.Runtime.Timing.Timings.Recorder = recorder;
            return recorder;
        }

        /// <summary>Turns the recorder off, saves the timings file (when one was named) and prints the summary on stderr.</summary>
        void FinishTimings(KScript.Runtime.Timing.TimingRecorder recorder, string file, string[] args)
        {
            KScript.Runtime.Timing.Timings.Recorder = null;
            Out.Flush();
            string saved = null;
            if (file != null)
            {
                string path = Path.GetFullPath(Path.Combine(WorkingFolder.Current, file));
                try
                {
                    KScript.Runtime.Timing.TimingReport.Write(path, recorder, args);
                    saved = file;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    new KScript.Output.CliOutput(Error).Error($"Could not save the timings to {file}: {ex.Message}");
                }
            }
            KScript.Runtime.Timing.TimingReport.WriteSummary(Error, recorder, saved);
        }

        int RunCommand(GlobalOptions options)
        {
            string[] args = options.Rest;
            DebugBreaks = options.Debug ? options.Breaks ?? Array.Empty<string>() : null;
            AddProjectOutputs();
            if (args.Length > 0 && args[0] == "lsp")
            {
                // stdout carries the protocol, so nothing else may write to it.
                return KScript.LanguageServer.KScriptLanguageServer.RunStdioAsync(StandardInput(), StandardOutput(), EditorDocs()).GetAwaiter().GetResult();
            }

            if (args.Length > 0 && args[0] == "debug")
            {
                // Like lsp: stdout carries the Debug Adapter Protocol, and the script's output goes to the editor in it.
                return KScript.Debugging.DebugAdapter.RunStdioAsync(StandardInput(), StandardOutput()).GetAwaiter().GetResult();
            }

            if (args.Length > 0 && args[0] == "mcp")
            {
                // Like lsp: on stdio, stdout carries the protocol.
                return RunMcp(args.Skip(1).ToArray());
            }

            Console.OutputEncoding = System.Text.Encoding.UTF8;
            KScript.Updates.SelfUpdater.CleanupPreviousBinary();

            // --ansi and --no-ansi force colours on or off for the whole run; --env staging picks the environment for
            // $config, and is also set as KSCRIPT_ENV so pages and child scripts see it.
            KScript.Output.CliStyle.Override = options.Ansi;
            if (options.Environment != null)
            {
                EnvironmentName = options.Environment;
                Environment.SetEnvironmentVariable("KSCRIPT_ENV", options.Environment);
            }

            if (args.Length > 0 && args[0] == "version")
            {
                return KScript.Updates.VersionCommand.Run(args.Skip(1).ToArray(), Out, Error);
            }

            if (args.Length > 0 && args[0] == "--version")
            {
                Out.WriteLine(KScript.Updates.SelfUpdater.CurrentVersion);
                return 0;
            }

            if (args.Length > 0 && (args[0] == "--help" || args[0] == "-h" || args[0] == "help" || args[0] == "-?" || args[0] == "/?"))
            {
                // kscript help serve shows one command, as artisan help does.
                if (args.Length > 1 && !args[1].StartsWith("-", StringComparison.Ordinal))
                {
                    if (CliReference.Find(args[1]) is CliCommand command)
                    {
                        CliReference.PrintCommand(Out, command);
                        return 0;
                    }
                    new KScript.Output.CliOutput(Error).Error($"There is no command '{args[1]}'. kscript --help lists them.");
                    return ExitCodes.Usage;
                }
                PrintUsage(Out);
                return 0;
            }

            // kscript serve --help: the command's help from CliReference. make and ide show their own, which list
            // their file types and editors.
            if (args.Length == 2 && (args[1] == "--help" || args[1] == "-h") && args[0] != "make" && args[0] != "ide"
                && CliReference.Find(args[0]) is CliCommand asked)
            {
                CliReference.PrintCommand(Out, asked);
                return 0;
            }

            if (args.Length > 0 && args[0] == "update")
            {
                return KScript.Updates.SelfUpdater.Run(args.Skip(1).ToArray(), Out, Error);
            }

            if (args.Length > 0 && args[0] == "ide")
            {
                return KScript.Ide.IdeCommand.Run(args.Skip(1).ToArray(), Out, Error);
            }

            if (args.Length > 0 && args[0] == "compile")
            {
                return KScript.Compile.CompileCommand.Run(args.Skip(1).ToArray(), Out, Error);
            }

            if (args.Length > 0 && args[0] == "check")
            {
                if (args.Contains("--print-config"))
                {
                    // --output takes a value (text or json), which is not the path.
                    string[] rest = args.Skip(1).Where((a, i) => i == 0 || args[i] != "--output").ToArray();
                    return KScript.LanguageServer.CheckCommand.PrintConfig(rest.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)), Out);
                }
                string format = "text";
                bool warningsAsErrors = false, fix = false, checkAll = false;
                var paths = new List<string>();
                for (int i = 1; i < args.Length; i++)
                {
                    string a = args[i];
                    if (CliFlags.Retired("check", a) is string renamed)
                    {
                        Error.WriteLine(renamed);
                        return ExitCodes.Usage;
                    }
                    if (a == "--warnings-as-errors") warningsAsErrors = true;
                    else if (a == "--fix") fix = true;
                    else if (a == "--all") checkAll = true;
                    else if (a == "--output" || a.StartsWith("--output=", StringComparison.Ordinal))
                    {
                        format = a == "--output" ? (i + 1 < args.Length ? args[++i] : null) : a.Substring(9);
                        if (format != "text" && format != "json")
                        {
                            Error.WriteLine(format == null ? "--output needs text or json, e.g. --output json" : $"Unknown --output '{format}'. Use text or json.");
                            return ExitCodes.Usage;
                        }
                    }
                    else if (a.StartsWith("--", StringComparison.Ordinal))
                    {
                        Error.WriteLine(CliReference.UnknownOption("check", a));
                        return ExitCodes.Usage;
                    }
                    else paths.Add(a);
                }
                return KScript.LanguageServer.CheckCommand.Run(paths, Out, warningsAsErrors: warningsAsErrors, json: format == "json", fix: fix, all: checkAll);
            }

            if (args.Length > 0 && args[0] == "watch")
            {
                return RunWatch(args.Skip(1).ToArray());
            }

            if (args.Length > 0 && args[0] == "agents")
            {
                return KScript.LanguageServer.AgentsCommand.Run(args.Skip(1), Out);
            }

            if (args.Length > 0 && args[0] == "fmt")
            {
                return KScript.LanguageServer.FormatCommand.Run(args.Skip(1), Out);
            }

            // kscript on its own runs the project's entry script (app.main, main.kscript, index.kscript); without one, the help.
            if (args.Length == 0)
            {
                if (!TryFindEntry(WorkingFolder.Current, folderNamed: false, out string entry, out int failed)) return failed;
                if (entry != null) return RunScript(entry, Array.Empty<string>());
                PrintUsage(Out);
                return ExitCodes.Ok;
            }

            if (args[0] == "serve")
            {
                return Serve(args.Skip(1).ToArray());
            }

            if (args[0] == "docs")
            {
                return RunDocs(args.Skip(1).ToArray());
            }

            if (args[0] == "css")
            {
                return KScript.Style.CssCommand.Run(args.Skip(1).ToArray(), Out, Error);
            }

            if (args[0] == "routes")
            {
                return Routes(args.Skip(1).ToArray());
            }

            if (args[0] == "openapi")
            {
                return OpenApi(args.Skip(1).ToArray());
            }

            if (args[0] == "convert")
            {
                return KScript.Conversion.ConvertCommand.Run(args.Skip(1).ToArray(), Out, Error);
            }

            if (args[0] == "test")
            {
                return RunTests(args.Skip(1).ToArray());
            }

            if (args[0] == "worker")
            {
                return RunWorker(args.Skip(1).ToArray());
            }

            if (args[0] == "schedule")
            {
                return RunSchedule(args.Skip(1).ToArray());
            }

            if (args[0] == "db")
            {
                return KScript.Databases.DbCommand.Run(args.Skip(1).ToArray(), Out, Error, environment: EnvironmentName);
            }

            if (args[0] == "queue")
            {
                return KScript.Queueing.QueueCommand.RunQueue(args.Skip(1).ToArray(), Out, Error, environment: EnvironmentName);
            }

            if (args[0] == "repo")
            {
                return KScript.Cli.RepoCommand.Run(args.Skip(1).ToArray(), Out, Error);
            }

            if (args[0] == "lib")
            {
                return KScript.Cli.LibCommand.Run(args.Skip(1).ToArray(), Out, Error);
            }

            // kscript make component Hero. The colon spelling (make:component) is gone: say what to write.
            if (args[0].StartsWith("make:", StringComparison.Ordinal))
            {
                string type = args[0].Substring(5);
                new KScript.Output.CliOutput(Error).Error($"'{args[0]}' is written with a space: kscript make {(type.Length == 0 ? "<type>" : type)}{(args.Length > 1 ? " " + string.Join(" ", args.Skip(1)) : string.Empty)}");
                return ExitCodes.Usage;
            }
            if (args[0] == "publish")
            {
                return KScript.Scaffolding.PublishCommand.Run(args.Skip(1).ToArray(), Out, Error);
            }

            if (args[0] == "make")
            {
                return KScript.Scaffolding.MakeCommand.Run(args.Skip(1).ToArray(), Out, Error);
            }

            if (args[0].StartsWith("-", StringComparison.Ordinal))
            {
                new KScript.Output.CliOutput(Error).Error($"Unknown option '{args[0]}'.\nRun kscript --help for usage.");
                return ExitCodes.Usage;
            }

            // kscript run app.kscript is kscript app.kscript. kscript run on its own runs the project's entry script.
            if (args[0] == "run")
            {
                if (args.Length < 2)
                {
                    if (!TryFindEntry(WorkingFolder.Current, folderNamed: false, out string entry, out int failed)) return failed;
                    if (entry != null) return RunScript(entry, Array.Empty<string>());
                    new KScript.Output.CliOutput(Error).Error(EntryScript.Missing(WorkingFolder.Current));
                    return ExitCodes.Usage;
                }
                args = args.Skip(1).ToArray();
            }

            // kscript run tools (or kscript .) runs the folder's entry script, with the rest as its arguments.
            string folder = Path.GetFullPath(Path.Combine(WorkingFolder.Current, args[0]));
            if (Directory.Exists(folder))
            {
                if (!TryFindEntry(folder, folderNamed: true, out string entry, out int failed)) return failed;
                if (entry == null)
                {
                    new KScript.Output.CliOutput(Error).Error(EntryScript.Missing(folder));
                    return ExitCodes.Usage;
                }
                args = new[] { entry }.Concat(args.Skip(1)).ToArray();
            }

            string path = ResolveScriptPath(args[0]);
            if (path == null)
            {
                new KScript.Output.CliOutput(Error).Error($"There is no script at '{args[0]}'." + (CliReference.Find(args[0]) == null && !args[0].Contains('.') ? " kscript --help lists the commands." : string.Empty));
                return ExitCodes.Usage;
            }

            // One extension per form: an old .ks or plain .xml script is told its new name.
            if (!KScript.Syntax.Markup.ScriptFiles.IsScript(path))
            {
                string renamed = KScript.Syntax.Markup.ScriptFiles.RenamedFrom(path);
                new KScript.Output.CliOutput(Error).Error($"'{args[0]}' is not a script: scripts end in .kscript, or .ks.xml for the XML form."
                    + (renamed != null ? $" Rename it to {Path.GetFileName(renamed)}." : string.Empty));
                return ExitCodes.Usage;
            }

            // kscript greet.test.kscript runs the file's tests.
            if (KScript.Projects.TestSettings.IsTestFileName(path))
            {
                if (DebugBreaks != null)
                {
                    new KScript.Output.CliOutput(Error).Error($"{Path.GetFileName(path)} is a test file. --debug runs scripts; tests can't be debugged yet.");
                    return ExitCodes.Usage;
                }
                return RunTests(new[] { path }.Concat(args.Skip(1)).ToArray());
            }

            return RunScript(path, args.Skip(1).ToArray());
        }

        /// <summary>
        /// Runs a program built by kscript compile. Its manifest (extracted by the .NET host next to the program's
        /// files) says what it is: a script, a desktop window, or a site to serve. The arguments all go to the program.
        /// </summary>
        internal int RunCompiledSafely(string manifest, string[] args)
        {
            try
            {
                return RunCompiled(manifest, args);
            }
            catch (Exception ex)
            {
                Out.Flush();
                ErrorReport.Write(Error, ex);
                return ExitCodes.Internal;
            }
        }

        internal int RunCompiled(string manifest, string[] args)
        {
            if (manifest == null)
            {
                Error.WriteLine("This program's files are missing. Delete its folder in the .net folder in your home folder (%TEMP%\\.net on Windows) and start it again.");
                return 1;
            }
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            CompiledApp.Manifest app = CompiledApp.Read(manifest);
            return app.Kind switch
            {
                "site" => ServeCompiled(app.Main, args),
                "window" => RunWindow(app.Main, args),
                _ => RunScript(app.Main, args),
            };
        }

        /// <summary>
        /// Serves a compiled site. It takes kscript serve's options and --env name (or --env=name), which kscript
        /// itself reads before the command: site --env production --port 80.
        /// </summary>
        int ServeCompiled(string main, string[] args)
        {
            var rest = new List<string> { main };
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a != "--env" && !a.StartsWith("--env=", StringComparison.Ordinal))
                {
                    rest.Add(a);
                    continue;
                }
                string value = a == "--env" ? (i + 1 < args.Length ? args[++i] : null) : a.Substring(6);
                if (string.IsNullOrWhiteSpace(value))
                {
                    Error.WriteLine("--env needs a name, e.g. --env production");
                    return ExitCodes.Usage;
                }
                EnvironmentName = value;
            }
            return Serve(rest.ToArray(), allowDocs: false, watch: false);
        }

        /// <summary>Runs a compiled desktop app. Opened from Finder or the Start menu there is no terminal, so a script that
        /// fails before its window opens shows why in a window instead.</summary>
        int RunWindow(string main, string[] args)
        {
            var host = KScriptHost.Console();
            host.Arguments = CompiledApp.ScriptArguments(args);
            var options = new InterpreterOptions();
            ProjectConfig project = null;
            try { project = ProjectConfig.FindAndLoad(Path.GetDirectoryName(main)); } catch (ProjectConfigException) { }
            if (project != null) options.DefaultPackages.AddRange(project.Packages);
            host.Config = project?.ConfigOptions(null);
            try
            {
                return new Interpreter(host, options: options).RunFile(main);
            }
            catch (Exception ex) when (ex is not ControlSignal)
            {
                ErrorReport.Write(Error, ex);
                ShowError(Path.GetFileName(main), ErrorReport.Format(ex));
                return 1;
            }
        }

        /// <summary>Opens a URL for kscript docs (tests replace it).</summary>
        public Action<string> OpenBrowser { get; init; }

        /// <summary>kscript watch: rebuilds the project's outputs as files change, until Ctrl+C.</summary>
        int RunWatch(string[] args)
        {
            using var cancel = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            ConsoleCancelEventHandler stop = (_, e) => e.Cancel = StopOnFirstCtrlC(cancel);
            Console.CancelKeyPress += stop;
            try
            {
                return KScript.LanguageServer.WatchCommand.Run(args, Out, cancel.Token);
            }
            finally
            {
                Console.CancelKeyPress -= stop;
            }
        }

        /// <summary>kscript docs: Ctrl+C stops the docs server, which then removes its files.</summary>
        int RunDocs(string[] args)
        {
            using var cancel = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            ConsoleCancelEventHandler stop = (_, e) => e.Cancel = StopOnFirstCtrlC(cancel);
            Console.CancelKeyPress += stop;
            try
            {
                return KScript.Docs.DocsCommand.Run(args, Out, Error, cancel.Token, OpenBrowser);
            }
            finally
            {
                Console.CancelKeyPress -= stop;
            }
        }

        /// <summary>The docs the editor shows on a Cmd-click, in the KScript Docs pane and on a docs tab: the same as kscript docs.</summary>
        // Not inlined into RunCommand, so a compiled program never loads KScript.Docs.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static KScript.LanguageServer.EditorDocsSource EditorDocs()
        {
            var docs = new KScript.Docs.EditorDocs();
            docs.WarmUpLater();
            return new KScript.LanguageServer.EditorDocsSource
            {
                Entry = docs.Entry,
                Search = docs.Search,
                Run = docs.Run,
                Convert = docs.Convert,
                Assets = docs.Assets,
            };
        }

        /// <summary>kscript mcp: the docs for AI coding assistants. Ctrl+C stops the HTTP server.</summary>
        int RunMcp(string[] args)
        {
            using var cancel = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            ConsoleCancelEventHandler stop = (_, e) => e.Cancel = StopOnFirstCtrlC(cancel);
            Console.CancelKeyPress += stop;
            try
            {
                return KScript.Docs.Mcp.McpCommand.Run(args, StandardInput(), StandardOutput(), Error, cancel.Token);
            }
            finally
            {
                Console.CancelKeyPress -= stop;
            }
        }

        /// <summary>kscript worker: runs queued jobs until Ctrl+C, which lets the running jobs finish.</summary>
        int RunWorker(string[] args)
        {
            using var cancel = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            ConsoleCancelEventHandler stop = (_, e) => e.Cancel = StopOnFirstCtrlC(cancel);
            Console.CancelKeyPress += stop;
            try
            {
                return KScript.Queueing.QueueCommand.RunWorker(args, Out, Error, cancel.Token, environment: EnvironmentName);
            }
            finally
            {
                Console.CancelKeyPress -= stop;
            }
        }

        /// <summary>kscript schedule: Ctrl+C stops schedule work after the running tasks finish.</summary>
        int RunSchedule(string[] args)
        {
            using var cancel = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            ConsoleCancelEventHandler stop = (_, e) => e.Cancel = StopOnFirstCtrlC(cancel);
            Console.CancelKeyPress += stop;
            try
            {
                return KScript.Queueing.ScheduleCommand.Run(args, Out, Error, cancel.Token, environment: EnvironmentName);
            }
            finally
            {
                Console.CancelKeyPress -= stop;
            }
        }

        /// <summary>kscript test: Ctrl+C stops the run after the current test.</summary>
        int RunTests(string[] args)
        {
            using var cancel = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            ConsoleCancelEventHandler stop = (_, e) => e.Cancel = StopOnFirstCtrlC(cancel);
            Console.CancelKeyPress += stop;
            try
            {
                return KScript.Testing.TestCommand.Run(args, Out, Error, cancel.Token);
            }
            finally
            {
                Console.CancelKeyPress -= stop;
            }
        }

        /// <summary>
        /// Runs a script. Packages listed in the nearest kscript.json are imported for it.
        /// </summary>
        /// <summary>Set to "full" by an editor that runs a script, so an error names its file with the whole path.</summary>
        public const string ErrorPathsVariable = KScript.Runtime.EnvironmentVariables.ErrorPaths;

        /// <summary>The --break lines when kscript --debug runs the script (empty to pause on the first line), else null.</summary>
        IReadOnlyList<string> DebugBreaks;

        int RunScript(string path, string[] scriptArgs)
        {
            // With --jit (or KSCRIPT_JIT=1, or "jit": true), the release kscript runs the script on the JIT runtime.
            if (handoverArgs != null && DebugBreaks == null && HandOver(serve: false, Path.GetDirectoryName(path)) is int handedOver) return handedOver;

            var options = new InterpreterOptions();
            ConfigOptions config = null;
            try
            {
                ProjectConfig project = ProjectConfig.FindAndLoad(Path.GetDirectoryName(path));
                if (project != null)
                {
                    foreach (string warning in project.Warnings) Error.WriteLine($"{project.FilePath}: {warning}");
                    options.DefaultPackages.AddRange(project.Packages);
                }
                config = project?.ConfigOptions(EnvironmentName);
            }
            catch (ProjectConfigException ex)
            {
                ErrorReport.Write(Error, ex);
                return ExitCodes.Usage;
            }

            // In the debugger, the terminal's input is for its commands, so the script reads none (as in the editor).
            var host = DebugBreaks != null ? new KScriptHost(Out, Error, TextReader.Null) : KScriptHost.Console();
            host.Arguments = scriptArgs;
            host.Config = config;
            Func<bool> debuggerEnded = null;
            if (DebugBreaks != null && !AttachDebugger(path, options, out debuggerEnded)) return ExitCodes.Usage;

            using var cancel = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            options.Cancellation = cancel.Token;
            ConsoleCancelEventHandler stop = (_, e) => e.Cancel = StopOnFirstCtrlC(cancel);
            Console.CancelKeyPress += stop;

            try
            {
                return new Interpreter(host, options: options).RunFile(path);
            }
            catch (Exception ex) when ((cancel.IsCancellationRequested || debuggerEnded?.Invoke() == true) && (ex is OperationCanceledException || ex is KScriptException { Type: "Cancelled" }))
            {
                // Stopped with Ctrl+C (or q in the debugger): the usual exit code for an interrupted command, without an error report.
                return ExitCodes.Interrupted;
            }
            catch (Exception ex) when (ex is not ControlSignal)
            {
                // A script's error, or anything else that went wrong while it ran: a KScript error either way.
                Out.Flush();
                string report = ErrorReport.Format(ex);
                if (ex is KScriptException { File: not null, Line: > 0 } at && report.StartsWith(at.Location + ": ", StringComparison.Ordinal)
                    && Environment.GetEnvironmentVariable(ErrorPathsVariable) == "full")
                {
                    // For editors: the error names its file with the whole path, so the editor can link to the line.
                    report = Path.GetFullPath(at.File) + report.Substring(Path.GetFileName(at.File).Length);
                }
                ErrorReport.WriteMessage(Error, report);
                return ScriptExitCode(ex);
            }
            finally
            {
                Console.CancelKeyPress -= stop;
            }
        }

        /// <summary>
        /// Puts kscript --debug's terminal debugger on <paramref name="options"/>. A method of its own, so a compiled
        /// program, which leaves the debugger's assembly out, never loads it. False when a --break is wrong.
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        bool AttachDebugger(string path, InterpreterOptions options, out Func<bool> ended)
        {
            var session = new KScript.Debugging.DebugSession();
            ended = () => session.HasEnded;
            try
            {
                _ = new KScript.Debugging.TerminalDebugger(session, path, DebugBreaks, In, Out, KScript.Output.CliStyle.Supports(Out));
            }
            catch (KScriptException ex)
            {
                new KScript.Output.CliOutput(Error).Error(ex.Message);
                return false;
            }
            options.Debugger = session;
            return true;
        }

        /// <summary>The exit code for what stopped a script: 3 for the script's own error, 70 for a fault inside kscript.</summary>
        internal static int ScriptExitCode(Exception ex) =>
            ErrorReport.ToKScript(ex).Type == ErrorReport.InternalType ? ExitCodes.Internal : ExitCodes.ScriptError;

        /// <summary>
        /// Resolves the script path given on the command line. Falls back to a case-insensitive
        /// lookup in the working directory, since Linux and macOS file systems are case-sensitive.
        /// </summary>
        /// <summary>
        /// The entry script of <paramref name="folder"/> (see <see cref="EntryScript"/>), or null when it has none. A folder
        /// named on the command line uses only its own kscript.json; the current folder uses the nearest one above it too.
        /// False, with the exit code, when kscript.json is broken or its app.main names a missing script.
        /// </summary>
        bool TryFindEntry(string folder, bool folderNamed, out string entry, out int failed)
        {
            entry = null;
            failed = ExitCodes.Ok;
            try
            {
                ProjectConfig project = folderNamed
                    ? (File.Exists(Path.Combine(folder, ProjectConfig.FileName)) ? ProjectConfig.Load(Path.Combine(folder, ProjectConfig.FileName)) : null)
                    : ProjectConfig.FindAndLoad(folder);
                entry = EntryScript.Find(folder, project);
                return true;
            }
            catch (Exception ex) when (ex is ProjectConfigException or EntryScriptException)
            {
                if (ex is EntryScriptException) new KScript.Output.CliOutput(Error).Error(ex.Message);
                else ErrorReport.Write(Error, ex);
                failed = ExitCodes.Usage;
                return false;
            }
        }

        static string ResolveScriptPath(string arg)
        {
            if (File.Exists(arg))
            {
                return Path.GetFullPath(arg);
            }

            string match = Directory.GetFiles(KScript.Runtime.WorkingFolder.Current)
                .FirstOrDefault(f => string.Equals(Path.GetFileName(f), arg, StringComparison.OrdinalIgnoreCase));

            return match;
        }
    }
}

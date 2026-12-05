using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using KScript.Output;

namespace KScript
{
    /// <summary>
    /// One option of a kscript command, written as help shows it: <c>--port, -p N</c> is the option --port, also -p,
    /// that takes a value. An entry that doesn't start with - (<c>status</c>, <c>list [queue]</c>) is a subcommand,
    /// with the options that go with it (<c>run --task name</c>).
    /// </summary>
    public sealed record CliOption(string Name, string Description)
    {
        /// <summary>The option's names without dashes, as written: <c>--port, -p N</c> is port and p. Empty for a subcommand.</summary>
        public IReadOnlyList<string> Flags => Name.Split(new[] { ',', '|', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.StartsWith('-')).Select(w => w.TrimStart('-')).Where(w => w.Length > 0).ToArray();

        /// <summary>The name the option is read by: its long name (port for <c>-p</c>).</summary>
        public string Long => Flags.FirstOrDefault(f => f.Length > 1) ?? Flags.FirstOrDefault();

        /// <summary>True when the option takes the next word as its value (<c>--filter text</c>); false for a flag (<c>--check</c>) or one whose value may be left out (<c>--changed [base]</c>).</summary>
        public bool TakesValue => Flags.Count > 0 && Name.Split(new[] { ',', '|', ' ' }, StringSplitOptions.RemoveEmptyEntries).Last() is string last
            && !last.StartsWith('-') && !last.StartsWith('[');
    }

    /// <summary>An example of a command: what to type, and what it does.</summary>
    public sealed record CliExample(string Command, string Does);

    /// <summary>One kscript command: how to call it, what it does, its options and an example.</summary>
    public sealed record CliCommand(string Name, string Usage, string Summary, IReadOnlyList<CliOption> Options, IReadOnlyList<CliExample> Examples = null, string Guide = null)
    {
        /// <summary>The heading kscript --help lists it under, such as "web" or "queue".</summary>
        public string Group { get; init; }

        /// <summary>More about the command, shown by kscript help &lt;command&gt; under its description.</summary>
        public string Details { get; init; }
    }

    /// <summary>
    /// Every kscript command. <c>kscript --help</c> prints it and the docs site (<c>kscript docs</c>) builds its command
    /// line page from it, so the two never disagree.
    /// </summary>
    public static class CliReference
    {
        private static CliOption O(string name, string description) => new CliOption(name, description);

        private static IReadOnlyList<CliExample> Ex(params (string Command, string Does)[] examples) =>
            examples.Select(e => new CliExample(e.Command, e.Does)).ToArray();

        /// <summary>A command as the terminal shows it: the program and its command in green, flags in yellow.</summary>
        internal static string Highlight(CliStyle style, string command)
        {
            string[] words = command.Split(' ');
            return string.Join(" ", words.Select((w, i) => i == 0 || (i == 1 && !w.StartsWith('-') && words[0] == "kscript" && Commands.Any(c => c.Name == w))
                ? style.Green(w) : w.StartsWith('-') ? style.Yellow(w) : w));
        }

        public static readonly IReadOnlyList<CliCommand> Commands = new[]
        {
            new CliCommand("run", "kscript [run] [--env name] [--jit | --no-jit] [--debug [--break line]...] [script-or-folder] [script arguments]",
                "Run a script ($args holds the arguments; --env picks kscript.staging.json, .env.staging...). The word run can be left out. With no script, or a folder, it runs the main script: app.main in kscript.json, then main.kscript, then index.kscript.",
                new[]
                {
                    O("--env name", "The environment for $config: lays kscript.<name>.json over kscript.json, reads .env.<name> and sets KSCRIPT_ENV."),
                    O("--debug", "Run the script in the terminal debugger: it pauses before the first statement (or at each --break line), then steps a line at a time and prints variables."),
                    O("--break line", "Run the script in the debugger and pause at this line of it, or at file:line in another script. Give it once for each breakpoint."),
                    O("--jit | --no-jit", "Run the script on the JIT runtime, which makes long loops and number work several times faster but starts about a third of a second slower. The release kscript downloads it the first time. \"jit\": true in kscript.json or KSCRIPT_JIT=1 does the same for every script; --no-jit turns it off."),
                },
                Ex(("kscript hello.kscript Joan", "Runs hello.kscript with Joan as its first argument ($args[0])."), ("kscript run hello.kscript Joan", "The same, with the command written out."), ("kscript run", "Runs the project's main script: app.main in kscript.json, or main.kscript, or index.kscript."), ("kscript . Joan", "Runs this folder's main script with Joan as $args[0]."), ("kscript --env staging deploy.kscript", "Runs deploy.kscript with the staging settings (kscript.staging.json and .env.staging)."), ("kscript --debug --break 12 basket.kscript", "Runs basket.kscript in the debugger, pausing at line 12."), ("kscript --jit solve.kscript", "Runs solve.kscript on the JIT runtime, for a script that spends seconds in loops."), ("kscript --timings timings.trace.json basket.kscript", "Runs basket.kscript, shows where the time went, and saves a trace to open in Perfetto.")), "language") { Group = "run" },
            new CliCommand("check", "kscript check [file-or-folder]... [--fix] [--all] [--warnings-as-errors] [--output text|json]",
                "Check scripts and pages without running them (no path: the current project).",
                new[]
                {
                    O("--fix", "Apply the fixes that are always safe (text in quotes, true and false, lists as arrays), then check what is left."),
                    O("--all", "Analyse every file. Without it, a project's files that nothing has changed for since the last check give the problems they gave then."),
                    O("--warnings-as-errors", "Fail on warnings too, for CI (lint.warnings_as_errors in kscript.json does the same)."),
                    O("--output text|json", "How to print the problems: text (the default), or json with each one's range and its fixes as exact text edits (for coding agents and tools)."),
                    O("--print-config [path]", "Show the lint and format settings that apply, and which standard set each."),
                },
                Ex(("kscript check", "Checks every script in the project for errors and warnings."), ("kscript check scripts/ --warnings-as-errors", "Checks one folder, and fails on warnings too (for CI)."), ("kscript check --fix", "Fixes what can be fixed for you, such as old spellings, and reports the rest.")), "standards") { Group = "code" },
            new CliCommand("agents", "kscript agents [folder] [--check] [--print]",
                "Write AGENTS.md and .kscript/agents from project code, packages and Markdown listed in agents.merge.",
                new[]
                {
                    O("--check", "Write nothing; fail if the agent docs are out of date (for CI)."),
                    O("--print", "Print AGENTS.md's generated section instead of writing files."),
                },
                Ex(("kscript agents", "Writes AGENTS.md for coding agents from the project's code."), ("kscript agents --check", "Fails when AGENTS.md is out of date (for CI).")), "agents") { Group = "code" },
            new CliCommand("watch", "kscript watch [folder] [--once] [--check]",
                "Rebuild everything the project makes from its code (the agent docs, the OpenAPI file http.openapi.file names, and more as packages add to it) each time a file changes, until Ctrl+C. kscript serve and the editor (on save) do the same.",
                new[]
                {
                    O("--once", "Build once and stop."),
                    O("--check", "Write nothing; fail if anything is out of date (for CI)."),
                },
                Ex(("kscript watch", "Keeps the project's generated files up to date as you save."), ("kscript watch --check", "Also checks each file you save and prints its problems.")), "agents") { Group = "run" },
            new CliCommand("fmt", "kscript fmt [file-or-folder]... [--check]",
                "Tidy scripts and pages.",
                new[] { O("--check", "Only report files that would change, and fail if any would (for CI).") },
                Ex(("kscript fmt", "Formats every script and page in the project."), ("kscript fmt --check", "Changes nothing, and fails when a file isn't formatted (for CI).")), "formatting") { Group = "code", Details = "Tidies .kscript and .ks.xml scripts and kscript serve .html pages. With no path, formats the current project." },
            new CliCommand("test", "kscript test [file-or-folder]... [--all | --failed | --changed [base]] [--watch] [--filter text] [--timeout s] [--junit file]",
                "Run *.test.kscript and *.test.ks.xml tests.",
                new[]
                {
                    O("--all", "Run every test. Without it, a project run runs only the tests a change since the last run can affect."),
                    O("--failed", "Run only the tests that failed in the last run."),
                    O("--changed [base]", "Run only the tests git's changes can affect: the changes not committed yet, or everything since base (a branch, tag or commit)."),
                    O("--watch, -w", "Keep running: each time a file is saved, run the tests the change can affect."),
                    O("--filter text", "Only run tests whose name contains the text."),
                    O("--timeout s", "Stop a test that runs longer than this many seconds (default 10)."),
                    O("--junit file", "Also write a JUnit XML report, for CI."),
                },
                Ex(("kscript test", "Runs the project's tests that a change since the last run can affect (all of them the first time)."), ("kscript test --all", "Runs every test in the project."), ("kscript test --failed", "Runs the tests that failed last time."), ("kscript test --changed master", "Runs the tests this branch's changes since master can affect."), ("kscript test --watch", "Runs the affected tests again each time you save."), ("kscript test tests/cart.test.kscript --filter total", "Runs only the tests in one file whose names contain total.")), "testing") { Group = "run", Details = "Runs *.test.kscript and *.test.ks.xml files (or the files test.include names in kscript.json). With no paths, runs the current project's tests: only those that reached something that changed since they last passed, unless --all is given or CI is set. Naming files or --filter runs what you name." },
            new CliCommand("serve", "kscript serve [site folder] [--docker | --no-docker] [--port 8080] [--host localhost] [--env name] [--no-reload] [--migrate] [--with-docs [--docs-port 4180]] [--with-worker] [--with-scheduler] [--no-jit]",
                "Serve pages, and routes.kscript / api.kscript routes.",
                new[]
                {
                    O("--docker | --no-docker", "Launch the project's Compose service or serve locally. serve.docker sets the default."),
                    O("--migrate", "Apply pending database migrations before the server starts."),
                    O("--no-reload", "Disable automatic browser reload when site source or assets change. Production and compiled sites never inject the reload script."),
                    O("--port, -p N", "The port to listen on (default 8080, or serve.port in kscript.json)."),
                    O("--host H", "The address to listen on: localhost (default), 0.0.0.0 or * for every address."),
                    O("--env name", "The environment for $config."),
                    O("--with-docs", "Also serve the docs on localhost, with a page about this project: its conventions, routes, and the functions, types and constants its scripts declare. serve.docs in kscript.json turns it on by default; --no-docs turns it off. Never for compiled programs or the production environment."),
                    O("--docs-port N", "The port for the docs (default 4180, or a free one if that is in use)."),
                    O("--with-worker", "Also run a queue worker in the server's process, for working on a site: it runs the jobs routes dispatch, including on the memory connection."),
                    O("--with-scheduler", "Also run the schedule file's tasks at their times, as kscript schedule work does, while the server runs."),
                    O("--no-jit | --jit", "Serve from the installed kscript instead of the JIT runtime. The release kscript hands the server to the JIT runtime (downloaded the first time), whose compiler makes busy routes several times faster; \"jit\": false in kscript.json or KSCRIPT_JIT=0 does the same as --no-jit."),
                },
                Ex(("kscript serve", "Serves the project on http://localhost:8080, reloading as you save."), ("kscript serve site --port 3000", "Serves the site folder on port 3000."), ("kscript serve --with-docs", "Also serves these docs, with a page about your project, on a second port."), ("kscript serve --with-worker", "Also runs a queue worker, so queued jobs run while you work."), ("kscript serve --with-worker --with-scheduler", "Also runs the scheduled tasks, and a worker for the jobs they dispatch.")), "web") { Group = "web" },
            new CliCommand("worker", "kscript worker [--connection name] [--queue a,b] [--concurrency n] [--once] [--stop-when-empty] [--max-jobs n] [--max-time 1h] [--sleep 1s]",
                "Run queued jobs until stopped. Ctrl+C lets the running jobs finish first.",
                new[]
                {
                    O("--connection, -c name", "The connection in queue.connections to work (default queue.default)."),
                    O("--queue, -q a,b", "The queues to check, first to last (default queue.queues, else default and then every other queue)."),
                    O("--concurrency n", "How many jobs to run at once (default queue.worker.concurrency, else 1)."),
                    O("--once", "Run one job, if there is one, then stop: handy from cron."),
                    O("--stop-when-empty", "Stop once every queue is empty instead of waiting for more jobs."),
                    O("--max-jobs n", "Stop after this many jobs."),
                    O("--max-time t", "Stop after this long, such as 1h."),
                    O("--sleep t", "How long to wait when the queues are empty (default 1s)."),
                    O("--project folder", "The project to work on (default: the current folder's)."),
                },
                Ex(("kscript worker", "Runs queued jobs until you stop it."), ("kscript worker --queue high,default --concurrency 4", "Takes jobs from high before default, four at a time."), ("kscript worker --stop-when-empty", "Runs the jobs waiting now, then stops (for CI or a scheduled task).")), "queues") { Group = "queue", Details = "Settings come from the queue section of kscript.json." },
            new CliCommand("queue", "kscript queue status|list [queue]|failed|retry <id>|delete <id>|clear [queue] [--all] [--connection name] [--output text|json]",
                "Look after the queues: what is waiting, what failed and why, and run failed jobs again.",
                new[]
                {
                    O("status", "Waiting, delayed, running and failed jobs per queue."),
                    O("list [queue]", "The waiting jobs with their fields."),
                    O("failed", "The failed jobs with their errors."),
                    O("retry <id> | --all", "Put failed jobs back on their queues, with their tries reset."),
                    O("delete <id> | --all", "Delete failed jobs."),
                    O("clear [queue]", "Remove the waiting jobs of a queue (or of every queue)."),
                    O("--connection, -c name", "The connection to look at (default queue.default)."),
                    O("--project folder", "The project to look at (default: the current folder's)."),
                    O("--output text|json", "How to print: text (a table, the default) or json."),
                },
                Ex(("kscript queue status", "Shows how many jobs are waiting, running and failed in each queue."), ("kscript queue failed", "Lists the failed jobs with their errors."), ("kscript queue retry --all", "Puts every failed job back on its queue.")), "queues") { Group = "queue" },
            new CliCommand("schedule", "kscript schedule run [--task name]|work|list [--file path] [--project folder]",
                "Run the tasks of the schedule file (schedule.kscript) at their times: once for this minute, every minute until stopped, or list them.",
                new[]
                {
                    O("run", "Run the tasks due this minute, then stop: for a system cron line that runs it every minute."),
                    O("run --task name", "Run one task now, whether or not it is due."),
                    O("work", "Run the due tasks at the start of every minute until Ctrl+C, which lets running tasks finish."),
                    O("list", "Each task with when it runs, what it does and its next run."),
                    O("--file path", "The schedule file (default schedule.kscript, or routes/schedule.kscript)."),
                    O("--project folder", "The project whose schedule to run (default: the current folder's)."),
                },
                Ex(("kscript schedule work", "Runs the scheduled tasks at their times until you stop it."), ("kscript schedule list", "Shows each task and when it next runs."), ("kscript schedule run --task prune-sessions", "Runs one task now, to try it.")), "scheduling") { Group = "queue", Details = "Jobs a task dispatches go on their queue, for kscript worker. In production, run kscript schedule work as a service, or kscript schedule run from cron every minute." },
            new CliCommand("db", "kscript db diff [name] [--syntax kscript|xml]|migrate|rollback [--steps n]|status [--output text|json]|fresh [--seed]|seed [name] [--pretend] [--force]",
                "Migrations and seeders: write a migration from the models, run it on the database, undo it, and fill the tables.",
                new[]
                {
                    O("diff [name]", "Write a migration to database/migrations with the changes the models want that the migrations don't make yet."),
                    O("migrate", "Run the migrations that haven't run, as one batch. --seed runs the seeders after."),
                    O("rollback", "Undo the last batch. --steps n undoes the last n migrations, --all every one."),
                    O("status", "Which migrations have run, and the changes the models want that no migration makes."),
                    O("fresh", "Drop every table and run every migration again. --seed runs the seeders after."),
                    O("seed [name]", "Run the seeders in database/seeders (or the one named)."),
                    O("--seed", "With migrate or fresh: run the seeders after."),
                    O("--steps n", "With rollback: undo the last n migrations."),
                    O("--all", "With rollback: undo every migration."),
                    O("--pretend", "Print the SQL instead of running it (migrate, rollback, fresh: nothing is dropped), or the migration instead of writing it (diff)."),
                    O("--force", "Go ahead in the production environment without asking."),
                    O("--output text|json", "How status prints: text (a table, the default) or json."),
                    O("--syntax kscript|xml", "The syntax diff writes the migration in: .kscript (the default, or make.syntax in kscript.json) or .ks.xml."),
                    O("--project folder", "The project to work on (default: the current folder's)."),
                },
                Ex(("kscript db diff", "Writes a migration for what changed in the models since the last one."), ("kscript db migrate", "Runs the migrations that haven't run yet."), ("kscript db rollback", "Undoes the last batch of migrations."), ("kscript db fresh --seed", "Drops every table, runs all the migrations again and fills the tables from the seeders.")), "data")
            { Group = "data", Details = "The database is the project's default connection: database in config, else SQLite at data/app.sqlite." },
            new CliCommand("routes", "kscript routes [site folder] [-v] [--output text|json]",
                "List the routes of a site.", new[] { O("-v, --verbose", "Also show each route's middleware, and the file and line it is declared on."), O("--output text|json", "Print the route table as text, or return structured HTTP routes and file-based pages as JSON.") }, Ex(("kscript routes", "Lists the project's routes: method, path, name and what answers it."), ("kscript routes samples/http-app -v", "Lists a site's routes with their middleware and where each is declared."), ("kscript routes --output json", "Prints the routes and file pages as JSON, for scripts and tools.")), "http") { Group = "web" },
            new CliCommand("openapi", "kscript openapi [site folder] [--output json|yaml] [--out file]",
                "Write the OpenAPI 3.1 document for a site's routes, made from the code. kscript serve also answers /_openapi.json, /_openapi.yaml and /_api.",
                new[]
                {
                    O("--output json|yaml", "How to print the document: json (the default) or yaml (also chosen by an --out file ending in .yaml or .yml)."),
                    O("--out file", "Write to a file instead of the terminal."),
                },
                Ex(("kscript openapi", "Prints the OpenAPI document for the project's routes, as JSON."), ("kscript openapi --output yaml --out openapi.yaml", "Writes it to openapi.yaml as YAML.")), "http") { Group = "web" },
            new CliCommand("docs", "kscript docs [search words] [--port 4180] [--syntax kscript|xml] [--no-open] [--project] [--export-to folder [--published] [--hide list] [--config file] [--versions url] [--stylesheet url]] [--translate folder --locales folder [--langs list] [--missing file | --import file [--prune] | --check]]",
                "Open these docs: a local website with every package, element, command and method, and examples you can run.",
                new[]
                {
                    O("--port, -p N", "The port to serve the docs on (default 4180, or a free port if that one is taken)."),
                    O("--syntax kscript|xml", "Show examples as .kscript or XML (default: the project's make.syntax, else .kscript)."),
                    O("--no-open", "Don't open a browser; just print the address."),
                    O("--project", "Write .kscript/docs/project.md, the docs of this project's own code (its conventions, routes, functions and types). From then on kscript watch, kscript serve and saving in the editor keep it up to date."),
                    O("--export-to folder", "Write the whole docs site into a folder as plain files that work offline: open its index.html in a browser, no server or network needed. Search works; examples can't run, so each one carries a hidden placeholder for a runner of your own."),
                    O("--published", "With --export-to: a copy for a website, read as the product's documentation: no playground, no \"Edit this page on GitHub\" links, and no notes about how it was made."),
                    O("--hide list", "With --export-to: pages and reference entries to leave out, with every link to them, separated by commas: playground, /guide/editor, /reference/methods/* (every page under a path), /reference/ai#ask (one entry), or edit-links."),
                    O("--config file", "With --export-to: a JSON file that shapes the copy, with published, hide, pages (replace a page with your Markdown), before and after (add Markdown under a page's title or at its end), files (a folder of pictures and other files to copy in), versions, stylesheet and syntax."),
                    O("--versions url", "With --export-to: a JSON list of published versions, {\"latest\": \"0.55.0\", \"versions\": [...]}, that turns the version in the header into a picker. Each version's copy is a folder named after it, side by side."),
                    O("--stylesheet url", "With --export-to: a stylesheet to load after the docs' own, so they match the site they're put on."),
                    O("--translate folder", "Write a copy of exported docs in each language of --locales, in <folder>/<lang>/, with a language menu on every page. Words are translated; code, links and ids stay as they are."),
                    O("--locales folder", "With --translate: the translations, a folder per language with JSON files in it, as a site's locales are."),
                    O("--langs list", "With --translate: the languages, separated by commas (default: every folder in --locales)."),
                    O("--missing file", "With --translate: write the text that has no translation yet to a file, to be filled in, instead of the copies."),
                    O("--import file", "With --translate: check the translations filled in to a --missing file and add them to --locales."),
                    O("--prune", "With --import: drop translations the docs no longer use."),
                    O("--check", "With --translate: fail if any text has no translation, instead of writing the copies."),
                },
                Ex(("kscript docs", "Opens these docs in your browser."), ("kscript docs replace", "Opens them at the search results for replace."), ("kscript docs --syntax xml", "Shows the examples in XML."), ("kscript docs --project", "Writes .kscript/docs/project.md about this project's own code, and keeps it up to date."), ("kscript docs --export-to kscript-docs", "Writes the docs into the kscript-docs folder, to read offline or put on any web server."), ("kscript docs --export-to public/docs --config docs.json", "Writes a copy shaped by docs.json: pages hidden, added to or replaced, for your website."))) { Group = "docs", Details = "Examples show in the project's make.syntax (kscript.json), or .kscript outside a project; --syntax picks one." },
            new CliCommand("mcp", "kscript mcp [--syntax kscript|xml] [--dir folder] [--http [--port 4181]]",
                "Serve these docs to AI coding assistants (Claude Code, Cursor, VS Code...) over MCP, offline.",
                new[]
                {
                    O("--syntax kscript|xml", "Show examples as .kscript or XML (default: the project's make.syntax, else .kscript)."),
                    O("--dir folder", "The project whose kscript.json sets the syntax and the check and fmt rules (default: the current folder)."),
                    O("--http", "Serve on http://localhost:4181/mcp instead of stdin and stdout."),
                    O("--port, -p N", "The port for --http (default 4181)."),
                },
                Ex(("claude mcp add kscript -- kscript mcp", "Adds the KScript docs to Claude Code."), ("kscript mcp --http", "Serves them on http://localhost:4181/mcp for clients that connect over HTTP.")), "mcp") { Group = "docs", Details = "Setup for Claude Code, Cursor, VS Code and other clients: the \"AI assistants (MCP)\" page of kscript docs." },
            new CliCommand("css", "kscript css [file-or-folder]... [--out folder] [--var name=value]",
                "Compile .ks.css, .ks.scss and .ks.sass stylesheets.",
                new[]
                {
                    O("--out folder", "Where to write the .css files (default: next to each stylesheet)."),
                    O("--var name=value", "Set a stylesheet variable; repeat for more."),
                },
                Ex(("kscript css styles/ --out public", "Compiles every stylesheet in styles/ into public/."), ("kscript css styles/ --var brand=#3355ff", "Compiles them with $vars.brand set to #3355ff.")), "stylesheets") { Group = "web" },
            new CliCommand("convert", "kscript convert <file-or-folder>... [--syntax kscript|xml] [--out file] [--stdout] [--force]",
                "Write the .kscript version of an XML script, or the reverse.",
                new[]
                {
                    O("--syntax kscript|xml", "The syntax to write (default: the other one)."),
                    O("--out, -o file", "Where to write the result, for one file (default: next to it, with the new extension)."),
                    O("--stdout", "Print the result instead of writing a file."),
                    O("--force, -f", "Replace a file that is already there."),
                },
                Ex(("kscript convert hello.ks.xml", "Writes hello.kscript beside the XML script."), ("kscript convert hello.kscript --syntax xml --stdout", "Prints the XML version instead of writing a file.")), "code-format") { Group = "code", Details = "The original is left as it is. A folder converts every script in it (*.kscript and *.ks.xml, tests too).\nImports, and file names in comments and strings, that point at a converted script are changed to its new name." },
            new CliCommand("repo", "kscript repo add <owner/repo|github-url>",
                "Register a GitHub repository that provides named libraries.",
                Array.Empty<CliOption>(),
                Ex(("kscript repo add acme/kscript-libraries", "Adds a GitHub repository that publishes libraries to this project."), ("kscript lib add acme/kscript-libraries@slugs", "Installs the slugs library from it.")), "projects")
            {
                Group = "build",
                Details = "Give a custom publisher as owner/repo or its HTTPS GitHub URL. The command records the repository in .kscript/repos/ beside the nearest kscript.json, or in the current folder outside a project. The built-in catalog kylepantall/kscript and public repositories under the trusted GitHub owners waggr-gb and orimovo are available in every project.",
            },
            new CliCommand("lib", "kscript lib add <library|owner/repo@library|owner/repo|github-url>\nkscript lib restore",
                "Install a KScript source library or restore the project's pinned libraries.",
                Array.Empty<CliOption>(),
                Ex(("kscript lib add isolink-connect", "Finds a library by name and installs it."), ("kscript lib add waggr-gb/isolink-connect@isolink-connect", "Installs a library from one repository, without searching."), ("kscript lib restore", "Installs the libraries kscript.json lists, at their recorded commits.")), "projects")
            {
                Group = "build",
                Details = "A bare name searches kylepantall/kscript, all public repositories under orimovo and waggr-gb, and repositories registered in this project. Each repository can publish libraries/<name>/ or a matching library manifest at its root. One match installs immediately. For multiple matches, the CLI prints the count and each distinct owner/repo@library name. Rerun lib add with owner/repo@library to install your choice. A qualified name avoids the catalog search and uses GitHub API quota only for the selected publisher. Register another publisher with kscript repo add owner/repo. You can also install a GitHub repository or tree URL directly. The installer prints the import path and records the source and commit in the project's kscript.json. Commit that file so kscript lib restore fetches directly from the recorded repository at that commit.",
            },
            new CliCommand("compile", "kscript compile [script or folder] [--target mac-arm64,win-x64,linux-x64|all] [--out dist] [--to exe]",
                "Build programs that run without kscript.",
                new[]
                {
                    O("--target name[,name]", "mac-arm64, mac-x64, linux-x64, linux-arm64, win-x64, or all (default: this computer)."),
                    O("--out folder", "Where programs go (default: dist/ next to the script or kscript.json), one folder per target."),
                    O("--name \"My App\"", "The program's name (default: the app section of kscript.json, or the script's name)."),
                    O("--runtime file", "A kscript release binary or archive for the target, instead of downloading one."),
                    O("--to exe", "What to make: exe, a program, is the default and the only choice so far."),
                },
                Ex(("kscript compile hello.kscript", "Builds hello.kscript into a program for this computer."), ("kscript compile --target all", "Builds the project for macOS, Windows and Linux.")), "compile") { Group = "build", Details = "It holds the script, its imports and files, and only the packages it uses: a terminal script, a KScript.Window desktop app, or a kscript serve site.\nWith no script, kscript.json names it: { \"app\": { \"main\": \"app.kscript\", \"name\": \"My App\", \"icon\": \"icon.png\" } }. Without app.main, a project with pages compiles to a program that serves the site, and any other compiles its main.kscript (or index.kscript)." },
            new CliCommand("make", "kscript make project [folder] [--template web|api|fullstack|bare] [--db sqlite] [--auth] [--docker] [--examples]\nkscript make <type> <name> [--key value]\nkscript make auth [--passkeys] [--origin URL] [--rp-id DOMAIN] [--api]\nkscript make --list",
                "Start a new project, or generate a file: a route (added to the routes file), controller, request, middleware, view, mail, page, component, stylesheet, model, type, enum, window, config, test and more. kscript make --list shows them all, with their options.",
                new[]
                {
                    O("--list", "Every type of file kscript make can make, with its options and examples. kscript make <type> --help shows one."),
                    O("--template name", "kscript make project: web (the default), api (a JSON API), fullstack (pages and their API) or bare. With no options at a terminal, a setup wizard asks."),
                    O("--examples", "Add the optional Notes example to a fullstack project."),
                    O("-n, --no-interaction", "kscript make project: ask nothing, and take the defaults."),
                    O("--syntax kscript|xml", "Write .kscript (the default) or .ks.xml files."),
                    O("--dry-run", "Show what would be made, and make nothing."),
                    O("--force", "Replace a file that is already there."),
                    O("--key value", "Values for the template, such as --resource or --fields \"name: string\"."),
                    O("--model Name", "kscript make controller: fill the resource actions in with the model's records (Post->paginate, ->find_or_fail, ->create, ->update, ->delete)."),
                    O("--policy, --migration, --controller, --seeder, --all", "kscript make model: also make its policy, the migration for its table (with kscript db diff), a resource controller for it, a seeder, or all of them with --component."),
                },
                Ex(("kscript make project my-site", "Makes a new project in my-site, asking what it needs."), ("kscript make project shop --template api --db postgres --docker", "Makes an API project on Postgres, with Docker files."), ("kscript make route users --api", "Adds an API route for users and its controller."), ("kscript make controller people --resource", "Makes a controller with the index, show, store, update and destroy actions."), ("kscript make model Post --fields \"title: string\" --all", "Makes the Post model with its policy, migration, controller, seeder and component."), ("kscript make mail welcome --vars name", "Makes views/mail/welcome.html, an email's view for @send_mail.")), "projects") { Group = "build" },
            new CliCommand("publish", "kscript publish [model...|queue|sessions] [--syntax kscript|xml] [--force] [--dry-run] [--dir <folder>] [--connection <name>]",
                "Copy a model a package ships, such as User, Guest or Ownable, into your models folder to change it, or write the migration for the database queue's tables or the database sessions table.",
                new[]
                {
                    O("--syntax kscript|xml", "Write a .kscript (the default) or .ks.xml file."),
                    O("--force", "Replace the project's copy with the package's again."),
                    O("--dry-run", "Show where the copy would go, and write nothing."),
                    O("--dir <folder>", "Use the project in this folder instead of the current one."),
                    O("--connection <name>", "With queue: the database queue connection whose tables to write (default: database)."),
                },
                Ex(("kscript publish", "Lists the models and mixins the packages ship, and which ones the project has its own copy of."), ("kscript publish User", "Copies KScript.Auth's User model to models/user.kscript."), ("kscript publish queue", "Writes the migration that makes the database queue's tables, so kscript db migrate makes them."), ("kscript publish sessions", "Writes the migration for the table database sessions are kept in, and sets http.auth.sessions to database.")), "projects")
            {
                Group = "build",
                Details = "The copy replaces the package's model everywhere the package is imported: in scripts, routes, tests, migrations and the editor. Change its fields, its key or its options there. Ownable's user and guest follow the User and Guest models, so a uuid key on User makes Ownable's user_id a uuid too.",
            },
            new CliCommand("ide", "kscript ide [install|uninstall|config] [editor] [--version <tag>] [--vsix file]",
                "Set up VS Code, Cursor, VSCodium or another editor.",
                new[]
                {
                    O("--version tag", "With install: the extension of a specific release, such as v0.3.0 (default: the one for this kscript)."),
                    O("--vsix file", "With install: an extension file you already have, instead of downloading one."),
                },
                Ex(("kscript ide install", "Installs the KScript extension in every editor it finds."), ("kscript ide config neovim", "Prints the settings to use the language server in Neovim.")), "install") { Group = "tools" },
            new CliCommand("debug", "kscript debug", "Start the step debugger (Debug Adapter Protocol over stdio).", Array.Empty<CliOption>(),
                Ex(("kscript debug", "Starts the debugger. VS Code runs it for you when you press F5 in a script.")), "debugging")
            {
                Group = "tools",
                Details = "Editors start it and talk to it on stdin and stdout: it runs the script, stops at breakpoints, steps in, over and out, and shows the variables of every call on the stack.",
            },
            new CliCommand("lsp", "kscript lsp", "Start the language server (LSP over stdio).", Array.Empty<CliOption>(), Ex(("kscript lsp", "Starts the language server. Editors run it for you; kscript ide config shows how.")), "install") { Group = "tools" },
            new CliCommand("update", "kscript update [--check] [--force] [--no-ide]",
                "Update to the latest release.",
                new[]
                {
                    O("--check", "Only report whether there is a newer release."),
                    O("--force", "Install even if this version is already the latest."),
                    O("--no-ide", "Leave the KScript extension in your editors as it is."),
                },
                Ex(("kscript update", "Updates kscript and its editor extension to the latest release."), ("kscript update --check", "Says whether there is a newer release, without installing it.")), "install") { Group = "tools", Details = "The KScript extension is updated to the same release in every editor that has it (VS Code, Cursor, VSCodium, Windsurf). A default chosen with kscript version use is cleared, so the computer runs the new release; a project's own version in its kscript.json stays. To run an older release, use kscript version." },
            new CliCommand("version", "kscript version [list [--available]]\nkscript version install|use|pin|remove <version>\nkscript version unpin\nkscript version jit",
                "Show the version of KScript that runs here, and switch between versions.",
                new[]
                {
                    O("--available", "With list: every release on GitHub, newest first, not only the ones on this computer."),
                    O("jit", "Download this version's JIT runtime now, the one kscript serve and --jit run on, so they don't download it the first time they run (for Docker images and CI)."),
                },
                Ex(("kscript version", "Shows the version that runs here, and what chose it: the project's kscript.json, KSCRIPT_USE or this computer's default."),
                   ("kscript version use 0.50.0", "Runs KScript 0.50.0 everywhere on this computer, downloading it if it isn't here yet."),
                   ("kscript version pin 0.50", "Writes \"kscript\": \"0.50\" into the project's kscript.json, so the project runs the newest 0.50.x for everyone."),
                   ("kscript version list --available", "Lists every release, marking the ones on this computer."),
                   ("kscript version jit", "Downloads the JIT runtime that kscript serve runs on, ahead of time."),
                   ("kscript --version", "Prints just the version number that runs here.")), "install")
            {
                Group = "tools",
                Details = "Versions are kept side by side in a versions folder beside the installed kscript (~/.kscript/versions), each checked against its release's SHA256SUMS. The kscript on your PATH picks the version for each command: KSCRIPT_USE first, then the nearest kscript.json's \"kscript\" setting, then the default from kscript version use, and otherwise itself. KSCRIPT_USE=0.49.0 kscript test runs one command with another version. A version can be exact (0.50.0), a series (0.50, its newest release) or latest.",
            },
        };

        /// <summary>The headings of kscript --help, in order, with the commands under each.</summary>
        public static readonly IReadOnlyList<(string Group, string[] Commands)> Groups = new[]
        {
            ("run", new[] { "run", "test", "watch" }),
            ("code", new[] { "check", "fmt", "convert", "agents" }),
            ("web", new[] { "serve", "routes", "openapi", "css" }),
            ("data", new[] { "db" }),
            ("queue", new[] { "worker", "queue", "schedule" }),
            ("build", new[] { "make", "publish", "repo", "lib", "compile" }),
            ("docs", new[] { "docs", "mcp" }),
            ("tools", new[] { "ide", "lsp", "debug", "update", "version" }),
        };

        /// <summary>The options every command takes.</summary>
        public static readonly IReadOnlyList<CliOption> GlobalOptions = new[]
        {
            O("-h, --help", "Show help: kscript help <command> (or kscript <command> --help) shows one command."),
            O("--version", "Show the version of kscript."),
            O("--env name", "The environment for $config: lays kscript.<name>.json over kscript.json, reads .env.<name> and sets KSCRIPT_ENV."),
            O("--ansi | --no-ansi", "Force colours on, or turn them off. NO_COLOR and FORCE_COLOR do the same."),
            O("--stack-trace", "Show the .NET exception and stack trace behind an error (also KSCRIPT_STACK_TRACE=1)."),
            O("--timings [file.json]", "Time the command and show where the time went: each phase, the calls that took longest and how often each ran. A file also saves them: timings.json for the numbers, timings.trace.json for Perfetto or chrome://tracing, timings.speedscope.json for speedscope."),
        };

        /// <summary>What kscript's exit code means, the same for every command.</summary>
        public static IReadOnlyList<(int Code, string Meaning)> ExitCodeMeanings => ExitCodes.All;

        /// <summary>The command called <paramref name="name"/>, or null.</summary>
        public static CliCommand Find(string name) => Commands.FirstOrDefault(c => c.Name == name);

        /// <summary>The command called <paramref name="name"/>; one that isn't in the table is a bug in kscript.</summary>
        public static CliCommand Get(string name) => Find(name) ?? throw new InvalidOperationException($"kscript has no command '{name}' in its reference.");

        /// <summary>The usage lines of a command, as its errors show them: "Usage: kscript css [file-or-folder]... [--out folder]".</summary>
        public static string Usage(string name) => string.Join("\n", Get(name).Usage.Split('\n').Select((u, i) => (i == 0 ? "Usage: " : "       ") + u));

        /// <summary>The one wording for an option a command doesn't have.</summary>
        public static string UnknownOption(string command, string option) =>
            $"Unknown option '{option}' for kscript {command}. Run kscript {command} --help for the options.";

        /// <summary>
        /// Reads a command's arguments by its options in this table: an option that takes a value reads it from the next
        /// word (or after =), and a short name (-p) stands for its long one (--port). The options every command takes
        /// (--env, --stack-trace, --ansi) are known too.
        /// </summary>
        public static CliArgs Parse(string name, IEnumerable<string> args)
        {
            var options = Get(name).Options.Concat(GlobalOptions).Where(o => o.Flags.Count > 0).ToList();
            var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (CliOption option in options)
                foreach (string flag in option.Flags.Where(f => f.Length == 1))
                    aliases.TryAdd(flag, option.Long);
            return CliArgs.Parse(args, options.Where(o => o.TakesValue).Select(o => o.Long), aliases);
        }

        /// <summary>
        /// What is wrong with the options given, or null: a renamed flag says what to write now (<see cref="CliFlags"/>),
        /// any other option the command doesn't have is unknown, in one wording for every command.
        /// </summary>
        public static string OptionProblem(string name, CliArgs args) =>
            Unknown(name, args).Select(flag => CliFlags.Retired(name, flag) ?? UnknownOption(name, flag)).FirstOrDefault();

        /// <summary>The options given that the command doesn't have, as written: the first is the one to report.</summary>
        public static IEnumerable<string> Unknown(string name, CliArgs args)
        {
            // --no-reload is read as reload: false.
            var known = Get(name).Options.Concat(GlobalOptions).SelectMany(o => o.Flags)
                .SelectMany(f => f.StartsWith("no-", StringComparison.Ordinal) ? new[] { f, f.Substring(3) } : new[] { f }).Append("help").Append("h");
            return args.Unknown(known).Select(n => (n.Length == 1 ? "-" : "--") + n);
        }

        /// <summary><c>kscript --help</c>: like artisan list, the version, usage, options and the commands under headings.</summary>
        public static void PrintUsage(TextWriter output, string version)
        {
            var o = new CliOutput(output);
            o.Line($"{o.Style.Bold("KScript")} {o.Style.Green(version)}");
            o.NewLine();
            o.Heading("Usage:");
            o.Line("  kscript <command> [options] [arguments]");
            o.Line("  kscript [run] <script> [script arguments]");
            o.NewLine();
            o.Heading("Options:");
            int width = Math.Max(GlobalOptions.Max(g => g.Name.Length), Commands.Max(c => c.Name.Length));
            o.Definitions(GlobalOptions.Select(g => (g.Name, g.Description)), nameWidth: width);
            o.NewLine();
            o.Heading("Available commands:");
            bool first = true;
            foreach (var (group, names) in Groups)
            {
                if (!first) o.Line(" " + o.Style.Yellow(group));
                o.Definitions(names.Select(Find).Where(c => c != null).Select(c => (c.Name, FirstSentence(c.Summary))), nameWidth: width);
                first = false;
            }
            o.NewLine();
            o.Heading("Exit codes:");
            o.Definitions(ExitCodes.All.Select(c => (c.Code.ToString(), c.Meaning)), nameWidth: width);
            o.NewLine();
            o.Comment("  kscript help <command> shows a command's options and examples.");
        }

        /// <summary><c>kscript help &lt;command&gt;</c>: its description, usage, options and examples, as artisan's help.</summary>
        public static void PrintCommand(TextWriter output, CliCommand command)
        {
            var o = new CliOutput(output);
            o.Heading("Description:");
            foreach (string line in o.Wrap(command.Summary, o.Width - 2)) o.Line("  " + line);
            if (command.Details != null)
            {
                foreach (string paragraph in command.Details.Split('\n'))
                {
                    foreach (string line in o.Wrap(paragraph, o.Width - 2)) o.Line(("  " + line).TrimEnd());
                }
            }
            o.NewLine();
            o.Heading("Usage:");
            foreach (string usage in command.Usage.Split('\n')) o.Line("  " + usage);
            var options = command.Options.Concat(GlobalOptions.Where(g => g.Name != "--version" && !command.Options.Any(c => c.Name == g.Name))).ToList();
            o.NewLine();
            o.Heading("Options:");
            o.Definitions(options.Select(c => (c.Name, c.Description)));
            if (command.Examples != null)
            {
                o.NewLine();
                o.Heading("Examples:");
                foreach (CliExample example in command.Examples)
                {
                    o.Line("  " + o.Style.Gray("$") + " " + Highlight(o.Style, example.Command));
                    foreach (string line in o.Wrap(example.Does, o.Width - 4)) o.Line("    " + o.Style.Gray(line));
                }
            }
            if (command.Guide != null)
            {
                o.NewLine();
                o.Comment($"  More in the {command.Guide} guide: kscript docs {command.Guide}");
            }
        }

        private static string FirstSentence(string text)
        {
            int end = text.IndexOf(". ", StringComparison.Ordinal);
            return end > 0 ? text.Substring(0, end + 1) : text;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using KScript.Output;
using KScript.Projects;

namespace KScript.Scaffolding
{
    /// <summary>
    /// <c>kscript publish [model...]</c>: with no names, lists the models and mixins the packages ship and whether the
    /// project has its own copy; with names, copies each into the models folder (see <see cref="Publisher"/>).
    /// </summary>
    public static class PublishCommand
    {
        public static int Run(string[] args, TextWriter output, TextWriter error)
        {
            CliArgs given = CliReference.Parse("publish", args);
            string Value(string name) => given.Value(name) is string v && v != "true" ? v : null;
            if (CliReference.OptionProblem("publish", given) is string problem) return Fail(error, problem);
            var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool force = given.Flag("force") == true, dryRun = given.Flag("dry-run") == true;
            string dir = Value("dir"), connection = Value("connection");
            if (given.Has("dir") && dir == null) return Fail(error, "--dir needs a folder.");
            if (given.Has("connection") && connection == null) return Fail(error, "--connection needs a queue connection's name.");
            if (given.Has("syntax"))
            {
                if (Value("syntax") == null) return Fail(error, "--syntax needs kscript or xml.");
                options[ScriptFormat.Option] = Value("syntax");
            }
            List<string> names = given.Positional;

            string start = Path.GetFullPath(dir ?? KScript.Runtime.WorkingFolder.Current);
            string file = ProjectConfig.Find(start);
            string root = file != null ? Path.GetDirectoryName(file) : start;
            ProjectConfig project = file != null ? ProjectConfig.Load(file) : null;
            var cli = new CliOutput(output);
            try
            {
                if (names.Count == 0)
                {
                    cli.Heading("Models the packages ship. kscript publish <name> copies one into your project to change:");
                    foreach (Publisher.Publishable item in Publisher.All())
                    {
                        string mine = Publisher.Existing(root, project, item);
                        cli.Line($"  {cli.Style.Bold(item.Model)} {cli.Style.Gray($"({item.Kind}, {item.Source.Package})")}  {item.Summary}"
                            + (mine != null ? cli.Style.Gray($" Yours: {mine}.") : string.Empty));
                    }
                    string tables = QueueTables.Existing(root, project);
                    cli.Line($"  {cli.Style.Bold(QueueTables.Name)} {cli.Style.Gray("(migration, KScript.Queue)")}  {QueueTables.Summary}"
                        + (tables != null ? cli.Style.Gray($" Yours: {tables}.") : string.Empty));
                    string sessions = SessionTables.Existing(root, project);
                    cli.Line($"  {cli.Style.Bold(SessionTables.Name)} {cli.Style.Gray("(migration, KScript.Auth)")}  {SessionTables.Summary}"
                        + (sessions != null ? cli.Style.Gray($" Yours: {sessions}.") : string.Empty));
                    return 0;
                }
                if (file == null) return Fail(error, "kscript publish copies a model into a project's models folder, and there is no kscript.json here. Run it in a project, or make one with kscript make project.");
                if (names.Any(n => string.Equals(n, QueueTables.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    var (migration, config) = QueueTables.Publish(root, connection, options, force, dryRun);
                    cli.Info($"{(dryRun ? "Would write" : "Wrote")} the queue tables' migration to {cli.Style.Bold(migration)}, and set auto_create to false in {config}. Run kscript db migrate to make them.");
                    names = names.Where(n => !string.Equals(n, QueueTables.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                }
                else if (connection != null) return Fail(error, "--connection is for kscript publish queue.");
                if (names.Any(n => string.Equals(n, SessionTables.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    var (migration, config) = SessionTables.Publish(root, options, force, dryRun);
                    cli.Info($"{(dryRun ? "Would write" : "Wrote")} the sessions table's migration to {cli.Style.Bold(migration)}, and set http.auth.sessions to database (auto_create false) in {config}. Run kscript db migrate to make it.");
                    names = names.Where(n => !string.Equals(n, SessionTables.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                }
                var items = names.Select(Publisher.Find).Distinct().ToList();
                foreach (Publisher.Publishable item in items)
                {
                    string rel = Publisher.Publish(root, item, options, force, dryRun);
                    cli.Info($"{(dryRun ? "Would publish" : "Published")} {item.Model} to {cli.Style.Bold(rel)}. It replaces {item.Source.Package}'s {item.Model} in this project.");
                }
                return 0;
            }
            catch (StubException ex)
            {
                return Fail(error, ex.Message);
            }
        }

        private static int Fail(TextWriter error, string message) => CliFail.Usage(error, message);
    }
}

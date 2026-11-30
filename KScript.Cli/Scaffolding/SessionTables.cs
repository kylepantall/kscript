using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

using KScript.Cli;
using KScript.Language.Formatting;
using KScript.Projects;
using KScript.Syntax.Markup;

namespace KScript.Scaffolding
{
    /// <summary>
    /// <c>kscript publish sessions</c>: writes the migration that makes the table database sessions are kept in
    /// (sessions, API tokens, reset tokens and passkey challenges), and sets http.auth.sessions to database and
    /// http.auth.auto_create to false, so the project's migrations make the table.
    /// </summary>
    public static class SessionTables
    {
        /// <summary>The name kscript publish takes.</summary>
        public const string Name = "sessions";

        /// <summary>What kscript publish lists for it.</summary>
        public const string Summary = "The table database sessions, API tokens and passkey challenges are kept in, as a migration.";

        private const string FileSuffix = "_create_sessions_table";

        /// <summary>The migration's .kscript text.</summary>
        public static string Migration() => $$"""
            // Written by kscript publish sessions: the table http.auth.sessions: database keeps sessions,
            // API tokens, password reset tokens and passkey challenges in. Run kscript db migrate.
            import KScript.Data

            Migration {
              CreateTable(name: '{{AuthSettings.SessionsTable}}') {
            {{KScript.Data.KeyValueTable.MigrationFields.TrimEnd()}}
              }
            }

            """.Replace("\r\n", "\n");

        /// <summary>The sessions table's migration the project already has, relative to the project, or null.</summary>
        public static string Existing(string root, ProjectConfig project)
        {
            string folder = Path.Combine(root, project?.PathFor("migrations") ?? ProjectConfig.DefaultPaths["migrations"]);
            if (!Directory.Exists(folder)) return null;
            string found = Directory.EnumerateFiles(folder)
                .FirstOrDefault(f => Path.GetFileName(f).Split('.')[0].EndsWith(FileSuffix, StringComparison.Ordinal));
            return found != null ? Path.GetRelativePath(root, found).Replace('\\', '/') : null;
        }

        /// <summary>Writes the migration and the settings (unless <paramref name="dryRun"/>). Returns the migration's path and kscript.json's.</summary>
        public static (string Migration, string Config) Publish(string root, IReadOnlyDictionary<string, string> options, bool force, bool dryRun)
        {
            root = Path.GetFullPath(root);
            ProjectConfig project = ProjectConfig.FindAndLoad(root);
            string existing = Existing(root, project);
            if (existing != null && !force)
                throw new StubException($"This project already has the sessions table's migration in {existing}. Use --force to write it again.");

            string folder = (project.PathFor("migrations") ?? ProjectConfig.DefaultPaths["migrations"]).Replace('\\', '/').Trim('/');
            string rel = existing ?? folder + "/" + Scaffolder.Clock().ToString("yyyy_MM_dd_HHmmss", CultureInfo.InvariantCulture) + FileSuffix + ".kscript";
            string text = Migration();
            string format = existing != null ? (MarkupParser.IsCodePath(existing) ? ScriptFormat.KScript : ScriptFormat.Xml) : ScriptFormat.Resolve(options, project);
            (rel, text) = ScriptFormat.Apply("migration.kscript", rel, text, format, FormatOptions.From(project));

            string configFile = project.FilePath;
            string json = File.ReadAllText(configFile).Replace("\r\n", "\n");
            string[] at = { "http", "auth" };
            Func<Exception> notObject = () => new StubException("http and http.auth in kscript.json must be objects.");
            json = JsonConfigEdit.SetProperty(json, at.Append("sessions").ToArray(), JsonConfigEdit.Quote("database"), notObject);
            json = JsonConfigEdit.SetProperty(json, at.Append("auto_create").ToArray(), "false", notObject);

            if (!dryRun)
            {
                string full = Path.Combine(root, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, text);
                File.WriteAllText(configFile, json);
            }
            return (rel, Path.GetRelativePath(root, configFile).Replace('\\', '/'));
        }
    }
}

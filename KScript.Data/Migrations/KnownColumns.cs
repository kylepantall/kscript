using System.Collections.Concurrent;

using KScript.Projects;
using KScript.Runtime;

namespace KScript.Data.Migrations
{
    /// <summary>
    /// The columns each table has before a migration file runs, for the editor: <c>AddIndex(table: 'posts', columns: [‸])</c>
    /// offers the columns posts has. The project's earlier migrations are replayed (stopping at one that can't run),
    /// and a table they don't make yet is taken from the models. The answer is kept until one of the files changes.
    /// </summary>
    public static class KnownColumns
    {
        private static readonly ConcurrentDictionary<string, (string Stamp, KnownTables Tables)> Cache =
            new ConcurrentDictionary<string, (string, KnownTables)>(StringComparer.Ordinal);

        private static readonly KnownTables None = new KnownTables(new Dictionary<string, IReadOnlyList<KnownColumn>>(), Complete: true);

        /// <summary>
        /// Each table's columns, by table name, as the migrations before <paramref name="file"/> leave them (all of them
        /// when the file isn't a migration of the project), with the models' tables that they don't make. Empty outside a project.
        /// </summary>
        public static KnownTables Before(string file)
        {
            ProjectConfig project;
            try
            {
                project = ProjectConfig.FindAndLoad(Path.GetDirectoryName(Path.GetFullPath(file)));
            }
            catch (ProjectConfigException)
            {
                return None;
            }
            if (project?.FilePath == null) return None;
            var migrator = new Migrator(project.Directory, KScriptHost.ForText(new StringWriter()), project);
            string full = Path.GetFullPath(file);
            string self = ProjectConfig.ScriptName(full);
            bool isMigration = InFolder(full, migrator.MigrationsFolder);
            List<string> migrations = Migrator.Scripts(migrator.MigrationsFolder)
                .Where(path => !string.Equals(Path.GetFullPath(path), full, StringComparison.Ordinal)
                    && (!isMigration || string.CompareOrdinal(ProjectConfig.ScriptName(path), self) < 0))
                .ToList();
            List<string> models = migrator.ModelScripts();
            string stamp = string.Join("\n", migrations.Concat(models).Append(project.FilePath)
                .Select(f => f + "|" + File.GetLastWriteTimeUtc(f).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            string key = project.Directory + "|" + self;
            if (Cache.TryGetValue(key, out var cached) && cached.Stamp == stamp) return cached.Tables;

            var schema = new Schema();
            bool complete = true;
            Interpreter interpreter = migrator.NewInterpreter();
            foreach (string path in migrations)
            {
                try
                {
                    Migrator.Apply(schema, new MigrationFile { Name = ProjectConfig.ScriptName(path), Path = path, Plan = migrator.Read(interpreter, path) });
                }
                catch (KScriptException)
                {
                    // A migration that can't run: what the ones before it made is still known, but not all of it.
                    complete = false;
                    break;
                }
            }
            var tables = schema.Tables.ToDictionary(t => t.Name, Columns, StringComparer.Ordinal);
            var migrated = new HashSet<string>(tables.Keys, StringComparer.Ordinal);
            var indexes = schema.Tables.ToDictionary(t => t.Name,
                t => (IReadOnlyList<KnownIndex>)t.Indexes.Select(i => new KnownIndex(i.Columns, i.Unique)).ToList(), StringComparer.Ordinal);
            var modelTables = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                List<ModelInfo> declared = migrator.Models();
                foreach (ModelInfo model in declared) modelTables[model.Name] = model.Table;
                foreach (TableSpec table in Schema.FromModels(declared).Tables.Where(t => !tables.ContainsKey(t.Name)))
                    tables[table.Name] = Columns(table);
            }
            catch (KScriptException)
            {
                // Models that can't run add nothing.
                complete = false;
            }
            var known = new KnownTables(tables, complete) { ModelTables = modelTables, Migrated = migrated, Indexes = indexes };
            Cache[key] = (stamp, known);
            return known;
        }

        private static IReadOnlyList<KnownColumn> Columns(TableSpec table) => table.Columns.Select(c => new KnownColumn(c.Name, c.TypeWord)).ToList();

        private static bool InFolder(string file, string folder) =>
            file.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>A column a table has: its name and its type word (string, int...).</summary>
    public sealed record KnownColumn(string Name, string Type);

    /// <summary>
    /// The tables and their columns, by table name. <see cref="Complete"/> is false when a migration or a model couldn't
    /// run, so a table or column may be missing.
    /// </summary>
    public sealed record KnownTables(IReadOnlyDictionary<string, IReadOnlyList<KnownColumn>> Tables, bool Complete)
    {
        /// <summary>The table each of the project's models keeps its records in, by model name (Post is posts).</summary>
        public IReadOnlyDictionary<string, string> ModelTables { get; init; } = new Dictionary<string, string>();

        /// <summary>The tables the earlier migrations make: the others in <see cref="Tables"/> come from the models.</summary>
        public IReadOnlySet<string> Migrated { get; init; } = new HashSet<string>();

        /// <summary>The indexes each table the earlier migrations make has, by table name.</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<KnownIndex>> Indexes { get; init; } = new Dictionary<string, IReadOnlyList<KnownIndex>>();
    }

    /// <summary>An index a table has: its columns, in order, and whether it is unique.</summary>
    public sealed record KnownIndex(IReadOnlyList<string> Columns, bool Unique);
}

using System.Collections.Concurrent;

using KScript.Projects;
using KScript.Runtime;

namespace KScript.Data.Migrations
{
    /// <summary>
    /// Models whose tables the migrations don't make as they are now, for the editor and kscript check (KS5014). The
    /// files on disk are read (the models and migrations are run, as kscript db diff does), and the answer is kept
    /// until one of them changes.
    /// </summary>
    public static class Drift
    {
        private static readonly ConcurrentDictionary<string, (string Stamp, Found Found)> Cache =
            new ConcurrentDictionary<string, (string, Found)>(StringComparer.Ordinal);

        private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>();

        private static readonly Found Nothing = new Found(None, new Dictionary<(string, string), ModelColumn>(), new Dictionary<(string, string), string>());

        private sealed record Found(IReadOnlyDictionary<string, string> Models, IReadOnlyDictionary<(string Table, string Column), ModelColumn> Columns,
            IReadOnlyDictionary<(string Table, string Column), string> LastWriters);

        /// <summary>
        /// For the project around <paramref name="folder"/>: each model that has drifted, by name, with what the
        /// migration for it would do ("add field users.bio"). Empty when the project has no migrations yet, and when
        /// the models or migrations can't be run (their own errors say why).
        /// </summary>
        public static IReadOnlyDictionary<string, string> Of(string folder) => Read(folder).Models;

        /// <summary>
        /// For the project around <paramref name="folder"/>: the column a model field needs, by table and column
        /// (board_notes, color), so a migration's <c>type:</c> and <c>values:</c> can be checked against the model
        /// (<c>color: NoteColor</c> needs <c>type: enum, values: [...NoteColor's]</c>) where they are written.
        /// Null when no model stores that column.
        /// </summary>
        public static ModelColumn ModelColumnFor(string folder, string table, string column) =>
            Read(folder).Columns.GetValueOrDefault((table, column));

        /// <summary>True when a model of the project around <paramref name="folder"/> keeps its records in <paramref name="table"/>.</summary>
        public static bool HasModelTable(string folder, string table) => Read(folder).Columns.Keys.Any(k => k.Table == table);

        /// <summary>
        /// The migration file, of those on disk, that last changed a column (made it, changed it or renamed it to this
        /// name), or null when none has. An older migration's column is not the model's to check: a later one decides.
        /// </summary>
        public static string LastWriterOf(string folder, string table, string column) =>
            Read(folder).LastWriters.GetValueOrDefault((table, column));

        private static Found Read(string folder)
        {
            ProjectConfig project;
            try
            {
                project = ProjectConfig.FindAndLoad(folder);
            }
            catch (ProjectConfigException)
            {
                return Nothing;
            }
            if (project?.FilePath == null) return Nothing;
            var migrator = new Migrator(project.Directory, KScriptHost.ForText(new StringWriter()), project);
            List<string> migrations = Migrator.Scripts(migrator.MigrationsFolder);
            if (migrations.Count == 0) return Nothing;
            List<string> files = migrations.Concat(migrator.ModelScripts()).Append(project.FilePath).ToList();
            string stamp = string.Join("\n", files.Select(f => f + "|" + File.GetLastWriteTimeUtc(f).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if (Cache.TryGetValue(project.Directory, out var known) && known.Stamp == stamp) return known.Found;

            Found found;
            try
            {
                found = Find(migrator);
            }
            catch (KScriptException)
            {
                found = Nothing;
            }
            Cache[project.Directory] = (stamp, found);
            return found;
        }

        private static Found Find(Migrator migrator)
        {
            var current = new Schema();
            var lastWriters = new Dictionary<(string, string), string>();
            // A migration that can't run yet (one being written, values: []) stops the replay, but the models' columns
            // are still known, so a migration being edited is still checked against them and offered their values.
            string broken = null;
            var interpreter = migrator.NewInterpreter();
            foreach (string path in Migrator.Scripts(migrator.MigrationsFolder))
            {
                var before = current.Tables.SelectMany(t => t.Columns.Select(c => (t.Name, c))).ToDictionary(x => (x.Name, x.c.Name), x => x.c);
                try
                {
                    Migrator.Apply(current, new MigrationFile { Name = ProjectConfig.ScriptName(path), Path = path, Plan = migrator.Read(interpreter, path) });
                }
                catch (KScriptException)
                {
                    broken = path;
                    break;
                }
                foreach (TableSpec table in current.Tables)
                    foreach (ColumnSpec column in table.Columns)
                        if (!before.TryGetValue((table.Name, column.Name), out ColumnSpec was) || !ReferenceEquals(was, column) && !was.SameAs(column))
                            lastWriters[(table.Name, column.Name)] = path;
            }
            List<ModelInfo> models = migrator.Models();
            Schema target = Schema.FromModels(models);
            var drifted = new Dictionary<string, string>(StringComparer.Ordinal);
            var columns = new Dictionary<(string, string), ModelColumn>();
            foreach (ModelInfo model in models)
            {
                foreach (Column column in model.Columns)
                {
                    columns[(model.Table, column.Name)] = new ModelColumn($"{model.Name}.{column.Name}", column.Field?.Type.ToString().TrimEnd('?'),
                        TypeWordOf(column.Kind), column.Kind == ColumnKind.Enum ? column.Words ?? Array.Empty<string>() : null);
                    // What the broken migration and those after it do isn't known: none before it decides a column.
                    if (broken != null) lastWriters[(model.Table, column.Name)] = broken;
                }
                if (broken != null) continue;
                var made = new Schema();
                if (current.Table(model.Table) is TableSpec table) made.Add(table.Clone());
                var after = new Schema();
                after.Add(target.Table(model.Table).Clone());
                List<Step> steps = Differ.Diff(made, after);
                if (steps.Count == 0) continue;
                string first = steps[0].Describe();
                drifted[model.Name] = steps.Count == 1 ? first : $"{first}, and {steps.Count - 1} more change{(steps.Count == 2 ? string.Empty : "s")}";
            }
            return new Found(drifted, columns, lastWriters);
        }

        private static string TypeWordOf(ColumnKind kind) => ColumnSpec.TypeWords.FirstOrDefault(t => t.Kind == kind).Word;
    }

    /// <summary>
    /// The column a model field needs: <paramref name="Field"/> is BoardNote.color, <paramref name="FieldType"/> its type as
    /// the model writes it (NoteColor), <paramref name="Type"/> the migration type word for it (enum), and for an enum
    /// <paramref name="Words"/> its values (null for any other type).
    /// </summary>
    public sealed record ModelColumn(string Field, string FieldType, string Type, IReadOnlyList<string> Words);
}

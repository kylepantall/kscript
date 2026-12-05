using System.Collections.Concurrent;

using KScript.Projects;

namespace KScript.Runtime
{
    /// <summary>
    /// The project's defaults for built-in types, from the "types" section of the nearest kscript.json:
    /// <c>"types": { "uuid": { "v": 4 }, "password": { "min": 12 } }</c>. They apply wherever the type is used
    /// without arguments of its own.
    /// </summary>
    internal static class TypeDefaults
    {
        private sealed record Entry(string File, DateTime Modified, IReadOnlyDictionary<string, TypeRules> Types)
        {
            /// <summary>When the file was last seen unchanged (Environment.TickCount64).</summary>
            public long Seen = Environment.TickCount64;
        }

        /// <summary>How long, in milliseconds, <see cref="NoneNow"/> goes without looking at the file again.</summary>
        private const long SeenFor = 250;

        private static readonly ConcurrentDictionary<string, Entry> Cache = new ConcurrentDictionary<string, Entry>(StringComparer.Ordinal);

        private static readonly IReadOnlyDictionary<string, TypeRules> None = new Dictionary<string, TypeRules>();

        /// <summary>The defaults for <paramref name="type"/> in the project <paramref name="module"/> belongs to, or null.</summary>
        public static TypeRules For(Module module, string type)
        {
            if (module == null) return null;
            // Each module keeps the entry it last found, so a typed call doesn't look its folder up again.
            if (module.TypeDefaults is not Entry entry || !Fresh(entry))
            {
                string dir = module.Directory;
                if (dir == null) return null;
                entry = Cache.TryGetValue(dir, out Entry cached) && Fresh(cached) ? cached : Cache[dir] = Load(dir);
                module.TypeDefaults = entry;
            }
            return entry.Types.Count > 0 && entry.Types.TryGetValue(type, out TypeRules rules) ? rules : null;
        }

        /// <summary>
        /// True when <see cref="For"/> gives null for every type in this module: it has no kscript.json, or one with
        /// no "types" that was seen unchanged a moment ago. A call with typed parameters asks this each time, and
        /// looking at the file is a system call, so types added to kscript.json while a script runs reach its calls
        /// within a quarter of a second, not at once.
        /// </summary>
        public static bool NoneNow(Module module)
        {
            if (module?.TypeDefaults is not Entry entry || entry.Types.Count > 0) return false;
            if (entry.File == null) return true;
            long now = Environment.TickCount64;
            if (now - Volatile.Read(ref entry.Seen) < SeenFor) return true;
            if (!Fresh(entry)) return false;
            Volatile.Write(ref entry.Seen, now);
            return true;
        }

        // One look at the file: a file that is gone reads as 1601, which is never the time it was loaded at.
        private static bool Fresh(Entry entry) => entry.File == null || File.GetLastWriteTimeUtc(entry.File) == entry.Modified;

        private static Entry Load(string dir)
        {
            string file = ProjectConfig.Find(dir);
            if (file == null) return new Entry(null, default, None);
            DateTime modified = File.GetLastWriteTimeUtc(file);
            ProjectConfig config;
            try
            {
                config = ProjectConfig.Load(file);
            }
            catch (ProjectConfigException)
            {
                // The project's own commands report a broken kscript.json.
                return new Entry(file, modified, None);
            }
            // ProjectConfig has already dropped (with a warning) any types it couldn't read.
            var types = config.Types.ToDictionary(kv => kv.Key, kv => TypeRules.FromOptions(kv.Value, out _), StringComparer.Ordinal);
            return new Entry(file, modified, types);
        }
    }
}

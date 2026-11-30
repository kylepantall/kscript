using KScript.Metadata;
using System.Globalization;
using System.Text;

using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Runtime
{
    /// <summary>Fields taken from a sample of the data: <c>&lt;type name="Repo" path="repo.json" /&gt;</c>.</summary>
    internal static class SampleTypes
    {
        public static void Fill(RecordType type, object data, string file, ElementRun run)
        {
            Dictionary<string, object> map = data switch
            {
                Dictionary<string, object> m => m,
                List<object> list when list.Count > 0 && list.All(i => i is Dictionary<string, object>) => MergeMaps(list.Cast<Dictionary<string, object>>().ToList()),
                _ => throw run.Error($"The sample file '{file}' must hold a JSON object, or a list of objects.", "path", ErrorTypes.Syntax),
            };
            HashSet<string> partial = data is List<object> items ? KeysNotInAll(items.Cast<Dictionary<string, object>>().ToList()) : new HashSet<string>();
            foreach (FieldDefinition f in FieldsOf(map, partial, type.Name, type, 0)) type.SetField(f);
        }

        private static IEnumerable<FieldDefinition> FieldsOf(Dictionary<string, object> map, HashSet<string> partial, string owner, RecordType parent, int depth)
        {
            foreach (KeyValuePair<string, object> kv in map)
            {
                string name = FieldName(kv.Key);
                if (name == null) continue;
                TypeRef type = TypeOf(kv.Value, owner + "." + name, parent, depth);
                bool optional = partial.Contains(kv.Key) || kv.Value == null;
                yield return new FieldDefinition(name, type, name == kv.Key ? null : kv.Key, new object[] { kv.Key }, null, null, null, "From the sample file.", optional);
            }
        }

        /// <summary>A key as a field name: 'avatar-url' becomes avatar_url, and a key with no letters is skipped.</summary>
        private static string FieldName(string key)
        {
            var sb = new StringBuilder();
            foreach (char c in key) sb.Append(Lexer.IsIdentChar(c) ? c : '_');
            string name = sb.ToString();
            if (!name.Any(char.IsLetter)) return null;
            return Lexer.IsIdentStart(name[0]) ? name : "_" + name;
        }

        private static TypeRef TypeOf(object value, string name, RecordType parent, int depth)
        {
            switch (value)
            {
                case string: return TypeRef.Parse("string");
                case double: return TypeRef.Parse("number");
                case bool: return TypeRef.Parse("bool");
                case Dictionary<string, object> m when depth < 8: return TypeRef.Of(Nested(name, m, new HashSet<string>(), parent, depth));
                case Dictionary<string, object>: return TypeRef.Parse("map");
                case List<object> list:
                {
                    List<object> items = list.Where(i => i != null).ToList();
                    if (items.Count == 0) return TypeRef.Parse("any[]");
                    if (items.All(i => i is Dictionary<string, object>) && depth < 8)
                    {
                        List<Dictionary<string, object>> maps = items.Cast<Dictionary<string, object>>().ToList();
                        return TypeRef.Of(Nested(name, MergeMaps(maps), KeysNotInAll(maps), parent, depth), 1);
                    }
                    string first = Values.TypeOf(items[0]);
                    if (items.All(i => Values.TypeOf(i) == first) && first is "string" or "number" or "bool") return TypeRef.Parse(first + "[]");
                    return TypeRef.Parse("any[]");
                }
                default: return TypeRef.Any(optional: true);
            }
        }

        private static RecordType Nested(string name, Dictionary<string, object> map, HashSet<string> partial, RecordType parent, int depth)
        {
            var type = new RecordType(name, null, parent.Extra, parent.Closure, parent.Module);
            foreach (FieldDefinition f in FieldsOf(map, partial, name, parent, depth + 1)) type.SetField(f);
            return type;
        }

        /// <summary>One map with every key any of the maps has (the first non-null value wins).</summary>
        private static Dictionary<string, object> MergeMaps(List<Dictionary<string, object>> maps)
        {
            var merged = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (Dictionary<string, object> m in maps)
            {
                foreach (KeyValuePair<string, object> kv in m)
                {
                    if (!merged.TryGetValue(kv.Key, out object current) || current == null) merged[kv.Key] = kv.Value;
                }
            }
            return merged;
        }

        private static HashSet<string> KeysNotInAll(List<Dictionary<string, object>> maps) =>
            new HashSet<string>(maps.SelectMany(m => m.Keys).Distinct().Where(k => maps.Any(m => !m.ContainsKey(k) || m[k] == null)));
    }
}

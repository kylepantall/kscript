using System.Collections;

namespace KScript.Runtime
{
    /// <summary>
    /// A scope's own variables. Most scopes (a loop iteration, a function call) hold a handful, so they are kept in two
    /// short arrays and found by walking them, which is quicker than hashing; past a few, a dictionary takes over.
    /// Reading takes no lock: a change to the set of names publishes a new <see cref="Table"/>, so a reader on another
    /// thread sees the old one or the new one whole. Writers still hold the scope's lock.
    /// </summary>
    internal sealed class ScopeVariables : IEnumerable<KeyValuePair<string, object>>
    {
        private const int Small = 8;

        private sealed class Table
        {
            public static readonly Table Empty = new Table(null, null, 0, null);

            public Table(string[] names, object[] values, int count, Dictionary<string, object> map)
            {
                Names = names;
                Values = values;
                Count = count;
                Map = map;
            }

            public readonly string[] Names;
            public readonly object[] Values;
            public readonly int Count;
            // Never changed once published, except for the value of a name it already holds.
            public readonly Dictionary<string, object> Map;
        }

        private Table table = Table.Empty;

        /// <summary>
        /// Moves on before a script function held here is set to something else, and when the set is cleared or filled:
        /// a call that remembers finding a function here can tell the name still holds it without looking it up again
        /// (see <see cref="Scope.SeenFunction"/>). Adding a name or setting one that held anything else can't change it.
        /// </summary>
        internal long Version;

        public int Count
        {
            get
            {
                Table t = Volatile.Read(ref table);
                return t.Map?.Count ?? t.Count;
            }
        }

        public bool TryGetValue(string name, out object value)
        {
            Table t = Volatile.Read(ref table);
            if (t.Map != null) return t.Map.TryGetValue(name, out value);
            string[] names = t.Names;
            for (int i = 0; i < t.Count; i++)
            {
                string n = names[i];
                if (ReferenceEquals(n, name) || n.Length == name.Length && string.Equals(n, name, StringComparison.Ordinal))
                {
                    value = t.Values[i];
                    return true;
                }
            }
            value = null;
            return false;
        }

        public bool ContainsKey(string name) => TryGetValue(name, out _);

        /// <summary>
        /// <see cref="TryGetValue"/> for a name kept by reference (interned), asking first at <paramref name="hint"/>,
        /// which is set to where it was found: the names are distinct, so the one found there is the one.
        /// </summary>
        public bool TryGetValueAt(string name, ref int hint, out object value)
        {
            Table t = Volatile.Read(ref table);
            if (t.Map == null)
            {
                int at = hint;
                if ((uint)at < (uint)t.Count && ReferenceEquals(t.Names[at], name))
                {
                    value = t.Values[at];
                    return true;
                }
                string[] names = t.Names;
                for (int i = 0; i < t.Count; i++)
                {
                    string n = names[i];
                    if (ReferenceEquals(n, name) || n.Length == name.Length && string.Equals(n, name, StringComparison.Ordinal))
                    {
                        hint = i;
                        value = t.Values[i];
                        return true;
                    }
                }
                value = null;
                return false;
            }
            return t.Map.TryGetValue(name, out value);
        }

        /// <summary>Sets a variable. The caller holds the scope's lock.</summary>
        public object this[string name]
        {
            set
            {
                Table t = table;
                if (t.Map != null)
                {
                    if (t.Map.TryGetValue(name, out object old))
                    {
                        if (old is UserFunction) Version++;
                        t.Map[name] = value;
                        return;
                    }
                    var grown = new Dictionary<string, object>(t.Map, StringComparer.Ordinal) { [name] = value };
                    Volatile.Write(ref table, new Table(null, null, 0, grown));
                    return;
                }
                for (int i = 0; i < t.Count; i++)
                {
                    if (string.Equals(t.Names[i], name, StringComparison.Ordinal))
                    {
                        if (t.Values[i] is UserFunction) Version++;
                        t.Values[i] = value;
                        return;
                    }
                }
                if (t.Count == Small)
                {
                    var map = new Dictionary<string, object>(Small * 2, StringComparer.Ordinal);
                    for (int i = 0; i < t.Count; i++) map[t.Names[i]] = t.Values[i];
                    map[name] = value;
                    Volatile.Write(ref table, new Table(null, null, 0, map));
                    return;
                }
                string[] names = t.Names;
                object[] values = t.Values;
                if (names == null)
                {
                    names = new string[4];
                    values = new object[4];
                }
                else if (t.Count == names.Length)
                {
                    names = names.AsSpan().ToArray();
                    values = values.AsSpan().ToArray();
                    Array.Resize(ref names, Small);
                    Array.Resize(ref values, Small);
                }
                // Past the published count, so no reader looks at these slots until the new table is out.
                names[t.Count] = name;
                values[t.Count] = value;
                Volatile.Write(ref table, new Table(names, values, t.Count + 1, null));
            }
        }

        public void Clear()
        {
            Version++;
            Volatile.Write(ref table, Table.Empty);
        }

        /// <summary>
        /// Fills an empty set with distinct names and their values in one go. The names array is shared and never
        /// written: it is exactly as long as the count, so a name added later copies it first.
        /// </summary>
        public bool TryFill(string[] names, object[] values)
        {
            if (table.Count != 0 || table.Map != null || names.Length > Small || names.Length == 0) return false;
            Version++;
            Volatile.Write(ref table, new Table(names, values, names.Length, null));
            return true;
        }

        public IEnumerable<string> Keys => this.Select(entry => entry.Key);

        public IEnumerator<KeyValuePair<string, object>> GetEnumerator()
        {
            Table t = Volatile.Read(ref table);
            if (t.Map != null)
            {
                foreach (KeyValuePair<string, object> entry in t.Map) yield return entry;
                yield break;
            }
            for (int i = 0; i < t.Count; i++) yield return new KeyValuePair<string, object>(t.Names[i], t.Values[i]);
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

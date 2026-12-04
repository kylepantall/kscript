using System.Collections;
using System.Collections.Immutable;
using System.Numerics;

namespace KScript.Runtime
{
    /// <summary>
    /// A set: items that each appear once, in the order they were first added. Written as a list with a type,
    /// <c>['tea', 'milk'] as set</c> or <c>$seen: set = []</c>, and <c>set(of: string)</c> for a set of one type.
    /// Items match with <c>===</c>, so <c>1</c> and <c>'1'</c> are different items, and lists and maps match by what
    /// they hold. A set never changes: <c>-&gt;add()</c>, <c>+</c> and the rest give a new set, which shares what it
    /// can with the old one, so <c>$seen += $place</c> in a loop and <c>$place in $seen</c> stay fast however big it gets.
    /// </summary>
    public sealed class SetValue : IKObject, IEnumerable<object>
    {
        /// <summary>The set with no items.</summary>
        public static readonly SetValue Empty = new SetValue(
            ImmutableDictionary.Create<object, long>(ItemComparer.Instance), ImmutableSortedDictionary<long, object>.Empty, 0, null);

        /// <summary>Stands for null in the look-up, which can't hold null: a set may hold null once, like any item.</summary>
        private static readonly object NullItem = new object();

        private static object Key(object item) => Values.Unwrap(item) ?? NullItem;

        private readonly ImmutableDictionary<object, long> positions;
        private readonly ImmutableSortedDictionary<long, object> items;
        private readonly long next;

        private SetValue(ImmutableDictionary<object, long> positions, ImmutableSortedDictionary<long, object> items, long next, string itemType)
        {
            this.positions = positions;
            this.items = items;
            this.next = next;
            ItemType = itemType;
        }

        public string TypeName => "set";

        /// <summary>The type every item was converted to, from <c>set(of: string)</c>, or null for a plain <c>set</c>.</summary>
        public string ItemType { get; }

        public int Count => items.Count;

        /// <summary>A set of <paramref name="values"/>, each once, first one first.</summary>
        public static SetValue Of(IEnumerable<object> values, string itemType = null) => Empty.WithType(itemType).AddAll(values);

        /// <summary>The same items, remembered as a set of <paramref name="itemType"/>.</summary>
        public SetValue WithType(string itemType) => itemType == ItemType ? this : new SetValue(positions, items, next, itemType);

        public bool Contains(object item) => positions.ContainsKey(Key(item));

        public SetValue Add(object item)
        {
            item = Values.Unwrap(item);
            if (positions.ContainsKey(Key(item))) return this;
            return new SetValue(positions.Add(Key(item), next), items.Add(next, item), next + 1, ItemType);
        }

        public SetValue AddAll(IEnumerable<object> values)
        {
            ImmutableDictionary<object, long>.Builder p = positions.ToBuilder();
            ImmutableSortedDictionary<long, object>.Builder i = items.ToBuilder();
            long n = next;
            foreach (object value in values)
            {
                object item = Values.Unwrap(value);
                if (p.ContainsKey(Key(item))) continue;
                p.Add(Key(item), n);
                i.Add(n++, item);
            }
            return n == next ? this : new SetValue(p.ToImmutable(), i.ToImmutable(), n, ItemType);
        }

        public SetValue Remove(object item)
        {
            if (!positions.TryGetValue(Key(item), out long at)) return this;
            return new SetValue(positions.Remove(Key(item)), items.Remove(at), next, ItemType);
        }

        public SetValue RemoveAll(IEnumerable<object> values)
        {
            SetValue result = this;
            foreach (object value in values) result = result.Remove(value);
            return result;
        }

        /// <summary>The items for which <paramref name="keep"/> is true, in this set's order.</summary>
        public SetValue Keep(Func<object, bool> keep)
        {
            SetValue result = this;
            foreach (object item in items.Values)
                if (!keep(item)) result = result.Remove(item);
            return result;
        }

        /// <summary>The items, in the order they were first added.</summary>
        public List<object> ToList() => items.Values.ToList();

        public IEnumerator<object> GetEnumerator() => items.Values.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>Same items, in any order.</summary>
        public bool SameItems(SetValue other) => other != null && other.Count == Count && items.Values.All(other.Contains);

        public override bool Equals(object obj) => obj is SetValue other && SameItems(other);

        public override int GetHashCode()
        {
            int hash = Count;
            foreach (object item in items.Values) hash ^= ItemComparer.Instance.GetHashCode(item);
            return hash;
        }

        public bool TryGetMember(string name, out object value)
        {
            value = null;
            return false;
        }

        public bool TryCallMethod(CallContext call, string name, out object result)
        {
            result = null;
            return false;
        }

        /// <summary>Printed as a list is: <c>tea, milk</c>.</summary>
        public string ToText() => string.Join(", ", items.Values.Select(Values.ToStr));

        public override string ToString() => ToText();

        /// <summary>
        /// Why <c>$set + 1</c> or <c>$set - 'x'</c> stops: the other side of a set's <c>+</c> and <c>-</c> holds items. The
        /// runtime and the editor say it in these words.
        /// </summary>
        public static string OperatorNeedsItems(string op) => op == "+"
            ? "A set adds a set or a list with '+': $tags + ['new']. To add one item, use ->add(item) or +=."
            : "A set takes away a set or a list with '-': $tags - ['old']. To take away one item, use ->remove(item) or -=.";

        /// <summary>
        /// The items of a list, a set or a range given where a set is asked for: the right of <c>+</c> and <c>-</c>, and
        /// the other side of <c>-&gt;union()</c> and the rest. Null when the value is none of these.
        /// </summary>
        public static IEnumerable<object> ItemsOf(object value) => Values.Unwrap(value) switch
        {
            SetValue set => set,
            List<object> list => list,
            _ => null,
        };

        /// <summary>
        /// Matches items as <c>===</c> does: same type and same value, lists and maps by what they hold. Its hash agrees,
        /// so a set finds an item without looking at the others.
        /// </summary>
        internal sealed class ItemComparer : IEqualityComparer<object>
        {
            public static readonly ItemComparer Instance = new ItemComparer();

            public new bool Equals(object a, object b) => Values.StrictEquals(a, b);

            public int GetHashCode(object value) => Hash(Values.Unwrap(value), 0);

            private static int Hash(object value, int depth)
            {
                if (depth > 32) return 17;
                switch (value)
                {
                    case null: return 0;
                    case string s: return StringComparer.Ordinal.GetHashCode(s);
                    case double d: return d.GetHashCode();
                    case BigInteger big: return big.GetHashCode();
                    case bool b: return b ? 1 : 2;
                    case List<object> list:
                    {
                        int hash = 19 + list.Count;
                        foreach (object item in list) hash = hash * 31 + Hash(Values.Unwrap(item), depth + 1);
                        return hash;
                    }
                    case Dictionary<string, object> map:
                    {
                        // Keys in any order: a map equals another with the same keys and values.
                        int hash = 23 + map.Count;
                        foreach (KeyValuePair<string, object> entry in map)
                            hash ^= StringComparer.Ordinal.GetHashCode(entry.Key) * 31 + Hash(Values.Unwrap(entry.Value), depth + 1);
                        return hash;
                    }
                    case SetValue set: return set.GetHashCode();
                    case ICallable: return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value);
                    default: return value.GetHashCode();
                }
            }
        }
    }
}

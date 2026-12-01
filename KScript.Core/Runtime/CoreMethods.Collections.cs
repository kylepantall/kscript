using KScript.Metadata;

namespace KScript.Runtime
{
    public sealed partial class CorePackage
    {
        /// <summary>What a set operation compares an item by: the item itself, or what by: gives for it.</summary>
        private static Func<object, object> KeyOf(CallContext c, int i)
        {
            if (!c.Has(i) || c.Arg(i) == null) return item => item;
            ICallable by = c.Fn(i);
            return item => c.Call(by, item);
        }

        /// <summary>Items in order of first appearance, each once (by == on their keys), that pass keep.</summary>
        private static List<object> Once(IEnumerable<object> items, Func<object, object> key, Func<object, bool> keep)
        {
            var seen = new List<object>();
            var result = new List<object>();
            foreach (object item in items)
            {
                object k = key(item);
                if (seen.Any(s => Values.LooseEquals(s, k))) continue;
                seen.Add(k);
                if (keep(k)) result.Add(item);
            }
            return result;
        }

        private static void RegisterMoreListMethods(PackageBuilder p)
        {
            string l = KType.List;
            p.Method(l, "difference", "other: list, by?: fn(item)", "The items that aren't in other, each once and in order. Items match with ==, or by what by: gives for each.", l, (t, c) =>
            {
                Func<object, object> key = KeyOf(c, 1);
                var others = c.List(0).Select(key).ToList();
                return Once(L(t), key, k => !others.Any(o => Values.LooseEquals(o, k)));
            });
            p.Method(l, "intersect", "other: list, by?: fn(item)", "The items that are in other too, each once and in order. Items match with ==, or by what by: gives for each.", l, (t, c) =>
            {
                Func<object, object> key = KeyOf(c, 1);
                var others = c.List(0).Select(key).ToList();
                return Once(L(t), key, k => others.Any(o => Values.LooseEquals(o, k)));
            });
            p.Method(l, "union", "other: list, by?: fn(item)", "The items of both lists, each once: this list's first, then the new ones from other. Items match with ==, or by what by: gives for each.", l, (t, c) =>
                Once(L(t).Concat(c.List(0)), KeyOf(c, 1), _ => true));
            p.Method(l, "count_by", "fn(item)", "A map from fn's result to how many items gave it: ['a', 'bb', 'cc']->count_by(->count()) is { 1: 1, 2: 2 }.", KType.Map, (t, c) =>
            {
                var counts = new Dictionary<string, object>();
                foreach (object item in L(t))
                {
                    string key = Values.ToStr(c.Call(c.Fn(0), item));
                    counts[key] = (counts.TryGetValue(key, out object n) ? (double)n : 0) + 1;
                }
                return counts;
            });
            p.Method(l, "common", "count?: number, least?: bool, by?: fn(item)", "The items that occur most often, most first, each once and as they are (numbers stay numbers): [3, 7, 7, 9, 9, 9]->common(2) is [9, 7]. With least, the rarest come first instead: ->common(1, least) is [3]. Ties keep list order. Without count, every distinct item. Items match with ==, or by what by: gives for each.", l, (t, c) =>
            {
                Func<object, object> key = KeyOf(c, 2);
                var groups = new List<(object key, object item, int count)>();
                foreach (object item in L(t))
                {
                    object k = key(item);
                    int at = groups.FindIndex(g => Values.LooseEquals(g.key, k));
                    if (at < 0) groups.Add((k, item, 1));
                    else groups[at] = (groups[at].key, groups[at].item, groups[at].count + 1);
                }
                int take = groups.Count;
                if (c.Has(0) && c.Arg(0) != null)
                {
                    take = c.Int(0);
                    if (take < 0) throw c.Error($"->common() needs a count of 0 or more, not {take}.", ErrorTypes.Argument);
                }
                var ordered = c.Bool(1, false) ? groups.OrderBy(g => g.count) : groups.OrderByDescending(g => g.count);
                return ordered.Take(take).Select(g => g.item).ToList();
            });
            p.Method(l, "take_while", "fn(item, index?)", "The items from the start for as long as fn(item, index) is true.", l, (t, c) =>
            {
                var list = L(t);
                ICallable fn = c.Fn(0);
                int i = 0;
                while (i < list.Count && Values.Truthy(Apply(c, fn, list[i], i))) i++;
                return list.GetRange(0, i);
            });
            p.Method(l, "skip_while", "fn(item, index?)", "The items after those at the start for which fn(item, index) is true.", l, (t, c) =>
            {
                var list = L(t);
                ICallable fn = c.Fn(0);
                int i = 0;
                while (i < list.Count && Values.Truthy(Apply(c, fn, list[i], i))) i++;
                return list.GetRange(i, list.Count - i);
            });
            p.Method(l, "window", "size: number, step?: number", "Overlapping runs of size items, each starting step items after the last (1 by default): [1, 2, 3]->window(2) is [[1, 2], [2, 3]].", l, (t, c) =>
            {
                var list = L(t);
                int size = c.Int(0), step = c.Int(1, 1);
                if (size < 1) throw c.Error($"->window() needs a size of at least 1, not {size}.", ErrorTypes.Argument);
                if (step < 1) throw c.Error($"->window() needs a step of at least 1, not {step}.", ErrorTypes.Argument);
                var windows = new List<object>();
                for (int start = 0; start + size <= list.Count; start += step) windows.Add(list.GetRange(start, size));
                return windows;
            });
            p.Method(l, "split", "separator", "The list cut into lists at each separator item, which is dropped: ['tea', 'milk', '', 'juice']->split('') is [['tea', 'milk'], ['juice']]. The separator is a value (matched with ==) or a check such as .is_empty() or fn(item). Separators next to each other, or at the start or end, give empty lists.", l, (t, c) =>
            {
                object separator = Values.Unwrap(c.Arg(0));
                ICallable check = separator as ICallable;
                var parts = new List<object>();
                var part = new List<object>();
                foreach (object item in L(t))
                {
                    bool cut = check != null ? Values.Truthy(c.Call(check, item)) : Values.LooseEquals(item, separator);
                    if (!cut) { part.Add(item); continue; }
                    parts.Add(part);
                    part = new List<object>();
                }
                parts.Add(part);
                return parts;
            });
            p.Method(l, "replace_at", "index: number, item", "A new list with the item at index replaced; negative counts from the end.", l, (t, c) =>
            {
                var copy = L(t).ToList();
                int i = c.Int(0);
                if (i < 0) i += copy.Count;
                if (i < 0 || i >= copy.Count) throw c.Error($"->replace_at() needs an index from {-copy.Count} to {copy.Count - 1}, but got {c.Int(0)}.", ErrorTypes.Argument);
                copy[i] = c.Arg(1);
                return copy;
            });
        }

        private static void RegisterMoreMapMethods(PackageBuilder p)
        {
            string m = KType.Map;
            p.Method(m, "reject", "fn(value, key?)", "The entries for which fn(value, key) is false.", m, (t, c) =>
                M(t).Where(kv => !Values.Truthy(c.Call(c.Fn(0), kv.Value, kv.Key))).ToDictionary(kv => kv.Key, kv => kv.Value, M(t).Comparer));
            p.Method(m, "any", "fn(value, key?)", "True when fn(value, key) is true for any entry.", KType.Bool, (t, c) => M(t).Any(kv => Values.Truthy(c.Call(c.Fn(0), kv.Value, kv.Key))));
            p.Method(m, "all", "fn(value, key?)", "True when fn(value, key) is true for every entry.", KType.Bool, (t, c) => M(t).All(kv => Values.Truthy(c.Call(c.Fn(0), kv.Value, kv.Key))));
            p.Method(m, "find", "fn(value, key?)", "The first entry for which fn(value, key) is true, as { key, value }, or null.", KType.Map, (t, c) =>
            {
                foreach (var kv in M(t))
                    if (Values.Truthy(c.Call(c.Fn(0), kv.Value, kv.Key))) return new Dictionary<string, object> { ["key"] = kv.Key, ["value"] = kv.Value };
                return null;
            });
            p.Method(m, "reduce", "fn(total, value, key?), initial?", "Combines the entries into one value: fn(total, value, key) gives the next total, starting from initial. Without initial, the first value is the first total, as a list's ->reduce() does; an empty map then gives null.", KType.Any, (t, c) =>
            {
                bool started = c.Has(1);
                object total = started ? c.Arg(1) : null;
                foreach (var kv in M(t))
                {
                    total = started ? c.Call(c.Fn(0), total, kv.Value, kv.Key) : kv.Value;
                    started = true;
                }
                return total;
            });
            p.Method(m, "map_keys", "fn(key, value?)", "A new map with each key replaced by fn(key, value). A later entry wins when two get the same key.", m, (t, c) =>
            {
                var result = new Dictionary<string, object>(M(t).Comparer);
                foreach (var kv in M(t)) result[Values.ToStr(c.Call(c.Fn(0), kv.Key, kv.Value))] = kv.Value;
                return result;
            });
            p.Method(m, "sort", "by: fn(value, key?), order?: asc|desc", "A copy with its entries sorted by by: fn(value, key), as a list's ->sort(by:) is; order: desc puts the largest first.", m, (t, c) =>
            {
                var keyed = M(t).Select(kv => (kv, k: c.Call(c.Fn(0), kv.Value, kv.Key))).ToList();
                bool desc = c.Str(1, "asc").Equals("desc", StringComparison.OrdinalIgnoreCase);
                var sorted = desc ? keyed.OrderByDescending(e => e.k, Values.Comparer("sort")) : keyed.OrderBy(e => e.k, Values.Comparer("sort"));
                var result = new Dictionary<string, object>(M(t).Comparer);
                foreach (var e in sorted) result[e.kv.Key] = e.kv.Value;
                return result;
            });
        }
    }
}

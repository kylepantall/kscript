using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using KScript.Metadata;
using KScript.Syntax.Text;

namespace KScript.Runtime
{
    public sealed partial class CorePackage
    {
        /// <summary>Calls f with an item, and its index too when f can take one: @greet(who) gets only the item.</summary>
        private static object Apply(CallContext c, ICallable f, object item, int index)
        {
            // A pick from ->combinations() or ->permutations() fills a function that names one parameter per picked item:
            // ->combinations(2)->count_of(fn(left, right) => ...) gets the two picked items, and ->combinations(3) fills fn(first, second, third).
            if (Values.Unwrap(item) is Arrangement picked && picked.Count >= 2 && ParameterCount(f) == picked.Count)
                return c.Call(f, picked.ToArray());
            return TakesIndex(f) ? c.Call(f, item, (double)index) : c.Call(f, item);
        }

        /// <summary>How many parameters a script's function names; null for a built-in one.</summary>
        private static int? ParameterCount(ICallable f) => f switch
        {
            Lambda l => l.Parameters.Count,
            UserFunction u => u.Parameters.Count,
            _ => null,
        };

        private static bool TakesIndex(ICallable f) => f switch
        {
            UserFunction u => u.Parameters.Count >= 2,
            NativeFunction => false,
            _ => true,
        };

        private static List<object> L(object target) => (List<object>)target;

        // Kept so compiled code can tell these are the methods a call found, and do what they do without binding (see Module.CoreMethods).
        internal static readonly MethodHandler AnyToString = (t, c) => Values.ToStr(t);
        internal static readonly MethodHandler ListCount = (t, c) =>
            c.Has(0) ? throw c.Error("->count() takes no arguments. To count the items that match, use ->count_of(fn).", ErrorTypes.Argument) : (double)L(t).Count;
        internal static readonly MethodHandler MapHas = (t, c) => M(t).ContainsKey(c.Str(0));
        internal static readonly MethodHandler MapCount = (t, c) => (double)M(t).Count;
        private static Dictionary<string, object> M(object target) => (Dictionary<string, object>)target;
        private static string S(object target) => (string)target;
        /// <summary>The items (or fn of each, when the call passes one) combined with op from seed, exactly for whole numbers: ->sum() and ->product().</summary>
        private static object Fold(List<object> items, CallContext c, string op, double seed)
        {
            object total = seed;
            foreach (object item in items)
            {
                object value = Values.Unwrap(c.Has(0) ? c.Call(c.Fn(0), item) : item);
                if (value is not System.Numerics.BigInteger) value = Values.ToNumber(value, c.Display);
                total = WholeNumbers.Apply(op, total, value, c.Display);
            }
            return total;
        }

        private static double N(object target) => target is System.Numerics.BigInteger big ? (double)big : (double)target;
        private static DateTime D(object target) => (DateTime)target;

        /// <summary>The .NET format for a date_format argument: a date_format value, or text that is one (checked, with the reason when it isn't).</summary>
        private static string DateFormatOf(object value) =>
            DateFormatType.DotNet(value is NativeText { TypeName: "date_format" } format ? format : (NativeText)Native("date_format", Values.ToStr(value)));

        private static string ErrorName(CallContext c, object type) => Values.Unwrap(type) switch
        {
            ErrorType t => t.Name,
            string s => s,
            _ => throw c.Error($"->is() takes an error type, such as NotFound or 'NotFound', not {Values.Describe(type)}.", ErrorTypes.Type),
        };

        private static int Clamp(int i, int count) => Math.Clamp(i < 0 ? i + count : i, 0, count);

        /// <summary>
        /// A place to cut text, moved back when it falls inside a character that takes two places (an emoji, say),
        /// so no method hands back half of one.
        /// </summary>
        private static int Whole(string text, int at) =>
            at > 0 && at < text.Length && char.IsLowSurrogate(text[at]) && char.IsHighSurrogate(text[at - 1]) ? at - 1 : at;

        /// <summary>The characters of text as a reader sees them: an emoji, or a letter with its accents, is one.</summary>
        private static List<string> Characters(string text)
        {
            // Plain text (no line breaks, surrogates or combining marks): each char is one character, and ASCII ones come
            // from a table, so ->chars() on a long line in a loop stays cheap.
            if (IsPlain(text))
            {
                var plain = new List<string>(text.Length);
                foreach (char ch in text) plain.Add(ch < 128 ? Ascii[ch] : ch.ToString());
                return plain;
            }
            var characters = new List<string>();
            TextElementEnumerator each = StringInfo.GetTextElementEnumerator(text);
            while (each.MoveNext()) characters.Add(each.GetTextElement());
            return characters;
        }

        private static readonly string[] Ascii = Enumerable.Range(0, 128).Select(i => ((char)i).ToString()).ToArray();

        /// <summary>Text whose every char is a whole character: no \r (\r\n is one), surrogates, or marks and joiners that combine with the one before.</summary>
        private static bool IsPlain(string text)
        {
            foreach (char ch in text)
            {
                if (ch < 128) { if (ch == '\r') return false; continue; }
                if (char.IsSurrogate(ch) || ch is '\u200D' or >= '\uFE00' and <= '\uFE0F') return false;
                UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(ch);
                if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format) return false;
                // Hangul jamo combine into syllables.
                if (ch is >= '\u1100' and <= '\u11FF') return false;
            }
            return true;
        }

        /// <summary>Text without the given characters at its ends. Works by whole characters, so trimming one emoji never cuts another.</summary>
        private static string Trim(string text, string characters, bool start, bool end)
        {
            var remove = new HashSet<Rune>(characters.EnumerateRunes());
            int from = 0, to = text.Length;
            while (start && from < to && Rune.DecodeFromUtf16(text.AsSpan(from, to - from), out Rune first, out int used) == System.Buffers.OperationStatus.Done && remove.Contains(first)) from += used;
            while (end && to > from && Rune.DecodeLastFromUtf16(text.AsSpan(from, to - from), out Rune last, out int used) == System.Buffers.OperationStatus.Done && remove.Contains(last)) to -= used;
            return text.Substring(from, to - from);
        }

        private static string Pad(string text, int width, string with, bool left)
        {
            string fill = Characters(with).FirstOrDefault() ?? " ";
            string padding = string.Concat(Enumerable.Repeat(fill, Math.Max(0, width - text.Length)));
            return left ? padding + text : text + padding;
        }

        private static void RegisterMethods(PackageBuilder p)
        {
            // Any value.
            Conversions.Register(p);
            p.Method(KType.Any, "type", "", "Returns the value's type name. A list with one element type returns its type followed by `[]`, such as `number[]`. Mixed or untyped empty lists return `any[]`. A record returns its declared type name.", KType.String, (t, c) => Shapes.RuntimeTypeName(t));
            p.Method(KType.Any, "to_string", "", "The value as text.", KType.String, AnyToString);
            p.Method(KType.Any, "is_null", "", "True when the value is null.", KType.Bool, (t, c) => t == null);
            p.Method(KType.Any, "or", "fallback", "The value if it is truthy, otherwise fallback.", KType.Any, (t, c) => Values.Truthy(t) ? t : c.Arg(0));
            p.Method(KType.Fn, "call", "args...", "Calls the function with these arguments.", KType.Any, (t, c) =>
            {
                // $f->call(1, 2) for fn(a) => ...: the 2 has nowhere to go, as with $f(1, 2).
                if (t is Lambda lambda && (c.Named == null || c.Named.Count == 0) && c.Args.Count > lambda.Parameters.Count)
                    throw new KScriptException(Lambda.TooManyArguments("This fn", lambda.Parameters.Count, c.Args.Count), ErrorTypes.Argument).AtArgument(null, lambda.Parameters.Count);
                return c.Interpreter.Call((ICallable)t, c.Args.ToList(), c.Named, c.Scope, c.Module);
            });
            p.Method(KType.Bool, "not", "", "The opposite bool.", KType.Bool, (t, c) => !(bool)t);

            // Caught errors and error types.
            p.Method(KType.Error, "is", "type", "True when the error is this type or one that extends it: $err->is(NotFound), $err->is(IO).", KType.Bool, (t, c) => ((ErrorValue)t).Is(ErrorName(c, c.Arg(0))));
            p.Method(KType.Error, "chain", "", "The error's type and the types it extends, nearest first: ['NotFound', 'Validation', 'Error'].", KType.List, (t, c) => ErrorTypes.Chain(((ErrorValue)t).Exception).Cast<object>().ToList());
            foreach (var f in ErrorType.ValueFields)
                p.Field(KType.ErrorType, f.Name, f.Type, f.Description);
            foreach (var m in ErrorType.Methods)
                p.Method(KType.ErrorType, m.Name, m.Params, m.Description, m.Returns, (t, c) => ((ErrorType)t).TryCallMethod(c, m.Name, out object r) ? r : null);

            RegisterListMethods(p);
            RegisterMoreListMethods(p);
            RegisterMapMethods(p);
            RegisterMoreMapMethods(p);
            RegisterNumberMethods(p);
            RegisterDateMethods(p);
            RegisterMoreDateMethods(p);
            RegisterStringMethods(p);
            RegisterNativeMethods(p);
            RegisterSequenceMethods(p);
            RegisterShapeMethods(p);
            RegisterSetMethods(p);
        }

        private static void RegisterListMethods(PackageBuilder p)
        {
            string l = KType.List;
            p.Method(l, "count", "", "The number of items.", KType.Number, ListCount);
            p.Method(l, "count_of", "match", "Counts items for which a function is true, or items equal to a value using ==.", KType.Number, (t, c) =>
                Values.Unwrap(c.Arg(0)) is ICallable predicate ? (double)L(t).Where((x, i) => Values.Truthy(Apply(c, predicate, x, i))).Count() : (double)L(t).Count(x => Values.LooseEquals(x, c.Arg(0))));
            p.Method(l, "is_empty", "", "True when the list has no items.", KType.Bool, (t, c) => L(t).Count == 0);
            p.Method(l, "first", "", "The first item, or null.", KType.Any, (t, c) => L(t).Count > 0 ? L(t)[0] : null);
            p.Method(l, "last", "", "The last item, or null.", KType.Any, (t, c) => L(t).Count > 0 ? L(t)[^1] : null);
            p.Method(l, "at", "index: number", "The item at an index; negative counts from the end.", KType.Any, (t, c) =>
            {
                var list = L(t);
                int i = c.Int(0);
                if (i < 0) i += list.Count;
                return i >= 0 && i < list.Count ? list[i] : null;
            });
            p.Method(l, "filter", "fn(item, index?)", "The items for which fn(item, index) is true.", l, (t, c) => ListFilters.Where(L(t), (x, i) => Values.Truthy(Apply(c, c.Fn(0), x, i))));
            p.Method(l, "reject", "fn(item, index?)", "The items for which fn is false.", l, (t, c) => ListFilters.Where(L(t), (x, i) => !Values.Truthy(Apply(c, c.Fn(0), x, i))));
            p.Method(l, "map", "fn(item, index?)", "A new list with fn(item, index) applied to each item.", l, (t, c) => L(t).Select((x, i) => Apply(c, c.Fn(0), x, i)).ToList());
            p.Method(l, "flat_map", "fn(item, index?)", "Maps each item, then spreads each result list by one level.", l, (t, c) =>
            {
                ICallable fn = c.Fn(0);
                return L(t).SelectMany((item, index) => FlattenItem(Apply(c, fn, item, index))).ToList();
            });
            p.Method(l, "partition", "fn(item, index?)", "Returns [matching, remaining], testing each item once.", l, (t, c) =>
            {
                var items = L(t);
                ICallable fn = c.Fn(0);
                var matching = new List<object>();
                var remaining = new List<object>();
                for (int i = 0; i < items.Count; i++)
                    (Values.Truthy(Apply(c, fn, items[i], i)) ? matching : remaining).Add(items[i]);
                if (matching.Count == 0 || remaining.Count == 0)
                {
                    string type = Shapes.ListElementType(items);
                    if (matching.Count == 0) ListFilters.RememberEmptyType(matching, type);
                    if (remaining.Count == 0) ListFilters.RememberEmptyType(remaining, type);
                }
                return new List<object> { matching, remaining };
            });
            p.Method(l, "pluck", "key: Self.fields|Self.fields[]", "One field from each item, or a map of the selected fields for each item when given a list of keys.", l, Pluck).Info.KeepsBareWords = true;
            p.Method(l, "find", "fn(item, index?), last?: bool", "The first item for which fn(item, index) is true, or with last, the last one; null when none is.", KType.Any, (t, c) =>
            {
                int at = FindIndex(L(t), c, c.Fn(0), c.Bool(1));
                return at < 0 ? null : L(t)[at];
            });
            p.Method(l, "any", "fn(item, index?)?", "True when fn is true for any item (or, without fn, if the list isn't empty).", KType.Bool, (t, c) =>
                c.Has(0) ? L(t).Where((x, i) => Values.Truthy(Apply(c, c.Fn(0), x, i))).Any() : L(t).Count > 0);
            p.Method(l, "all", "fn(item, index?)", "True when fn is true for every item.", KType.Bool, (t, c) => L(t).Select((x, i) => Values.Truthy(Apply(c, c.Fn(0), x, i))).All(b => b));
            p.Method(l, "each", "fn(item, index?)", "Calls fn for each item and returns the list.", l, (t, c) =>
            {
                var list = L(t);
                for (int i = 0; i < list.Count; i++) Apply(c, c.Fn(0), list[i], i);
                return list;
            }).Info.IgnoresCallbackResult = true;
            p.Method(l, "reduce", "fn(total, item), initial?", "Combines the items into one value: fn(total, item) gives the next total from the last one and the next item, starting from initial: [1, 2, 3]->reduce(fn(total, n) => $total + $n, 10) is 16. Without initial, the first item is the first total, as ->scan() does; an empty list then gives null.", KType.Any, (t, c) =>
            {
                bool started = c.Has(1);
                object total = started ? c.Arg(1) : null;
                foreach (object item in L(t))
                {
                    total = started ? c.Call(c.Fn(0), total, item) : item;
                    started = true;
                }
                return total;
            });
            p.Method(l, "sort", "compare?: fn(a, b), by?: fn(item), order?: asc|desc", "A sorted copy: by: fn(item) gives the key to sort on, ->sort(by: .name), and order: desc puts the largest first. A compare fn(a, b) gives negative, 0 or positive instead.", l, (t, c) =>
            {
                var copy = L(t).ToList();
                bool desc = c.Str(2, "asc").Equals("desc", StringComparison.OrdinalIgnoreCase);
                if (c.Has(0) && c.Arg(0) != null)
                {
                    if (c.Has(1) && c.Arg(1) != null) throw c.Error($"{c.Display} takes a compare fn or by:, not both.", ErrorTypes.Argument);
                    ICallable cmp = c.Fn(0);
                    var compare = Comparer<object>.Create((a, b) => Math.Sign(Values.ToNumber(c.Call(cmp, a, b), c.Display)));
                    return (desc ? copy.OrderByDescending(x => x, compare) : copy.OrderBy(x => x, compare)).ToList();
                }
                if (c.Has(1) && c.Arg(1) != null)
                {
                    var keyed = copy.Select(x => (x, k: c.Call(c.Fn(1), x))).ToList();
                    return (desc ? keyed.OrderByDescending(e => e.k, Values.Comparer("sort")) : keyed.OrderBy(e => e.k, Values.Comparer("sort"))).Select(e => e.x).ToList();
                }
                return (desc ? copy.OrderByDescending(x => x, Values.Comparer("sort")) : copy.OrderBy(x => x, Values.Comparer("sort"))).ToList();
            });
            p.Method(l, "max", "by?: fn(item)", "The largest item, or the item with the largest by: fn(item): ->max(by: .score).", KType.Any, (t, c) =>
                c.Has(0) && c.Arg(0) != null ? ExtremeBy(t, c, max: true) : L(t).Count == 0 ? null : L(t).Aggregate((a, b) => Values.Compare(a, b, "max") >= 0 ? a : b));
            p.Method(l, "min", "by?: fn(item)", "The smallest item, or the item with the smallest by: fn(item): ->min(by: .price).", KType.Any, (t, c) =>
                c.Has(0) && c.Arg(0) != null ? ExtremeBy(t, c, max: false) : L(t).Count == 0 ? null : L(t).Aggregate((a, b) => Values.Compare(a, b, "min") <= 0 ? a : b));
            p.Method(l, "sum", "fn(item)?", "The total of the items (or of fn for each item).", KType.Number, (t, c) =>
                Fold(L(t), c, "+", 0.0));
            p.Method(l, "average", "fn(item)?", "The mean of the items (or of fn for each item), or null when empty.", KType.Number, (t, c) =>
                L(t).Count == 0 ? null : L(t).Average(x => Values.ToNumber(c.Has(0) ? c.Call(c.Fn(0), x) : x, c.Display)));
            p.Method(l, "group_by", "fn(item)", "A map from fn's result to the items that gave it.", KType.Map, (t, c) =>
            {
                var groups = new Dictionary<string, object>();
                foreach (object item in L(t))
                {
                    string key = Values.ToStr(c.Call(c.Fn(0), item));
                    if (!groups.TryGetValue(key, out object g)) groups[key] = g = new List<object>();
                    ((List<object>)g).Add(item);
                }
                return groups;
            });
            p.Method(l, "reverse", "", "A reversed copy.", l, (t, c) => { var copy = L(t).ToList(); copy.Reverse(); return copy; });
            p.Method(l, "join", "separator?", "The items joined into text (', ' by default).", KType.String, (t, c) => string.Join(c.Str(0, ", "), L(t).Select(Values.ToStr)));
            p.Method(l, "contains", "item", "True when the list contains the item.", KType.Bool, (t, c) => L(t).Any(x => Values.LooseEquals(x, c.Arg(0))));
            p.Method(l, "index_of", "item, last?: bool", "The index of an item (compared with ==), or of the first item for which a fn(item, index) is true; with last, the last one. -1 when there is none.", KType.Number, (t, c) =>
                (double)(Values.Unwrap(c.Arg(0)) is ICallable fn ? FindIndex(L(t), c, fn, c.Bool(1))
                    : c.Bool(1) ? L(t).FindLastIndex(x => Values.LooseEquals(x, c.Arg(0))) : L(t).FindIndex(x => Values.LooseEquals(x, c.Arg(0)))));
            p.Method(l, "slice", "start: number, end?: number", "The items from start up to (not including) end; negative positions count from the end.", l, (t, c) =>
            {
                var list = L(t);
                int start = Clamp(c.Int(0), list.Count);
                int end = Math.Max(start, Clamp(c.Int(1, list.Count), list.Count));
                return list.GetRange(start, end - start);
            });
            p.Method(l, "take", "count: number", "The first count items.", l, (t, c) => L(t).Take(c.Int(0)).ToList());
            p.Method(l, "skip", "count: number", "All but the first count items.", l, (t, c) => L(t).Skip(c.Int(0)).ToList());
            p.Method(l, "unique", "by?: fn(item, index?)", "The list without duplicates, using strict equality (===), or keeping the first item for each by: fn(item, index) key: ->unique(by: .email).", l, (t, c) =>
            {
                var list = L(t);
                ICallable fn = c.Has(0) && c.Arg(0) != null ? c.Fn(0) : null;
                var keys = new List<object>();
                return ListFilters.Where(list, (item, index) =>
                {
                    object key = fn == null ? item : Apply(c, fn, item, index);
                    if (keys.Any(seen => Values.StrictEquals(seen, key))) return false;
                    keys.Add(key);
                    return true;
                });
            });
            p.Method(l, "push", "items...", "A new list with items added to the end.", l, (t, c) => L(t).Concat(c.Args).ToList());
            p.Method(l, "prepend", "items...", "A new list with items added to the start.", l, (t, c) => c.Args.Concat(L(t)).ToList());
            p.Method(l, "insert", "index: number, item", "A new list with item inserted at index.", l, (t, c) =>
            {
                var copy = L(t).ToList();
                copy.Insert(Clamp(c.Int(0), copy.Count), c.Arg(1));
                return copy;
            });
            p.Method(l, "pop", "", "A new list without its last item.", l, (t, c) => L(t).Take(Math.Max(0, L(t).Count - 1)).ToList());
            p.Method(l, "remove", "item", "A new list without any items equal to item.", l, (t, c) => L(t).Where(x => !Values.LooseEquals(x, c.Arg(0))).ToList());
            p.Method(l, "remove_at", "index: number", "A new list without the item at index.", l, (t, c) =>
            {
                var copy = L(t).ToList();
                int i = c.Int(0);
                if (i < 0) i += copy.Count;
                if (i >= 0 && i < copy.Count) copy.RemoveAt(i);
                return copy;
            });
            p.Method(l, "flatten", "", "Lists inside the list are spread into it.", l, (t, c) => L(t).SelectMany(FlattenItem).ToList());
            p.Method(l, "chunk", "size: number", "The items in lists of size.", l, (t, c) =>
            {
                int size = Math.Max(1, c.Int(0));
                List<object> items = L(t);
                var chunks = new List<object>((items.Count + size - 1) / size);
                for (int i = 0; i < items.Count; i += size) chunks.Add(items.GetRange(i, Math.Min(size, items.Count - i)));
                return chunks;
            });
            p.Method(l, "zip", "other", "Pairs of items from both lists: [[a1, b1], [a2, b2]...].", l, (t, c) => L(t).Zip(c.List(0), (a, b) => (object)new List<object> { a, b }).ToList());
            p.Method(l, "to_map", "fn(item)", "A map with fn(item) as each item's key.", KType.Map, (t, c) =>
            {
                var map = new Dictionary<string, object>();
                foreach (object item in L(t)) map[Values.ToStr(c.Call(c.Fn(0), item))] = item;
                return map;
            });
        }

        private static IEnumerable<object> FlattenItem(object value) =>
            Values.Unwrap(value) is List<object> list ? list : new[] { value };

        private static object Pluck(object target, CallContext call)
        {
            string Key(object value) => Values.Unwrap(value) switch
            {
                string name => name,
                BareWord { Negated: false } word => word.Name,
                _ => throw call.Error($"->pluck() needs a field name or list of field names, but got {Values.Describe(value)}.", ErrorTypes.Argument),
            };

            object selector = Values.Unwrap(call.Need(0));
            if (selector is List<object> list)
            {
                var keys = list.Select(Key).Distinct(StringComparer.Ordinal).ToList();
                return L(target).Select(item => (object)keys.ToDictionary(key => key,
                    key => call.Interpreter.GetMember(item, key, call.Module), StringComparer.Ordinal)).ToList();
            }
            string key = Key(selector);
            return L(target).Select(item => call.Interpreter.GetMember(item, key, call.Module)).ToList();
        }

        /// <summary>The index of the first (or last) item for which fn(item, index) is true, or -1. Indexes are the list's own.</summary>
        private static int FindIndex(List<object> list, CallContext c, ICallable fn, bool last)
        {
            if (last)
            {
                for (int i = list.Count - 1; i >= 0; i--) if (Values.Truthy(Apply(c, fn, list[i], i))) return i;
                return -1;
            }
            for (int i = 0; i < list.Count; i++) if (Values.Truthy(Apply(c, fn, list[i], i))) return i;
            return -1;
        }

        private static object ExtremeBy(object t, CallContext c, bool max)
        {
            var list = L(t);
            if (list.Count == 0) return null;
            ICallable f = c.Fn(0);
            object best = list[0];
            object bestKey = c.Call(f, best);
            foreach (object item in list.Skip(1))
            {
                object k = c.Call(f, item);
                int cmp = Values.Compare(k, bestKey, c.Name);
                if (max ? cmp > 0 : cmp < 0) { best = item; bestKey = k; }
            }
            return best;
        }

        private static void RegisterMapMethods(PackageBuilder p)
        {
            string m = KType.Map;
            p.Method(m, "keys", "", "The keys, as a list.", KType.List, (t, c) => M(t).Keys.Cast<object>().ToList());
            p.Method(m, "values", "", "The values, as a list.", KType.List, (t, c) => M(t).Values.ToList());
            p.Method(m, "entries", "", "The entries, as a list of { key, value } maps.", KType.List, (t, c) =>
                M(t).Select(kv => (object)new Dictionary<string, object> { ["key"] = kv.Key, ["value"] = kv.Value }).ToList());
            p.Method(m, "has", "key", "True when the key exists.", KType.Bool, MapHas);
            p.Method(m, "get", "key, default?", "The value for a key, or the default.", KType.Any, (t, c) => M(t).TryGetValue(c.Str(0), out object v) ? v : c.Arg(1));
            p.Method(m, "set", "key, value", "A new map with the key set.", m, (t, c) => new Dictionary<string, object>(M(t)) { [c.Str(0)] = c.Arg(1) });
            p.Method(m, "remove", "key", "A new map without the key.", m, (t, c) => { var copy = new Dictionary<string, object>(M(t)); copy.Remove(c.Str(0)); return copy; });
            p.Method(m, "merge", "other", "A new map with other's keys added or replaced.", m, (t, c) =>
            {
                var copy = new Dictionary<string, object>(M(t));
                foreach (var kv in c.Map(0)) copy[kv.Key] = kv.Value;
                return copy;
            });
            p.Method(m, "pick", "keys: Self.fields[]", "A copy containing only the given keys, in the original map's order.", m, (t, c) => SelectKeys(M(t), Keys(t, c), keep: true)).Info.KeepsBareWords = true;
            p.Method(m, "omit", "keys: Self.fields[]", "A copy without the given keys, in the original map's order.", m, (t, c) => SelectKeys(M(t), Keys(t, c), keep: false)).Info.KeepsBareWords = true;
            p.Method(m, "deep_merge", "other: map", "Recursively merges maps. The right value replaces lists, nulls, and other leaves.", m, (t, c) => DeepMerge(M(t), c.Map(0), c, 0));
            p.Method(m, "count", "", "The number of keys.", KType.Number, MapCount);
            p.Method(m, "is_empty", "", "True when the map has no keys.", KType.Bool, (t, c) => M(t).Count == 0);
            p.Method(m, "map", "fn(value, key?)", "A new map with fn(value, key) applied to each value.", m, (t, c) => M(t).ToDictionary(kv => kv.Key, kv => c.Call(c.Fn(0), kv.Value, kv.Key)));
            p.Method(m, "filter", "fn(value, key?)", "The entries for which fn(value, key) is true.", m, (t, c) => M(t).Where(kv => Values.Truthy(c.Call(c.Fn(0), kv.Value, kv.Key))).ToDictionary(kv => kv.Key, kv => kv.Value));
        }

        /// <summary>
        /// The keys ->pick() and ->omit() are given, written bare or quoted. On a record they are Self.fields[]: each
        /// must be one of its fields.
        /// </summary>
        private static List<string> Keys(object target, CallContext call)
        {
            var keys = call.List(0).Select(k => Values.Unwrap(k) is BareWord word ? word.Name : Values.ToStr(k)).ToList();
            if (Values.Unwrap(target) is Record record)
            {
                foreach (string key in keys.Where(k => record.Type.Field(k) == null))
                {
                    var names = record.Type.Fields.Select(f => f.Name).ToList();
                    string close = Spelling.Closest(key, names);
                    throw call.Error($"{record.Type.Name} has no field '{key}'." + (close != null ? $" Did you mean {close}?" : $" Its fields are: {string.Join(", ", names)}."), ErrorTypes.Argument);
                }
            }
            return keys;
        }

        private static Dictionary<string, object> SelectKeys(Dictionary<string, object> map, IEnumerable<object> keys, bool keep)
        {
            var requested = keys.Select(Values.ToStr).ToHashSet(map.Comparer);
            return map.Where(entry => requested.Contains(entry.Key) == keep).ToDictionary(entry => entry.Key, entry => entry.Value, map.Comparer);
        }

        private static Dictionary<string, object> DeepMerge(Dictionary<string, object> left, Dictionary<string, object> right, CallContext call, int depth)
        {
            if (depth >= 128) throw call.Error("Maps are nested too deeply to merge.", ErrorTypes.Argument);
            var result = new Dictionary<string, object>(left, left.Comparer);
            foreach (var entry in right)
            {
                result[entry.Key] = result.TryGetValue(entry.Key, out object current) && current is Dictionary<string, object> a
                    && entry.Value is Dictionary<string, object> b ? DeepMerge(a, b, call, depth + 1) : entry.Value;
            }
            return result;
        }

        /// <summary>->bits(and:|or:|xor:|shift:, invert): one bitwise step on a whole number, as a 64-bit signed integer.</summary>
        private static object Bits(object number, CallContext c)
        {
            System.Numerics.BigInteger Whole(object value, string what)
            {
                if (WholeNumbers.TryWhole(value, out System.Numerics.BigInteger whole)) return whole;
                throw c.Error($"->bits() works on whole numbers, but {what} is {(value is double d ? Values.FormatNumber(d) : Values.Describe(value))}. Round it first: ->round().", ErrorTypes.Argument);
            }
            System.Numerics.BigInteger self = Whole(number, "the number");
            string[] names = { "and", "or", "xor", "shift" };
            object[] given = names.Select((name, i) => c.Arg(i, name)).ToArray();
            bool flip = c.Arg(4, "invert") is true;
            int count = given.Count(v => v != null) + (flip ? 1 : 0);
            if (count == 0) throw c.Error("->bits() needs one of and:, or:, xor:, shift: or invert, as in 12->bits(and: 10).", ErrorTypes.Argument);
            if (count > 1) throw c.Error("->bits() does one step at a time: call it again for the next, as in $flags->bits(and: 12)->bits(invert).", ErrorTypes.Argument);
            if (flip) return WholeNumbers.Settle(~self);
            int which = Array.FindIndex(given, v => v != null);
            System.Numerics.BigInteger other = Whole(Values.Unwrap(given[which]), names[which] + ":");
            if (which < 3) return WholeNumbers.Settle(which == 0 ? self & other : which == 1 ? self | other : self ^ other);
            // Shifting right past every bit leaves 0, or -1 for a negative number; left past the limit stops with Limit.
            if (other < 0) return WholeNumbers.Settle(-other > self.GetBitLength() ? (self.Sign < 0 ? -1 : 0) : self >> (int)-other);
            if (self.IsZero) return 0.0;
            if (other + self.GetBitLength() > WholeNumbers.MaxBits) return WholeNumbers.Settle(System.Numerics.BigInteger.One << (WholeNumbers.MaxBits + 1));
            return WholeNumbers.Settle(self << (int)other);
        }

        private static void RegisterNumberMethods(PackageBuilder p)
        {
            string n = KType.Number;
            p.Method(n, "round", "digits?: number", "Rounded to a number of decimal places (0 by default).", n, (t, c) => t is System.Numerics.BigInteger ? t : Math.Round(N(t), Math.Clamp(c.Int(0, 0), 0, 15), MidpointRounding.AwayFromZero));
            p.Method(n, "floor", "", "Rounded down.", n, (t, c) => t is System.Numerics.BigInteger ? t : Math.Floor(N(t)));
            p.Method(n, "ceil", "", "Rounded up.", n, (t, c) => t is System.Numerics.BigInteger ? t : Math.Ceiling(N(t)));
            p.Method(n, "abs", "", "Without its sign.", n, (t, c) => t is System.Numerics.BigInteger big ? WholeNumbers.Settle(System.Numerics.BigInteger.Abs(big)) : Math.Abs(N(t)));
            p.Method(n, "min", "other: number", "The smaller of the two.", n, (t, c) => Math.Min(N(t), c.Num(0)));
            p.Method(n, "max", "other: number", "The larger of the two.", n, (t, c) => Math.Max(N(t), c.Num(0)));
            p.Method(n, "bits", "and|or|xor|shift?: number, invert?: bool",
                "Works on the number's bits, as a whole number: and: keeps the bits both have (12->bits(and: 10) is 8), or: the bits either has (15), xor: the bits only one has (6), shift: moves them left, or right when negative (1->bits(shift: 4) is 16), and invert flips every bit (5->bits(invert) is -6). One at a time.",
                n, (t, c) => Bits(Values.Unwrap(t), c));
            p.Method(n, "clamp", "min: number, max: number", "The number limited to min..max.", n, (t, c) =>
            {
                double min = c.Num(0), max = c.Num(1);
                if (min > max) throw c.Error($"->clamp() needs min ({Values.FormatNumber(min)}) to be at most max ({Values.FormatNumber(max)}).", ErrorTypes.Argument);
                return Math.Clamp(N(t), min, max);
            });
            p.Method(n, "to_date", "", "Reads the number as a Unix timestamp, seconds since 1970-01-01 UTC: 1795996800->to_date() is 30 November 2026. ->timestamp() turns a date back into one.", KType.Date, (t, c) =>
            {
                double seconds = N(t);
                // DateTimeOffset holds years 0001 to 9999.
                if (double.IsNaN(seconds) || seconds < -62_135_596_800 || seconds > 253_402_300_799) throw c.Error($"{Values.ToStr(t)} is not a Unix timestamp (seconds since 1970).", ErrorTypes.Format);
                return DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds * 1000)).LocalDateTime;
            });
            p.Method(n, "to_number", "default?", "The number itself.", n, (t, c) => t is System.Numerics.BigInteger ? t : N(t));
            p.Method(n, "to_int", "", "The whole-number part.", n, (t, c) => t is System.Numerics.BigInteger ? t : Math.Truncate(N(t)));
            p.Method(n, "format", "pattern?", "Formats the number (.NET format, N0 by default: 1,234).", KType.String, (t, c) =>
            {
                try
                {
                    return N(t).ToString(c.Str(0, "N0"), CultureInfo.InvariantCulture);
                }
                catch (FormatException)
                {
                    throw c.Error($"'{c.Str(0)}' isn't a number format. Use one such as N2 (1,234.50), 0.00 or P0.", ErrorTypes.Argument);
                }
            });
            p.Method(n, "increment", "", "The number plus 1.", n, (t, c) => N(t) + 1);
            p.Method(n, "decrement", "", "The number minus 1.", n, (t, c) => N(t) - 1);
            p.Method(n, "is_even", "", "True when the number is even.", KType.Bool, (t, c) => t is System.Numerics.BigInteger big ? big.IsEven : N(t) % 2 == 0);
            p.Method(n, "is_odd", "", "True when the number is odd.", KType.Bool, (t, c) => t is System.Numerics.BigInteger big ? !big.IsEven : Math.Abs(N(t) % 2) == 1);
            p.Method(n, "times", "fn(i)", "Calls fn(i) for i from 0 up to the number, and returns the results.", KType.List, (t, c) =>
                Enumerable.Range(0, Math.Max(0, (int)N(t))).Select(i => c.Call(c.Fn(0), (double)i)).ToList());
        }

        private static void RegisterDateMethods(PackageBuilder p)
        {
            string d = KType.Date;
            p.Method(d, "format", "pattern?: date_format", "Writes the date the way a date_format says: ->format(dd-MM-yyyy), ->format('d MMMM yyyy') or ->format('HH:mm'). yyyy-MM-dd by default.", KType.String, (t, c) =>
                D(t).ToString(c.Has(0) && c.Arg(0) != null ? DateFormatOf(c.Arg(0)) : "yyyy-MM-dd", CultureInfo.InvariantCulture));
            p.Field(d, "year", KType.Number, "The year.", (t, _) => (double)D(t).Year);
            p.Field(d, "month", KType.Number, "The month, 1 to 12.", (t, _) => (double)D(t).Month);
            p.Field(d, "day", KType.Number, "The day of the month.", (t, _) => (double)D(t).Day);
            p.Field(d, "hour", KType.Number, "The hour, 0 to 23.", (t, _) => (double)D(t).Hour);
            p.Field(d, "minute", KType.Number, "The minute.", (t, _) => (double)D(t).Minute);
            p.Field(d, "second", KType.Number, "The second.", (t, _) => (double)D(t).Second);
            p.Field(d, "weekday", KType.String, "The day of the week, such as Monday.", (t, _) => D(t).DayOfWeek.ToString());
            p.Method(d, "add", CalendarCounts, "The date this many years, months, weeks and days later: ->add(months: 1, days: 2). Months and years keep the day of the month where they can (31 January plus a month is 28 or 29 February). For hours and minutes, add a duration: $date + 2h30m.", d, (t, c) => AddCalendar(D(t), c, 1));
            p.Method(d, "subtract", CalendarCounts, "The date this many years, months, weeks and days earlier: ->subtract(days: 7). For hours and minutes, take away a duration: $date - 30m.", d, (t, c) => AddCalendar(D(t), c, -1));
            p.Method(d, "date", "", "The date at midnight.", d, (t, c) => D(t).Date);
            p.Method(d, "iso", "", "The date in ISO 8601 format.", KType.String, (t, c) => D(t).ToString("o", CultureInfo.InvariantCulture));
            p.Method(d, "timestamp", "", "Seconds since 1970-01-01 UTC.", KType.Number, (t, c) => (double)new DateTimeOffset(D(t)).ToUnixTimeSeconds());
        }

        private static void RegisterStringMethods(PackageBuilder p)
        {
            string s = KType.String;
            p.Method(s, "upper", "", "The text in upper case.", s, (t, c) => S(t).ToUpperInvariant());
            p.Method(s, "lower", "", "The text in lower case.", s, (t, c) => S(t).ToLowerInvariant());
            p.Method(s, "trim", "characters?, start?: bool, end?: bool", "The text without spaces (or the given characters) at either end, or only at the start or the end: ->trim(start), ->trim('/', end).", s, (t, c) =>
            {
                bool start = c.Bool(1), end = c.Bool(2);
                if (!start && !end) start = end = true;
                return c.Has(0) && c.Arg(0) != null ? Trim(S(t), c.Str(0), start, end) : start && end ? S(t).Trim() : start ? S(t).TrimStart() : S(t).TrimEnd();
            });
            p.Method(s, "count", "", "The number of characters.", KType.Number, (t, c) =>
                c.Has(0) ? throw c.Error("->count() takes no arguments. To count how often text occurs, use ->count_of(text).", ErrorTypes.Argument) : (double)S(t).Length);
            p.Method(s, "count_of", "match", "How many times a piece of text occurs.", KType.Number, (t, c) =>
                (double)(c.Str(0).Length == 0 ? 0 : (S(t).Length - S(t).Replace(c.Str(0), string.Empty, StringComparison.Ordinal).Length) / c.Str(0).Length));
            p.Method(s, "is_empty", "", "True when the text has zero characters.", KType.Bool, (t, c) => S(t).Length == 0);
            p.Method(s, "is_blank", "", "True when the text is empty or contains only whitespace.", KType.Bool, (t, c) => string.IsNullOrWhiteSpace(S(t)));
            p.Method(s, "contains", "text, ignore_case?: bool", "True when the text contains this text. With ignore_case: true, upper and lower case match.", KType.Bool, (t, c) => S(t).Contains(c.Str(0), CaseOf(c, 1)));
            p.Method(s, "starts_with", "text, ignore_case?: bool", "True when the text starts with this text. With ignore_case: true, upper and lower case match.", KType.Bool, (t, c) => S(t).StartsWith(c.Str(0), CaseOf(c, 1)));
            p.Method(s, "ends_with", "text, ignore_case?: bool", "True when the text ends with this text. With ignore_case: true, upper and lower case match.", KType.Bool, (t, c) => S(t).EndsWith(c.Str(0), CaseOf(c, 1)));
            p.Method(s, "strip", "prefix?: string, suffix?: string", "The text without one exact prefix, suffix or both, where present: 'v1.2'->strip(prefix: 'v'), 'a.txt'->strip(suffix: '.txt').", s, (t, c) =>
            {
                if (!c.Has(0) && !c.Has(1)) throw c.Error($"{c.Display} needs what to take off: prefix:, suffix: or both, such as ->strip(prefix: 'v').", ErrorTypes.Argument);
                string text = S(t);
                if (c.Has(0) && c.Arg(0) != null && text.StartsWith(c.Str(0), StringComparison.Ordinal)) text = text[c.Str(0).Length..];
                if (c.Has(1) && c.Arg(1) != null && text.EndsWith(c.Str(1), StringComparison.Ordinal)) text = text[..(text.Length - c.Str(1).Length)];
                return text;
            });
            p.Method(s, "normalize_unicode", "form?: NFC|NFD|NFKC|NFKD", "Normalizes Unicode using the given form (NFC by default).", s, (t, c) => S(t).Normalize(c.Str(0, "NFC") switch
            {
                "NFC" => NormalizationForm.FormC,
                "NFD" => NormalizationForm.FormD,
                "NFKC" => NormalizationForm.FormKC,
                "NFKD" => NormalizationForm.FormKD,
                _ => throw c.Error("Unicode normalization needs NFC, NFD, NFKC, or NFKD.", ErrorTypes.Argument),
            }));
            p.Method(s, "replace", "old, new, ignore_case?: bool", "The text with every old replaced by new. old can be a regex: ->replace(/\\s+/, ' '), and new can use its groups as $1 or ${name}. With ignore_case, plain text matches in any case.", s, (t, c) =>
                Values.Unwrap(c.Arg(0)) is RegexValue rx ? RegexValue.Run(rx, r => r.Replace(S(t), c.Str(1)))
                : c.Str(0).Length == 0 ? S(t) : S(t).Replace(c.Str(0), c.Str(1), CaseOf(c, 2)));
            p.Method(s, "split", "separator?", "The parts between each separator (or between spaces), as a list. The separator can be a regex: ->split(/\\s*,\\s*/).", "string[]", (t, c) =>
                (Values.Unwrap(c.Arg(0)) is RegexValue rx ? RegexValue.Run(rx, r => r.Split(S(t)))
                : c.Has(0) ? S(t).Split(c.Str(0)) : S(t).Split((char[])null, StringSplitOptions.RemoveEmptyEntries)).Cast<object>().ToList());
            p.Method(s, "lines", "", "The lines of the text, as a list.", "string[]", (t, c) => S(t).Replace("\r\n", "\n").Split('\n').Cast<object>().ToList());
            p.Method(s, "chars", "", "The characters, as a list.", "string[]", (t, c) => Characters(S(t)).ConvertAll(ch => (object)ch));
            p.Method(s, "index_of", "text, ignore_case?: bool, last?: bool", "Where text first occurs, or with last, where it last occurs; -1 when it doesn't. With ignore_case, upper and lower case match.", KType.Number, (t, c) =>
                (double)(c.Bool(2) ? S(t).LastIndexOf(c.Str(0), CaseOf(c, 1)) : S(t).IndexOf(c.Str(0), CaseOf(c, 1))));
            p.Method(s, "repeat", "count: number", "The text repeated count times.", s, (t, c) =>
                (double)Math.Max(0, c.Int(0)) * S(t).Length > 100_000_000 ? throw c.Error($"Repeating the text {c.Int(0)} times would make it too long.", ErrorTypes.Limit)
                : string.Concat(Enumerable.Repeat(S(t), Math.Max(0, c.Int(0)))));
            p.Method(s, "reverse", "", "The text backwards.", s, (t, c) => string.Concat(Characters(S(t)).AsEnumerable().Reverse()));
            p.Method(s, "first", "", "The first character.", s, (t, c) => Characters(S(t)).FirstOrDefault() ?? string.Empty);
            p.Method(s, "last", "", "The last character.", s, (t, c) => Characters(S(t)).LastOrDefault() ?? string.Empty);
            p.Method(s, "slice", "start: number, end?: number", "Part of the text; negative positions count from the end.", s, (t, c) =>
            {
                int start = Whole(S(t), Clamp(c.Int(0), S(t).Length));
                int end = Math.Max(start, Whole(S(t), Clamp(c.Int(1, S(t).Length), S(t).Length)));
                return S(t).Substring(start, end - start);
            });
            p.Method(s, "truncate", "length: number, suffix?", "Shortens the text to length, adding suffix (… by default).", s, (t, c) =>
            {
                int max = c.Int(0);
                return S(t).Length <= max ? S(t) : S(t).Substring(0, Whole(S(t), Math.Max(0, max))).TrimEnd() + c.Str(1, "…");
            });
            p.Method(s, "pad", "width: number, char?, start?: bool", "The text padded at the end to width, or at the start with start: '7'->pad(3, '0', start) is 007.", s, (t, c) => Pad(S(t), c.Int(0), c.Str(1, " "), left: c.Bool(2)));
            p.Method(s, "capitalize", "", "The text with its first letter upper-cased.", s, (t, c) => S(t).Length == 0 ? S(t) : char.ToUpperInvariant(S(t)[0]) + S(t).Substring(1));
            p.Method(s, "title", "", "The text in Title Case.", s, (t, c) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(S(t).ToLowerInvariant()));
            p.Method(s, "escape", "", "The text HTML-escaped.", s, (t, c) => Values.HtmlEscape(S(t)));
            p.Method(s, "url_encode", "", "The text escaped for a URL.", s, (t, c) => Uri.EscapeDataString(S(t)));
            p.Method(s, "url_decode", "", "URL-escaped text decoded.", s, (t, c) => Uri.UnescapeDataString(S(t)));
            foreach (var f in RecordType.ValueFields)
                p.Field(KType.Type, f.Name, f.Type, f.Description, (t, _) => ((IKObject)t).TryGetMember(f.Name, out object v)
                    ? v : throw new KScriptException($"{((IKObject)t).ToText()} is made from another type, so it has no .{f.Name}. It has ->check() and .name.", ErrorTypes.Name));
            foreach (var m in RecordType.Methods)
                p.Method(KType.Type, m.Name, m.Params, m.Description, m.Returns, (t, c) => ((IKObject)t).TryCallMethod(c, m.Name, out object r)
                    ? r : throw c.Error($"{((IKObject)t).ToText()} is made from another type, so it has no ->{m.Name}(). It has ->check() and .name.", ErrorTypes.Name));
            p.Method(s, "to_number", "default?", "The text as a number, or default when it isn't one.", KType.Number, (t, c) =>
                WholeNumbers.TryParseBig(S(t).Trim(), out object big) ? big : Values.TryNumber(S(t), out double d) ? d : c.Has(0) ? c.Arg(0) : throw c.Error($"'{S(t)}' is not a number. Pass a default: ->to_number(0).", ErrorTypes.Type));
            p.Method(s, "to_int", "default?", "The text as a whole number, or default when it isn't one.", KType.Number, (t, c) =>
                WholeNumbers.TryParseBig(S(t).Trim(), out object big) ? big : Values.TryNumber(S(t), out double d) ? Math.Truncate(d) : c.Has(0) ? c.Arg(0) : throw c.Error($"'{S(t)}' is not a number. Pass a default: ->to_int(0).", ErrorTypes.Type));
            p.Method(s, "to_bool", "", "Text such as 'true', 'false', 'yes', 'no', '1' or '0' as a bool.", KType.Bool, (t, c) =>
                Values.ParseBool(S(t)) ?? throw c.Error($"'{S(t)}' is not a true/false value.", ErrorTypes.Type));
            p.Method(s, "to_date", "format?: date_format", "Reads the text as a date: '2026-11-22'->to_date(), or with the way it is written, '22-11-2026'->to_date(dd-MM-yyyy).", KType.Date, (t, c) =>
            {
                if (c.Has(0) && c.Arg(0) != null)
                {
                    string format = DateFormatOf(c.Arg(0));
                    return DateTime.TryParseExact(S(t).Trim(), format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out DateTime exact)
                        ? exact : throw c.Error($"'{S(t)}' isn't a date written {Values.ToStr(c.Arg(0))}.", ErrorTypes.Format);
                }
                return Values.TryDate(S(t), out DateTime dt) ? dt : throw c.Error($"'{S(t)}' is not a date.", ErrorTypes.Format);
            });
            p.Method(s, "to_base64", "url?: bool", "The text encoded as base64. With url: true, it is URL-safe base64 without padding.", "base64", (t, c) =>
            {
                string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(S(t)));
                if (Values.Truthy(c.Arg(0, "url"))) b64 = b64.TrimEnd('=').Replace('+', '-').Replace('/', '_');
                return Native("base64", b64);
            });
            p.Method(s, "from_base64", "", "Base64 text decoded.", s, (t, c) => Encoding.UTF8.GetString(Convert.FromBase64String(S(t))));
            p.Method(s, "md5", "", "The MD5 hash of the text, in hex.", s, (t, c) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(S(t)))).ToLowerInvariant());
            p.Method(s, "sha256", "", "The SHA-256 hash of the text, in hex.", s, (t, c) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(S(t)))).ToLowerInvariant());
            RegisterTextMethods(p);
            // pattern is a regex (/^[a-z]+$/i, flags and all) or text holding one; either way a slow match stops after a second.
            p.Method(s, "matches", "pattern: regex", "True when the text matches a regular expression: ->matches(/^[a-z]+$/i).", KType.Bool, (t, c) =>
                RegexValue.Run(RegexValue.From(c.Arg(0), "->matches()"), r => r.IsMatch(S(t))));
            p.Method(s, "find_all", "pattern: regex", "Every match of a regular expression, as a list.", "string[]", (t, c) =>
                RegexValue.Run(RegexValue.From(c.Arg(0), "->find_all()"), r => r.Matches(S(t)).Select(m => (object)m.Value).ToList()));
        }
    }
}

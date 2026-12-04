using KScript.Metadata;

namespace KScript.Runtime
{
    public sealed partial class CorePackage
    {
        private static SetValue Set(object target) => (SetValue)target;

        /// <summary>The items of a set or a list given as another set: ->union(), ->is_subset(of:) and the rest.</summary>
        private static IEnumerable<object> OtherItems(CallContext c, int i) =>
            SetValue.ItemsOf(c.Need(i)) ?? throw c.Error($"{c.Display} needs a set or a list, but got {Values.Describe(c.Arg(i))}.", ErrorTypes.Argument);

        /// <summary>The other side of a set operation as a set, so each look-up in it is quick.</summary>
        private static SetValue OtherSet(CallContext c, int i) => Values.Unwrap(c.Need(i)) as SetValue ?? SetValue.Of(OtherItems(c, i));

        /// <summary>
        /// The list callbacks that make sense for a set. Each runs the list method on the set's items, in order, and a
        /// list it gives back is a set again (->map() drops the repeats it makes), except ->sort(), which is about order.
        /// </summary>
        private static readonly (string Name, string Parameters, string Returns, string Description)[] SetCallbacks =
        {
            ("all", "fn(item)", KType.Bool, "True when fn is true for every item: ->all(fn(name) => $name->count() > 2). An empty set gives true."),
            ("any", "fn(item)?", KType.Bool, "True when fn is true for any item, or without fn, when the set isn't empty."),
            ("average", "fn(item)?", KType.Number, "The mean of the items (or of fn for each item), or null when the set is empty."),
            ("count_by", "fn(item)", KType.Map, "A map from fn's result to how many items gave it."),
            ("each", "fn(item)", KType.Set, "Calls fn for each item, in the order they were added, and gives back the set."),
            ("filter", "fn(item)", KType.Set, "The items for which fn(item) is true, as a set."),
            ("find", "fn(item)", KType.Any, "The first item (in the order they were added) for which fn(item) is true, or null."),
            ("group_by", "fn(item)", KType.Map, "A map from fn's result to a list of the items that gave it."),
            ("join", "separator?", KType.String, "The items joined into text (', ' by default), in the order they were added."),
            ("map", "fn(item)", KType.Set, "A set of fn(item) for each item. Items that map to the same value become one."),
            ("max", "by?: fn(item)", KType.Any, "The largest item, or the item with the largest by: fn(item)."),
            ("min", "by?: fn(item)", KType.Any, "The smallest item, or the item with the smallest by: fn(item)."),
            ("reduce", "fn(total, item), initial?", KType.Any, "Combines the items, in the order they were added, into one value: fn(total, item) gives the next total, starting from initial."),
            ("reject", "fn(item)", KType.Set, "The items for which fn(item) is false, as a set."),
            ("sort", "compare?: fn(a, b), by?: fn(item), order?: asc|desc", KType.List, "The items as a sorted list: by: fn(item) gives the key and order: desc puts the largest first."),
            ("sum", "fn(item)?", KType.Number, "The total of the items (or of fn for each item)."),
        };

        private static void RegisterSetMethods(PackageBuilder p)
        {
            string s = KType.Set;
            p.Method(s, "count", "", "How many items the set has.", KType.Number, (t, c) => (double)Set(t).Count);
            p.Method(s, "is_empty", "", "True when the set has no items.", KType.Bool, (t, c) => Set(t).Count == 0);
            p.Method(s, "contains", "item", "True when the item is in the set, matched with ===. It stays quick however big the set gets, and so does item in $set.", KType.Bool, (t, c) => Set(t).Contains(c.Arg(0)));
            p.Method(s, "add", "items...", "A new set with the items added. An item the set has already is left where it is.", s, (t, c) => Set(t).AddAll(c.Args));
            p.Method(s, "remove", "items...", "A new set without the items. An item the set doesn't have is ignored.", s, (t, c) => Set(t).RemoveAll(c.Args));
            p.Method(s, "union", "other: set|list", "The items of both: this set's first, then the new ones from other. $set + $other gives this too.", s, (t, c) => Set(t).AddAll(OtherItems(c, 0)));
            p.Method(s, "intersect", "other: set|list", "The items that are in other too, in this set's order.", s, (t, c) =>
            {
                SetValue other = OtherSet(c, 0);
                return Set(t).Keep(other.Contains);
            });
            p.Method(s, "difference", "other: set|list, symmetric?: bool", "The items that aren't in other, as $set - $other gives. With symmetric, the items in exactly one of the two: this set's, then other's.", s, (t, c) =>
            {
                SetValue mine = Set(t);
                SetValue other = OtherSet(c, 0);
                SetValue left = mine.Keep(item => !other.Contains(item));
                return c.Bool(1) ? left.AddAll(other.Where(item => !mine.Contains(item))) : left;
            });
            p.Method(s, "is_subset", "of: set|list, strict?: bool", "True when every item is also in of. With strict, of must have at least one item more. Turn it round for a superset: $big->is_subset(of: $small) asks the other way.", KType.Bool, (t, c) =>
            {
                SetValue mine = Set(t);
                SetValue other = OtherSet(c, 0);
                return mine.All(other.Contains) && (!c.Bool(1) || other.Count > mine.Count);
            });
            p.Method(s, "overlaps", "other: set|list", "True when the two share at least one item. not $a->overlaps($b) is true when they have nothing in common.", KType.Bool, (t, c) =>
            {
                SetValue mine = Set(t);
                return OtherItems(c, 0).Any(mine.Contains);
            });

            foreach ((string name, string parameters, string returns, string description) in SetCallbacks)
            {
                MethodDefinition list = p.Registered(KType.List, name) ?? throw new InvalidOperationException($"Sets borrow ->{name}() from lists, which don't have it.");
                MethodDefinition borrowed = p.Method(s, name, parameters, description, returns, (t, c) =>
                {
                    SetValue set = Set(t);
                    object result = list.Handler(set.ToList(), c);
                    if (name == "each") return set;
                    return returns == KType.Set && Values.Unwrap(result) is List<object> items ? SetValue.Of(items, name is "map" ? null : set.ItemType) : result;
                });
                borrowed.Info.IgnoresCallbackResult = list.Info.IgnoresCallbackResult;
            }

            p.Examples(
                ("set->count", "(['red', 'green', 'red'] as set)->count()"),
                ("set->is_empty", "([] as set)->is_empty()"),
                ("set->contains", "(['a', 'e', 'i'] as set)->contains('e')"),
                ("set->add", "(['apple', 'pear'] as set)->add('fig', 'pear')"),
                ("set->remove", "(['apple', 'pear', 'fig'] as set)->remove('pear')"),
                ("set->union", "(['tea', 'milk'] as set)->union(['milk', 'juice'])"),
                ("set->intersect", "(['flour', 'eggs', 'milk'] as set)->intersect(['eggs', 'flour'])"),
                ("set->difference", "(['tea', 'milk'] as set)->difference(['milk', 'juice'], symmetric)"),
                ("set->is_subset", "(['flour', 'eggs'] as set)->is_subset(of: ['flour', 'eggs', 'milk'])"),
                ("set->overlaps", "(['nuts', 'milk'] as set)->overlaps(['flour', 'milk'])"),
                ("set->all", "(['ada', 'grace'] as set)->all(fn(name) => $name->count() >= 3)"),
                ("set->any", "(['ada', 'grace'] as set)->any(fn(name) => $name->starts_with('g'))"),
                ("set->average", "([70, 90, 70, 80] as set)->average()"),
                ("set->count_by", "(['tea', 'toast', 'jam'] as set)->count_by(fn(word) => $word->first())"),
                ("set->each", "(['ada', 'grace'] as set)->each(fn(name) => $name->upper())"),
                ("set->filter", "([3, 8, 12, 5] as set)->filter(fn(number) => $number > 4)"),
                ("set->find", "(['ada', 'grace'] as set)->find(fn(name) => $name->count() > 3)"),
                ("set->group_by", "(['apple', 'avocado', 'banana'] as set)->group_by(fn(food) => $food->first())"),
                ("set->join", "(['news', 'tech', 'news'] as set)->join(' / ')"),
                ("set->map", "(['tea', 'jam', 'toast'] as set)->map(fn(word) => $word->count())"),
                ("set->max", "([4, 9, 2] as set)->max()"),
                ("set->min", "([4, 9, 2] as set)->min()"),
                ("set->reduce", "([3, 5, 3] as set)->reduce(fn(total, price) => $total + $price, 10)"),
                ("set->reject", "([3, 8, 12, 5] as set)->reject(fn(number) => $number > 4)"),
                ("set->sort", "([70, 90, 70, 80] as set)->sort(order: desc)"),
                ("set->sum", "([1, 2, 2, 5] as set)->sum()"));
        }
    }
}

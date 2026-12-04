# Sets

A set is a group of items where each item appears once. Adding an item the set already has does nothing, asking whether an item is in it is quick however big the set gets, and two sets can be joined, compared and taken away from each other. Use a set where you would otherwise call `->unique()` again and again, or check `in` on a long list inside a loop.

You write a set as a list and say it is a set. `as set` turns a list into one, and a variable or field declared as `set` turns whatever list it is given into one:

```kscript
$colours = ['red', 'green', 'red', 'blue'] as set
echo $colours            // ['red', 'green', 'blue'] because the second 'red' is already in the set
echo $colours->count()   // 3

$seen: set = []          // an empty set, ready to fill
$seen += 'home'
echo 'home' in $seen     // true
```

`set(of: string)` is a set whose items are all of one type. Each item is converted to that type as it goes in, just as a typed list does, so `'2'` and `2` end up as the same item in a `set(of: int)`:

```kscript
$ids: set(of: int) = ['1', '2', 2, 3]
echo $ids                // [1, 2, 3] because '2' becomes the int 2, which is already there
echo $ids->type()        // 'set(of: int)'

type Post {
  title: string
  tags: set(of: string) = []
}
```

A set keeps its items in the order they were first added, so printing it, looping over it and `->join()` always give the same order. `echo` and JSON write a set as a list. To get a list back, write `$set as list`, or `->sort()` for a sorted one.

Items match with `===`: the same type and the same value. `1` and `'1'` are two different items, and lists and maps match by what they hold, so `[1, 2]` is one item however many times it is added.

**Operators.** `+` gives every item of both sides and `-` takes away the items on the right. The right side may be a set or a plain list, so `$colours - ['red']` needs no `as set`. `+=` adds one item, or every item of a list or set, and `-=` takes away one item. `in` asks whether an item is in the set. `==` is true when two sets hold the same items, in any order:

```kscript
$mine = ['tea', 'milk'] as set
$yours = ['milk', 'juice']
echo $mine + $yours                            // ['tea', 'milk', 'juice'] because milk is only added once
echo $mine - $yours                            // ['tea'] because milk is in both
echo $mine == ['milk', 'tea'] as set           // true because order doesn't matter between sets
```

`+=` with a list on the right adds each item of the list, as it does for a list. To add a list itself as one item, such as a `[row, column]` pair, use `->add([row, column])`.

Set methods never change the set they are called on. A method such as `->add()` or `->filter()` gives a new set, so you keep the result or chain the next method onto it. The new set shares what it can with the old one, so `$seen += $place` in a loop stays quick.

**Find out about a set:** [count](#-count) · [is_empty](#-is_empty) · [contains](#-contains) · [any](#-any) · [all](#-all) · [find](#-find) · [is_subset](#-is_subset) · [overlaps](#-overlaps)

**Add and take away:** [add](#-add) · [remove](#-remove) · [union](#-union) · [intersect](#-intersect) · [difference](#-difference)

**Keep some items:** [filter](#-filter) · [reject](#-reject)

**Change every item:** [map](#-map) · [each](#-each)

**Combine into one value:** [sum](#-sum) · [average](#-average) · [max](#-max) · [min](#-min) · [reduce](#-reduce) · [join](#-join) · [count_by](#-count_by) · [group_by](#-group_by) · [sort](#-sort)

## ->add()

`->add(items...)` gives a new set with the items added at the end. An item the set has already stays where it was, so adding it again changes nothing:

```kscript
$basket = ['apple', 'pear'] as set
echo $basket->add('fig')            // ['apple', 'pear', 'fig'] because fig is new
echo $basket->add('pear', 'plum')   // ['apple', 'pear', 'plum'] because pear is there already
echo $basket                        // ['apple', 'pear'] because ->add() gives a new set and leaves this one alone
```

`->add()` adds each argument as one item, so a list is added whole. That is how to keep points such as `[row, column]` in a set:

```kscript
$visited = [] as set
$visited = $visited->add([0, 1])->add([0, 1])
echo $visited->count()   // 1 because the second [0, 1] matches the first
```

## ->all()

`->all(fn(item))` is true when the function is true for every item. An empty set gives `true`, because no item fails:

```kscript
$names = ['ada', 'grace', 'linus'] as set
echo $names->all(fn(name) => $name->count() >= 3)   // true because every name has at least 3 letters
echo $names->all(fn(name) => $name->count() > 3)    // false because ada has only 3
```

## ->any()

`->any(fn(item)?)` is true when the function is true for at least one item. Without a function, it asks whether the set has any items at all:

```kscript
$names = ['ada', 'grace'] as set
echo $names->any(fn(name) => $name->starts_with('g'))   // true because grace starts with g
echo ([] as set)->any()                                 // false because the set is empty
```

## ->average()

`->average(fn(item)?)` adds the items up and divides by how many there are. Given a function, it averages what the function gives for each item. An empty set gives `null`:

```kscript
$scores = [70, 90, 70, 80] as set
echo $scores->average()   // 80 because the set holds 70, 90 and 80 once each, and 240 / 3 is 80
```

## ->contains()

`->contains(item)` is true when the item is in the set. `item in $set` asks the same thing. Both stay quick however many items the set holds, which is the reason to use a set instead of a list for a long list of things already seen:

```kscript
$vowels = ['a', 'e', 'i', 'o', 'u'] as set
echo $vowels->contains('e')   // true
echo 'y' in $vowels           // false because y isn't one of the five
echo $vowels->contains('E')   // false because items match exactly, and 'E' isn't 'e'
```

## ->count()

`->count()` gives how many items the set has. Each item counts once, however many times it was added:

```kscript
$line = 'rr?gb?r'
echo ($line->chars() as set)->count()           // 4 because the characters are r, ?, g and b
echo ($line->chars() as set - ['?'])->count()   // 3 because taking away ? leaves r, g and b
```

## ->count_by()

`->count_by(fn(item))` groups the items by what the function gives and counts each group. The keys are the function's results as text:

```kscript
$words = ['tea', 'toast', 'jam', 'tea'] as set
echo $words->count_by(fn(word) => $word->first())   // { t: 2, j: 1 } because tea and toast start with t, and tea is only in the set once
```

## ->difference()

`->difference(other, symmetric?)` gives the items that aren't in `other`, in this set's order. It takes away what `$set - $other` takes away. With `symmetric`, it gives the items that are in exactly one of the two: this set's own, then the other's:

```kscript
$mine = ['tea', 'milk', 'sugar'] as set
$yours = ['milk', 'juice']
echo $mine->difference($yours)              // ['tea', 'sugar'] because milk is in both
echo $mine->difference($yours, symmetric)   // ['tea', 'sugar', 'juice'] because juice is only in yours
```

## ->each()

`->each(fn(item))` calls the function once for each item, in the order they were added, and gives back the set, so you can keep chaining:

```kscript
$guests = ['ada', 'grace', 'ada'] as set
$guests->each(fn(guest) {
  echo "Welcome, { $guest }"
})
// prints Welcome, ada then Welcome, grace because ada is only in the set once
```

## ->filter()

`->filter(fn(item))` keeps the items for which the function is true, as a new set:

```kscript
$numbers = [3, 8, 3, 12, 5] as set
echo $numbers->filter(fn(number) => $number > 4)   // [8, 12, 5] because 3 is too small, and it was only in the set once
```

## ->find()

`->find(fn(item))` gives the first item, in the order they were added, for which the function is true. It gives `null` when no item fits:

```kscript
$names = ['ada', 'grace', 'linus'] as set
echo $names->find(fn(name) => $name->count() > 3)    // 'grace' because ada has only 3 letters
echo $names->find(fn(name) => $name->count() > 9)    // null because no name is that long
```

## ->group_by()

`->group_by(fn(item))` puts the items into lists by what the function gives, as a map from each result to its items:

```kscript
$foods = ['apple', 'avocado', 'banana', 'apple'] as set
echo $foods->group_by(fn(food) => $food->first())   // { a: ['apple', 'avocado'], b: ['banana'] } because apple is in the set once
```

## ->intersect()

`->intersect(other)` keeps the items that are in `other` too, in this set's order. `other` may be a set or a list:

```kscript
$needed = ['flour', 'eggs', 'milk'] as set
$cupboard = ['eggs', 'rice', 'flour']
echo $needed->intersect($cupboard)   // ['flour', 'eggs'] because there is no milk in the cupboard
```

## ->is_empty()

`->is_empty()` is true when the set has no items:

```kscript
$seen: set = []
echo $seen->is_empty()               // true
echo $seen->add('home')->is_empty()  // false because the new set holds home
```

## ->is_subset()

`->is_subset(of: other, strict?)` is true when every item of this set is also in `other`. With `strict`, `other` must also have at least one item this set doesn't. To ask the other way round, whether this set holds every item of another, turn it round: `$small->is_subset(of: $big)`:

```kscript
$needed = ['flour', 'eggs'] as set
$have = ['flour', 'eggs', 'milk']
echo $needed->is_subset(of: $have)            // true because flour and eggs are both there
echo $needed->is_subset(of: $have, strict)    // true because have also holds milk
echo $needed->is_subset(of: ['eggs'])         // false because flour is missing
echo $needed->is_subset(of: $needed, strict)  // false because a set has nothing more than itself
```

## ->join()

`->join(separator?)` joins the items into text, in the order they were added, with `', '` between them unless you give another separator:

```kscript
$tags = ['news', 'tech', 'news'] as set
echo $tags->join()      // 'news, tech' because news is only in the set once
echo $tags->join(' / ') // 'news / tech'
```

## ->map()

`->map(fn(item))` gives a new set of what the function gives for each item. Items that map to the same value become one item:

```kscript
$words = ['tea', 'jam', 'toast'] as set
echo $words->map(fn(word) => $word->count())   // [3, 5] because tea and jam both have 3 letters
```

## ->max()

`->max(by?: fn(item))` gives the largest item, or with `by:`, the item whose `by:` value is largest. An empty set gives `null`:

```kscript
echo ([4, 9, 2] as set)->max()                                  // 9
$people = [{ name: 'ada', age: 36 }, { name: 'bo', age: 41 }] as set
echo $people->max(by: .age).name                                // 'bo' because 41 is older than 36
```

## ->min()

`->min(by?: fn(item))` gives the smallest item, or with `by:`, the item whose `by:` value is smallest. An empty set gives `null`:

```kscript
echo ([4, 9, 2] as set)->min()                                  // 2
$people = [{ name: 'ada', age: 36 }, { name: 'bo', age: 41 }] as set
echo $people->min(by: .age).name                                // 'ada' because 36 is younger than 41
```

## ->overlaps()

`->overlaps(other)` is true when the two share at least one item. `not $a->overlaps($b)` is true when they have nothing in common:

```kscript
$allergies = ['nuts', 'milk'] as set
echo $allergies->overlaps(['flour', 'milk'])        // true because milk is in both
echo not $allergies->overlaps(['flour', 'sugar'])   // true because they share nothing
```

## ->reduce()

`->reduce(fn(total, item), initial?)` combines the items into one value, in the order they were added. The function gets the total so far and the next item, and gives the next total, starting from `initial`:

```kscript
$prices = [3, 5, 3] as set
echo $prices->reduce(fn(total, price) => $total + $price, 10)   // 18 because the set holds 3 and 5, and 10 + 3 + 5 is 18
```

## ->reject()

`->reject(fn(item))` keeps the items for which the function is false, as a new set. It is the opposite of `->filter()`:

```kscript
$numbers = [3, 8, 12, 5] as set
echo $numbers->reject(fn(number) => $number > 4)   // [3] because 8, 12 and 5 are all more than 4
```

## ->remove()

`->remove(items...)` gives a new set without the items. An item the set doesn't have is ignored:

```kscript
$basket = ['apple', 'pear', 'fig'] as set
echo $basket->remove('pear')           // ['apple', 'fig']
echo $basket->remove('fig', 'kiwi')    // ['apple', 'pear'] because there was no kiwi to take away
```

## ->sort()

`->sort(compare?, by?, order?)` gives the items as a sorted list, since a sorted order is a list's job. `by:` gives the value to sort on, and `order: desc` puts the largest first:

```kscript
$scores = [70, 90, 70, 80] as set
echo $scores->sort()                // [70, 80, 90] because each score is in the set once
echo $scores->sort(order: desc)     // [90, 80, 70]
echo $scores->sort()->type()        // 'number[]' because ->sort() gives a list
```

## ->sum()

`->sum(fn(item)?)` adds the items up, or what the function gives for each item. Each item counts once:

```kscript
$coins = [1, 2, 2, 5] as set
echo $coins->sum()   // 8 because the set holds 1, 2 and 5
```

## ->union()

`->union(other)` gives every item of both: this set's first, then the new ones from `other`. It gives what `$set + $other` gives:

```kscript
$mine = ['tea', 'milk'] as set
echo $mine->union(['milk', 'juice'])   // ['tea', 'milk', 'juice'] because milk is only added once
```

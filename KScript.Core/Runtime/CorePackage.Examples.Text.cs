namespace KScript.Runtime
{
    public sealed partial class CorePackage
    {
        /// <summary>Examples for the text, list and map helpers: case conversions, hashes, set operations and the rest.</summary>
        private static void RegisterTextExamples(PackageBuilder p)
        {
            p.Examples(
                // Lists
                ("list->difference", "[1, 2, 3, 4]->difference([2, 4])"),
                ("list->intersect", "['tea', 'coffee', 'milk']->intersect(['milk', 'tea'])"),
                ("list->union", "[1, 2, 3]->union([3, 4])"),
                ("list->count_by", "['apple', 'avocado', 'banana']->count_by(fn(f) => $f->first())"),
                ("list->common", "[3, 7, 7, 9, 9, 9]->common(2)"),
                ("list->split", "['tea', 'milk', '', 'juice']->split('')"),
                ("list->product", "[2, 3, 4]->product()"),
                ("list->combinations", "[1, 2, 3]->combinations(2)"),
                ("list->permutations", "['a', 'b', 'c']->permutations()"),
                ("list->scan", "[1, 2, 3, 4]->scan(fn(total, n) => $total + $n)"),
                ("list->cells", "[[1, 2, 3], [4, 5, 6]]->cells(columns)"),
                ("list->shapes", "[['#', '#'], ['#', '#']]->shapes(square, of: '#')->count()"),
                ("string->shapes", "('##' + @char_of(10) + '##')->shapes(square, of: '#')->count()"),
                ("list->positions_of", "('#.' + @char_of(10) + '.#')->grid()->positions_of('#')"),
                ("list->rotate", "[1, 2, 3, 4]->rotate(1)"),
                ("string->numbers", "'x=-3, y=12'->numbers()"),
                ("list->numbers", "['-3 4', 5]->numbers()"),
                ("string->blocks", "('a' + @char_of(10) + @char_of(10) + 'b')->blocks()"),
                ("string->grid", "('#.' + @char_of(10) + '.#')->grid()"),
                ("list->take_while", "[2, 4, 5, 6]->take_while(fn(n) => $n->is_even())"),
                ("list->skip_while", "[2, 4, 5, 6]->skip_while(fn(n) => $n->is_even())"),
                ("list->window", "[1, 2, 3, 4]->window(2)"),
                ("list->replace_at", "['a', 'x', 'c']->replace_at(1, 'b')"),

                // Maps
                ("map->reject", "{ apples: 3, pears: 0, plums: 2 }->reject(fn(n) => $n > 0)"),
                ("map->any", "{ apples: 3, pears: 0 }->any(fn(n) => $n == 0)"),
                ("map->all", "{ apples: 3, pears: 0 }->all(fn(n) => $n > 0)"),
                ("map->find", "{ apples: 3, pears: 0 }->find(fn(n) => $n == 0).key"),
                ("map->reduce", "{ apples: 3, pears: 5 }->reduce(fn(total, n) => $total + $n, 0)"),
                ("map->map_keys", "{ first_name: 'Ada' }->map_keys(fn(key) => $key->case(camel))"),
                ("map->sort", "{ pears: 5, apples: 3, plums: 9 }->sort(by: fn(n) => $n, order: desc)->keys()"),

                // Strings
                ("string->sha1", "'hello'->sha1()"),
                ("string->sha512", "'hello'->sha512()->slice(0, 16)"),
                ("string->hmac", "'{\"id\": 1}'->hmac('whsec_test')"),
                ("string->case", "'Order Total'->case(snake)"),
                ("string->before", "'joan@example.com'->before('@')"),
                ("string->after", "'joan@example.com'->after('@')"),
                ("string->squish", "'  too   many    spaces '->squish()"),
                ("string->words", "'Hello, world! A well-known phrase.'->words()"),
                ("string->wrap", "'The quick brown fox jumps over the lazy dog'->wrap(width: 15)->lines()"),
                ("string->mask", "'4242424242424242'->mask('*', keep_end: 4)"),
                ("string->is_numeric", "['42', '-3.5', 'abc']->map(fn(t) => $t->is_numeric())"));
        }
    }
}

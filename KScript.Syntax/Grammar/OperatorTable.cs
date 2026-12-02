namespace KScript.Syntax.Grammar
{
    /// <summary>What an operator does, so each reader can pick the ones it handles.</summary>
    public enum OperatorKind
    {
        /// <summary>Maths on two values: <c>+ - * / % **</c>. Native types may declare these.</summary>
        Arithmetic,

        /// <summary>An ordering or membership test: <c>&lt; &lt;= &gt; &gt;= in</c>.</summary>
        Comparison,

        /// <summary><c>== != === !==</c>.</summary>
        Equality,

        /// <summary><c>and or not !</c>.</summary>
        Logic,

        /// <summary>A statement that stores a value: <c>= += -= ...</c>.</summary>
        Assignment,

        /// <summary>Everything else that has a meaning of its own: <c>-&gt; |&gt; =&gt; ?? ?. .. step</c>.</summary>
        Other,

        /// <summary>Brackets, commas and other marks the lexer reads but that do nothing on their own.</summary>
        Punctuation,
    }

    /// <summary>One operator: its text, what kind it is and what hover says about it.</summary>
    /// <param name="Text">As written: <c>**</c>, or a word such as <c>and</c>.</param>
    /// <param name="Kind">What it does.</param>
    /// <param name="Summary">The hover text, with an example. Null for punctuation.</param>
    /// <param name="Word">True for words (<c>and</c>, <c>eq</c>), which the lexer reads as names.</param>
    /// <param name="Level">For a maths operator, how tightly it binds: <see cref="OperatorTable.PowerLevel"/>, <see cref="OperatorTable.TermLevel"/> or <see cref="OperatorTable.SumLevel"/>.</param>
    public sealed record OperatorInfo(string Text, OperatorKind Kind, string Summary, bool Word = false, int Level = 0)
    {
        /// <summary>For an assignment such as <c>+=</c>, the operator it applies (<c>+</c>); null otherwise.</summary>
        public string Applies => Kind == OperatorKind.Assignment && Text.Length > 1 ? Text.Substring(0, Text.Length - 1) : null;
    }

    /// <summary>
    /// Every operator KScript has, in one table. The lexer, the parser's assignment and arithmetic levels, hover, type
    /// inference, the analyzer's arithmetic checks and the native types' operator declarations all read it, so a new
    /// operator is added here once (CoreAgreementTests holds the TextMate grammar and the rest to it).
    /// </summary>
    public static class OperatorTable
    {
        /// <summary><c>**</c>: binds tightest of the maths operators, right to left.</summary>
        public const int PowerLevel = 2;

        /// <summary><c>* / % %% ~/</c>.</summary>
        public const int TermLevel = 4;

        /// <summary><c>+ -</c>.</summary>
        public const int SumLevel = 5;

        public static IReadOnlyList<OperatorInfo> All { get; } = new[]
        {
            // Maths.
            new OperatorInfo("+", OperatorKind.Arithmetic, "Adds numbers, joins text and lists, merges maps: `2 + 3` is 5, `'a' + 'b'` is 'ab'.", Level: SumLevel),
            new OperatorInfo("-", OperatorKind.Arithmetic, "Subtracts, or negates one value: `10 - 4` is 6, `-$n` flips its sign.", Level: SumLevel),
            new OperatorInfo("*", OperatorKind.Arithmetic, "Multiplies: `6 * 7` is 42. Text times a number repeats it: `'ab' * 3` is 'ababab'.", Level: TermLevel),
            new OperatorInfo("/", OperatorKind.Arithmetic, "Divides, keeping any fraction: `7 / 2` is 3.5.", Level: TermLevel),
            new OperatorInfo("%", OperatorKind.Arithmetic, "Remainder, which keeps the sign of the left side: `7 % 3` is 1, `-7 % 3` is -1. For wrapping round like a clock, use `%%`.", Level: TermLevel),
            new OperatorInfo("%%", OperatorKind.Arithmetic, "Mod, which wraps round like a clock: the answer has the sign of the right side, so `-3 %% 12` is 9 and `10 %% 9` is 1.", Level: TermLevel),
            new OperatorInfo("~/", OperatorKind.Arithmetic, "Whole-number division, rounded down: `135 ~/ 60` is 2, `-7 ~/ 2` is -4. It pairs with `%%`: `($a ~/ $b) * $b + $a %% $b` is `$a`.", Level: TermLevel),
            new OperatorInfo("**", OperatorKind.Arithmetic, "Power, worked out right to left and before a minus in front: `2 ** 10` is 1024, `-2 ** 2` is -4.", Level: PowerLevel),

            // Comparisons.
            new OperatorInfo("<", OperatorKind.Comparison, "Less than: `2 < 3` is true. Chains as in maths: `0 <= $n < 10`. In XML, also written `lt`."),
            new OperatorInfo("<=", OperatorKind.Comparison, "Less than or equal: `3 <= 3` is true. Chains as in maths: `1 <= $n <= 10`. In XML, also written `le`."),
            new OperatorInfo(">", OperatorKind.Comparison, "Greater than: `3 > 2` is true. Chains as in maths: `10 > $n > 0`. In XML, also written `gt`."),
            new OperatorInfo(">=", OperatorKind.Comparison, "Greater than or equal: `3 >= 3` is true. Chains as in maths: `10 >= $n >= 1`. In XML, also written `ge`."),
            new OperatorInfo("lt", OperatorKind.Comparison, "Less than. The XML spelling of `<` (XML doesn't allow a raw `<` in attributes).", Word: true),
            new OperatorInfo("le", OperatorKind.Comparison, "Less than or equal. The XML spelling of `<=`.", Word: true),
            new OperatorInfo("gt", OperatorKind.Comparison, "Greater than. The XML spelling of `>`.", Word: true),
            new OperatorInfo("ge", OperatorKind.Comparison, "Greater than or equal. The XML spelling of `>=`.", Word: true),
            new OperatorInfo("in", OperatorKind.Comparison, "Membership: true if the left value is in the list (or a key of the map, or a substring) on the right.", Word: true),

            // Equality.
            new OperatorInfo("==", OperatorKind.Equality, "Loose equality: compares after conversion, so `'3' == 3` is true. In XML, also written `eq`."),
            new OperatorInfo("!=", OperatorKind.Equality, "Loose inequality. In XML, also written `ne`."),
            new OperatorInfo("===", OperatorKind.Equality, "Strict equality: type and value must both match, so `'3' === 3` is false."),
            new OperatorInfo("!==", OperatorKind.Equality, "Strict inequality: true if the type or the value differs."),
            new OperatorInfo("eq", OperatorKind.Equality, "Loose equality: compares after conversion, so `'3' eq 3` is true. The XML spelling of `==`.", Word: true),
            new OperatorInfo("ne", OperatorKind.Equality, "Loose inequality. The XML spelling of `!=`.", Word: true),

            // Logic.
            new OperatorInfo("and", OperatorKind.Logic, "True if both sides are true.", Word: true),
            new OperatorInfo("or", OperatorKind.Logic, "True if either side is true.", Word: true),
            new OperatorInfo("not", OperatorKind.Logic, "Negates a condition.", Word: true),
            new OperatorInfo("!", OperatorKind.Logic, "Negates a condition like `not`. After a method arrow, `->!method()` negates the result of that call."),
            new OperatorInfo("&&", OperatorKind.Logic, null),
            new OperatorInfo("||", OperatorKind.Logic, null),

            // Assignment.
            new OperatorInfo("=", OperatorKind.Assignment, "Stores a value: `$total = 0`."),
            new OperatorInfo("+=", OperatorKind.Assignment, "Adds to a variable: `$total += 5` is `$total = $total + 5`."),
            new OperatorInfo("-=", OperatorKind.Assignment, "Subtracts from a variable: `$stock -= 1` is `$stock = $stock - 1`."),
            new OperatorInfo("*=", OperatorKind.Assignment, "Multiplies a variable: `$price *= 2` is `$price = $price * 2`."),
            new OperatorInfo("/=", OperatorKind.Assignment, "Divides a variable: `$share /= 4` is `$share = $share / 4`."),
            new OperatorInfo("%=", OperatorKind.Assignment, "Keeps the remainder in a variable: `$pence %= 100` is `$pence = $pence % 100`."),
            new OperatorInfo("%%=", OperatorKind.Assignment, "Wraps a variable round: `$hour %%= 24` is `$hour = $hour %% 24`."),
            new OperatorInfo("~/=", OperatorKind.Assignment, "Divides a variable into whole numbers: `$seconds ~/= 60` is `$seconds = $seconds ~/ 60`."),
            new OperatorInfo("**=", OperatorKind.Assignment, "Raises a variable to a power: `$area **= 2` is `$area = $area ** 2`."),
            new OperatorInfo("??=", OperatorKind.Assignment, "Stores a value only when the variable is null: `$name ??= 'guest'`."),

            // The rest.
            new OperatorInfo("??", OperatorKind.Other, "The left value, or the right value if the left is null: `$user.name ?? 'guest'`."),
            new OperatorInfo("?.", OperatorKind.Other, "Field access that gives null instead of an error when the value is null."),
            new OperatorInfo("|>", OperatorKind.Other, "Pipe: `a |> f(b)` calls `f(a, b)`, so steps read left to right."),
            new OperatorInfo("->", OperatorKind.Other, "Method call on a value: `$name->upper()`."),
            new OperatorInfo("=>", OperatorKind.Other, "Separates a lambda's parameters from its body: `fn(x) => $x * 2`."),
            new OperatorInfo("..", OperatorKind.Other, "Range, end excluded: `0..10` stops at 9, or `0..100 step 5`. For the end too, write `..=`."),
            new OperatorInfo("..=", OperatorKind.Other, "Range, end included: `1..=10` stops at 10, or `0..=100 step 25` ends on 100."),
            new OperatorInfo("step", OperatorKind.Other, "The step of a range: `0..100 step 5`.", Word: true),
            new OperatorInfo("?", OperatorKind.Other, null),
            new OperatorInfo(":", OperatorKind.Other, null),

            // Punctuation.
            new OperatorInfo("(", OperatorKind.Punctuation, null),
            new OperatorInfo(")", OperatorKind.Punctuation, null),
            new OperatorInfo("[", OperatorKind.Punctuation, null),
            new OperatorInfo("]", OperatorKind.Punctuation, null),
            new OperatorInfo("{", OperatorKind.Punctuation, null),
            new OperatorInfo("}", OperatorKind.Punctuation, null),
            new OperatorInfo(",", OperatorKind.Punctuation, null),
            new OperatorInfo(";", OperatorKind.Punctuation, null),
            new OperatorInfo(".", OperatorKind.Punctuation, null),
            new OperatorInfo("|", OperatorKind.Punctuation, null),
            new OperatorInfo("&", OperatorKind.Punctuation, null),
        };

        private static readonly Dictionary<string, OperatorInfo> ByText = All.ToDictionary(o => o.Text, StringComparer.Ordinal);

        /// <summary>The symbols the lexer reads, longest first so <c>**</c> wins over <c>*</c>.</summary>
        public static IReadOnlyList<string> Symbols { get; } =
            All.Where(o => !o.Word).Select(o => o.Text).OrderByDescending(t => t.Length).ToArray();

        /// <summary>The maths operators: <c>+ - * / % **</c>.</summary>
        public static IReadOnlySet<string> Arithmetic { get; } = Of(OperatorKind.Arithmetic);

        /// <summary>The assignments a statement can start with after its target: <c>= += -= ...</c>.</summary>
        public static IReadOnlySet<string> Assignments { get; } = Of(OperatorKind.Assignment);

        /// <summary>The assignments that apply an operator, longest first: <c>??= += -= ...</c>.</summary>
        public static IReadOnlyList<string> CompoundAssignments { get; } =
            All.Where(o => o.Applies != null).Select(o => o.Text).OrderByDescending(t => t.Length).ToArray();

        /// <summary>True for a maths operator of <paramref name="level"/>, written as a symbol.</summary>
        public static bool IsAtLevel(string text, int level) => Find(text) is { Word: false, Kind: OperatorKind.Arithmetic } info && info.Level == level;

        public static OperatorInfo Find(string text) => text != null && ByText.TryGetValue(text, out OperatorInfo info) ? info : null;

        /// <summary>True for a maths operator.</summary>
        public static bool IsArithmetic(string op) => op != null && Arithmetic.Contains(op);

        /// <summary>
        /// The operator two symbols make when written together, for <c>2 * * 10</c> or <c>1 &lt; = 2</c>: the space
        /// splits one operator into two that never follow each other. Null when they don't make one.
        /// </summary>
        public static string Joined(string first, string second)
        {
            if (first == null || second == null) return null;
            OperatorInfo joined = Find(first + second);
            return joined == null || joined.Word || joined.Kind == OperatorKind.Punctuation || joined.Text is "&&" or "||" ? null : joined.Text;
        }

        private static IReadOnlySet<string> Of(OperatorKind kind) =>
            All.Where(o => o.Kind == kind).Select(o => o.Text).ToHashSet(StringComparer.Ordinal);
    }
}

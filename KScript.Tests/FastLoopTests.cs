using System.Globalization;

using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// A loop of numbers and lists has a second compiled copy that takes the types it finds as read, and hands back to
/// the first where one isn't so (see FastBlocks.Loops). Every program here must print the same, count the same
/// steps and stop with the same error at the same place however it is run.
/// </summary>
public class FastLoopTests
{
    private static (string Output, string Error) Run(string code, Compilation compile, long? maxSteps = null)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var options = new InterpreterOptions { Timeout = TimeSpan.FromSeconds(60), Compile = compile, MaxSteps = maxSteps };
        try
        {
            new Interpreter(KScriptHost.ForText(output, ""), options: options).RunText(code, Path.Combine(Path.GetTempPath(), "loops.kscript"));
            return (output.ToString(), null);
        }
        catch (KScriptException e)
        {
            return (output.ToString(), $"{e.Type}: {e.Message} @{e.Line}:{e.Column}");
        }
    }

    private static (string Output, string Error) Same(string code, long? maxSteps = null)
    {
        var interpreted = Run(code, Compilation.Off, maxSteps);
        Assert.Equal(interpreted, Run(code, Compilation.Scopes, maxSteps));
        Assert.Equal(interpreted, Run(code, Compilation.Regions, maxSteps));
        Assert.Equal(interpreted, Run(code, Compilation.Full, maxSteps));
        return interpreted;
    }

    [Theory]
    // A table filled and read by nested loops.
    [InlineData("""
        fn run(n) {
            $best = []
            for i in 0..50 {
                $best[$i] = $i
            }
            $s = 0
            for a in 0..$n {
                for b in 0..50 {
                    $t = $best[$b] + $a
                    if $t > $s {
                        $s = $t
                    }
                }
            }
            return $s
        }
        echo @run(40)
        """, "88\n")]
    // Counting change, with a list a function call made and a variable that swaps lists.
    [InlineData("""
        fn run(target) {
            $items = [1, 2, 5]
            $ways = []
            for v in 0..=$target {
                $ways[$v] = 0
            }
            $ways[0] = 1
            for a in $items {
                for v in $a..=$target {
                    $s = $ways[$v] + $ways[$v - $a]
                    $ways[$v] = $s >= 1000 ? $s - 1000 : $s
                }
            }
            $cur = $ways->map(fn(x) => 0)
            $cur[0] = 1
            for a in $items {
                $next = []
                for v in 0..=$target {
                    $s = $cur[$v]
                    if $v >= $a {
                        $s = $s + $next[$v - $a]
                    }
                    $s = $s % 1000
                    $next[$v] = $s
                }
                $cur = $next
            }
            return "{ $ways[$target] } { $cur[$target] }"
        }
        echo @run(100)
        """, "541 541\n")]
    // Flags in a list, while, break and continue, elif and else.
    [InlineData("""
        fn run(n) {
            $has = []
            for i in 0..$n {
                $has[$i] = false
            }
            $count = 0
            for mask in 1..200 {
                $i = 0
                while $has[$i] {
                    $has[$i] = false
                    $i = $i + 1
                }
                $has[$i] = true
                for j in 0..$n {
                    if $has[$j] {
                        continue
                    } elif $j > 6 {
                        break
                    } else {
                        $count += $j
                    }
                }
            }
            return $count
        }
        echo @run(10)
        """, null)]
    // A return from inside the loops.
    [InlineData("""
        fn find(n) {
            for a in 1..$n {
                for b in $a..$n {
                    if $a * $a + $b * $b == 25 * 25 {
                        return "{ $a } { $b }"
                    }
                }
            }
            return 'none'
        }
        echo @find(30)
        """, "7 24\n")]
    // Steps that aren't whole, a range that counts down, and minus zero.
    [InlineData("""
        fn run() {
            $t = 0
            for x in 0..2 step 0.25 {
                $t = $t + $x
            }
            for y in 10..0 step -3 {
                $t = $t - $y
            }
            $z = 0
            for k in 0..3 {
                $z = $z * -1
            }
            echo $z
            return $t
        }
        echo @run()
        """, null)]
    // A text among the numbers.
    [InlineData("""
        fn run() {
            $list = [1, 2, 'three', 4]
            $t = 0
            for i in 0..4 {
                $t = $t + $list[$i]
            }
            return $t
        }
        echo @run()
        """, null)]
    // Dividing by nothing, at the same place.
    [InlineData("""
        fn run() {
            $list = [4, 2, 0, 1]
            $t = 0
            for i in 0..4 {
                $t = $t + 8 / $list[$i]
            }
            return $t
        }
        echo @run()
        """, null)]
    [InlineData("""
        fn run() {
            $t = 0
            for i in 0..6 {
                $t = $t + 10 % (3 - $i)
            }
            return $t
        }
        echo @run()
        """, null)]
    // Reading past the end, and from the end.
    [InlineData("""
        fn run() {
            $list = [1, 2, 3]
            $t = 0
            for i in 0..5 {
                $t = $t + $list[$i]
            }
            return $t
        }
        echo @run()
        """, null)]
    [InlineData("""
        fn run() {
            $list = [1, 2, 3]
            $t = 0
            for i in 1..4 {
                $t = $t * 10 + $list[0 - $i]
            }
            return $t
        }
        echo @run()
        """, "321\n")]
    // Setting further than one past the end.
    [InlineData("""
        fn run() {
            $list = []
            for i in 0..4 {
                $list[$i * 2] = $i
            }
            return $list
        }
        echo @run()
        """, null)]
    // An index that isn't whole.
    [InlineData("""
        fn run() {
            $list = [1, 2, 3]
            $t = 0
            for i in 0..3 {
                $t = $t + $list[$i / 2]
            }
            return $t
        }
        echo @run()
        """, null)]
    // Numbers too large to count exactly.
    [InlineData("""
        fn run() {
            $t = 1
            for i in 0..80 {
                $t = $t * 3
            }
            $u = 9007199254740990
            for i in 0..5 {
                $u = $u + 1
            }
            return "{ $t } { $u }"
        }
        echo @run()
        """, null)]
    // A variable that stops being a number part of the way through.
    [InlineData("""
        fn run() {
            $t = 0
            for i in 0..6 {
                if $i == 3 {
                    $t = "at { $t }"
                }
                $t = $t + $i
            }
            return $t
        }
        echo @run()
        """, null)]
    // A loop variable with the name of one outside, and a variable only the loop has.
    [InlineData("""
        fn run() {
            $i = 100
            $t = 0
            for i in 0..5 {
                $inner = $i * 2
                $t = $t + $inner
            }
            for j in 0..3 {
                for i in 0..3 {
                    $t = $t + $i * $j
                }
            }
            return "{ $t } { $i }"
        }
        echo @run()
        """, "29 100\n")]
    // More steps than one stretch of the second copy may count.
    [InlineData("""
        fn run(n) {
            $t = 0
            for i in 0..$n {
                $t = $t + $i % 7
            }
            $j = 0
            while $j < $n {
                $j = $j + 1
                $t = $t - 1
            }
            return $t
        }
        echo @run(700000)
        """, "1400000\n")]
    // Whole numbers that stop being whole: a range that starts on a fraction, a variable given one part of the way
    // through, minus zero from arithmetic, and an index past what an int holds.
    [InlineData("""
        fn run() {
            $list = [10, 20, 30, 40, 50]
            $t = 0
            for x in 0.5..4 {
                $t = $t + $list[$x - 0.5]
            }
            $v = 0
            for i in 0..6 {
                $v = $v + ($i == 3 ? 0.5 : 1)
                $t = $t + $v
            }
            $z = 0
            for i in 0..4 {
                $z = $i % 2 == 0 ? 0 * -1 : -4 % 2
                $z = $i == 3 ? 0 ~/ -3 : $z
                $t = $t + $list[$z]
            }
            $far = 0
            for i in 0..4 {
                if $list[3000000000 * ($i - 2)] == null {
                    $far = $far + 1
                }
            }
            return "{ $t } { $v } { $z } { $z ** (0 - 1) } { $far }"
        }
        echo @run()
        """, null)]
    // List numbers used as indexes that turn out to be fractions, and a list that grows while it is read.
    [InlineData("""
        fn run() {
            $next = [1, 2, 3, 0]
            $t = 0
            for i in 0..8 {
                $t = $t + $next[$next[$i % 4]]
                if $i == 4 {
                    $next[1] = 2.5
                }
            }
            $grow = [0]
            for i in 0..20 {
                $grow[$grow->count()] = $grow[$i] + $i
            }
            return "{ $t } { $grow }"
        }
        echo @run()
        """, null)]
    // The commands and powers the second copy works out itself, with fractions, NaN and minus zero among them.
    [InlineData("""
        import KScript.Math
        fn run() {
            $z = 0 * -1
            $nan = (0 - 1) ** 0.5
            $list = [3, -2.5, 0, 7, 9007199254740991, $z, 1.5]
            $t = ''
            for i in 0..7 {
                $x = $list[$i]
                $t = "{ $t } { @max($x, 1) } { @min($x, $i, 2) } { @abs($x) } { @floor($x / 2) } { @ceil($x / 2) }"
            }
            $u = 0
            $w = 0
            for i in 0..4 {
                $u = @max($u, $nan, $i) + @min($nan, $i)
                $w = $w + @max($i, $z) + @min($z, $i) + @max(0, $z) + @min($z, 0)
            }
            $n = 0
            for i in 0..9 {
                $n = $n + @abs($i - 4) * @max($i, 3, 5) - @min(7, $i) + @floor($i) + @ceil($i / 3) + @floor(0 - $i / 3)
            }
            return "{ $t } / { $u } { $w } { 1 / $w } { $n }"
        }
        echo @run()
        """, null)]
    [InlineData("""
        fn run() {
            $t = 0
            $p = 0
            for i in 0..64 {
                $p = 2 ** $i
                $t = $t + $p % 1000
            }
            $q = 0
            for i in 0..6 {
                $q = $q + 3 ** (2 - $i)
            }
            $r = 0
            for i in 0..4 {
                $r = $r + 2 ** 0.5 + (0 - 2) ** (0 - $i) + $i ** 0 + 0 ** $i
            }
            $big = 0
            for i in 0..2 {
                $big = 2 ** 1024 + $i
            }
            $odd = 0
            for i in 0..3 {
                $odd = (0 - 2) ** (0 - 2001 - $i)
            }
            return "{ $t } { $p } { $q } { $r } { $big } { $odd } { $odd ** (0 - 1) } { (0 - 8) ** (1 / 3) }"
        }
        echo @run()
        """, null)]
    // A function of a command's name is called instead of the command, wherever it is set.
    [InlineData("""
        fn max(a, b) => 100
        fn run() {
            $t = 0
            for i in 0..5 {
                $t = $t + @max($i, 2)
            }
            return $t
        }
        echo @run()
        """, "500\n")]
    [InlineData("""
        $min = fn(a, b) => 7
        fn run() {
            $t = 0
            for i in 0..5 {
                $t = $t + @min($i, 2)
            }
            return $t
        }
        echo @run()
        """, null)]
    [InlineData("""
        fn run(min) {
            $t = 0
            for i in 0..5 {
                $t = $t + @min($i, 2)
            }
            return $t
        }
        echo @run(fn(a, b) => 3)
        """, "15\n")]
    // ->count() on what isn't a list, on a list as it grows, and the same list read by two names.
    [InlineData("""
        fn run() {
            $text = 'abc'
            $map = { a: 1, b: 2 }
            $list = [1]
            $same = $list
            $t = 0
            for i in 0..6 {
                $t = $t + $text->count() + $map->count() + $list->count()
                $same[$same->count()] = $i
                $t = $t + $list[$list->count() - 1]
                $text = $i == 3 ? [1, 2] : $text
            }
            return "{ $t } { $list }"
        }
        echo @run()
        """, null)]
    [InlineData("""
        extend list {
            override fn count() => 42
        }
        fn run() {
            $l = [1, 2]
            $t = 0
            for i in 0..3 {
                $t = $t + $l->count()
            }
            return $t
        }
        echo @run()
        """, "126\n")]
    // A list a for-each goes over, added to as it goes: the loop goes over the items it had.
    [InlineData("""
        fn run() {
            $list = [1, 2, 3]
            $t = 0
            for x in $list {
                $list[$list->count()] = $x * 2
                for i in 0..$list->count() {
                    $t = $t + $list[$i]
                }
            }
            return "{ $t } { $list }"
        }
        echo @run()
        """, null)]
    // Lists walked while they change: set in place, added to, replaced and shortened; the loop walks the items
    // it started with.
    [InlineData("""
        fn run() {
            $list = [1, 2, 3, 4]
            $other = [10, 20]
            $t = 0
            for r in 0..3 {
                for x in $list {
                    $t = $t * 3 + $x
                    $list[0] = $list[0] + $x
                    $list[$list->count()] = $r
                    for y in $other {
                        $t = $t + $y * $x
                        $other[1] = $y + 1
                    }
                }
                $t = $t % 1000003
                $list = $r == 1 ? $other : $list
            }
            $short = [5, 6, 7, 8]
            for r in 0..2 {
                for x in $short {
                    $t = $t + $x + $short->count()
                }
                $short->pop()
            }
            return "{ $t } { $list->count() } { $other } { $short }"
        }
        echo @run()
        """, null)]
    // What a for-each walks that isn't a list, and lists of more than numbers.
    [InlineData("""
        fn run() {
            $range = 0..5
            $map = { a: 1, b: 2 }
            $text = 'xyz'
            $mixed = [1, 'two', null, 4.5, true, [6]]
            $t = 0
            $s = ''
            for k in 0..2 {
                for x in $range {
                    $t = $t + $x
                }
                for x in $map {
                    $s = "{ $s }{ $x }"
                }
                for x in $text {
                    $s = "{ $s }{ $x }"
                }
                for x in $mixed {
                    if $x == null {
                        $t = $t + 100
                    } elif $x == 4.5 {
                        $t = $t + $x
                    }
                }
                $range = $mixed
            }
            for x in $mixed {
                $t = $t + $x
            }
            return "{ $t } { $s }"
        }
        echo @run()
        """, null)]
    // %% takes the sign of its right side, so 1 %% y may be as large as y: as an index it is checked like any other.
    [InlineData("""
        fn run(y) {
            $list = [10, 20, 30]
            $t = 0
            $s = 0
            for i in 0..3 {
                if $list[1 %% $y] == null {
                    $t = $t + 1
                }
                $s = (1 %% $y) + (1 %% $y) + $i
            }
            return "{ $t } { $s }"
        }
        echo @run(-4294967297)
        echo @run(-9007199254740991)
        """, "3 -8589934590\n3 -18014398509481978\n")]
    // Ranges whose numbers aren't whole, or are past what an int holds, and near 2^53.
    [InlineData("""
        fn run() {
            $t = 0
            for x in 0.5..5 {
                $t = $t + $x
            }
            for x in 0..3 step 0.5 {
                $t = $t + $x * 2
            }
            for x in 1.5..=-2 {
                $t = $t + $x
            }
            for x in 0..10 step 3 {
                $t = $t + $x
            }
            for x in 2147483640..2147483650 {
                $t = $t + $x % 7
            }
            for x in -2147483650..-2147483640 {
                $t = $t + $x % 7
            }
            for x in 9007199254740980..9007199254740995 {
                $t = $t + $x % 7
            }
            $z = 0 * -1
            for x in $z..3 {
                $t = $t + 1 / ($x + 1)
            }
            return $t
        }
        echo @run()
        """, null)]
    // Whole numbers that later get a fraction or a text, and sums that cross 2^53 either way.
    [InlineData("""
        fn run() {
            $w = 0
            $out = 0
            for i in 0..10 {
                $w = $w + 1
                if $i == 5 {
                    $w = $w + 0.5
                }
                $out = $out + $w * 2
            }
            $v = 0
            for i in 0..10 {
                $v = $v + 1
                if $i == 7 {
                    $v = 'x'
                    break
                }
            }
            $a = 9007199254740990
            $t = 0
            for i in 0..5 {
                $a = $a + 1
                $t = $t + $a % 10
            }
            $b = 4503599627370496
            for i in 0..3 {
                $b = $b * 2
            }
            $c = 0 - 9007199254740990
            for i in 0..4 {
                $c = $c - 1
            }
            $d = 3
            for i in 0..40 {
                $d = $d * 3 - $i
            }
            return "{ $w } { $out } { $v } { $a } { $t } { $b } { $c } { $d }"
        }
        echo @run()
        """, null)]
    // Minus zero made in the loop, printed, and divided by.
    [InlineData("""
        fn run() {
            $q = 0
            $m = 0
            $n = 0
            $f = 0
            for i in 0..3 {
                $q = $i * -1
                $m = (0 - $i) % 3
                $n = -$i
                $f = (0 - $i) ~/ 5
            }
            $z = 0
            $t = 0
            for i in 0..3 {
                $z = 0 * -1
                $t = $t + $i / ($z - 1)
            }
            echo "{ 1 / $q } { $q } { $m } { 1 / $m } { $n } { 1 / $n } { $f } { $z } { $t }"
            for i in 0..3 {
                $t = $t + 1 / $z
            }
            return $t
        }
        echo @run()
        """, null)]
    // NaN and Infinity reaching an index.
    [InlineData("""
        fn run() {
            $list = [10, 20]
            $t = 0
            for i in 0..3 {
                $t = $t + $list[0 / 0]
            }
            return $t
        }
        echo @run()
        """, null)]
    [InlineData("""
        fn run() {
            $list = [10, 20]
            $t = 0
            $big = 0.5 * 10 ** 300
            for i in 0..3 {
                $t = $t + $list[$big * $big * $i]
            }
            return $t
        }
        echo @run()
        """, null)]
    [InlineData("""
        fn run() {
            $list = [10, 20]
            $t = 0
            $nan = (0 - 1) ** 0.5
            for i in 0..3 {
                if $list[$nan] == null {
                    $t = $t + 1
                }
            }
            return $t
        }
        echo @run()
        """, null)]
    // Powers: fractions, negative and zero powers, past 2^53 and past what a double holds.
    [InlineData("""
        fn run() {
            $t = 0
            for i in 0..3 {
                $t = $t + 2 ** 0.5 + 2 ** -1 + 0 ** 0 + (0 - 1) ** $i + 3 ** 33 % 1000
            }
            $p = 0
            for i in 0..3 {
                $p = 2 ** (1022 + $i)
            }
            $q = 0
            for i in 50..56 {
                $q = 2 ** $i + 1
            }
            $r = 0
            for i in 0..3 {
                $r = $r + 10 ** 15 + 3 ** 33 - 7 ** 18 + 0 ** $i
            }
            $s = 0
            for i in 0..3 {
                $s = $s + 0 ** (0 - $i)
            }
            return "{ $t } { $p } { $q } { $r } { $s }"
        }
        echo @run()
        """, null)]
    // A command's name set as a variable that isn't a function, and a function of its name set once the loop has run.
    [InlineData("""
        $max = 5
        fn run() {
            $t = 0
            for i in 0..5 {
                $t = $t + @max($i, 2)
            }
            return $t
        }
        echo @run()
        """, null)]
    [InlineData("""
        import KScript.Math
        fn run() {
            $t = 0
            for i in 0..5 {
                $t = $t + @floor($i / 2) + @abs(0 - $i) + @ceil($i / 4)
            }
            return $t
        }
        echo @run()
        $floor = fn(x) => 1000
        echo @run()
        $floor = 2
        echo @run()
        """, null)]
    [InlineData("""
        import KScript.Math
        fn run() {
            $t = 0
            $floor = fn(x) => 3
            for i in 0..5 {
                $t = $t + @floor($i)
            }
            return $t
        }
        echo @run()
        """, "15\n")]
    [InlineData("""
        fn run() {
            $t = 0
            for i in 0..5 {
                $t = $t + @abs(0 - $i)
            }
            return $t
        }
        echo @run()
        """, null)]
    // ->count() on a number.
    [InlineData("""
        fn run() {
            $t = 0
            $n = [1, 2]
            for i in 0..3 {
                $t = $t + $n->count()
                $n = $i == 1 ? 5 : $n
            }
            return $t
        }
        echo @run()
        """, null)]
    public void EveryWayAgrees(string code, string expected)
    {
        var result = Same(code);
        if (expected != null) Assert.Equal((expected, (string)null), result);
        Assert.False(result.Error?.StartsWith("Syntax", StringComparison.Ordinal) == true, result.Error);
    }

    private static readonly object Switch = new object();

    // With the second copies and without.
    private static ((string Output, string Error) With, (string Output, string Error) Without) Both(string code, long maxSteps)
    {
        lock (Switch)
        {
            bool loops = FastBlocks.Loops;
            try
            {
                Assert.True(loops);
                var with = Run(code, Compilation.Full, maxSteps);
                FastBlocks.Loops = false;
                return (with, Run(code, Compilation.Full, maxSteps));
            }
            finally
            {
                FastBlocks.Loops = loops;
            }
        }
    }

    private static (string Output, string Error) SameSteps(string code, long maxSteps)
    {
        var (with, without) = Both(code, maxSteps);
        Assert.True(without == with, $"at {maxSteps}: {without.Error} / {with.Error}");
        return with;
    }

    private const string Counted = """
        fn run(n) {
            $t = 0
            for a in 0..$n {
                for b in 0..$n {
                    if $b > $a {
                        $t = $t + 1
                    } elif $b == $a {
                        $t = $t + 2
                    } else {
                        continue
                    }
                }
                $k = 0
                while $k < $a {
                    $k = $k + 1
                    if $k == 3 {
                        break
                    }
                }
            }
            return $t
        }
        echo @run(12)
        """;

    /// <summary>The limit on steps stops a loop at the same statement with its second copy and without, wherever that is.</summary>
    [Fact]
    public void StepsAreCountedTheSame()
    {
        Assert.Null(Same(Counted).Error);
        int stopped = 0;
        var differ = new List<string>();
        for (long max = 1; max < 1200; max += 5)
        {
            var (with, without) = Both(Counted, max);
            if (with.Error != null) stopped++;
            if (with != without) differ.Add($"{max}: {without.Error?.Split('@')[1]} / {with.Error?.Split('@')[1]}");
        }
        Assert.True(differ.Count == 0, differ.Count + ": " + string.Join("; ", differ.Take(60)));
        Assert.InRange(stopped, 20, 220);
        Assert.Null(SameSteps(Counted, 100000).Error);
    }

    /// <summary>Reading and setting lists as well.</summary>
    [Fact]
    public void StepsAreCountedTheSameWithLists()
    {
        const string code = """
            fn run(n) {
                $list = []
                for i in 0..$n {
                    $list[$i] = $i
                }
                $t = 0
                for a in 0..$n {
                    for b in 0..$n {
                        if $list[$b] > $a {
                            $t = $t + $list[$a]
                        }
                    }
                }
                return $t
            }
            echo @run(12)
            """;
        for (long max = 1; max < 600; max += 3)
        {
            var (with, without) = Both(code, max);
            Assert.Equal(without, with);
        }
    }

    /// <summary>With the commands, powers and counts the second copy works out itself.</summary>
    [Fact]
    public void StepsAreCountedTheSameWithCommands()
    {
        const string code = """
            import KScript.Math
            fn run(n) {
                $list = []
                for i in 0..$n {
                    $list[$list->count()] = @abs($i - 5) + 2 ** ($i % 4)
                }
                $t = 0
                for a in 0..$n {
                    for b in 0..$list->count() {
                        if @max($list[$b], $a) > @min(6, $b) {
                            $t = $t + @floor($list[$a] / 3) + @ceil($b / 2)
                        }
                    }
                }
                return $t
            }
            echo @run(12)
            """;
        Assert.Null(Same(code).Error);
        for (long max = 1; max < 700; max += 3)
        {
            var (with, without) = Both(code, max);
            Assert.Equal(without, with);
        }
        const string walked = """
            fn run(n) {
                $list = [3, 1, 4, 1, 5]
                $t = 0
                for a in 0..$n {
                    for x in $list {
                        if $x > $a % 4 {
                            $t = $t + $x
                        } else {
                            $list[$list->count()] = $a
                            continue
                        }
                        for y in $list {
                            if $y == 4 {
                                break
                            }
                            $t = $t + 1
                        }
                    }
                }
                return "{ $t } { $list->count() }"
            }
            echo @run(9)
            """;
        Assert.Null(Same(walked).Error);
        for (long max = 1; max < 900; max += 2)
        {
            var (with, without) = Both(walked, max);
            Assert.Equal(without, with);
        }
    }

    /// <summary>
    /// With whole numbers that turn into fractions part way, a for-each over a list that grows and is replaced, and
    /// returns from inside the loops: wherever the limit lands, it stops at the same statement.
    /// </summary>
    [Fact]
    public void StepsAreCountedTheSameWithWholeNumbersAndWalks()
    {
        const string code = """
            import KScript.Math
            fn run(n) {
                $list = [3, 1, 4, 1, 5]
                $other = [2, 7, 1]
                $w = 0
                $t = 0
                for a in 0..$n {
                    $w = $w + @max($a, 2) %% 7 - @min($a ~/ 2, 3)
                    if $a == 4 {
                        $w = $w + 0.5
                    }
                    for x in $list {
                        if $x > 4 {
                            $t = $t + 2 ** ($x % 3) + @abs($x - $a)
                        } elif $x == 1 {
                            $list[$list->count()] = $a % 3
                            continue
                        } else {
                            $t = $t + @floor($w) + @ceil($x / 2)
                        }
                        if $t > 100000 {
                            return -1
                        }
                        $k = 0
                        while $k < $x {
                            $k = $k + 1
                            if $k * $k > $a {
                                break
                            }
                        }
                        $t = $t + $k
                    }
                    $list = $a % 4 == 3 ? $other : $list
                }
                for x in $list {
                    if $x == 7 {
                        return "{ $t } { $w } { $list->count() }"
                    }
                }
                return 'none'
            }
            echo @run(6)
            """;
        Assert.Equal(("217 12.5 6\n", (string)null), Same(code));
        // Every limit through the first turns, then every seventh, up to the one it runs to the end under.
        long max = 1;
        for (; max < 2000; max += max < 160 ? 1 : 7)
        {
            var (with, without) = Both(code, max);
            Assert.Equal(without, with);
            if (with.Error == null) break;
        }
        Assert.InRange(max, 300, 1999);
    }

    /// <summary>A limit far into a long loop is kept to the step.</summary>
    [Fact]
    public void ALimitFarInIsExact()
    {
        const string code = """
            fn run(n) {
                $t = 0
                for i in 0..$n {
                    $t = $t + 1
                }
                return $t
            }
            echo @run(2000000)
            """;
        var at = SameSteps(code, 1500000);
        Assert.NotNull(at.Error);
        Assert.NotNull(SameSteps(code, 2000001).Error);
        Assert.Null(SameSteps(code, 5000000).Error);
    }
}

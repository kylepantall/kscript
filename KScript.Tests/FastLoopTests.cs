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

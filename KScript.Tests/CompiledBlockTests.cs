using System.Globalization;

using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// Blocks are compiled before they run (see FastBlocks). Every program here runs four ways (compiled to methods,
/// compiled with variables in slots, compiled with variables in scopes, and interpreted) and must print the same thing, or stop with the
/// same error at the same place.
/// </summary>
public class CompiledBlockTests
{
    private static (string Output, string Error) Run(string code, Compilation compile)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var options = new InterpreterOptions { Timeout = TimeSpan.FromSeconds(20), Compile = compile };
        try
        {
            new Interpreter(KScriptHost.ForText(output, ""), options: options).RunText(code, Path.Combine(Path.GetTempPath(), "compiled.kscript"));
            return (output.ToString(), null);
        }
        catch (KScriptException e)
        {
            return (output.ToString(), $"{e.Type}: {e.Message} @{e.Line}:{e.Column}");
        }
    }

    [Fact]
    public void A_short_lived_interpreter_keeps_loops_in_the_first_tier()
    {
        // A server makes an interpreter for each request: a method compiled for a loop would be made again every time.
        var options = new InterpreterOptions();
        Compilation usual = options.Compile;
        options.ShortLived = true;
        Assert.True(options.ShortLived);
        Assert.Equal(usual == Compilation.Full ? Compilation.Regions : usual, options.Compile);
        options = new InterpreterOptions { Compile = Compilation.Off, ShortLived = true };
        Assert.Equal(Compilation.Off, options.Compile);
        Assert.Equal(("0\n1\n2\n", (string)null), Run("for n in [0, 1, 2] {\n  echo $n\n}", new InterpreterOptions { ShortLived = true }.Compile));
    }

    private static (string Output, string Error) Same(string code)
    {
        var interpreted = Run(code, Compilation.Off);
        Assert.Equal(interpreted, Run(code, Compilation.Scopes));
        Assert.Equal(interpreted, Run(code, Compilation.Regions));
        Assert.Equal(interpreted, Run(code, Compilation.Full));
        return interpreted;
    }

    [Theory]
    [InlineData("""
        fn fib(n) {
            if $n < 2 { return $n }
            return @fib($n - 1) + @fib($n - 2)
        }
        echo @fib(15)
        """, "610\n")]
    [InlineData("""
        fn sum(n) {
            $t = 0
            $i = 0
            while $i < $n {
                $i += 1
                if $i % 3 == 0 { continue }
                if $i > 20 { break }
                $t += $i
            }
            return $t
        }
        echo @sum(100)
        """, "147\n")]
    [InlineData("""
        fn knap(tin, n) {
            $one = []
            for i in 0..($tin + 1) { $one[$one->count()] = 0 }
            for k in 0..$n {
                $w = 10 + $k % 80
                $v = $k * 2 + 3
                $c = $tin
                while $c >= $w {
                    $cand = $one[$c - $w] + $v
                    if $cand > $one[$c] { $one[$c] = $cand }
                    $c -= 1
                }
            }
            return $one[$tin]
        }
        echo @knap(300, 40)
        """, null)]
    [InlineData("""
        fn shadow() {
            $x = 1
            if true {
                $x = 2
                $y = 3
            }
            return "{$x} {$y ?? 'none'}"
        }
        echo @shadow()
        """, null)]
    [InlineData("""
        fn pairs(m) {
            $out = []
            for k, v in $m { $out[$out->count()] = "{$k}={$v}" }
            return $out->join(',')
        }
        echo @pairs({a: 1, b: 2})
        """, "a=1,b=2\n")]
    [InlineData("""
        fn makers() {
            $fs = []
            for i in [1, 2, 3] { $fs[$fs->count()] = fn() => $i * 10 }
            return $fs->map(fn(f) => $f())->join(' ')
        }
        echo @makers()
        """, null)]
    [InlineData("""
        fn first(list, want) {
            for item in $list {
                for j in [1, 2] {
                    if $item * $j == $want { return "{$item}*{$j}" }
                }
            }
            return 'none'
        }
        echo @first([1, 2, 3], 6)
        echo @first([1], 9)
        """, "3*2\nnone\n")]
    [InlineData("""
        fn rec() {
            $r = {name: 'a', n: 1}
            $r.n += 4
            $r.name = $r.name + 'b'
            return "{$r.name}{$r.n}"
        }
        echo @rec()
        """, "ab5\n")]
    [InlineData("""
        fn loud(xs) {
            for x in $xs { echo $x }
        }
        @loud(['p', 'q'])
        """, "p\nq\n")]
    [InlineData("""
        fn typed() {
            $n: int = 2
            $n = $n * 3
            return $n
        }
        echo @typed()
        """, "6\n")]
    [InlineData("""
        fn bad() {
            $a = 1
            $b = $a + @missing_thing()
            return $b
        }
        echo @bad()
        """, null)]
    [InlineData("""
        fn idx() {
            $l = [1, 2]
            return $l[5]
        }
        echo @idx()
        """, null)]
    [InlineData("""
        fn wrong() {
            $n: int = 1
            $n = 'text'
            return $n
        }
        echo @wrong()
        """, null)]
    [InlineData("""
        $total = 0
        for i in [1, 2, 3, 4] { $total += $i }
        echo $total
        """, "10\n")]
    [InlineData("""
        fn count() {
            $seen = 0
            for i in [1, 2, 3] {
                $inner = $i * 2
                $seen += $inner
            }
            return $seen
        }
        echo @count()
        """, "12\n")]
    // A loop over a range walks its numbers as it goes: far past the 10 million a range value may hold.
    [InlineData("""
        fn first(n) {
            $seen = []
            for i in 0..$n {
                if $i == 3 { break }
                $seen = $seen->push($i)
            }
            return $seen
        }
        echo @first(50000000)
        for i in 0..50000000 {
            if $i == 2 { break }
            echo $i
        }
        """, "0, 1, 2\n0\n1\n")]
    [InlineData("""
        fn walk() {
            $out = []
            for i in 0..=1 step 0.25 { $out = $out->push($i) }
            for i in 5..0 { $out = $out->push($i) }
            for i in 10..=0 step -5 { $out = $out->push($i) }
            for i in 3..3 { $out = $out->push($i) }
            for i in 4 { $out = $out->push($i) }
            return $out
        }
        echo @walk()
        $top = []
        for i in 1..=3 { $top = $top->push($i) }
        echo $top
        """, "0, 0.25, 0.5, 0.75, 1, 5, 4, 3, 2, 1, 10, 5, 0, 0, 1, 2, 3\n1, 2, 3\n")]
    [InlineData("""
        fn make() {
            $fs = []
            for i in 0..3 {
                $k = $i * 10
                $fs = $fs->push(fn(x) => $x + $k + $i)
            }
            return $fs
        }
        echo @make()->map(fn(f) => $f(1))
        fn later() {
            $t = 1
            $g = fn(x) => $x + $t
            $t = 5
            return $g(0)
        }
        echo @later()
        fn early() {
            $g = fn(x) => $x + $u
            $u = 7
            return $g(0)
        }
        echo @early()
        fn param(w: bool) {
            return [1, 2]->map(fn(c) => $w ? $c : 0)
        }
        echo @param(true)
        """, "1, 12, 23\n5\n7\n1, 2\n")]
    [InlineData("""
        fn bad() {
            for i in 0..10 step 0 { echo $i }
        }
        @bad()
        """, null)]
    // A function with a body of statements changes a variable of the function that made it.
    // An if's chain carried through elifs, a for's else and an elif left to the first tier, in a function called
    // often enough to be compiled.
    [InlineData("""
        fn pick(n) {
            $out = ''
            for i in 0..$n {
                if $i % 3 == 0 { $out = $out + 'a' } elif $i % 3 == 1 { $out = $out + 'b' } else { $out = $out + 'c' }
                for k in 0..($i % 2) { $out = $out + 'x' }
                else { $out = $out + 'e' }
                for k in [] { $out = $out + 'y' }
                else { $out = $out + 'n' }
                if $i > 100 { $out = $out + 'z' }
                elif @string_of($i) == '4' { $out = $out + 'f' }
                elif $i == 5 { $out = $out + 'g' }
                else { $out = $out + '.' }
            }
            return $out
        }
        fn string_of(v) { return "{ $v }" }
        $last = ''
        for r in 0..80 { $last = @pick(9) }
        echo $last
        """, "aen.bxn.cen.axn.benfcxngaen.bxn.cen.\n")]
    [InlineData("""
        fn apply(f) {
            @f()
            @f()
            @f()
        }
        fn run() {
            $count = 0
            $bump = fn() { $count += 1 }
            @apply($bump)
            return $count
        }
        echo @run()
        """, "3\n")]
    public void CompiledAndInterpretedAgree(string code, string expected)
    {
        var result = Same(code);
        if (expected != null) Assert.Equal((expected, (string)null), result);
        // A program that only fails to parse would agree with itself without running anything.
        Assert.False(result.Error?.StartsWith("Syntax", StringComparison.Ordinal) == true, result.Error);
    }
}

using System.Globalization;

using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// Blocks are compiled before they run (see FastBlocks). Every program here runs three ways (compiled with variables
/// in slots, compiled with variables in scopes, and interpreted) and must print the same thing, or stop with the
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

    private static (string Output, string Error) Same(string code)
    {
        var interpreted = Run(code, Compilation.Off);
        Assert.Equal(interpreted, Run(code, Compilation.Scopes));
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
    public void CompiledAndInterpretedAgree(string code, string expected)
    {
        var result = Same(code);
        if (expected != null) Assert.Equal((expected, (string)null), result);
        // A program that only fails to parse would agree with itself without running anything.
        Assert.False(result.Error?.StartsWith("Syntax", StringComparison.Ordinal) == true, result.Error);
    }
}

using System.Globalization;

using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// Calls to script functions take a shorter path when every argument is positional, and maps, fields and list
/// items have shortcuts in compiled code. Each program here runs interpreted and compiled three ways and must
/// print the same thing, or stop with the same error at the same place, as the expected result.
/// </summary>
public class CompiledCallTests
{
    private static (string Output, string Error) Run(string code, Compilation compile, long? maxSteps)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var options = new InterpreterOptions { Timeout = TimeSpan.FromSeconds(20), Compile = compile, MaxSteps = maxSteps };
        try
        {
            new Interpreter(KScriptHost.ForText(output, ""), options: options).RunText(code, Path.Combine(Path.GetTempPath(), "calls.kscript"));
            return (output.ToString(), null);
        }
        catch (KScriptException e)
        {
            return (output.ToString(), $"{e.Type}: {e.Message} @{e.Line}:{e.Column}");
        }
    }

    private static void Expect(string code, string output, string error = null, long? maxSteps = null,
        (string Output, string Error)? interpreted = null)
    {
        Assert.Equal(interpreted ?? (output, error), Run(code, Compilation.Off, maxSteps));
        foreach (var mode in new[] { Compilation.Scopes, Compilation.Regions, Compilation.Full })
            Assert.Equal((output, error), Run(code, mode, maxSteps));
    }

    [Fact]
    public void TypedParametersConvertOrRefuse()
    {
        Expect("""
            fn add(a: number, b: number) { return $a + $b }
            fn twice(s: string) { return $s + $s }
            echo @add(1, 2)
            echo @twice('ab')
            echo @add('x', 2)
            """, "3\nabab\n", "Type: The 'a' argument of @add() must be a number, but got the string 'x'. @5:11");
    }

    [Fact]
    public void TooFewAndTooManyArguments()
    {
        Expect("""
            fn two(a, b) { return $a }
            echo @two(1, 2)
            echo @two(1)
            """, "1\n", "Argument: @two() needs a value for 'b'. @3:6");
        Expect("""
            fn two(a, b) { return $a }
            echo @two(1, 2, 3)
            """, "", "Argument: @two() takes 2 arguments but was given 3. @2:17");
    }

    [Fact]
    public void DefaultsFillMissingArguments()
    {
        Expect("""
            fn greet(name, greeting = 'hi', n: number = 2) { return "{$greeting} {$name} {$n}" }
            echo @greet('rex')
            echo @greet('rex', 'yo')
            echo @greet('rex', 'yo', 5)
            """, "hi rex 2\nyo rex 2\nyo rex 5\n");
    }

    [Fact]
    public void RecursionLimitStopsTheSameWay()
    {
        Expect("""
            fn down(n) { return @down($n + 1) }
            echo @down(0)
            """, "", "Limit: Too much recursion: more than 1000 function calls inside each other. @1:21");
    }

    [Fact]
    public void RedefinedFunctionIsCalledAfterwards()
    {
        Expect("""
            fn f(x) { return $x + 1 }
            fn use() {
                $out = []
                for i in 0..2 { $out = $out->push(@f($i)) }
                return $out
            }
            echo @use()
            $f = fn(x) => $x - 1
            echo @use()
            fn swap() {
                $f = fn(x) => $x * 10
                return @f(2)
            }
            echo @swap()
            echo @use()
            """, "1, 2\n-1, 0\n20\n0, 10\n");
    }

    [Fact]
    public void ErrorInsideCalleeKeepsItsPlace()
    {
        Expect("""
            fn inner(l) {
                $x = 1
                return $l[9] * 2
            }
            fn outer() {
                $total = 0
                $total += @inner([1, 2])
                return $total
            }
            echo @outer()
            """, "", "Type: '*' in '$l[9] * 2' needs a number, but got null. @3:12");
    }

    [Fact]
    public void ReturnTypeIsChecked()
    {
        Expect("""
            fn num(): number { return 'text' }
            fn ok(): number { return 4 }
            echo @ok()
            echo @num()
            """, "4\n", "Type: The result of num() must be a number, but got the string 'text'. @4:6");
    }

    [Fact]
    public void ClosuresSeeTheirVariables()
    {
        Expect("""
            fn adder(n) { return fn(x) => $x + $n }
            fn run() {
                $a = @adder(3)
                $total = 0
                for i in 0..4 { $total += $a($i) }
                return $total
            }
            echo @run()
            fn early(x) {
                $f = fn() {
                    if $x > 2 { return 'big' }
                    return 'small'
                }
                return $f()
            }
            echo @early(1) + ' ' + @early(5)
            """, "18\nsmall big\n");
    }

    private const string Limit = "Limit: The script took more than 20,000 steps. Is there an endless loop? @3:5";

    // Interpreted and compiled code already count steps differently; each must keep its own count.
    [Fact]
    public void StepLimitInsideCallee()
    {
        Expect("""
            fn spin(n) {
                $i = 0
                while $i < $n { $i += 1 }
                return $i
            }
            fn run() {
                $t = 0
                for k in 0..100 {
                    $t += @spin(1000)
                    echo $t
                }
                return $t
            }
            echo @run()
            """, "1000\n2000\n3000\n4000\n5000\n6000\n7000\n8000\n9000\n", Limit, maxSteps: 20_000,
            interpreted: ("1000\n2000\n3000\n", Limit));;
    }

    [Fact]
    public void FunctionCatchesStillApply()
    {
        Expect("""
            fn risky(l) {
                return $l[5] * 2
            } catch err {
                return 'caught'
            }
            fn run() { return @risky([1]) }
            echo @run()
            """, "caught\n");
    }

    [Fact]
    public void MapsFieldsAndItems()
    {
        Expect("""
            fn run() {
                $m = {}
                $m['a'] = 1
                $m.b = 2
                $m['a'] = $m['a'] + 10
                $grid = [[1, 2], [3, 4]]
                $grid[1][0] = 30
                $cover = { cover: {} }
                for i in 0..3 { $cover.cover["k{$i}"] = $i * 2 }
                echo $m['a'] + ' ' + $m.b + ' ' + $m['missing'] + ' ' + $grid[1][0] + ' ' + $grid[0][1]
                echo $cover.cover['k2'] + ' ' + $cover.cover->count()
                $l = []
                $l[0] = 'x'
                $l[$l->count()] = 'y'
                echo $l
                $l[5] = 'z'
                return $l
            }
            echo @run()
            """, "11 2  30 2\n4 3\nx, y\n", "Index: Index 5 is outside the list (it has 2 items). @16:5");
    }

    [Fact]
    public void ConstantsAndTypedItemsStillRefuse()
    {
        Expect("""
            const $limits = { a: 1 }
            fn run() {
                $limits['a'] = 2
                return $limits['a']
            }
            echo @run()
            """, "", "Const: $limits is const, so it can't be changed. @3:5");
        Expect("""
            fn run() {
                $l: number[] = [1, 2]
                $l[0] = 'text'
                return $l
            }
            echo @run()
            """, "", "Type: An item of $l must be a number, but got the string 'text'. @3:5");
    }

    [Fact]
    public void CallsFromCompiledBodies()
    {
        const string code = """
            fn apply(f, x) { return $f($x) }
            fn run() {
                $total = 0
                $double = fn(x) => $x * 2
                for i in 0..3 { $total += @apply($double, $i) }
                return $total
            }
            echo @run()
            fn g(a, b = $a * 2) { return $a + $b }
            fn h(n: int) { return $n }
            fn calls() {
                $t = 0
                for i in 0..3 { $t += @g($i) + @g($i, 1) + @h($i + 0.5) }
                return $t
            }
            echo @calls()
            fn same<T>(a: T, b: T) { return $a }
            fn gen() { return @same(1, 2) + @same('a', 'b') }
            echo @gen()
            fn mixed() { return @same(1, 'b') }
            echo @mixed()
            """;
        var interpreted = Run(code, Compilation.Off, null);
        Assert.Equal("6\n18\n1a\n", interpreted.Output);
        Assert.StartsWith("Type: @same() takes one type for T", interpreted.Error);
        Expect(code, interpreted.Output, interpreted.Error);
    }

    [Fact]
    public void ArgumentErrorsFromCompiledBodies()
    {
        foreach (string call in new[] { "@two(1)", "@two(1, 2, 3)", "@typed('x', 1)", "@typed(1, 2)", "@nothing(1)", "@notfn(1)" })
        {
            string code = $$"""
                fn two(a, b) { return $a }
                fn typed(a: number, b: string) { return $b }
                $notfn = 3
                fn run() {
                    $t = 0
                    for i in 0..2 { $t += 1 }
                    return {{call}}
                }
                echo @run()
                """;
            var interpreted = Run(code, Compilation.Off, null);
            Assert.NotNull(interpreted.Error);
            Expect(code, interpreted.Output, interpreted.Error);
        }
    }

    [Fact]
    public void OutsideContainersRefuseTheSameWay()
    {
        foreach (string set in new[] { "$g0.a['x'] = 1", "$num['x'] = 1", "$nope['x'] = 1", "$list['x'] = 1", "$list[7] = 1", "$m[1] = 'one'" })
        {
            string code = $$"""
                $g0 = { a: null }
                $num = 5
                $list = [1]
                $m = {}
                fn run() {
                    for i in 0..2 { {{set}} }
                    return $m
                }
                echo @run()
                """;
            var interpreted = Run(code, Compilation.Off, null);
            Expect(code, interpreted.Output, interpreted.Error);
        }
    }

    [Fact]
    public void CoreMethodsAnswerAsInvoked()
    {
        const string code = """
            fn run(l, m) {
                $out = []
                for i in 0..3 {
                    $out[$out->count()] = $l->count()
                    $out[$out->count()] = $m->count()
                    $out[$out->count()] = $m->has('a')
                    $out[$out->count()] = $m->has(1)
                    $out[$out->count()] = $m->has('zz')
                    $out[$out->count()] = $i->to_string() + '!'
                    $out[$out->count()] = (0.1 + 0.2)->to_string()
                    $out[$out->count()] = 'text'->count()
                    $out[$out->count()] = []->count()
                    $out[$out->count()] = [[1], [2]]->count()
                }
                return $out
            }
            echo @run([1, 2, 3], { a: 1, '1': 2 })
            fn bad(x) {
                $t = 0
                for i in 0..2 { $t += $x->count() }
                return $t
            }
            echo @bad([1])
            echo @bad(null)
            """;
        var interpreted = Run(code, Compilation.Off, null);
        Assert.StartsWith("Null:", interpreted.Error);
        Expect(code, interpreted.Output, interpreted.Error);
    }

    [Fact]
    public void ExtensionsStillOverrideCoreMethods()
    {
        foreach (string extend in new[] { "extend list {\n  override fn count() => 99\n}\n", "extend map {\n  override fn has(k) => 'yes'\n}\n",
            "extend number {\n  override fn to_string() => 'N'\n}\n", "" })
        {
            string code = extend + """
                fn run() {
                    $l = [1, 2]
                    $m = { a: 1 }
                    for i in 0..2 {
                        echo $l->count()
                        echo $m->has('a')
                        echo $i->to_string()
                    }
                    return 'done'
                }
                echo @run()
                """;
            var interpreted = Run(code, Compilation.Off, null);
            Assert.Null(interpreted.Error);
            Expect(code, interpreted.Output, interpreted.Error);
        }
    }

    [Fact]
    public void CountWithArgumentsStillRefuses()
    {
        const string code = """
            fn run(l) {
                $t = 0
                for i in 0..2 { $t += $l->count(1) }
                return $t
            }
            echo @run([1, 2])
            """;
        var interpreted = Run(code, Compilation.Off, null);
        Assert.NotNull(interpreted.Error);
        Expect(code, interpreted.Output, interpreted.Error);
    }

    [Fact]
    public void EachKindOfTypedParameter()
    {
        foreach (string call in new[] { "@f(1, 'a', 2.5, null, [1], { a: 1 }, true)", "@f(1, 'a', 2.5, 3, 4, { a: 1 }, true)",
            "@f('1', 'a', 2.5, null, [1], { a: 1 }, true)", "@f(1, 2, 2.5, null, [1], { a: 1 }, true)", "@f(1, 'a', 2.5, null, [1], [1], true)",
            "@f(1, 'a', 2.5, null, [1], { a: 1 }, 'yes')", "@f(1, 'a', 'x', null, [1], { a: 1 }, true)" })
        {
            string code = $$"""
                fn f(a: number, b: string, c: int, d: number?, e: number[], g: map, h: bool) { return "{$a} {$b} {$c} {$d} {$e} {$g.a} {$h}" }
                fn run() {
                    $out = ''
                    for i in 0..2 { $out = {{call}} }
                    return $out
                }
                echo @run()
                """;
            var interpreted = Run(code, Compilation.Off, null);
            Expect(code, interpreted.Output, interpreted.Error);
        }
    }

    // A block run as a block (a closure's body, a loop's) hands its return on as a signal.
    [Fact]
    public void ReturnsFromCompiledClosuresAndLoops()
    {
        Expect("""
            fn pick(l) {
                $find = fn(want) {
                    $i = 0
                    while true {
                        if $l[$i] == $want {
                            return $i
                        }
                        $i = $i + 1
                    }
                }
                return $find(3) + $find(1)
            }
            echo @pick([1, 2, 3])
            $first = fn(l) {
                for x in $l {
                    if $x > 1 {
                        return $x
                    }
                }
                return null
            }
            echo $first([1, 5, 7])
            for k in 0..100 {
                if $k == 3 {
                    echo 'three'
                }
            }
            """, "2\n5\nthree\n");
    }
}

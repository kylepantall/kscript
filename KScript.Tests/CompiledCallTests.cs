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
    private static (string Output, string Error) Run(string code, Compilation compile, long? maxSteps, string dir = null)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var options = new InterpreterOptions { Timeout = TimeSpan.FromSeconds(20), Compile = compile, MaxSteps = maxSteps };
        try
        {
            new Interpreter(KScriptHost.ForText(output, ""), options: options).RunText(code, Path.Combine(dir ?? Path.GetTempPath(), "calls.kscript"));
            return (output.ToString(), null);
        }
        catch (KScriptException e)
        {
            return (output.ToString(), $"{e.Type}: {e.Message} @{e.Line}:{e.Column}");
        }
    }

    private static void Expect(string code, string output, string error = null, long? maxSteps = null,
        (string Output, string Error)? interpreted = null, string dir = null)
    {
        Assert.Equal(interpreted ?? (output, error), Run(code, Compilation.Off, maxSteps, dir));
        foreach (var mode in new[] { Compilation.Scopes, Compilation.Regions, Compilation.Full })
            Assert.Equal((output, error), Run(code, mode, maxSteps, dir));
    }

    /// <summary>As <see cref="Expect"/>, with whatever the interpreter gives as the expected result.</summary>
    private static void SameAsInterpreted(string code, long? maxSteps = null, string dir = null)
    {
        var interpreted = Run(code, Compilation.Off, maxSteps, dir);
        Expect(code, interpreted.Output, interpreted.Error, maxSteps, dir: dir);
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

    // A function called often enough from compiled code runs its compiled body straight from the call: the
    // values are still checked and converted as the parameters' types say, and a wrong one is still refused.
    [Fact]
    public void CompiledCalleesCalledOftenCheckTheirArguments()
    {
        SameAsInterpreted("""
            fn add(a: number, b: int, c: string) { return $a + $b + $c->count() }
            fn run(bad) {
                $t = 0
                for i in 0..300 {
                    $t += @add($i, 2.7, 'xy')
                    if $i == 250 { $t += @add($i, 1, $bad) }
                }
                return $t
            }
            echo @run('z')
            echo @run(5)
            """);
    }

    // Parameters are read from the call's scope as before: set in the body, read after a call, read many times.
    [Fact]
    public void ParametersReadAndSetInCompiledCallees()
    {
        Expect("""
            fn id(v) { return $v }
            fn f(a: number, b: number, c, d: list, e: map, g: number, h: number) {
                $a = $a + 1
                $x = @id($b) + $a + $b + $a
                if $c != null { $x += $c->count() }
                $d[0] = $d[0] + $g
                return $x + $e.k + $h + $d[0]
            }
            fn run() {
                $t = 0
                $l = [0]
                for i in 0..200 { $t += @f($i, 2, $i % 2 == 0 ? 'abc' : null, $l, { k: $i }, 1, -1) }
                return "{$t} {$l[0]}"
            }
            echo @run()
            """, "81100 200\n");
    }

    // The slow paths of a compiled callee are calls out of its method; each still fails where the interpreter does,
    // after the callee has been called often enough to be compiled.
    [Fact]
    public void SlowPathsOfCompiledCalleesKeepTheirPlace()
    {
        foreach (string bad in new[]
        {
            "$a - $b", "-$b", "$a < $b", "$b[1]", "$b.k", "$b->nope()", "$a ~/ $b", "$a + $b * 2",
            "@missing($a)", "$g[$b] = 1", "$c[0] = $b", "$g2 += $b", "$k = $b", "$u.x = $b",
        })
        {
            string code = $$"""
                $g = [0, 0]
                const $c = [1]
                $g2 = 0
                $k = 0
                $u = { x: 0 }
                fn f(a, b) {
                    $t = $a
                    if $b == 'x' { {{bad}} }
                    return $t + $b
                }
                fn run() {
                    $s = 0
                    for i in 0..200 { $s += @f($i, 1) }
                    echo $s
                    echo @f(1, 'x')
                    return @f(2, [1])
                }
                echo @run()
                echo "{$g2} {$k} {$u.x}"
                """;
            var interpreted = Run(code, Compilation.Off, null);
            Assert.StartsWith("20100\n", interpreted.Output);
            Expect(code, interpreted.Output, interpreted.Error);
        }
    }

    // A variable of the scope outside is read again after anything that could change it, here a closure that sets it.
    [Fact]
    public void OutsideVariablesReadAgainAfterCalls()
    {
        SameAsInterpreted("""
            $n = 1
            fn bump() { $n += 1 }
            fn f(a) {
                $x = $n + $a
                @bump()
                $y = $n + $a
                $z = $n + $x
                return $x * 100 + $y * 10 + $z
            }
            fn run() {
                $t = 0
                for i in 0..100 { $t += @f(1) }
                echo $t
                $n = 'a'
                return @f(1)
            }
            echo @run()
            """);
    }

    // A deep recursion of a compiled function hits the same limit at the same place.
    [Fact]
    public void RecursionLimitInCompiledCallees()
    {
        Expect("""
            fn down(n: number, acc: number) {
                if $n == 0 { return $acc }
                return @down($n - 1, $acc + 1)
            }
            echo @down(500, 0)
            echo @down(2000, 0)
            """, "500\n", "Limit: Too much recursion: more than 1000 function calls inside each other. @3:12");
    }

    // A call remembers where it found its function only while nothing could have changed what the name means.
    [Fact]
    public void FunctionsFoundAgainWhenTheNameChanges()
    {
        Expect("""
            fn f(x) { return $x + 1 }
            fn g(x) { return $x * 2 }
            fn use(n) {
                $t = 0
                for i in 0..$n { $t += @f($i) }
                return $t
            }
            echo @use(100)
            $f = @g
            echo @use(100)
            $f = fn(x) => 0
            echo @use(100)
            fn shadow(f) {
                $t = 0
                for i in 0..100 { $t += @f($i) }
                return $t
            }
            echo @shadow(@g)
            fn local() {
                fn f(x) { return 3 }
                $t = 0
                for i in 0..100 { $t += @f($i) }
                return $t
            }
            echo @local()
            echo @use(100)
            $f = 5
            echo @use(100)
            """, "5050\n9900\n0\n9900\n300\n0\n", "Name: Unknown command @f(). Did you mean @t? @5:28");
    }

    // A function made anew by each call of its maker keeps its own closure, however often it is called.
    [Fact]
    public void FunctionsDeclaredInsideCalledOften()
    {
        Expect("""
            fn maker(k) {
                fn inner(x: number) { return $x + $k }
                $t = 0
                for i in 0..100 { $t += @inner($i) }
                return $t
            }
            $out = []
            for k in 0..3 { $out = $out->push(@maker($k * 1000)) }
            echo $out
            """, "4950, 104950, 204950\n");
    }

    // What the straight path doesn't take: return types, catches, value bodies, defaults, names and leftover
    // arguments go the usual way however often they are called.
    [Fact]
    public void FunctionsTheStraightPathLeavesAlone()
    {
        SameAsInterpreted("""
            fn typed(x: number): string { return $x > 150 ? $x : 'n' }
            fn caught(l) {
                return $l[5] * 2
            } catch err {
                return 1
            }
            fn value(x) => $x * 2
            fn some(a, b = 3) { return $a + $b }
            fn run() {
                $t = 0
                for i in 0..200 {
                    $t += @caught([1]) + @value($i) + @some($i) + @some(b: 1, a: $i) + @some($i, 2)
                    $s = @typed($i)
                }
                return $t
            }
            echo @run()
            """);
        SameAsInterpreted("""
            fn two(a, b) { return $a }
            fn run() {
                $t = 0
                for i in 0..200 { $t += @two($i, 1) }
                for i in 0..200 { $t += @two($i) }
                return $t
            }
            echo @run()
            """);
    }

    // Breaks, continues and returns inside a compiled callee behave as before.
    [Fact]
    public void SignalsFromCompiledCallees()
    {
        SameAsInterpreted("""
            fn first(l: list, want: number) {
                for x in $l {
                    if $x == $want { return $x * 10 }
                    if $x < 0 { continue }
                }
                return null
            }
            fn stray(n: number) {
                if $n > 150 { break }
                return $n
            }
            fn run() {
                $t = 0
                for i in 0..200 {
                    $t += @first([1, -2, 3], 3)
                    $t += @stray($i)
                }
                return $t
            }
            echo @run()
            """);
    }

    // The step limit stops a run of compiled calls at the same step.
    [Fact]
    public void StepLimitAcrossManyCompiledCalls()
    {
        Expect("""
            fn step(n: number) {
                $m = $n + 1
                return $m
            }
            fn run() {
                $t = 0
                for k in 0..100000 {
                    $t = @step($t)
                    if $t % 1000 == 0 { echo $t }
                }
                return $t
            }
            echo @run()
            """, "1000\n2000\n3000\n4000\n", "Limit: The script took more than 20,000 steps. Is there an endless loop? @7:5",
            maxSteps: 20_000, interpreted: ("1000\n", "Limit: The script took more than 20,000 steps. Is there an endless loop? @9:12"));
    }

    // A project's defaults for a built-in type still apply to every call (see TypeDefaults).
    [Fact]
    public void ProjectTypeDefaultsStillApply()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kscript-calls-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "kscript.json"), """{"types":{"string":{"min":3}}}""");
            SameAsInterpreted("""
                fn name(s: string, n: number) { return $s->count() + $n }
                fn run() {
                    $t = 0
                    for i in 0..200 { $t += @name($i < 150 ? 'abcd' : 'ab', $i) }
                    return $t
                }
                echo @run()
                """, dir: dir);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // A project whose kscript.json sets no type defaults: typed calls check their values as ever, without looking at
    // the file for each one.
    [Fact]
    public void AProjectWithNoTypeDefaultsChecksTypedCalls()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kscript-calls-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "kscript.json"), """{"name":"calls"}""");
            SameAsInterpreted("""
                fn name(s: string, n: number) { return $s->count() + $n }
                fn run() {
                    $t = 0
                    for i in 0..400 { $t += @name($i < 350 ? 'abcd' : 'ab', $i) }
                    return $t
                }
                echo @run()
                try { echo @name(5, 'x') } catch err { echo $err.message }
                """, dir: dir);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // A compiled function given every parameter makes its call's scope only when something could see it. Called
    // often, each of these runs with no scope until the call at 150 and after does something that looks.
    [Fact]
    public void CallsWithNoScopeGiveTheSameResults()
    {
        Expect("""
            fn fib(n: number) {
                if $n < 2 { return $n }
                return @fib($n - 1) + @fib($n - 2)
            }
            echo @fib(20)
            fn update(t: map, node: number, lo: number, hi: number, l: number, r: number, d: number) {
                if $r <= $lo or $hi <= $l { return null }
                if $l <= $lo and $hi <= $r {
                    $t.cover[$node] = $t.cover[$node] + $d
                } else {
                    $mid = ($lo + $hi) ~/ 2
                    @update($t, $node * 2, $lo, $mid, $l, $r, $d)
                    @update($t, $node * 2 + 1, $mid, $hi, $l, $r, $d)
                }
                if $t.cover[$node] > 0 {
                    $t.len[$node] = $t.ys[$hi] - $t.ys[$lo]
                } elif $hi - $lo == 1 {
                    $t.len[$node] = 0
                } else {
                    $t.len[$node] = $t.len[$node * 2] + $t.len[$node * 2 + 1]
                }
                return null
            }
            $t = { ys: [], cover: [], len: [] }
            for i in 0..33 { $t.ys[$i] = $i * 3 }
            for i in 0..128 {
                $t.cover[$i] = 0
                $t.len[$i] = 0
            }
            for k in 0..60 {
                @update($t, 1, 0, 32, $k % 29, $k % 29 + 3, 1)
                if $k % 7 == 0 { @update($t, 1, 0, 32, $k % 23, $k % 23 + 5, 1) }
            }
            echo $t.len[1]
            """, "6765\n93\n");
    }

    // What a function's body hands its scope to sees the parameters as they are: an interpolated string, a lambda
    // kept and called later, a lambda given to a method, a command that reads a variable of its caller by name
    // (@up reads $breakpoints) and one whose message works out the parameter again (@assert).
    [Fact]
    public void WhatSeesTheScopeSeesTheParameters()
    {
        SameAsInterpreted("""
            import KScript.Style
            import KScript.Test
            $k = 10
            fn seen(a: number, b, breakpoints) {
                $t = $a + $k
                if $a > 150 {
                    $keep = fn(x) => $x + $a + $t
                    $l = [1, 2]->map(fn(v) => $v * $a)
                    return "{$a}/{$b}/{$t} {$keep(1)} {@up('md')} {$l}"
                }
                return $t
            }
            fn check(n: number) {
                @assert($n < 190)
                return $n
            }
            fn run() {
                $total = 0
                for i in 0..200 {
                    $r = @seen($i, 'b', { md: 500 + $i })
                    if $i > 196 { echo $r }
                    elif $i <= 150 { $total += $r }
                    try {
                        $total += @check($i)
                    } catch e {
                        if $i < 192 { echo $e.message }
                    }
                }
                return $total
            }
            echo @run()
            """);
    }

    // An <echo>, which the region leaves to the interpreter, sees the parameters and the body's own variables.
    [Fact]
    public void EchoInsideAFunctionSeesItsParameters()
    {
        SameAsInterpreted("""
            fn say(a: number, b) {
                $c = $a * 2
                if $a % 50 == 0 {
                    echo "{$a} {$b} {$c}"
                }
                return $c
            }
            $t = 0
            for i in 0..201 { $t += @say($i, 'x') }
            echo $t
            """);
    }

    // An error that suggests a name looks among the parameters: a variable misspelt, a command misspelt next to
    // a parameter that holds a function (which a call by its own name finds).
    [Fact]
    public void ErrorsThatSuggestNamesSeeTheParameters()
    {
        foreach (string bad in new[] { "$countt + 1", "@fxx(1)", "@fx(1)", "$count.nope.deeper", "@count(1)" })
        {
            SameAsInterpreted($$"""
                fn f(count: number, fx) {
                    if $count == 150 { return {{bad}} }
                    return $count
                }
                fn run() {
                    $t = 0
                    for i in 0..200 { $t += @f($i, fn(x) => $x) }
                    return $t
                }
                echo @run()
                """);
        }
    }

    // A parameter set by the body, in its own block or an inner one, by = or +=, or shadowed by a let, reads as the
    // interpreter reads it, and so does a lambda made after.
    [Fact]
    public void ParametersSetAndShadowedWithNoScope()
    {
        SameAsInterpreted("""
            fn f(a: number, b: number) {
                $x = $a + $b
                if $a > 100 { $a = $a * 2 }
                if $a > 300 {
                    let b = 1000
                    $x += $b
                }
                $b += 1
                $g = fn() => $a + $b
                return $x + $a + $b + $g()
            }
            fn run() {
                $t = 0
                for i in 0..200 { $t += @f($i, 3) }
                return $t
            }
            echo @run()
            """);
    }

    // Variables from outside the function, read and set before its scope is made: changed between calls, set
    // through, a const refusing, a type read as a value, and one that isn't there until later.
    [Fact]
    public void OutsideVariablesWithNoScope()
    {
        SameAsInterpreted("""
            $k = 1
            $list = [0, 0]
            const $fixed = [1]
            type Pair { a: number, b: number }
            fn f(n: number) {
                $list[0] = $list[0] + $n
                if $n == 120 { $k = 5 }
                if $n == 160 { return Pair(a: $n, b: $k).a }
                if $n == 170 { $fixed[0] = 2 }
                return $n + $k
            }
            fn g(n: number) {
                if $n == 190 { return $late }
                return $n
            }
            fn run() {
                $t = 0
                for i in 0..200 {
                    try {
                        $t += @f($i) + @g($i)
                    } catch e {
                        echo $e.message
                    }
                }
                return "{$t} {$list[0]} {$k}"
            }
            echo @run()
            $late = 1
            echo @run()
            """);
    }

    // Calls from a body with no scope: to a parameter that holds a function, to a command, by name with named
    // arguments, and to a function that is redefined between runs.
    [Fact]
    public void CallsOutOfABodyWithNoScope()
    {
        SameAsInterpreted("""
            import KScript.Math
            fn two(a, b) { return $a - $b }
            fn g(x) { return $x + 1 }
            fn f(h, n: number) {
                return @h($n) + @max($n, 100) + @two(b: 1, a: $n) + @g($n)
            }
            fn run() {
                $t = 0
                for i in 0..200 { $t += @f(fn(x) => $x * 2, $i) }
                return $t
            }
            echo @run()
            $g = fn(x) => 0
            echo @run()
            """);
    }

    // Loops in a body with no scope: over a list parameter, over a range it bounds, nested number loops, and a
    // loop's own variable named as one outside.
    [Fact]
    public void LoopsInABodyWithNoScope()
    {
        SameAsInterpreted("""
            $x = 100
            fn f(l: list, n: number) {
                $s = 0
                for v in $l { $s += $v }
                for i in 0..$n { $s += $i }
                for i in 0..3 {
                    for j in 0..$n { $s += $i * $j }
                }
                for i in 0..2 {
                    $x = $i
                    $s += $x
                }
                return $s
            }
            fn run() {
                $t = 0
                for i in 0..200 { $t += @f([1, 2, $i], $i % 7) }
                return "{$t} {$x}"
            }
            echo @run()
            """);
    }

    // A function spawned on its own thread calls a function with no scope as often as the main thread does.
    [Fact]
    public void ThreadsCallFunctionsWithNoScope()
    {
        SameAsInterpreted("""
            fn add(a: number, b: number) { return $a + $b }
            fn sum(n: number) {
                $t = 0
                for i in 0..$n { $t = @add($t, $i) }
                return $t
            }
            fn background() { echo "background {@sum(500)}" }
            spawn(fn: @background)
            $here = @sum(300)
            """);
    }

    // The step limit stops a body with no scope at the same step, inside a call that is compiled. Each tier stops
    // where it always did: the method counts a run of steps and looks at the count when one is due.
    [Theory]
    [InlineData(1_000, "3:5", "8:29", "2:5")]
    [InlineData(3_333, "2:5", "8:29", "4:5")]
    [InlineData(9_999, "3:8", "8:5", "8:24")]
    public void StepLimitInsideACallWithNoScope(long limit, string interpreted, string compiled, string methods)
    {
        string code = """
            fn f(a: number, b: number) {
                $c = $a + $b
                if $c > 10 { $c = $c - 1 }
                return $c
            }
            fn run() {
                $t = 0
                for i in 0..5000 { $t = @f($t, 1) % 1000 }
                return $t
            }
            echo @run()
            """;
        string stopped = $"Limit: The script took more than {limit:N0} steps. Is there an endless loop? @";
        Assert.Equal((string.Empty, stopped + interpreted), Run(code, Compilation.Off, limit));
        Assert.Equal((string.Empty, stopped + compiled), Run(code, Compilation.Scopes, limit));
        Assert.Equal((string.Empty, stopped + compiled), Run(code, Compilation.Regions, limit));
        Assert.Equal((string.Empty, stopped + methods), Run(code, Compilation.Full, limit));
        // The whole run takes as many steps as it always did: 99,969 interpreted, 24,995 compiled.
        Assert.Equal(("10\n", (string)null), Run(code, Compilation.Off, 99_969));
        Assert.NotNull(Run(code, Compilation.Off, 99_968).Error);
        foreach (var mode in new[] { Compilation.Scopes, Compilation.Regions, Compilation.Full })
        {
            Assert.Equal(("10\n", (string)null), Run(code, mode, 24_995));
            Assert.NotNull(Run(code, mode, 24_994).Error);
        }
    }
}

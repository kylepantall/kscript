using System.Globalization;

using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// A <c>for</c> over a list walks the items the list had when the loop began, whatever the loop then does to the
/// list: through an alias, a function it calls or a closure, or in a loop over the same list inside it. Every program
/// here runs four ways (compiled to methods, compiled with variables in slots, compiled with variables in scopes, and
/// interpreted) and must print the same, and stop with the same error at the same place.
/// </summary>
public class LoopSnapshotTests
{
    private static (string Output, string Error) Run(string code, Compilation compile, bool xml, long? maxSteps = null)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var options = new InterpreterOptions { Timeout = TimeSpan.FromSeconds(20), Compile = compile, MaxSteps = maxSteps };
        try
        {
            new Interpreter(KScriptHost.ForText(output, ""), options: options).RunText(code, xml ? null : Path.Combine(Path.GetTempPath(), "snapshot.kscript"));
            return (output.ToString(), null);
        }
        catch (KScriptException e)
        {
            return (output.ToString(), $"{e.Type}: {e.Message} @{e.Line}:{e.Column}");
        }
    }

    private static (string Output, string Error) Same(string code, bool xml = false, long? maxSteps = null)
    {
        var interpreted = Run(code, Compilation.Off, xml, maxSteps);
        Assert.Equal(interpreted, Run(code, Compilation.Scopes, xml, maxSteps));
        Assert.Equal(interpreted, Run(code, Compilation.Regions, xml, maxSteps));
        Assert.Equal(interpreted, Run(code, Compilation.Full, xml, maxSteps));
        return interpreted;
    }

    private const string Grows = """
        fn grow(l: list) {
          $seen = []
          for x in $l {
            $seen[$seen->count()] = $x
            $l[$l->count()] = $x * 10
            if $l->count() > 1 {
              $l[1] = 99
            }
          }
          return "{ $seen->join(',') } / { $l->join(',') }"
        }
        echo @grow([1, 2, 3])
        $g = fn(l) {
          $seen = []
          for x in $l {
            $seen[$seen->count()] = $x
            $l[$l->count()] = $x * 10
            $l[2] = 77
          }
          return "{ $seen->join(',') } / { $l->join(',') }"
        }
        echo $g([1, 2, 3])
        $top = [4, 5, 6]
        for i, x in $top {
          $top[$i + 1] = $x + 100
          echo "{ $i }:{ $x }"
        }
        echo $top->join(',')
        """;

    private const string Elsewhere = """
        fn poke(l: list, v: any) {
          $l[$l->count()] = $v
          $l[0] = 'z'
        }
        fn run() {
          $a = [1, 2, 3]
          $b = $a
          $out = []
          for x in $a {
            $out[$out->count()] = $x
            $b[0] = $x + 50
            $b[$b->count()] = 0
          }
          $c = ['p', 'q']
          for x in $c {
            $out[$out->count()] = $x
            @poke($c, $x)
          }
          $d = [7, 8]
          $add = fn(v) {
            $d[$d->count()] = $v
            $d[1] = 'w'
          }
          for x in $d {
            $out[$out->count()] = $x
            $add($x)
          }
          return "{ $out->join(',') } / { $a->join(',') } / { $c->join(',') } / { $d->join(',') }"
        }
        echo @run()
        $f = fn() {
          $d = [7, 8]
          $out = []
          $add = fn(v) {
            $d[$d->count()] = $v
            $d[1] = 'w'
          }
          for x in $d {
            $out[$out->count()] = $x
            $add($x)
            @poke($d, 'k')
          }
          return "{ $out->join(',') } / { $d->join(',') }"
        }
        echo $f()
        """;

    private const string Nested = """
        fn run() {
          $l = [1, 2, 3]
          $n = 0
          for a in $l {
            for b in $l {
              $n = $n + 1
              if $b == 2 {
                $l[$l->count()] = $a * 10 + $b
              }
            }
          }
          $m = [3, 1, 2]
          $seen = []
          for x in $m {
            $seen[$seen->count()] = $x
            $m = $m->sort()
            $m[0] = 'r'
          }
          $w = [5, 6, 7]
          for x in $w {
            $seen[$seen->count()] = $x
            for i in 0..$w->count() {
              $w[$i] = null
            }
          }
          $e = [9, 8, 7, 6]
          for x in $e {
            $e[3] = 'gone'
            if $x == 8 {
              break
            }
          }
          return "{ $n } / { $l->join(',') } / { $seen->join(',') } / { $m->join(',') } / { $w->count() } / { $e->join(',') }"
        }
        echo @run()
        $g = fn() {
          $l = [1, 2, 3]
          $n = 0
          for a in $l {
            for b in $l {
              $n = $n + 1
              $l[$l->count()] = $b
            }
          }
          return "{ $n } { $l->count() }"
        }
        echo $g()
        """;

    private const string Members = """
        $people = [{ name: 'ann', pets: [{ name: 'rex' }, { kind: 'cat' }] }, { name: 'bo', pets: [{ name: 'tib' }] }]
        for p in $people {
          for q in .pets {
            echo .name
          }
        }
        """;

    [Theory]
    [InlineData(Grows, "1,2,3 / 1,99,3,10,20,30\n1,2,3 / 1,2,77,10,20,30\n0:4\n1:5\n2:6\n4,104,105,106\n")]
    [InlineData(Elsewhere, "1,2,3,p,q,7,8 / 53,2,3,0,0,0 / z,q,p,q / 7,w,7,8\n7,8 / z,w,7,k,8,k\n")]
    [InlineData(Nested, "12 / 1,2,3,12,22,32 / 3,1,2,5,6,7 / r,r,r / 3 / 9,8,7,gone\n21 24\n")]
    [InlineData(Members, "rex\nann\ntib\n")]
    public void ALoopWalksTheListAsItWas(string code, string expected)
    {
        Assert.Equal((expected, (string)null), Same(code));
    }

    /// <summary>Names a turn declares twice: the later one is what the body sees.</summary>
    [Fact]
    public void NamesGivenTwiceKeepTheLaterOne()
    {
        const string loops = """
            <for each="x, x" in="[1, 2]"><echo>$x</echo></for>
            <for each="loop" in="[5, 6]"><echo value="$loop.index" /></for>
            <for each="x" at="x" in="['a', 'b']"><echo>$x</echo></for>
            <for each="v" at="loop" in="['a', 'b']"><echo>$loop.count $v</echo></for>
            """;
        string once = "1\n2\n0\n1\n0\n1\n2 a\n2 b\n";
        Assert.Equal((once + once, (string)null),
            Same("<kscript>" + loops + "<fn name=\"run\">" + loops + "</fn><echo value=\"@run()\" newline=\"false\" /></kscript>", xml: true));
        Assert.Equal(("3\n4\n1\n", (string)null), Same("""
            $lam = fn() {
              for x, x in [3, 4] {
                echo $x
              }
              for loop in [5] {
                echo $loop.count
              }
            }
            $lam()
            """));
    }

    [Theory]
    [InlineData("""
        fn run(v) {
          $t = 0
          for x in $v {
            $t = $t + 1
          }
          return $t
        }
        echo @run([1, 2])
        echo @run(true)
        """, "2\n", "Type: for can't loop over a bool (true). @3:12")]
    [InlineData("""
        $run = fn(v) {
          for x in $v {
            echo $x
          }
        }
        $run(['a'])
        $run(true)
        """, "a\n", "Type: for can't loop over a bool (true). @2:12")]
    public void WhatCantBeWalkedStopsAtTheSamePlace(string code, string output, string error)
    {
        Assert.Equal((output, error), Same(code));
    }

    [Fact]
    public void BadNamesStopAtTheSamePlace()
    {
        var result = Same("<kscript><fn name=\"run\"><for each=\"a, b, c\" in=\"[1]\"><echo>$a</echo></for></fn><echo value=\"@run()\" /></kscript>", xml: true);
        Assert.StartsWith("Syntax: ", result.Error);
        result = Same("<kscript><fn name=\"run\"><for each=\"x\" at=\"2x\" in=\"[1]\"><echo>$x</echo></for></fn><echo value=\"@run()\" /></kscript>", xml: true);
        Assert.Contains("isn't a variable name", result.Error);
    }

    // The fewest steps the program runs to the end in.
    private static long StepsOf(string code, Compilation compile)
    {
        long low = 1, high = 1 << 20;
        Assert.Null(Run(code, compile, false, high).Error);
        while (low < high)
        {
            long mid = (low + high) / 2;
            if (Run(code, compile, false, mid).Error == null) high = mid;
            else low = mid + 1;
        }
        return low;
    }

    /// <summary>A loop over a list counts the steps it always has, each way it runs.</summary>
    [Fact]
    public void StepsAreCountedTheSame()
    {
        const string code = """
            fn walk(l: list) {
              $t = 0
              for x in $l {
                $l[$l->count()] = $x
                for y in $l {
                  $t = $t + $y
                }
              }
              return $t
            }
            $lam = fn(l) {
              $t = 0
              for x in $l {
                $t = $t + @walk([$x, 1])
              }
              return $t
            }
            echo @walk([1, 2, 3])
            echo $lam([4, 5])
            """;
        Assert.Equal(("28\n42\n", (string)null), Same(code));
        // Interpreted, then in scopes, in slots and as a method.
        Assert.Equal("217,71,71,71", string.Join(",", new[] { Compilation.Off, Compilation.Scopes, Compilation.Regions, Compilation.Full }.Select(c => StepsOf(code, c))));
    }
}

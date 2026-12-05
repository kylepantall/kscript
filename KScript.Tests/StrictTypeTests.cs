using System.Globalization;

using KScript.Language.Analysis;
using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// Strict types at run time: a strict script (it starts with <c>strict</c>, or its project says <c>"strict": true</c>)
/// doesn't run with a type error, and nothing of it runs before the check. Typed lambda parameters convert their
/// arguments in every way a block can run.
/// </summary>
[Collection(nameof(StrictTypeTests))]
public class StrictTypeTests : IDisposable
{
    public StrictTypeTests()
    {
        StrictChecker.Install();
        StrictTypes.Forget();
    }

    public void Dispose() => StrictTypes.Forget();

    private static readonly string Here = Path.Combine(Path.GetTempPath(), "kscript-strict-" + Environment.ProcessId);

    private static (string Output, KScriptException Error) Run(string code, string path = null, Compilation mode = Compilation.Full)
    {
        var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        var options = new InterpreterOptions { Timeout = TimeSpan.FromSeconds(20), Compile = mode };
        try
        {
            new Interpreter(KScriptHost.ForText(output, ""), options: options).RunText(code, path ?? Path.Combine(Here, "loose", "strict.kscript"));
            return (output.ToString(), null);
        }
        catch (KScriptException e)
        {
            return (output.ToString(), e);
        }
    }

    private static string Runs(string code, string path = null)
    {
        (string output, KScriptException error) = Run(code, path);
        Assert.True(error == null, error?.Message);
        return output;
    }

    private static KScriptException Stops(string code, string path = null)
    {
        (string output, KScriptException error) = Run(code, path);
        Assert.NotNull(error);
        Assert.Equal(string.Empty, output);
        return error;
    }

    [Fact]
    public void AStrictScriptWithProvenTypesRuns() => Assert.Equal("26\n", Runs("""
        strict
        fn area(w: number, h: number) => $w * $h
        $total = 0
        for i in 0..3 {
          $total += @area($i, 2)
        }
        $names: string[] = []
        $names = $names->push('a')
        echo $total + $names->count() + 19
        """));

    [Fact]
    public void AStrictScriptWithATypeErrorDoesNotStart()
    {
        KScriptException e = Stops("""
            strict
            echo 'started'
            $name = 'Joan'
            echo $name - 1
            """);
        Assert.Equal(ErrorTypes.Type, e.Type);
        Assert.Contains("This script is strict, so it doesn't run with a type error.", e.Message);
        Assert.Contains("'-' needs a number here", e.Message);
        Assert.Contains("(KS5005)", e.Message);
        Assert.Equal(4, e.Line);
    }

    [Fact]
    public void AStrictScriptStopsAtItsFirstTypeErrorAndCountsTheRest()
    {
        KScriptException e = Stops("""
            strict
            $empty = []
            $nothing = null
            $mixed = 1
            $mixed = 'two'
            echo "{ $empty }{ $nothing }{ $mixed }"
            """);
        Assert.Equal(2, e.Line);
        Assert.Contains("The checker can't tell what the items of $empty are.", e.Message);
        Assert.Contains("(KS5019) There are 2 more type errors; kscript check lists them all.", e.Message);
    }

    [Fact]
    public void AStrictScriptNeedsTypedParameters()
    {
        KScriptException e = Stops("strict\nfn shout(text) => $text->upper()\necho @shout('a')\n");
        Assert.Contains("Give text a type", e.Message);
        Assert.Contains("(KS6007)", e.Message);
    }

    [Fact]
    public void TheSameScriptRunsWhenItIsNotStrict() =>
        Assert.Equal("a\n", Runs("$empty = []\n$empty = $empty->push('a')\necho $empty->join(',')\n"));

    [Fact]
    public void StrictGoesAtTheTop()
    {
        (_, KScriptException e) = Run("$n = 1\nstrict\necho $n\n");
        Assert.Equal(ErrorTypes.Syntax, e.Type);
        Assert.Contains("strict goes at the top of the file, before anything but imports.", e.Message);
        Assert.Equal(2, e.Line);

        Assert.Equal("1\n", Runs("import KScript.Math\nstrict\n$n = 1\necho $n\n"));
    }

    [Fact]
    public void StrictInXml()
    {
        string path = Path.Combine(Here, "loose", "strict.ks.xml");
        Assert.Equal("3\n", Runs("<kscript>\n  <strict />\n  <let name=\"n\" value=\"3\" />\n  <echo value=\"$n\" />\n</kscript>\n", path));
        Assert.Contains("(KS5019)", Stops("<kscript>\n  <strict />\n  <let name=\"n\" value=\"[]\" />\n  <echo value=\"$n\" />\n</kscript>\n", path).Message);
    }

    [Fact]
    public void AProjectCanMakeEveryScriptStrict()
    {
        string project = Path.Combine(Here, "project-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(project, "lib"));
        try
        {
            File.WriteAllText(Path.Combine(project, "kscript.json"), "{ \"name\": \"strict-project\", \"strict\": true }");
            string script = Path.Combine(project, "lib", "main.kscript");
            KScriptException e = Stops("$empty = []\necho $empty\n", script);
            Assert.Contains("(KS5019)", e.Message);
            Assert.Equal("1\n", Runs("$n = 1\necho $n\n", script));
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    [Fact]
    public void AnImportedStrictScriptIsCheckedToo()
    {
        string folder = Path.Combine(Here, "imports-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "helpers.kscript"), "strict\nfn half(n) => $n / 2\n");
            KScriptException e = Stops("import \"helpers.kscript\"\necho @half(4)\n", Path.Combine(folder, "main.kscript"));
            Assert.Contains("Give n a type", e.Message);
            Assert.EndsWith("helpers.kscript", e.File);

            File.WriteAllText(Path.Combine(folder, "helpers.kscript"), "strict\nfn half(n: number) => $n / 2\n");
            Assert.Equal("2\n", Runs("import \"helpers.kscript\"\necho @half(4)\n", Path.Combine(folder, "main.kscript")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void WithoutACheckerAStrictScriptRunsAsOthersDo()
    {
        StrictTypes.Checker = null;
        try
        {
            Assert.Equal("0\n", Runs("strict\n$empty = []\necho $empty->count()\n"));
        }
        finally
        {
            StrictChecker.Install();
        }
    }

    [Theory]
    [InlineData((int)Compilation.Off)]
    [InlineData((int)Compilation.Scopes)]
    [InlineData((int)Compilation.Regions)]
    [InlineData((int)Compilation.Full)]
    public void TypedLambdaParametersConvertTheirArguments(int mode)
    {
        string code = """
            fn total(items: number[]): number {
              $sum = 0
              $double = fn(n: int) => $n * 2
              for item in $items {
                $sum += $double($item->to_string())
              }
              return $sum
            }
            echo @total([1, 2, 3])
            echo [1, 2]->map(fn(x: string) => $x + '!')->join(' ')
            echo [1, 2, 3]->reduce(fn(a: number, b: number) => $a + $b)
            $shout = fn(s: string, times: int = 1) => $s->upper()->repeat($times)
            echo $shout('a', '3')
            """;
        (string output, KScriptException error) = Run(code, mode: (Compilation)mode);
        Assert.Null(error);
        Assert.Equal("12\n1! 2!\n6\nAAA\n", output);
    }

    [Theory]
    [InlineData((int)Compilation.Off)]
    [InlineData((int)Compilation.Full)]
    public void ATypedLambdaParameterRefusesAValueOfAnotherType(int mode)
    {
        (_, KScriptException e) = Run("$add = fn(a: number, b: number) => $a + $b\necho $add('x', 1)\n", mode: (Compilation)mode);
        Assert.Equal(ErrorTypes.Type, e.Type);
        Assert.Contains("The 'a' argument must be a number, but got the string 'x'.", e.Message);
    }
}

[CollectionDefinition(nameof(StrictTypeTests), DisableParallelization = true)]
public class StrictTypeTestsCollection
{
}

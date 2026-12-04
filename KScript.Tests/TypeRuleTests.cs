using System.Globalization;

using KScript.Runtime;

namespace KScript.Tests;

/// <summary>Type parameters (<c>fn first&lt;T&gt;</c>), typed lists keeping their item type, and records of the wrong type, at run time.</summary>
public class TypeRuleTests
{
    private static string Run(string code) => ScriptRunner.Run(code, path: Path.Combine(Path.GetTempPath(), "types.kscript"));

    private static KScriptException Fails(string code) => Assert.Throws<KScriptException>(() => Run(code));

    private const string Generic = """
        fn first<T>(items: T[]): T {
          return $items[0]
        }
        fn same<T>(a: T, b: T): bool => $a == $b
        fn wrong<T>(a: T): T {
          return 'text'
        }
        fn pair<K, V>(key: K, value: V) => "{$key}={$value}"

        """;

    [Theory]
    [InlineData("echo @first([3, 4])", "3\n")]
    [InlineData("echo @first(['fig'])->upper()", "FIG\n")]
    [InlineData("echo @same('a', 'a')", "true\n")]
    [InlineData("echo @same(1, null)", "false\n")]
    [InlineData("echo @pair('a', 1)", "a=1\n")]
    [InlineData("echo @wrong(null) ?? 'none'", "text\n")]
    public void TypeParametersTakeAnyType(string call, string expected) => Assert.Equal(expected, Run(Generic + call));

    [Theory]
    [InlineData("echo @same(1, 'x')", "@same() takes one type for T: 'a' is a number, so 'b' must be too, but it is the string 'x'.")]
    [InlineData("echo @wrong(5)", "@wrong() returns T, and this call made T a number ('a' is one), but it returned the string 'text'.")]
    public void OneCallGivesATypeParameterOneType(string call, string message)
    {
        KScriptException e = Fails(Generic + call);
        Assert.Equal(ErrorTypes.Type, e.Type);
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void ATypeParameterIsNamedLikeAType() =>
        Assert.Contains("isn't a type parameter", Fails("fn bad<t>(a: t) => $a\necho @bad(1)\n").Message);

    [Theory]
    [InlineData("$scores[0] = '85'\necho $scores->join(',')", "85,72\n")]
    [InlineData("$scores[2] = 60\necho $scores->join(',')", "90,72,60\n")]
    [InlineData("$scores[1] += 3\necho $scores->join(',')", "90,75\n")]
    public void TypedListsKeepTheirItemType(string code, string expected) =>
        Assert.Equal(expected, Run("$scores: int[] = [90, 72]\n" + code));

    [Fact]
    public void ATypedListRefusesAnItemOfAnotherType()
    {
        string code = "$scores: int[] = [90, 72]\n$scores[1] = 'high'\n";
        Assert.Contains("An item of $scores must be an int", Fails(code).Message);
        // Inside a function too, where the body is compiled.
        Assert.Contains("An item of $scores must be an int", Fails("fn set() {\n  $scores: int[] = [1]\n  $scores[0] = 'high'\n}\n@set()\n").Message);
        Assert.Contains("An item of $scores must be an int", Fails("$scores: int[] = [1]\nfn set() {\n  $scores[0] = 'high'\n}\n@set()\n").Message);
    }

    [Fact]
    public void AnUntypedListTakesAnything() => Assert.Equal("x,2\n", Run("$l = [1, 2]\n$l[0] = 'x'\necho $l->join(',')\n"));
}

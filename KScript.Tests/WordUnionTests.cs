using KScript.Metadata;
using KScript.Runtime;

namespace KScript.Tests;

/// <summary>Built-in options and parameters that take one of a few words declare them as a word union, read in one place.</summary>
public class WordUnionTests
{
    private static string RunCode(string text)
    {
        string dir = Path.Combine(Path.GetTempPath(), "kscript-words-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "main.kscript");
        File.WriteAllText(file, text);
        var output = new StringWriter { NewLine = "\n" };
        new Interpreter(KScriptHost.ForText(output, string.Empty), options: new InterpreterOptions { Timeout = TimeSpan.FromSeconds(20) }).RunFile(file);
        return output.ToString();
    }

    [Theory]
    [InlineData("serif|sans|mono", "serif,sans,mono")]
    [InlineData("text|'json'|'markdown'", "text,json,markdown")]
    [InlineData("numeric|author-year", "numeric,author-year")]
    [InlineData("'='|'+='|'??='", "=,+=,??=")]
    public void WordsAreRead(string type, string words) =>
        Assert.Equal(words, string.Join(",", WordUnion.Words(type)));

    [Theory]
    [InlineData("model|string")]
    [InlineData("int|uuid")]
    [InlineData("text|json")]
    [InlineData("serif")]
    [InlineData("Post.fields")]
    [InlineData(null)]
    public void AnythingElseIsNotAWordUnion(string type) => Assert.Null(WordUnion.Words(type));

    [Fact]
    public void WritingQuotesWordsThatNameATypeAndSymbols() =>
        Assert.Equal("text|'json'|bullet|'number'|'+='", WordUnion.Write(new[] { "text", "json", "bullet", "number", "+=" }));

    [Fact]
    public void AnEnumOptionTakesItsWordsFromItsType()
    {
        var a = new AttributeInfo("font", AttributeKind.Enum, "Body text.") { Type = "serif|sans|mono" };
        Assert.Equal(new[] { "serif", "sans", "mono" }, a.Options);
        Assert.Throws<ArgumentException>(() => new AttributeInfo("font", AttributeKind.Enum, "Body text.", false, "serif", "sans"));
    }

    [Fact]
    public void EveryBuiltInEnumOptionIsAWordUnion()
    {
        foreach (KScriptPackage package in PackageRegistry.Default.LoadAll())
            foreach (var element in package.Elements.Values)
                foreach (AttributeInfo a in element.Info.Attributes.Where(a => a.Kind == AttributeKind.Enum))
                    Assert.True(WordUnion.Words(a.Type) is { Count: > 0 }, $"<{element.Info.Name} {a.Name}> has type '{a.Type}'.");
    }

    [Fact]
    public void ParametersReadTheirWordsTheSameWay()
    {
        Signature s = Signature.Parse("as?: 'markdown'|'latex', table: model|string");
        Assert.Equal(new[] { "markdown", "latex" }, s.Parameters[0].Values);
        Assert.Equal("as?: 'markdown'|'latex'", s.Parameters[0].Label);
        Assert.Empty(s.Parameters[1].Values);
        Assert.Equal("model|string", s.Parameters[1].Type);
        Assert.Equal("as?: 'markdown'|'latex', table: model|string", s.Label);
    }

    [Fact]
    public void SortByOrderIsAscOrDesc()
    {
        Assert.Equal("3, 2, 1\n", RunCode("echo [1, 3, 2]->sort(by: fn(n) => $n, order: desc)"));
        Assert.Equal("3, 2, 1\n", RunCode("echo [1, 3, 2]->sort(by: fn(n) => $n, order: desc)"));
        string message = Assert.Throws<KScriptException>(() => RunCode("echo [1, 3, 2]->sort(by: fn(n) => $n, order: down)")).Message;
        Assert.Contains("asc or desc", message);
    }

    [Fact]
    public void LogLevelsAreWords()
    {
        string message = Assert.Throws<KScriptException>(() => RunCode("$log->log(loud, 'x')")).Message;
        Assert.Contains("'loud'", message);
        Assert.Contains("fatal", message);
    }
}

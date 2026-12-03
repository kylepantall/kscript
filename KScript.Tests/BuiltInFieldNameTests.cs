using KScript.Runtime;

namespace KScript.Tests;

/// <summary>Methods whose parameters are typed Self.fields: ->pick, ->omit and ->pluck take field names, bare or quoted.</summary>
public class BuiltInFieldNameTests
{
    private static string RunCode(string text)
    {
        string dir = Path.Combine(Path.GetTempPath(), "kscript-fieldnames-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "main.kscript");
        File.WriteAllText(file, text);
        var output = new StringWriter { NewLine = "\n" };
        new Interpreter(KScriptHost.ForText(output, string.Empty), options: new InterpreterOptions { Timeout = TimeSpan.FromSeconds(20) }).RunFile(file);
        return output.ToString();
    }

    private const string Post = "type Post {\n  title: string\n  views: int\n}\n$p = Post({ title: 'Hi', views: 3 })\n";

    [Fact]
    public void PickAndOmitTakeBareFieldNamesOnARecord()
    {
        Assert.Equal("title\nviews\n", RunCode(Post + "echo $p->pick([title])->keys()->first()\necho $p->omit([title])->keys()->first()"));
    }

    [Fact]
    public void AnUnknownFieldOfARecordIsAnError()
    {
        string message = Assert.Throws<KScriptException>(() => RunCode(Post + "echo $p->pick([titel])")).Message;
        Assert.Contains("Post has no field 'titel'.", message);
    }

    [Fact]
    public void PlainMapsTakeAnyKey() =>
        Assert.Equal("1\n", RunCode("$m = { a: 1, b: 2 }\necho $m->pick([a, zz])->count()"));
}

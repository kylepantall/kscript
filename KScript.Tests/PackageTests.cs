using KScript.Runtime;

using static KScript.Tests.ScriptRunner;

namespace KScript.Tests;

/// <summary>Packages: imports, and the Terminal, Math, IO, Markdown and Net packages.</summary>
public class PackageTests
{
    #region Imports

    [Fact]
    public void PackageElementsNeedAnImport()
    {
        KScriptException ex = Fails("<input into=\"x\">?</input>");
        Assert.Equal("Import", ex.Type);
        Assert.Contains("<import package=\"KScript.Terminal\" />", ex.Message);
    }

    [Fact]
    public void PackageCommandsNeedAnImport()
    {
        KScriptException ex = Fails("<echo>{ @sqrt(4) }</echo>");
        Assert.Contains("KScript.Math", ex.Message);
    }

    [Fact]
    public void ImportsWithAndWithoutPrefix()
    {
        Assert.Equal("2\n", RunBody("<echo>{ @sqrt(4) }</echo>", "", "KScript.Math"));
        Assert.Equal("3 3\n", Run("<kscript><import package=\"Math\" as=\"math\" /><echo>{ @math.sqrt(9) } { math.sqrt(9) }</echo></kscript>"));
    }

    [Fact]
    public void APrefixedImportKeepsCommandsUnderThePrefix()
    {
        Assert.Throws<KScriptException>(() => Run("<kscript><import package=\"KScript.Math\" as=\"m\" /><echo>{ @sqrt(9) }</echo></kscript>"));
    }

    [Fact]
    public void UnknownPackagesSuggestTheClosest()
    {
        KScriptException ex = Assert.Throws<KScriptException>(() => Run("<kscript><import package=\"KScript.Termnal\" /></kscript>"));
        Assert.Contains("KScript.Terminal", ex.Message);
    }

    [Fact]
    public void ImportsGoAtTheTop()
    {
        Assert.Throws<KScriptException>(() => Run("<kscript><if test=\"true\"><import package=\"KScript.Math\" /></if></kscript>"));
    }

    [Fact]
    public void DefaultPackagesComeFromOptions()
    {
        var options = new InterpreterOptions();
        options.DefaultPackages.Add("KScript.Math");
        Assert.Equal("2\n", Run("<kscript><echo>{ @sqrt(4) }</echo></kscript>", options: options));
    }

    [Fact]
    public void ScriptImports()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kscript-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "lib.ks.xml"), "<kscript><fn name=\"double\" params=\"n\" value=\"$n * 2\" /><let name=\"limit\" value=\"10\" const=\"yes\" /></kscript>");
            string main = Path.Combine(dir, "main.ks.xml");
            Assert.Equal("8 10 6\n", Run("<kscript><import path=\"lib.ks.xml\" as=\"lib\" /><import path=\"lib.ks.xml\" names=\"double\" /><echo>{ lib.double(4) } { lib.limit } { @double(3) }</echo></kscript>", path: main));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void PackageRegistryLoadsLazily()
    {
        var registry = PackageRegistry.Default;
        Assert.True(registry.IsKnown("Terminal"));
        Assert.Equal("KScript.Terminal", PackageRegistry.Normalise("terminal".Replace("t", "T", StringComparison.Ordinal)[..1] + "erminal"));
        Assert.NotNull(registry.Get("KScript.Terminal"));
        Assert.Null(registry.Get("KScript.Nothing"));
    }

    #endregion

    #region Terminal

    [Fact]
    public void InputConvertsAndRetries()
    {
        Assert.Equal("Age: \nPlease enter a whole number.\nAge: \n43\n", RunBody("<input into=\"age\" type=\"int\">Age: </input><echo>{ $age + 1 }</echo>", "abc\n42\n", "KScript.Terminal"));
    }

    [Fact]
    public void InputDefault()
    {
        Assert.EndsWith("Kyle\n", RunBody("<input into=\"name\" default=\"'Kyle'\">Name? </input><echo>$name</echo>", "\n", "KScript.Terminal"));
    }

    [Fact]
    public void InputWithNoMoreInputIsAnError()
    {
        Assert.Throws<KScriptException>(() => RunBody("<input into=\"name\">Name? </input>", "", "KScript.Terminal"));
    }

    [Fact]
    public void MenuPicksByNumberOrLabel()
    {
        Assert.EndsWith("Exit 1\n", RunBody("<menu into=\"choice\" at=\"i\" options=\"['Settings', 'Exit']\">Next?</menu><echo>$choice $i</echo>", "2\n", "KScript.Terminal"));
        Assert.EndsWith("Settings\n", RunBody("<menu into=\"choice\" options=\"['Settings', 'Exit']\" /><echo>$choice</echo>", "settings\n", "KScript.Terminal"));
    }

    [Fact]
    public void ConfirmAndPause()
    {
        Assert.EndsWith("true\n", RunBody("<confirm into=\"ok\">Sure?</confirm><echo>$ok</echo>", "y\n", "KScript.Terminal"));
        Assert.EndsWith("false\n", RunBody("<confirm into=\"ok\" default=\"no\">Sure?</confirm><echo>$ok</echo>", "\n", "KScript.Terminal"));
        Assert.StartsWith("Press enter", RunBody("<pause>Press enter</pause>", "\n", "KScript.Terminal"));
    }

    [Fact]
    public void ColoursArePlainWhenNotATerminal()
    {
        Assert.Equal("ok\n", RunBody("<echo>{ @color('ok', color: 'green') }</echo>", "", "KScript.Terminal"));
        Assert.Equal("false\n", RunBody("<echo>{ @is_terminal() }</echo>", "", "KScript.Terminal"));
    }

    [Fact]
    public void MarkdownEchoFormat()
    {
        string output = RunBody("<echo format=\"markdown\">\n  # Title\n  Some **bold** text\n  - one\n  - two\n</echo>", "", "KScript.Terminal");
        Assert.Equal("Title\n\nSome bold text\n\n• one\n• two\n", output);
    }

    [Fact]
    public void MarkdownEchoNeedsTerminal()
    {
        KScriptException ex = Fails("<echo format=\"markdown\">x</echo>");
        Assert.Contains("KScript.Terminal", ex.Message);
    }

    #endregion

    #region Math

    [Theory]
    [InlineData("@sqrt(16)", "4")]
    [InlineData("2 ** 8", "256")]
    [InlineData("@round(2.345, digits: 2)", "2.35")]
    [InlineData("@clamp(15, min: 0, max: 10)", "10")]
    [InlineData("@median(3, 1, 2, 10)", "2.5")]
    [InlineData("@average([2, 4])", "3")]
    [InlineData("@gcd(a: 12, b: 18)", "6")]
    [InlineData("@factorial(5)", "120")]
    [InlineData("$pi->round(digits: 4)", "3.1416")]
    [InlineData("[1, 2, 3]->median()", "2")]
    public void MathCommands(string expression, string expected)
    {
        Assert.Equal(expected, Eval(expression, "KScript.Math"));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    [InlineData(3, 4)]
    [InlineData(16, 22)]
    public void RandomBytesReturnTheRequestedEncoding(int count, int base64Length)
    {
        string hex = Eval($"@random_bytes({count})", "KScript.Math");
        Assert.Matches("^[0-9a-f]+$", hex);
        Assert.Equal(count, Convert.FromHexString(hex).Length);
        string url = Eval($"@random_bytes(format: 'base64url', count: {count})", "KScript.Math");
        Assert.Matches("^[A-Za-z0-9_-]+$", url);
        Assert.Equal(base64Length, url.Length);
        string padded = url.Replace('-', '+').Replace('_', '/').PadRight((url.Length + 3) / 4 * 4, '=');
        Assert.Equal(count, Convert.FromBase64String(padded).Length);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("65537")]
    [InlineData("16, format: 'text'")]
    public void RandomBytesRejectInvalidRequests(string arguments)
    {
        Assert.Equal("Argument", Fails($"<echo>{{ @random_bytes({arguments}) }}</echo>", "KScript.Math").Type);
    }

    [Fact]
    public void ASeededGeneratorGivesSfc32sNumbers()
    {
        // The numbers JavaScript's sfc32 gives for this seed, run 15 times first.
        string Run(string body) => ScriptRunner.RunBody(
            "<let name=\"r\" value=\"@random_generator('000102030405060708090a0b0c0d0e0f')\" />" + body, "", "KScript.Math").TrimEnd('\n');
        Assert.Equal("1700192633 4113955211 2246991127",
            Run("<echo value=\"[$r->next(), $r->next(), $r->next()]->join(' ')\" />"));
        Assert.Equal("1700192633,4113955211,2246991127,0.932252493221313,49,-4,30,1 5 4 2 3",
            Run("<echo value=\"[$r->next(), $r->next(), $r->next(), $r->float(), $r->int(1, 100), $r->int(-5, 5), $r->pick([10, 20, 30]), $r->shuffle([1, 2, 3, 4, 5])->join(' ')]->join(',')\" />"));
        Assert.Equal(Eval("@random_generator('a'->hmac('key'))->next()", "KScript.Math"), Eval("@random_generator('a'->hmac('key'))->next()", "KScript.Math"));
    }

    [Theory]
    [InlineData("'abc'")]
    [InlineData("'00112233'")]
    [InlineData("'zz0102030405060708090a0b0c0d0e0f'")]
    public void ASeedMustBeSixteenBytesOfHex(string seed)
    {
        Assert.Equal("Argument", Fails($"<echo>{{ @random_generator({seed})->next() }}</echo>", "KScript.Math").Type);
    }

    [Fact]
    public void ASeededIntNeedsLowAtMostHigh()
    {
        Assert.Equal("Argument", Fails("<echo>{ @random_generator('000102030405060708090a0b0c0d0e0f')->int(5, 1) }</echo>", "KScript.Math").Type);
        Assert.Equal("Argument", Fails("<echo>{ @random_generator('000102030405060708090a0b0c0d0e0f')->pick([]) }</echo>", "KScript.Math").Type);
    }

    [Fact]
    public void MathKeepsWholeNumbersExactAtAnySize()
    {
        Assert.Equal("NaN 6 12 0", Eval("[@sign(@sqrt(-1)), @gcd(12, 18), @lcm(4, 6), @lcm(0, 5)]->join(' ')", "KScript.Math"));
        Assert.Equal("2", Eval("@gcd(-9223372036854775808, 2)", "KScript.Math"));
        Assert.Equal("12000000028000000000", Eval("@lcm(4000000000, 3000000007)", "KScript.Math"));
        Assert.Equal("51090942171709440000", Eval("@factorial(21)", "KScript.Math"));
        Assert.Equal("6", Eval("@gcd(12.9, -18.4)", "KScript.Math"));
        Assert.Contains("@random() works with whole numbers up to 9007199254740992", Fails("<echo>{ @random(1, 9223372036854775807) }</echo>", "KScript.Math").Message);
    }

    [Fact]
    public void ASeedBelongsToItsOwnRun()
    {
        // One run's seed leaves the next run's numbers alone: eight rolls of a million never repeat by chance.
        const string rolls = "<echo>{ [1, 2, 3, 4, 5, 6, 7, 8]->map(fn(i) => @random(1, 1000000))->join(' ') }</echo>";
        string seeded = RunBody("<do>@random_seed(7)</do>" + rolls, "", "KScript.Math");
        Assert.Equal(seeded, RunBody("<do>@random_seed(7)</do>" + rolls, "", "KScript.Math"));
        Assert.NotEqual(seeded, RunBody(rolls, "", "KScript.Math"));
        Assert.Equal("3", Eval("@shuffle([1, 2, 3])->count()", "KScript.Math"));
    }

    [Fact]
    public void RandomIsRepeatableWithASeed()
    {
        string a = RunBody("<do>@random_seed(7)</do><echo>{ @random(low: 1, high: 100) } { @random(low: 1, high: 100) }</echo>", "", "KScript.Math");
        string b = RunBody("<do>@random_seed(7)</do><echo>{ @random(low: 1, high: 100) } { @random(low: 1, high: 100) }</echo>", "", "KScript.Math");
        Assert.Equal(a, b);
    }

    #endregion

    #region IO

    [Fact]
    public void FilesCanBeWrittenListedReadMovedAndDeleted()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kscript-io-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string script = """
                <kscript>
                  <import package="KScript.IO" />
                  <do>@write_text('out/a.txt', 'hello')</do>
                  <do>@append_text('out/a.txt', @char_of(10) + 'again')</do>
                  <do>@write_json('out/data.json', value: { n: 1 })</do>
                  <echo>{ @read_lines('out/a.txt')->count() } { @read_json('out/data.json').n }</echo>
                  <for each="f" in="@files('out', pattern: '*.txt')">
                    <echo>{ $f.name } { $f.extension } { $f.size gt 0 }</echo>
                  </for>
                  <do>@create_folder('moved')</do>
                  <do>@move('out/a.txt', 'moved')</do>
                  <do>@copy('moved/a.txt', 'moved/b.txt')</do>
                  <echo>{ @exists('out/a.txt') } { @is_file('moved/a.txt') } { @is_file('moved/b.txt') }</echo>
                  <do>@delete('moved')</do>
                  <echo>{ @is_folder('moved') }</echo>
                </kscript>
                """;
            Assert.Equal("2 1\na.txt txt true\nfalse true true\nfalse\n", Run(script, path: Path.Combine(dir, "io.ks.xml")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void MissingFilesAreFileNotFound()
    {
        Assert.Equal("FileNotFound\n", RunBody("<try><echo>{ @read_text('/no/such/file.txt') }</echo><catch as=\"e\"><echo>$e.type</echo></catch></try>", "", "KScript.IO"));
    }

    [Fact]
    public void MoveDoesntOverwriteUnlessAsked()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kscript-mv-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "a.txt"), "a");
            File.WriteAllText(Path.Combine(dir, "b.txt"), "b");
            string path = Path.Combine(dir, "s.ks.xml");
            Assert.Throws<KScriptException>(() => Run("<kscript><import package=\"KScript.IO\" /><do>@move('a.txt', 'b.txt')</do></kscript>", path: path));
            Run("<kscript><import package=\"KScript.IO\" /><do>@move('a.txt', 'b.txt', overwrite: true)</do></kscript>", path: path);
            Assert.Equal("a", File.ReadAllText(Path.Combine(dir, "b.txt")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    #endregion

    #region Markdown and Net

    [Fact]
    public void MarkdownToHtml()
    {
        Assert.Equal("Hi|<h1 id=\"hi\">Hi</h1>", Eval("@markdown('# Hi').title + '|' + @markdown('# Hi').html->trim()", "KScript.Markdown"));
        Assert.Equal("<p><em>x</em></p>", Eval("'*x*'->convert(from: markdown, to: html)->trim()", "KScript.Markdown"));
    }

    [Fact]
    public void Markdown_heading_ids_are_githubs()
    {
        string html = KScript.Markdown.MarkdownText.ToHtml("## 1. About us\n\n## Änderungen und Kontakt\n\n## The isolink.app community\n\n## About us");
        Assert.Contains("<h2 id=\"1-about-us\">", html);
        Assert.Contains("<h2 id=\"änderungen-und-kontakt\">", html);
        Assert.Contains("<h2 id=\"the-isolinkapp-community\">", html);
        Assert.Contains("<h2 id=\"about-us\">", html);
        Assert.Equal(html, KScript.Pages.PageMarkdown.ToHtml("## 1. About us\n\n## Änderungen und Kontakt\n\n## The isolink.app community\n\n## About us"));
    }

    [Fact]
    public void Markdown_links_a_bare_email_address()
    {
        string html = KScript.Markdown.MarkdownText.ToHtml("Email privacy@waggr.app. Or [write](mailto:a@b.co) to a@b.co, not `c@d.co`.");
        Assert.Equal("<p>Email <a href=\"mailto:privacy@waggr.app\">privacy@waggr.app</a>. Or <a href=\"mailto:a@b.co\">write</a> to <a href=\"mailto:a@b.co\">a@b.co</a>, not <code>c@d.co</code>.</p>", html.Trim());
    }

    [Fact]
    public void FrontMatterEndsAtALineOfThreeDashes()
    {
        // An empty block, with nothing between its two lines.
        Assert.Equal("0|body", Eval("@markdown('---' + @char_of(10) + '---' + @char_of(10) + 'body').meta->count() + '|' + @markdown('---' + @char_of(10) + '---' + @char_of(10) + 'body').text", "KScript.Markdown"));
        Assert.Equal("0|", Eval("@markdown('---' + @char_of(10) + '---').meta->count() + '|' + @markdown('---' + @char_of(10) + '---').text", "KScript.Markdown"));
        // Only a line that is exactly --- ends the block: not a value with dashes in it, and not ----.
        var (meta, body) = KScript.Markdown.MarkdownText.SplitFrontMatter("---\ntitle: A\nnote: --- x\n---\nbody\n---\nmore");
        Assert.Equal("A", meta["title"]);
        Assert.Equal("body\n---\nmore", body);
        Assert.Equal("---\ntitle: A\n----\nbody", KScript.Markdown.MarkdownText.SplitFrontMatter("---\ntitle: A\n----\nbody").Body);
    }

    [Fact]
    public void FrontMatter()
    {
        Assert.Equal("Post 3", Eval("@markdown('---\ntitle: Post\nn: 3\n---\nBody').title + ' ' + @markdown('---\ntitle: Post\nn: 3\n---\nBody').meta.n", "KScript.Markdown"));
    }

    [Fact]
    public void NetHelpers()
    {
        Assert.Equal("a=1&b=x%20y", Eval("@query_string({ a: 1, b: 'x y' })", "KScript.Net"));
        KScriptException ex = Fails("<echo>{ @api('ftp://example.com') }</echo>", "KScript.Net");
        Assert.Contains("http", ex.Message);
    }

    #endregion
}

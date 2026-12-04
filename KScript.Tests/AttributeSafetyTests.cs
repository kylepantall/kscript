using KScript.Pages;

namespace KScript.Tests;

/// <summary>
/// A page's { } values can't become code: an address that starts with a value can't run javascript:, and a value
/// can't go into an event handler or an iframe's srcdoc, where the browser would run it however it was escaped.
/// </summary>
public sealed class AttributeSafetyTests
{
    private static string Render(string template, string value)
    {
        using var site = new TempSite(("index.html", template));
        return PageRenderer.RenderFile(new PageContext(site.Root), "index.html", parameters: null,
            variables: new Dictionary<string, object> { ["u"] = value }).Body;
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("JavaScript:alert(1)")]
    [InlineData("  javascript:alert(1)")]
    [InlineData("\tjava\tscript:alert(1)")]
    [InlineData("java\nscript:alert(1)")]
    [InlineData("\u0001javascript:alert(1)")]
    [InlineData("javascript&#58;alert(1)")]
    [InlineData("vbscript:msgbox(1)")]
    public void An_address_from_a_value_cannot_run_code(string value)
    {
        Assert.Contains("href=\"about:blank#blocked\"", Render("<a href=\"{$u}\">x</a>", value));
        Assert.Contains("href=\"about:blank#blocked\"", Render("<a href=\" { $u }\">x</a>", value));
        Assert.Contains("src=\"about:blank#blocked\"", Render("<img src=\"{$u}\">", value));
        Assert.Contains("action=\"about:blank#blocked\"", Render("<form action=\"{$u}\"></form>", value));
        Assert.Contains("formaction=\"about:blank#blocked\"", Render("<button formaction=\"{$u}\">x</button>", value));
    }

    [Theory]
    [InlineData("https://example.com/a?b=c")]
    [InlineData("/people/7")]
    [InlineData("mailto:ada@example.com")]
    [InlineData("#top")]
    [InlineData("notes/javascript:x")]
    public void Ordinary_addresses_are_kept(string value)
    {
        Assert.Contains($"href=\"{System.Net.WebUtility.HtmlEncode(value)}\"", Render("<a href=\"{$u}\">x</a>", value));
    }

    [Fact]
    public void An_address_the_page_starts_itself_is_not_checked()
    {
        Assert.Contains("href=\"/search?q=javascript:alert(1)\"", Render("<a href=\"/search?q={$u}\">x</a>", "javascript:alert(1)"));
        Assert.Contains("href=\"https://example.com/javascript:alert(1)\"", Render("<a href=\"https://example.com/{$u}\">x</a>", "javascript:alert(1)"));
    }

    [Fact]
    public void Raw_values_are_the_pages_word_that_they_are_safe()
    {
        Assert.Contains("href=\"javascript:void(0)\"", Render("<a href=\"{! $u }\">x</a>", "javascript:void(0)"));
    }

    [Fact]
    public void A_written_javascript_link_is_the_pages_own()
    {
        Assert.Contains("href=\"javascript:void(0)\"", Render("<a href=\"javascript:void(0)\" title=\"{$u}\">x</a>", "t"));
    }

    [Theory]
    [InlineData("<div onclick=\"go('{$u}')\">x</div>", "onclick")]
    [InlineData("<body onload=\"{$u}\"></body>", "onload")]
    [InlineData("<img src=\"a.png\" OnError=\"x({$u})\">", "OnError")]
    [InlineData("<iframe srcdoc=\"{$u}\"></iframe>", "srcdoc")]
    public void Values_cannot_go_into_attributes_the_browser_runs(string template, string name)
    {
        var ex = Assert.Throws<PageException>(() => Render(template, "'); alert(1); ('"));
        Assert.Contains(name + " can't hold { } values", ex.Message);
    }

    [Fact]
    public void Event_handlers_without_values_are_fine()
    {
        Assert.Contains("onclick=\"go(this.dataset.id)\"", Render("<div data-id=\"{$u}\" onclick=\"go(this.dataset.id)\">x</div>", "7"));
    }

    [Theory]
    [InlineData("red; background: url(https://evil.test/steal)")]
    [InlineData("red} body { display: none")]
    [InlineData("url(https://evil.test/x)")]
    [InlineData("u\\72l(https://evil.test/x)")]
    [InlineData("expression(alert(1))")]
    [InlineData("red/* */")]
    [InlineData("\"red")]
    public void A_value_in_a_style_cannot_add_css_of_its_own(string value)
    {
        string html = Render("<div style=\"color: {$u}; width: 2px\">x</div>", value);
        Assert.Contains("style=\"color: ; width: 2px\"", html);
    }

    [Theory]
    [InlineData("12")]
    [InlineData("#ff8800")]
    [InlineData("rgb(10, 20, 30)")]
    [InlineData("calc(100% - 2px)")]
    [InlineData("var(--accent)")]
    public void Ordinary_css_values_are_kept(string value) =>
        Assert.Contains($"style=\"color: {value}; width: 2px\"", Render("<div style=\"color: {$u}; width: 2px\">x</div>", value));

    [Fact]
    public void A_whole_style_the_page_works_out_cannot_load_anything()
    {
        Assert.Contains("<div>x</div>", Render("<div style=\"{ $u }\">x</div>", "background: url(https://evil.test/x)"));
        Assert.Contains("style=\"color: red; width: 2px\"", Render("<div style=\"{ $u }\">x</div>", "color: red; width: 2px"));
        Assert.Contains("style=\"background: url(/a.png)\"", Render("<div style=\"{! $u }\">x</div>", "background: url(/a.png)"));
    }
}

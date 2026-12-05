using KScript.Markdown.Highlighting;

namespace KScript.Tests;

/// <summary>
/// The same code in the same language always highlights to the same HTML, so <see cref="CodeHighlighter.ToHtml"/>
/// keeps its answers: a page that shows the same examples on every request reads them with the grammar once.
/// </summary>
[Collection("Highlight keeping")]
public class HighlightKeepingTests
{
    [Fact]
    public void The_same_code_is_highlighted_once()
    {
        string first = CodeHighlighter.ToHtml("$kept = 'once'", "kscript");
        Assert.Same(first, CodeHighlighter.ToHtml("$kept = 'once'", "KScript"));
        Assert.Same(first, CodeHighlighter.ToHtml("$kept = 'once'"));
        Assert.NotSame(first, CodeHighlighter.ToHtml("$kept = 'once'", "css"));
        // Plain text has nothing to read: it is escaped, not kept.
        Assert.Equal("a &lt; b", CodeHighlighter.ToHtml("a < b", "text"));
    }

    [Fact]
    public void Past_the_limit_the_kept_answers_start_again()
    {
        long limit = CodeHighlighter.KeptLimit;
        try
        {
            CodeHighlighter.KeptLimit = 1;
            string html = CodeHighlighter.ToHtml("$past = 'the limit'");
            Assert.Equal(0, CodeHighlighter.Kept);
            Assert.Equal(html, CodeHighlighter.ToHtml("$past = 'the limit'"));
        }
        finally
        {
            CodeHighlighter.KeptLimit = limit;
        }
    }
}

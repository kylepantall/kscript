namespace KScript.Tests;

/// <summary>Markdown and LaTeX fences have the document outputs, and save their own source as .md or .tex (#187).</summary>
public sealed class FenceDocumentMethodTests : DocumentFixture
{
    private const string Fences = """
        fn notes() => ```md
          # Notes
          Ship *soon*.
          ```
        fn paper() => ```latex
          \section{Draft}
          ```

        """;

    [Fact]
    public void A_markdown_fence_renders_like_a_document()
    {
        string output = Run(Fences + """
            echo @notes()->convert(to: html)->contains('<em>soon</em>')
            echo @notes()->convert(to: latex)->contains('\emph{soon}')
            echo @notes()->words()
            echo @notes()->pages()
            @notes()->save('notes.pdf')
            @notes()->save('notes.docx')
            @notes()->save('notes')
            @notes()->save('page', as: html)
            """);
        Assert.Equal("true\ntrue\n3\n1\n", output);
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(PathOf("notes.pdf")), 0, 5));
        Assert.True(File.Exists(PathOf("notes.docx")));
        Assert.Equal("# Notes\nShip *soon*.", Read("notes.md"));
        Assert.Contains("<em>soon</em>", Read("page.html"));
    }

    [Fact]
    public void A_latex_fence_saves_its_source_and_renders_what_a_document_part_reads()
    {
        Run(Fences + "@paper()->replace('Draft', 'Final')->save('paper')\n@paper()->save('copy.tex')");
        Assert.Equal("\\section{Final}", Read("paper.tex"));
        Assert.Equal("\\section{Draft}", Read("copy.tex"));
        string output = Run(Fences + """
            echo @paper()->convert(to: html)->contains('Draft')
            echo @paper()->convert(to: markdown)
            echo @paper()->words()
            @paper()->save('paper.pdf')
            @paper()->save('paper.docx')
            @paper()->save('page', as: html)
            """);
        var lines = output.Split('\n');
        Assert.Equal("true", lines[0]);
        Assert.Contains("Draft", lines[1]);
        Assert.Equal("1", lines[^2]);
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(PathOf("paper.pdf")), 0, 5));
        Assert.True(File.Exists(PathOf("paper.docx")));
        // LaTeX a document part doesn't read is named when it is rendered, and still saves as .tex.
        const string chapter = "fn book() => ```latex\n  \\chapter{One}\n  ```\n\n";
        Assert.Contains("\\chapter isn't LaTeX a document part reads", Fails(chapter + "@book()->save('book.pdf')").Message);
        Run(chapter + "@book()->save('book.tex')");
        Assert.Equal("\\chapter{One}", Read("book.tex"));
    }

    [Fact]
    public void A_document_reads_latex_from_its_text_a_value_or_a_file()
    {
        File.WriteAllText(PathOf("method.tex"), "\\subsection{From a file}\nRead \\textbf{as written}.");
        string output = Run(Fences + """
            Document(title: "Paper", into: doc) {
              Latex(value: @paper())
              Latex(path: "method.tex")
              Latex ```latex
                \section{Inline}
                Some \emph{text}.
                ```
            }

            echo $doc->convert(to: markdown)
            """);
        Assert.Contains("Draft", output);
        Assert.Contains("From a file", output);
        Assert.Contains("**as written**", output);
        Assert.Contains("Inline", output);
        Assert.Contains("*text*", output);
    }
}

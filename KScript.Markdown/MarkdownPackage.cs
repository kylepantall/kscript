using System.Globalization;
using System.Text.RegularExpressions;

using KScript.Metadata;
using KScript.Runtime;

using Markdig;
using Markdig.Syntax;

namespace KScript.Markdown
{
    /// <summary>Markdown rendering shared by KScript.Markdown, KScript.Terminal and KScript.Web.</summary>
    public static class MarkdownText
    {
        // Heading ids are GitHub's (## 1. About us is #1-about-us, ## Änderungen is #änderungen), as GitHub, the
        // KScript docs and most Markdown writers make them, so a link written for one works on the others.
        public static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
            .UseAutoIdentifiers(Markdig.Extensions.AutoIdentifiers.AutoIdentifierOptions.GitHub)
            .UseAdvancedExtensions()
            .Use<EmailAutolinkExtension>()
            .Build();

        /// <summary>
        /// Markdown for text a visitor wrote: the same extensions without raw HTML (it is shown as text) and without
        /// {attributes} (which could add onclick), so a comment can't add a script to the page.
        /// </summary>
        public static readonly MarkdownPipeline SafePipeline = new MarkdownPipelineBuilder()
            .UseAutoIdentifiers(Markdig.Extensions.AutoIdentifiers.AutoIdentifierOptions.GitHub)
            .UseAlertBlocks()
            .UseAbbreviations()
            .UseCitations()
            .UseCustomContainers()
            .UseDefinitionLists()
            .UseEmphasisExtras()
            .UseFigures()
            .UseFooters()
            .UseFootnotes()
            .UseGridTables()
            .UseMathematics()
            .UsePipeTables()
            .UseListExtras()
            .UseTaskLists()
            .UseDiagrams()
            .UseAutoLinks()
            .Use<EmailAutolinkExtension>()
            .DisableHtml()
            .Build();

        public static string ToHtml(string markdown) => Markdig.Markdown.ToHtml(markdown ?? string.Empty, Pipeline);

        /// <summary>
        /// Markdown as HTML. Without <paramref name="html"/> raw HTML is shown as text and links that would run code
        /// (javascript:, vbscript:) go nowhere: the form for text a visitor wrote.
        /// </summary>
        public static string ToHtml(string markdown, bool html)
        {
            if (html) return ToHtml(markdown);
            Markdig.Syntax.MarkdownDocument doc = Markdig.Markdown.Parse(markdown ?? string.Empty, SafePipeline);
            foreach (var link in doc.Descendants<Markdig.Syntax.Inlines.LinkInline>())
                if (UrlSafety.RunsCode(link.Url)) link.Url = "#";
            foreach (var link in doc.Descendants<Markdig.Syntax.Inlines.AutolinkInline>())
                if (UrlSafety.RunsCode(link.Url)) link.Url = "#";
            return doc.ToHtml(SafePipeline);
        }

        /// <summary>
        /// Splits a leading <c>---</c> front matter block off a document. Lines are <c>key: value</c>; values that
        /// look like numbers or true/false become those types, and quotes around strings are removed.
        /// </summary>
        public static (Dictionary<string, object> Meta, string Body) SplitFrontMatter(string text)
        {
            var meta = new Dictionary<string, object>();
            text ??= string.Empty;
            string normalised = text.Replace("\r\n", "\n");
            if (!normalised.StartsWith("---\n", StringComparison.Ordinal)) return (meta, text);
            // The block ends at the next line that is exactly ---; that can be the very next line (an empty block).
            int end = normalised.IndexOf("\n---", 3, StringComparison.Ordinal);
            while (end >= 0 && !(end + 4 == normalised.Length || (end + 4 < normalised.Length && normalised[end + 4] == '\n')))
                end = normalised.IndexOf("\n---", end + 1, StringComparison.Ordinal);
            if (end < 0) return (meta, text);

            string block = end < 4 ? string.Empty : normalised.Substring(4, end - 4);
            int bodyStart = normalised.IndexOf('\n', end + 1);
            string body = bodyStart < 0 ? string.Empty : normalised.Substring(bodyStart + 1);
            foreach (string raw in block.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                int colon = line.IndexOf(':');
                if (colon <= 0) throw new KScriptException($"Front matter lines must look like 'key: value', but got: {line}", ErrorTypes.Format);
                meta[line.Substring(0, colon).Trim()] = ParseScalar(line.Substring(colon + 1).Trim());
            }
            return (meta, body);
        }

        private static object ParseScalar(string value)
        {
            if (value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\'')) return value.Substring(1, value.Length - 2);
            if (value == "true") return true;
            if (value == "false") return false;
            if (value == "null" || value == "~" || value.Length == 0) return null;
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
            if (value.StartsWith("[", StringComparison.Ordinal) && value.EndsWith("]", StringComparison.Ordinal))
                return value.Substring(1, value.Length - 2).Split(',').Select(v => ParseScalar(v.Trim())).Where(v => v != null).ToList();
            return value;
        }

        /// <summary>A Markdown document as a map: <c>html</c>, <c>meta</c> (front matter), <c>title</c> and <c>text</c>.</summary>
        public static Dictionary<string, object> Document(string text) => Document(text, html: true);

        /// <summary>A Markdown document as a map; without <paramref name="html"/> its raw HTML and code links are left out (<see cref="ToHtml(string, bool)"/>).</summary>
        public static Dictionary<string, object> Document(string text, bool html)
        {
            var (meta, body) = SplitFrontMatter(text);
            string title = meta.TryGetValue("title", out object t) && t != null ? Values.ToStr(t) : FirstHeading(body);
            return new Dictionary<string, object> { ["html"] = ToHtml(body, html), ["meta"] = meta, ["title"] = title, ["text"] = body };
        }

        private static string FirstHeading(string body)
        {
            Match m = Regex.Match(body ?? string.Empty, @"^#{1,6}\s+(.+?)\s*#*\s*$", RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>Escapes a value placed in Markdown so it is shown literally, not read as Markdown or HTML.</summary>
        public static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new System.Text.StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                if ("\\`*_[]#|~".IndexOf(c) >= 0) sb.Append('\\').Append(c);
                else if (c == '<') sb.Append("&lt;");
                else if (c == '>') sb.Append("&gt;");
                else if (c == '&') sb.Append("&amp;");
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }

    /// <summary>KScript.Markdown: <c>@markdown(text)</c>, <c>@read_markdown(path)</c> and <c>->convert(from: markdown, to: html)</c>.</summary>
    public sealed class MarkdownPackage : KScriptPackage
    {
        public override string Name => "KScript.Markdown";

        public override string Description => "Markdown to HTML, with front matter.";

        protected override void Register(PackageBuilder p)
        {
            p.Command("markdown", "text, html?: bool", "Renders Markdown: $doc.html, $doc.title, $doc.meta (front matter) and $doc.text. Raw HTML in the text is shown as text and javascript: links go nowhere, so a visitor's comment can't add a script; html keeps raw HTML, for text you wrote yourself.", KType.Map,
                c => MarkdownText.Document(c.Str(0), html: c.Bool(1)), "<let name=\"post\" value=\"@markdown('# Hello *world*')\" />\n<echo>{ $post.title }: { $post.html }</echo>");
            p.Command("read_markdown", "path", "Reads a Markdown file: $doc.html, $doc.title, $doc.meta (front matter) and $doc.text. Relative paths are from the script's folder.", KType.Map,
                c => MarkdownText.Document(KScript.Runtime.Dependencies.DependencyTrace.ReadText(c.Host.ResolvePath(c.Str(0), c.Module?.Directory ?? c.Host.WorkingDirectory))),
                "<let name=\"post\" value=\"@read_markdown('posts/hello.md')\" />");
            // ->convert(from: markdown, to: html). KScript.Document writes it too, with maths, and comes first when loaded.
            KScript.Runtime.Conversions.AddWriter(Name, "html", (c, value) => KScript.Runtime.Values.Unwrap(value) is KScript.Runtime.FencedFile { TypeName: KType.Markdown } doc ? MarkdownText.ToHtml(doc.ToText()) : null);
            p.Method(KType.String, "highlight", "lang?: string",
                "The code as highlighted HTML for a <pre>, coloured with the grammars the VS Code extension uses: each token in a <span class=\"hl-kw\"> (hl-com, hl-str, hl-num, hl-kw, hl-op, hl-fn, hl-type, hl-var, hl-tag, hl-attr, hl-expr, hl-re) for a stylesheet to colour. lang is kscript (the default), ks.xml, html (a page), ks.css, text, or a language VS Code knows: css, js, ts, json, sql, sh, yaml, python...",
                KType.String, (t, c) => KScript.Markdown.Highlighting.CodeHighlighter.ToHtml((string)t, c.Str(0, "kscript")));
            p.Method(KType.String, "markdown_escape", "", "The text escaped so Markdown shows it as written.", KType.String, (t, c) => MarkdownText.Escape((string)t));
            RegisterExamples(p);
        }

        /// <summary>Usage examples, shown in hover and run by kscript docs.</summary>
        private static void RegisterExamples(PackageBuilder p)
        {
            p.Examples(
                ("string->markdown_escape", "'2 * 3 = 6'->markdown_escape()"),
                ("string->highlight", "<let name=\"code\" value=\"'$total = $price * 2 // with tax'\" />\n<echo>{ $code->highlight(lang: 'kscript') }</echo>"));
        }
    }
}

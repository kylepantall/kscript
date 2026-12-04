using System.Text.RegularExpressions;

using Markdig;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace KScript.Markdown
{
    /// <summary>
    /// GitHub's extended email autolinks: a bare address in text (hello@example.com) becomes a mailto: link, as
    /// GitHub, marked and most Markdown writers show it. Markdig links only addresses written in &lt;angle brackets&gt;.
    /// </summary>
    public sealed class EmailAutolinkExtension : IMarkdownExtension
    {
        // The GFM rule: letters, digits and . - _ + before the @, then dot-separated parts of letters, digits, - and _,
        // the last of which may not end in - or _. A full stop after the address is the sentence's, not the address's.
        private static readonly Regex Address = new(
            @"(?<![A-Za-z0-9._+-])[A-Za-z0-9._+-]+@[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+)+",
            RegexOptions.CultureInvariant);

        public void Setup(MarkdownPipelineBuilder pipeline)
        {
            pipeline.DocumentProcessed -= Link;
            pipeline.DocumentProcessed += Link;
        }

        public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
        {
        }

        private static void Link(MarkdownDocument document)
        {
            foreach (LiteralInline literal in document.Descendants<LiteralInline>().ToList())
            {
                if (InsideLink(literal)) continue;
                string text = literal.Content.ToString();
                MatchCollection found = Address.Matches(text);
                if (found.Count == 0) continue;

                int at = 0;
                foreach (Match m in found)
                {
                    string address = m.Value;
                    // A domain ends in a letter or digit: -, _ or a trailing part made of them doesn't belong to it.
                    while (address.Length > 0 && (address[^1] == '-' || address[^1] == '_')) address = address[..^1];
                    if (!address.Contains('@') || address.EndsWith('@')) continue;
                    if (m.Index > at) literal.InsertBefore(new LiteralInline(text[at..m.Index]));
                    literal.InsertBefore(new AutolinkInline(address) { IsEmail = true });
                    at = m.Index + address.Length;
                }
                if (at == 0) continue;
                if (at < text.Length) literal.InsertBefore(new LiteralInline(text[at..]));
                literal.Remove();
            }
        }

        private static bool InsideLink(Inline inline)
        {
            for (ContainerInline parent = inline.Parent; parent != null; parent = parent.Parent)
            {
                if (parent is LinkInline) return true;
            }
            return false;
        }
    }
}

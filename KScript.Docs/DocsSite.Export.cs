using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KScript.Docs
{
    /// <summary>
    /// <c>kscript docs --export-to</c>: the site as plain files that work offline, opened straight from the disk
    /// (file://) or put on any web server. Each page is its own .html file, every link is relative, and search reads its
    /// index from a script file, since a page opened from the disk can't fetch one. Examples can't run without
    /// <c>kscript docs</c>, so each "try it" box becomes a plain code block with a hidden placeholder that a runner of
    /// your own can take the place of.
    /// </summary>
    public sealed partial class DocsSite
    {
        /// <summary>The class of the hidden placeholder each runnable example leaves in an exported copy.</summary>
        public const string ExamplePlaceholderClass = "kscript-try";

        /// <summary>The file an exported copy keeps its search index in, as <c>window.KScriptDocsSearch = [...]</c>.</summary>
        public const string SearchScript = "assets/search.js";

        /// <summary>What an exported home page says about running examples, in place of <see cref="TryItIntro"/>.</summary>
        internal const string ExportedTryItIntro = "<p>This copy of the docs was written by <code>kscript docs --export-to</code>, so its examples can be read and copied but not run. Run <code>kscript docs</code> to edit and run them in your browser. Switch between XML and <code>.kscript</code> to see the same script in both formats.</p>";

        // A "try it" box: Html.Try's wrapper around one code block (Html.Single), whose code is escaped, so the first
        // </code></pre></div> after it is the end of that block.
        private static readonly Regex TryBox = new Regex(@"<div class=""try"" ((?:data-[a-z]+=""[^""]*"" ?)*)>(<div class=""code"".*?</code></pre></div>)</div>", RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex DataAttribute = new Regex(@"data-([a-z]+)=""([^""]*)""", RegexOptions.Compiled);
        private static readonly Regex SiteLink = new Regex(@"(?<= (?:href|src)="")/(?!/)[^""]*(?="")", RegexOptions.Compiled);

        /// <summary>
        /// Writes every page into <paramref name="folder"/> as described on <see cref="DocsSite"/>'s export, with the
        /// assets and the search index. Returns the number of pages written.
        /// </summary>
        public int Export(string folder)
        {
            Directory.CreateDirectory(folder);
            foreach (DocPage page in Pages)
            {
                string file = PageFile(page.Path);
                string path = System.IO.Path.Combine(folder, file.Replace('/', System.IO.Path.DirectorySeparatorChar));
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                File.WriteAllText(path, ExportPage(page));
            }
            string assets = System.IO.Path.Combine(folder, "assets");
            Directory.CreateDirectory(assets);
            foreach (string asset in new[] { "docs.css", "docs.js", "favicon.svg" })
                File.WriteAllText(System.IO.Path.Combine(assets, asset), ReadAsset(asset));
            File.WriteAllText(System.IO.Path.Combine(folder, SearchScript.Replace('/', System.IO.Path.DirectorySeparatorChar)), ExportedSearchScript());
            return Pages.Count;
        }

        /// <summary>One page as an exported copy has it: see <see cref="Export"/>.</summary>
        internal string ExportPage(DocPage page)
        {
            string body = page.Body;
            if (page.Path == "/playground") body = ExportedPlayground();
            else if (page.Path == "/") body = body.Replace(TryItIntro, Published ? PublishedTryItIntro : ExportedTryItIntro);
            int number = 0;
            string slug = PageFile(page.Path).Replace(".html", string.Empty).Replace('/', '-');
            body = TryBox.Replace(body, m => ExamplePlaceholder(m.Groups[1].Value, slug + "-" + ++number));
            body = body.Replace(Html.OpenInPlayground, string.Empty);

            var exported = new DocPage
            {
                Path = page.Path,
                Title = page.Title,
                Section = page.Section,
                Description = page.Description,
                NavTitle = page.NavTitle,
                Source = page.Source,
                ParentPath = page.ParentPath,
                Body = body,
            };
            exported.Toc.AddRange(page.Toc);
            foreach (var code in page.TocCode) exported.TocCode[code.Key] = code.Value;
            exported.Topics.AddRange(page.Topics);

            string root = RootFrom(page.Path);
            string html = Render(exported);
            html = html.Replace("<html lang=\"en\"", $"<html lang=\"en\" data-root=\"{root}\"");
            html = SiteLink.Replace(html, m => root + ExportedUrl(WebUtility.HtmlDecode(m.Value)));
            // Added after the links are made relative: it's a URL on the site the copy is put on, not a file of the copy.
            if (!string.IsNullOrEmpty(Stylesheet))
                html = html.Replace("</head>", $"<link rel=\"stylesheet\" href=\"{Html.H(Stylesheet)}\"></head>");
            return html;
        }

        /// <summary>The way from a page's file to the top of the export: "" for index.html, "../" for guide/language.html.</summary>
        internal static string RootFrom(string path) =>
            string.Concat(Enumerable.Repeat("../", PageFile(path).Count(c => c == '/')));

        /// <summary>
        /// A site URL as a file from the top of an exported copy: /guide/language#types is guide/language.html#types,
        /// /assets/docs.css stays assets/docs.css, and a page the site doesn't have is 404.html.
        /// </summary>
        internal string ExportedUrl(string url)
        {
            int cut = url.IndexOfAny(new[] { '#', '?' });
            string path = cut < 0 ? url : url.Substring(0, cut);
            string rest = cut < 0 ? string.Empty : url.Substring(cut);
            string last = path.TrimEnd('/');
            last = last.Substring(last.LastIndexOf('/') + 1);
            string file = last.Contains('.') ? path.TrimStart('/') : Find(path) == null ? "404.html" : PageFile("/" + path.Trim('/'));
            return Html.H(file + rest);
        }

        /// <summary>The playground page of an exported copy: there's nothing to run scripts, so it says how to get one.</summary>
        private static string ExportedPlayground()
        {
            var sb = new StringBuilder();
            sb.Append("<h1>Playground</h1><p class=\"lead\">The playground runs scripts on your computer, so it needs <code>kscript docs</code>. This copy of the docs was written by <code>kscript docs --export-to</code> to read offline.</p>");
            sb.Append("<p>Run <code>kscript docs</code> to open the docs with the playground, and with a <em>Run</em> button on every example.</p>");
            sb.Append(ExamplePlaceholder(Html.Try(HelloExample, title: "playground"), "playground"));
            return sb.ToString();
        }

        /// <summary>
        /// A runnable example in an exported copy: its code to read (in both formats, when it converts), and a hidden
        /// &lt;template class="kscript-try"&gt; with the example's id, format and code in the same data- attributes
        /// the "try it" box has, for a runner of your own to replace.
        /// </summary>
        private static string ExamplePlaceholder(string attributesOrBox, string id)
        {
            Match box = TryBox.Match(attributesOrBox);
            string attributes = box.Success ? box.Groups[1].Value : attributesOrBox;
            var data = DataAttribute.Matches(attributes).ToDictionary(a => a.Groups[1].Value, a => WebUtility.HtmlDecode(a.Groups[2].Value));
            string format = data.GetValueOrDefault("format") == "kscript" ? "kscript" : "xml";
            data.TryGetValue("xml", out string xml);
            data.TryGetValue("kscript", out string kscript);

            var sb = new StringBuilder("<div class=\"kscript-example\" data-example=\"").Append(Html.H(id)).Append("\">");
            if (xml != null && kscript != null)
                sb.Append("<div class=\"code-pair\">").Append(Html.Single(xml.TrimEnd('\n'), "xml", paired: true)).Append(Html.Single(kscript.TrimEnd('\n'), "kscript", paired: true)).Append("</div>");
            else
                sb.Append(Html.Single(format == "xml" ? xml ?? kscript ?? string.Empty : kscript ?? xml ?? string.Empty, format));
            sb.Append("<template class=\"").Append(ExamplePlaceholderClass).Append("\" data-example=\"").Append(Html.H(id)).Append('"');
            foreach (string key in new[] { "format", "xml", "kscript", "title", "input" })
            {
                if (data.TryGetValue(key, out string value)) sb.Append(" data-").Append(key).Append("=\"").Append(Html.H(value)).Append('"');
            }
            sb.Append("></template></div>");
            return sb.ToString().Replace(Html.OpenInPlayground, string.Empty);
        }

        /// <summary>The search index as a script, with each URL a file from the top of the export.</summary>
        internal string ExportedSearchScript()
        {
            JsonArray entries = JsonNode.Parse(SearchJson()).AsArray();
            foreach (JsonNode entry in entries)
            {
                string url = (string)entry["u"];
                if (url != null && url.StartsWith("/", StringComparison.Ordinal)) entry["u"] = WebUtility.HtmlDecode(ExportedUrl(url));
            }
            return "window.KScriptDocsSearch = " + entries.ToJsonString() + ";\n";
        }
    }
}

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KScript.Docs
{
    /// <summary>
    /// How <c>kscript docs --export-to</c> shapes a copy: pages and reference entries to leave out, pages to replace
    /// with Markdown of your own, and whether it is a published copy (<see cref="Published"/>). Read from the
    /// command line and a <c>--config</c> JSON file; the command line wins.
    /// </summary>
    public sealed class DocsExportOptions
    {
        /// <summary>What <see cref="Hide"/> calls the "Edit this page on GitHub" links.</summary>
        public const string EditLinks = "edit-links";

        /// <summary>
        /// Pages (<c>/guide/editor</c>, or <c>playground</c> without the slash), every page under a path
        /// (<c>/reference/methods/*</c>), reference entries (<c>/reference/ai#ask</c>), and <see cref="EditLinks"/>.
        /// </summary>
        public List<string> Hide { get; } = new List<string>();

        /// <summary>Pages whose content is replaced, by path, with the Markdown to show instead.</summary>
        public Dictionary<string, string> Pages { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Markdown added to pages, by path, under the page's title (an illustration, a note, a hero).</summary>
        public Dictionary<string, string> Before { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Markdown added to the end of pages, by path.</summary>
        public Dictionary<string, string> After { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// A folder copied into the top of the copy, for the pictures and other files the added Markdown uses:
        /// <c>illustrations/flow.svg</c> in it is <c>/illustrations/flow.svg</c> in a page.
        /// </summary>
        public string Files { get; set; }

        /// <summary>
        /// A copy published on a website as the product's documentation: no playground, no "Edit this page on
        /// GitHub" links, and no notes about how the copy was made.
        /// </summary>
        public bool Published { get; set; }

        public string VersionsUrl { get; set; }
        public string Stylesheet { get; set; }
        public string Syntax { get; set; }

        /// <summary>
        /// Reads a config file: <c>{"published": true, "hide": [...], "pages": {"/guide/install": "install.md"},
        /// "before": {...}, "after": {...}, "files": "docs-files", "versions": "...", "stylesheet": "...", "syntax": "xml"}</c>.
        /// Files and folders are found from the config file's folder.
        /// </summary>
        public static DocsExportOptions Read(string file)
        {
            var options = new DocsExportOptions();
            JsonNode root;
            try
            {
                root = JsonNode.Parse(File.ReadAllText(file));
            }
            catch (System.Text.Json.JsonException ex)
            {
                throw new FormatException($"{file} isn't valid JSON: {ex.Message}");
            }
            if (root is not JsonObject config) throw new FormatException($"{file} needs to be a JSON object, such as {{\"published\": true}}.");
            string folder = Path.GetDirectoryName(Path.GetFullPath(file));
            foreach (var (key, value) in config)
            {
                switch (key)
                {
                    case "published":
                        options.Published = value?.GetValueKind() == System.Text.Json.JsonValueKind.True;
                        break;
                    case "hide":
                        if (value is not JsonArray list) throw new FormatException($"\"hide\" in {file} needs a list, such as [\"playground\", \"/guide/editor\"].");
                        options.Hide.AddRange(list.Select(item => (string)item));
                        break;
                    case "pages":
                    case "before":
                    case "after":
                        if (value is not JsonObject pages) throw new FormatException($"\"{key}\" in {file} needs an object of paths and Markdown files, such as {{\"/guide/install\": \"install.md\"}}.");
                        var into = key == "pages" ? options.Pages : key == "before" ? options.Before : options.After;
                        foreach (var (path, source) in pages)
                        {
                            string markdown = Path.GetFullPath((string)source, folder);
                            if (!File.Exists(markdown)) throw new FormatException($"\"{key}\" in {file}: there's no {markdown} for {path}.");
                            into[DocsSite.PagePath(path)] = File.ReadAllText(markdown);
                        }
                        break;
                    case "files":
                        options.Files = Path.GetFullPath((string)value, folder);
                        if (!Directory.Exists(options.Files)) throw new FormatException($"\"files\" in {file}: there's no folder {options.Files}.");
                        break;
                    case "versions": options.VersionsUrl = (string)value; break;
                    case "stylesheet": options.Stylesheet = (string)value; break;
                    case "syntax": options.Syntax = (string)value; break;
                    default:
                        throw new FormatException($"{file} has \"{key}\", which isn't a docs export setting. They are published, hide, pages, before, after, files, versions, stylesheet and syntax.");
                }
            }
            return options;
        }
    }

    public sealed partial class DocsSite
    {
        /// <summary>No playground, no edit links and no notes about how the copy was made: see <see cref="DocsExportOptions.Published"/>.</summary>
        public bool Published { get; set; }

        /// <summary>Whether pages made from docs/ end with "Edit this page on GitHub".</summary>
        public bool EditLinks { get; set; } = true;

        /// <summary>What a published home page says about running examples, in place of <see cref="TryItIntro"/>.</summary>
        internal const string PublishedTryItIntro = "<p>Switch between XML and <code>.kscript</code> to see the same script in both formats. To run an example, save it to a file and run it with <code>kscript</code>, or open these docs with <code>kscript docs</code>, where every example has a <em>Run</em> button.</p>";

        private static readonly Regex Link = new Regex(@"<a\b([^>]*?)\bhref=""(/[^""#]*)(?:#([^""]*))?""([^>]*)>(.*?)</a>", RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex BlockLink = new Regex(@"\bclass=""[^""]*\b(?:button|card|prev|next)\b", RegexOptions.Compiled);

        /// <summary>"/guide/install/" and "guide/install" are both "/guide/install".</summary>
        internal static string PagePath(string path) => "/" + (path ?? string.Empty).Trim().Trim('/');

        /// <summary>Applies <paramref name="options"/> to the built site. Returns what it couldn't find, for an error.</summary>
        public List<string> Customize(DocsExportOptions options)
        {
            var missing = new List<string>();
            Published = options.Published;
            if (Published) EditLinks = false;
            VersionsUrl = options.VersionsUrl ?? VersionsUrl;
            Stylesheet = options.Stylesheet ?? Stylesheet;
            foreach (var (path, markdown) in options.Pages)
            {
                if (!Replace(path, markdown)) missing.Add(path);
            }
            foreach (var (path, markdown) in options.Before)
            {
                if (!AddTo(path, markdown, before: true)) missing.Add(path);
            }
            foreach (var (path, markdown) in options.After)
            {
                if (!AddTo(path, markdown, before: false)) missing.Add(path);
            }
            var hide = options.Hide.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim()).ToList();
            if (Published) hide.Add("/playground");
            missing.AddRange(HidePages(hide));
            RebuildContents();
            return missing;
        }

        /// <summary>Makes the Contents page again, from the guides as they are now: hidden ones gone, replaced ones as they read now.</summary>
        private void RebuildContents()
        {
            if (Pages.RemoveAll(p => p.Path == "/guide") == 0) return;
            Search.RemoveAll(s => s.Url == "/guide" || s.Url.StartsWith("/guide#", StringComparison.Ordinal));
            AddContents();
        }

        /// <summary>Gives a page the content of <paramref name="markdown"/>; its sub-pages (a guide's topics) go.</summary>
        internal bool Replace(string path, string markdown)
        {
            DocPage page = Find(path);
            if (page == null || page.Path == "/404") return false;
            HidePages(page.Topics.Select(t => t.Path).ToList());
            page.Topics.Clear();
            page.Body = RenderMarkdown(markdown, Format == "xml" ? "xml" : "kscript");
            page.Toc.Clear();
            page.TocCode.Clear();
            Search.RemoveAll(s => s.Kind == "heading" && s.Url.StartsWith(page.Path + "#", StringComparison.Ordinal));
            AddHeadings(page);
            return true;
        }

        private static readonly Regex FirstHeading = new Regex(@"^\s*<h1\b.*?</h1>(\s*<p class=""lead"">.*?</p>)?", RegexOptions.Singleline | RegexOptions.Compiled);

        /// <summary>Adds Markdown to a page: under its title (and lead), or at its end. Its headings join "On this page".</summary>
        internal bool AddTo(string path, string markdown, bool before)
        {
            DocPage page = Find(path);
            if (page == null) return false;
            string html = RenderMarkdown(markdown, Format == "xml" ? "xml" : "kscript");
            var headings = Heading.Matches(html).Where(m => m.Groups[1].Value != "1")
                .Select(m => (int.Parse(m.Groups[1].Value), m.Groups[2].Value, Html.Text(m.Groups[3].Value))).ToList();
            if (before)
            {
                Match title = FirstHeading.Match(page.Body);
                int at = title.Success ? title.Index + title.Length : 0;
                page.Body = page.Body.Insert(at, html);
                page.Toc.InsertRange(0, headings);
            }
            else
            {
                page.Body += html;
                page.Toc.AddRange(headings);
            }
            return true;
        }

        /// <summary>Leaves pages and reference entries out, with every link to them. Returns what matched nothing.</summary>
        internal List<string> HidePages(List<string> what)
        {
            var missing = new List<string>();
            var pages = new HashSet<string>(StringComparer.Ordinal);
            var entries = new HashSet<string>(StringComparer.Ordinal);
            foreach (string item in what)
            {
                if (item == DocsExportOptions.EditLinks)
                {
                    EditLinks = false;
                    continue;
                }
                int hash = item.IndexOf('#');
                string path = PagePath(hash < 0 ? item : item.Substring(0, hash));
                if (hash >= 0)
                {
                    string id = item.Substring(hash + 1);
                    DocPage page = Find(path);
                    if (page == null || !page.Body.Contains($" id=\"{id}\"", StringComparison.Ordinal)) missing.Add(item);
                    else entries.Add(page.Path + "#" + id);
                    continue;
                }
                bool under = path.EndsWith("/*", StringComparison.Ordinal);
                string prefix = under ? path.Substring(0, path.Length - 1) : null;
                var matched = Pages.Where(p => under ? p.Path.StartsWith(prefix, StringComparison.Ordinal) : p.Path == path).ToList();
                if (matched.Count == 0 || matched.Any(p => p.Path == "/" || p.Path == "/404"))
                {
                    missing.Add(item);
                    continue;
                }
                foreach (DocPage page in matched)
                {
                    pages.Add(page.Path);
                    foreach (DocPage topic in page.Topics) pages.Add(topic.Path);
                }
            }
            if (pages.Count == 0 && entries.Count == 0) return missing;

            Pages.RemoveAll(p => pages.Contains(p.Path));
            foreach (DocPage page in Pages) page.Topics.RemoveAll(t => pages.Contains(t.Path));
            Search.RemoveAll(s =>
            {
                int hash = s.Url.IndexOf('#');
                return pages.Contains(hash < 0 ? s.Url : s.Url.Substring(0, hash)) || entries.Contains(s.Url);
            });
            foreach (DocPage page in Pages)
            {
                foreach (string entry in entries.Where(e => e.StartsWith(page.Path + "#", StringComparison.Ordinal)))
                {
                    string id = entry.Substring(page.Path.Length + 1);
                    page.Body = Regex.Replace(page.Body, $@"<section class=""entry[^""]*"" id=""{Regex.Escape(id)}"">.*?</section>", string.Empty, RegexOptions.Singleline);
                    page.Toc.RemoveAll(t => t.Id == id);
                }
                page.Body = Link.Replace(page.Body, m =>
                {
                    string target = m.Groups[2].Value;
                    bool gone = pages.Contains(target) || (m.Groups[3].Success && entries.Contains(target + "#" + m.Groups[3].Value));
                    if (!gone) return m.Value;
                    return BlockLink.IsMatch(m.Groups[1].Value + m.Groups[4].Value) ? string.Empty : m.Groups[5].Value;
                });
            }
            return missing;
        }
    }
}

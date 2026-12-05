using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using KScript.Docs.Mcp;

namespace KScript.Docs
{
    /// <summary>
    /// The docs as the editor shows them: the popup a Cmd-click on a built-in opens, the full page it opens as a tab,
    /// the KScript Docs pane's search, and the page's Run button. It reads the same docs as <c>kscript docs</c> and
    /// <c>kscript mcp</c> (<see cref="DocsMarkdown"/> and <see cref="DocsTools"/>), inside the language server, so the
    /// editor needs nothing else running and the docs always match the kscript it runs.
    /// </summary>
    public sealed class EditorDocs
    {
        private readonly Lazy<DocsTools> tools;
        private readonly string format;

        /// <param name="format">The format examples show in: the project's make.format, or kscript.</param>
        public EditorDocs(Func<DocsSite> build = null, string format = null)
        {
            this.format = DocsCommand.NormalizeFormat(format) ?? "kscript";
            // The site is built the first time the docs are asked for, not when the language server starts.
            tools = new Lazy<DocsTools>(() => new DocsTools(new DocsMarkdown((build ?? (() => DocsSite.Build()))()), this.format, KScript.Runtime.WorkingFolder.Current));
        }

        /// <summary>
        /// Builds the docs on a background thread a few seconds after the language server starts, once the editor's first
        /// requests are answered, so the first Cmd-click doesn't wait for them.
        /// </summary>
        public void WarmUpLater(TimeSpan? delay = null) =>
            _ = Task.Delay(delay ?? TimeSpan.FromSeconds(5)).ContinueWith(_ => tools.Value, TaskScheduler.Default);

        private DocsTools Tools => tools.Value;
        private DocsMarkdown Docs => Tools.Docs;

        private static readonly Regex FirstHeading = new Regex(@"\A\s*#[^\n]*\n", RegexOptions.Compiled);
        private static readonly Regex FenceStart = new Regex(@"^```(kscript|xml)[^\n]*$", RegexOptions.Multiline | RegexOptions.Compiled);
        private static readonly Regex DocsUri = new Regex(@"\]\(" + Regex.Escape(DocsMarkdown.UriPrefix) + @"([^)]*)\)", RegexOptions.Compiled);

        /// <summary>
        /// What the docs say about a name (<c>@now</c>, <c>list->count</c>, <c>echo</c>, <c>Shape</c>) or a page
        /// (<c>/guide/language/errors#error-types</c>), or null when they say nothing:
        /// <c>{ name, title, kind, markdown, html, path }</c>. The Markdown is for the popup; the HTML is the full page,
        /// with every example a playground.
        /// </summary>
        public JsonObject Entry(string name, string format = null)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            format = DocsCommand.NormalizeFormat(format) ?? this.format;
            name = name.Trim();
            string markdown, title, kind, path;
            if (name.StartsWith("/", StringComparison.Ordinal) || name.StartsWith(DocsMarkdown.UriPrefix, StringComparison.Ordinal))
            {
                (markdown, title, path) = PageSection(name, format);
                kind = "guide";
            }
            else
            {
                ToolResult found = Tools.Lookup(new JsonObject { ["name"] = name, ["format"] = format });
                if (found.IsError) return null;
                markdown = found.Text;
                SearchEntry entry = SearchEntryFor(name);
                title = TitleOf(name);
                kind = KindOf(name, entry);
                path = entry?.Url;
            }
            if (markdown == null) return null;

            // The popup and the page show the title themselves, and a function's or method's heading is its signature.
            string heading = FirstHeading.Match(markdown) is { Success: true } h ? h.Value.Trim().TrimStart('#').Trim() : null;
            string signature = kind is "function" or "method" && heading != null && heading.Contains('(') ? Regex.Replace(Regex.Replace(heading.Replace(" → ", ": "), @" \(deprecated\)$", string.Empty), @"^[\w\[\]]+->", "->")
                : kind == "error type" && KScript.Runtime.ErrorTypes.BuiltIn[name] is { Parent: not null } error ? $"error {error.Name} extends {error.Parent.Name}"
                : null;
            string body = FirstHeading.Replace(markdown, string.Empty, 1).Trim() + "\n";
            return new JsonObject
            {
                ["name"] = name,
                ["title"] = title,
                ["kind"] = kind,
                ["signature"] = signature,
                ["markdown"] = PopupMarkdown(body),
                ["html"] = Docs.Site.RenderMarkdown(PageMarkdown(body), format),
                ["path"] = path,
            };
        }

        /// <summary>
        /// The pane's search: the best matches for <paramref name="query"/>, each with what to open it by
        /// (<c>name</c>: a name, or a site path for a guide).
        /// </summary>
        public JsonArray Search(string query, int limit = 30)
        {
            var results = new JsonArray();
            if (string.IsNullOrWhiteSpace(query)) return results;
            foreach (DocsTools.SearchHit hit in Tools.Search(query, Math.Clamp(limit, 1, 50)))
            {
                results.Add((JsonNode)new JsonObject
                {
                    ["name"] = hit.Name ?? hit.Path,
                    ["title"] = hit.Title,
                    ["kind"] = hit.Kind,
                    ["section"] = hit.Section,
                    ["summary"] = hit.Summary,
                });
            }
            return results;
        }

        /// <summary>Runs an example in the docs sandbox, as the docs site's Run button does: <c>{ output, error, exit_code, ms, truncated }</c>.</summary>
        public JsonObject Run(string code, string format = null, string input = null)
        {
            if (code == null) return new JsonObject { ["error"] = "There is no code to run." };
            if (code.Length > Playground.MaxCode) return new JsonObject { ["error"] = "The example is too long to run here." };
            PlaygroundResult result = Playground.Run(code, DocsCommand.NormalizeFormat(format) ?? (code.TrimStart().StartsWith("<", StringComparison.Ordinal) ? "xml" : "kscript"), input);
            return new JsonObject { ["output"] = result.Output, ["error"] = result.Error, ["exit_code"] = result.ExitCode, ["ms"] = result.Milliseconds, ["truncated"] = result.Truncated };
        }

        /// <summary>Converts an example between XML and .kscript, for the page's format tabs: <c>{ code }</c> or <c>{ error }</c>.</summary>
        public JsonObject Convert(string code, string to)
        {
            string target = to == "kscript" ? "kscript" : "xml";
            string converted = code == null ? null : Playground.Convert(code, target);
            return converted == null
                ? new JsonObject { ["error"] = $"This code can't be converted to {(target == "kscript" ? ".kscript" : "XML")} until it parses. Run it to see the problem." }
                : new JsonObject { ["code"] = converted };
        }

        /// <summary>The docs page's stylesheet and script, which the editor's page uses so it looks and runs like the site.</summary>
        public JsonObject Assets() => new JsonObject { ["css"] = DocsSite.ReadAsset("docs.css"), ["js"] = DocsSite.ReadAsset("docs.js") };

        /// <summary>The site's search entry for a name, for its kind and the path of its place in the reference.</summary>
        private SearchEntry SearchEntryFor(string name)
        {
            string bare = name.TrimStart('@');
            return Docs.Site.Search.FirstOrDefault(s => s.Kind switch
            {
                "method" => s.Title == name + "()",
                "command" => s.Title == name + "()",
                "element" or "error" or "type" or "variable" => (s.CodeTitle ?? s.Title).Trim('<', '>', '/', '$') == bare,
                _ => false,
            });
        }

        /// <summary>The title the popup and page show: the name as code writes it.</summary>
        private static string TitleOf(string name) => name.Contains("->", StringComparison.Ordinal) ? name.Substring(name.IndexOf("->", StringComparison.Ordinal)) + "()" : name.StartsWith("@", StringComparison.Ordinal) ? name + "()" : name;

        private static string KindOf(string name, SearchEntry entry)
        {
            if (KScript.Runtime.ErrorTypes.BuiltIn.TryGetValue(name, out var error) && error.Name == name) return "error type";
            if (KScript.Syntax.Grammar.Lexicon.IsStatement(name)) return "statement";
            return entry?.Kind switch
            {
                "command" => "function",
                "method" => "method",
                "element" => "element",
                "type" => "type",
                "variable" => "variable",
                _ => name.StartsWith("@", StringComparison.Ordinal) ? "function" : name.Contains("->", StringComparison.Ordinal) ? "method" : "built-in",
            };
        }

        /// <summary>A docs page, or the section of one an anchor names, as Markdown, with its title and site path.</summary>
        private (string Markdown, string Title, string Path) PageSection(string where, string format)
        {
            string anchor = null;
            int hash = where.IndexOf('#');
            if (hash >= 0)
            {
                anchor = where.Substring(hash + 1);
                where = where.Substring(0, hash);
            }
            string path = Docs.Resolve(where) ?? where;
            string markdown = Docs.Page(path, format);
            DocPage page = Docs.Site.Find(path);
            if (markdown == null || page == null) return (null, null, null);
            if (anchor == null) return (markdown, page.Title, path);

            // The heading the anchor names, down to the next heading at its level or above.
            var toc = page.Toc.FirstOrDefault(t => t.Id == anchor);
            if (toc.Id == null) return (markdown, page.Title, path);
            foreach (Match m in Regex.Matches(markdown, @"^(#{2,3}) ([^\n]+)\n", RegexOptions.Multiline))
            {
                string heading = Regex.Replace(m.Groups[2].Value, @"[`*]|\[([^\]]*)\]\([^)]*\)", "$1").Trim();
                if (heading != toc.Text) continue;
                int level = m.Groups[1].Length;
                Match next = new Regex(@"^#{1," + level + @"} ", RegexOptions.Multiline).Match(markdown, m.Index + m.Length);
                string section = markdown.Substring(m.Index, (next.Success ? next.Index : markdown.Length) - m.Index);
                return (section, toc.Text, path + "#" + anchor);
            }
            return (markdown, page.Title, path);
        }

        /// <summary>
        /// The Markdown for the popup: examples in fences the editor colours as KScript, and links to other docs pages
        /// that open in the editor's docs tab instead of a browser.
        /// </summary>
        private static string PopupMarkdown(string markdown)
        {
            string text = FenceStart.Replace(markdown, m => m.Groups[1].Value == "kscript" ? "```kscript-code" : "```xml");
            return DocsUri.Replace(text, m => "](command:kscript.docs.open?" + Uri.EscapeDataString(new JsonArray(JsonValue.Create("/" + m.Groups[1].Value.TrimStart('/'))).ToJsonString()) + ")");
        }

        /// <summary>The Markdown for the full page: every KScript example becomes a playground, and docs links are site paths.</summary>
        private static string PageMarkdown(string markdown)
        {
            string text = FenceStart.Replace(markdown, m => "```" + m.Groups[1].Value + " try");
            return DocsUri.Replace(text, m => "](/" + m.Groups[1].Value.TrimStart('/') + ")");
        }
    }
}

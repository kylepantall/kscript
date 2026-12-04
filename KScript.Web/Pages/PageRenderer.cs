using KScript.Syntax.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

using KScript.Runtime;
using KScript.Syntax.Markup;

namespace KScript.Pages
{
    /// <summary>What a page produced: usually HTML, or a response set by &lt;respond&gt;.</summary>
    public sealed class PageResult
    {
        public int Status { get; set; } = 200;
        public string ContentType { get; set; } = "text/html; charset=utf-8";
        public string Body { get; set; } = string.Empty;
        public byte[] BodyBytes { get; set; }
        public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Set-Cookie header values, each sent as a header of its own.</summary>
        public List<string> Cookies { get; } = new List<string>();

        /// <summary>For static files: the file to send instead of <see cref="Body"/>.</summary>
        public string FilePath { get; set; }
    }

    /// <summary>Thrown by &lt;respond&gt; to stop rendering and send a specific response.</summary>
    internal sealed class PageResponseSignal : Exception
    {
        public PageResponseSignal(PageResult result) : base("response") { Result = result; }
        public PageResult Result { get; }
    }

    /// <summary>Per-request state: the site folder, the request, and limits that stop runaway pages.</summary>
    public sealed class PageContext
    {
        public PageContext(string siteRoot, Dictionary<string, object> request = null)
        {
            SiteRoot = Path.GetFullPath(siteRoot ?? KScript.Runtime.WorkingFolder.Current);
            Request = request ?? new Dictionary<string, object>();
        }

        public string SiteRoot { get; }
        public Dictionary<string, object> Request { get; }

        public KScript.Runtime.ConfigValue StartupConfig { get; init; }
        public Dictionary<string, object> HostItems { get; } = new Dictionary<string, object>();

        /// <summary>Maximum evaluation steps for one request, so an endless loop can't hang the server.</summary>
        public long MaxSteps { get; set; } = 5_000_000;

        /// <summary>Set when re-rendering a &lt;live&gt; block for a browser event.</summary>
        public LiveEvent Live { get; set; }

        /// <summary>Allows a signed controller view action to write within the same file root as its controller.</summary>
        public bool CanWriteLiveFiles { get; set; }

        /// <summary>For a routed GET view, issues the proof required to replay its route in this session.</summary>
        public Func<string> RoutedLiveProof { get; set; }
        private string routeProof;
        internal string RouteProof => routeProof ??= RoutedLiveProof?.Invoke();

        /// <summary>For a routed view, why its live blocks could not call back (in plain words), or null when they can.</summary>
        public Func<string> LiveUnavailable { get; set; }
        internal string EntryFile { get; set; }
        internal List<string> LiveParents { get; } = new();
        internal List<object> LiveEffects { get; } = new();
        internal bool InLiveAction { get; set; }
        internal HashSet<string> LiveStreamTargets { get; set; }
        internal string LiveRedirect { get; set; }
        internal Dictionary<string, object> LiveDownload { get; set; }
        internal bool SkipLiveRender { get; set; }
        internal bool ContainsModelForm;
        internal int LiveCounter;
        internal Dictionary<(string File, int Line, int Offset, string Tag), int> LiveComponentOccurrences = new();
        internal int IncludeDepth;

        // A model form contains this session's CSRF token and may contain private record values.
        internal PageResult Finish(PageResult result)
        {
            if (ContainsModelForm || routeProof != null) result.Headers["Cache-Control"] = "private, no-store";
            return result;
        }

        private PageRuntime runtime;

        /// <summary>The KScript interpreter for this request, made when the page first needs it.</summary>
        internal PageRuntime Runtime => runtime ??= new PageRuntime(this);

        /// <summary>Resolves a path inside the site folder. Paths that would leave it are refused.</summary>
        public string ResolveSitePath(string path, string where = null)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new PageException($"Missing file path{(where != null ? $" ({where})" : string.Empty)}.");
            string full = Path.GetFullPath(Path.Combine(SiteRoot, path.TrimStart('/', '\\')));
            string root = SiteRoot.EndsWith(Path.DirectorySeparatorChar) ? SiteRoot : SiteRoot + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.Ordinal) && full != SiteRoot)
                throw new PageException($"'{path}' is outside the site folder{(where != null ? $" ({where})" : string.Empty)}.");
            return full;
        }

        internal string ReadSiteFile(string path, string where)
        {
            string full = ResolveSitePath(path, where);
            if (!File.Exists(full)) throw new PageException($"File not found: {path} ({where}).");
            return KScript.Runtime.Dependencies.DependencyTrace.ReadText(full);
        }

        /// <summary>For paths the renderer builds itself (such as _components/name.html), which stay in the site.</summary>
        internal bool SiteFileExists(string path) => File.Exists(ResolveSitePath(path));

        private string componentsFolder;
        internal string ComponentsFolder => componentsFolder ??=
            Projects.ProjectConfig.FindAndLoad(SiteRoot)?.PathFor("components") ?? "_components";

        private readonly Dictionary<string, string> componentFiles = new(StringComparer.OrdinalIgnoreCase);
        internal string ComponentFile(string tag)
        {
            if (!componentFiles.TryGetValue(tag, out string file))
                componentFiles[tag] = file = KScript.Syntax.Markup.ComponentScript.FindFile(ComponentsFolder, tag,
                    SiteFileExists, path => ReadSiteFile(path, "component script"));
            return file;
        }
    }

    /// <summary>
    /// Renders KScript pages: HTML (or Markdown) files with KScript control elements written inline,
    /// <c>{ expression }</c> interpolation in text and attributes, layouts and components.
    /// </summary>
    public static partial class PageRenderer
    {
        private sealed record ComponentCall(string File, int Line, int Offset, string Tag, string LiveId);

        private sealed class RenderState
        {
            public PageContext Ctx;
            public string File;
            public bool Markdown;
            public string Slot;
            public IReadOnlyDictionary<string, object> Inputs;
            public Action<object> Loaded;
            public string Companion;

            /// <summary>Set after an empty slot on its own line, so the line's newline is dropped too.</summary>
            public bool SwallowNewline;

            /// <summary>Inside a &lt;live&gt; block: the block's scope, where its state lives.</summary>
            public Scope LiveScope;
            public string ActionScope;
            public Dictionary<string, object> BoundFields;
            public HashSet<string> VisibleActions;
            public HashSet<string> SelectedOptions;
            public HashSet<string> UploadFields;
            public HashSet<string> StreamTargets;
            public HashSet<string> LockedFields;
            public bool InPlaceholder;

            /// <summary>Inside a &lt;live&gt; block: its on-* handlers, numbered as the browser sends them.</summary>
            public List<PageAttribute> Handlers;

            /// <summary>The file's packages and imported scripts.</summary>
            public Module Module;

            /// <summary>A script component: the scope its render() ran in, which the template reads its locals from.</summary>
            public Scope RenderScope;

            /// <summary>The file's top-level &lt;import&gt; elements, which run before the rest of it renders.</summary>
            public HashSet<PageElement> Imports;

            /// <summary>A state for nested content of the same file (a &lt;live&gt; or &lt;markdown&gt; body).</summary>
            public RenderState With(bool? markdown = null, Scope liveScope = null) => new RenderState
            {
                Ctx = Ctx, File = File, Markdown = markdown ?? Markdown, Slot = Slot, LiveScope = liveScope ?? LiveScope, Module = Module, Imports = Imports,
                ActionScope = ActionScope, BoundFields = BoundFields, VisibleActions = VisibleActions,
                SelectedOptions = SelectedOptions, UploadFields = UploadFields, StreamTargets = StreamTargets,
                LockedFields = LockedFields, InPlaceholder = InPlaceholder, Handlers = Handlers,
            };
        }

        /// <summary>Renders a page file (relative to the site folder): .html or .md.</summary>
        public static PageResult RenderFile(PageContext ctx, string relativePath, Dictionary<string, object> parameters = null)
            => RenderFile(ctx, relativePath, parameters, variables: null);

        /// <summary>
        /// Renders a page file with extra <paramref name="variables"/> declared for it, as a controller's
        /// <c>@view('people/show.html', person: $p)</c> does.
        /// </summary>
        public static PageResult RenderFile(PageContext ctx, string relativePath, Dictionary<string, object> parameters, IReadOnlyDictionary<string, object> variables)
        {
            ctx.EntryFile = relativePath;
            var scope = NewScope(ctx, parameters);
            if (variables != null)
            {
                foreach (var kv in variables) scope.Declare(kv.Key, kv.Value);
            }
            try
            {
                string html = RenderFileInScope(ctx, relativePath, scope, slot: null);
                if (ctx.Live != null && ctx.RoutedLiveProof != null) throw new LiveExpiredException();
                if (ctx.Live != null) throw new PageException($"There is no <live id=\"{ctx.Live.BlockId}\"> block on this page any more. Reload the page.");
                return ctx.Finish(new PageResult { Body = AddLiveRuntime(html.TrimStart()) });
            }
            catch (PageResponseSignal signal)
            {
                return ctx.Finish(signal.Result);
            }
        }

        /// <summary>Renders a page from a string. Used by tests and by tools that hold the template in memory.</summary>
        public static PageResult RenderString(string template, PageContext ctx = null, bool markdown = false, string fileName = "page.html")
        {
            ctx ??= new PageContext(KScript.Runtime.WorkingFolder.Current);
            var scope = NewScope(ctx, null);
            try
            {
                string html = markdown
                    ? RenderMarkdownSource(template, fileName, ctx, scope, null)
                    : RenderSource(template, 1, NewState(ctx, fileName, null, false), scope);
                return ctx.Finish(new PageResult { Body = AddLiveRuntime(html.TrimStart()) });
            }
            catch (PageResponseSignal signal)
            {
                return ctx.Finish(signal.Result);
            }
        }

        /// <summary>Live blocks and passkey buttons share one delegated browser runtime.</summary>
        private static string AddLiveRuntime(string html)
        {
            if (!html.Contains("data-ks-live=\"", StringComparison.Ordinal) && !html.Contains("data-ks-passkey=\"", StringComparison.Ordinal)
                && !html.Contains("data-ks-autosave=\"", StringComparison.Ordinal) &&
                !html.Contains(" live-navigate", StringComparison.OrdinalIgnoreCase)) return html;
            const string tag = "<script src=\"/_ks/live.js\" defer></script>";
            int body = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            return body >= 0 ? html.Insert(body, tag + "\n") : html + "\n" + tag;
        }

        private static Scope NewScope(PageContext ctx, Dictionary<string, object> parameters)
        {
            var globals = new Scope();
            var request = ctx.Request;
            if (parameters != null) request["params"] = parameters.ToDictionary(kv => kv.Key, kv => kv.Value);
            globals.Declare("request", request);
            return globals.Child();
        }

        private static string RenderFileInScope(PageContext ctx, string relativePath, Scope scope, string slot,
            IReadOnlyDictionary<string, object> inputs = null, string companion = null, Action<object> loaded = null,
            ComponentCall component = null)
        {
            if (++ctx.IncludeDepth > 32) throw new PageException($"Layouts, components or includes are nested more than 32 deep (at {relativePath}). Does one include itself?");
            try
            {
                string text = ctx.ReadSiteFile(relativePath, "page");
                string name = relativePath.Replace('\\', '/').TrimStart('/');
                if (name.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                    return RenderMarkdownSource(text, name, ctx, scope, slot, inputs, companion, loaded, component);
                return RenderSource(text, 1, NewState(ctx, name, slot, false, inputs, companion, loaded), scope, component);
            }
            finally
            {
                ctx.IncludeDepth--;
            }
        }

        private static string RenderMarkdownSource(string text, string name, PageContext ctx, Scope scope, string slot,
            IReadOnlyDictionary<string, object> inputs = null, string companion = null, Action<object> loaded = null,
            ComponentCall component = null)
        {
            var (meta, body, bodyLine) = PageMarkdown.SplitFrontMatter(text);
            var pageScope = scope.Child();
            foreach (var kv in meta) pageScope.Declare(kv.Key, kv.Value);
            pageScope.Declare("page", meta);

            string markdown = RenderSource(body, bodyLine, NewState(ctx, name, slot, true, inputs, companion, loaded), pageScope, component);
            string html = PageMarkdown.ToHtml(markdown);

            if (meta.TryGetValue("layout", out var layout) && layout != null)
            {
                var layoutInputs = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var entry in meta) layoutInputs[TemplateContract.VariableName(entry.Key)] = entry.Value;
                return RenderFileInScope(ctx, Values.ToStr(layout), pageScope, html, layoutInputs);
            }
            return html;
        }

        private static RenderState NewState(PageContext ctx, string file, string slot, bool markdown,
            IReadOnlyDictionary<string, object> inputs = null, string companion = null, Action<object> loaded = null)
        {
            string full;
            try { full = ctx.ResolveSitePath(file); }
            catch (PageException) { full = Path.Combine(ctx.SiteRoot, file); }
            return new RenderState
            {
                Ctx = ctx, File = file, Slot = slot, Markdown = markdown, Module = ctx.Runtime.ModuleFor(file, full),
                Inputs = inputs, Companion = companion, Loaded = loaded,
            };
        }

        private static string RenderSource(string text, int firstLine, RenderState state, Scope scope, ComponentCall component = null,
            IReadOnlySet<string> classFields = null, string css = null)
        {
            List<PageNode> nodes;
            try
            {
                nodes = PageTemplate.Parse(text, firstLine, state.Markdown);
            }
            catch (PageException ex)
            {
                ex.Location ??= state.File;
                throw;
            }
            CheckInputs(nodes, scope, state);
            if (state.Companion != null || state.Loaded != null)
            {
                var props = new Dictionary<string, object>(state.Inputs ?? new Dictionary<string, object>(), StringComparer.Ordinal);
                var exports = scope.Child();
                if (state.Companion != null) state.Ctx.Runtime.ImportCompanion(state.Module, state.Companion, exports);
                object data = exports.HasOwn("load") && exports.TryGet("load", out object hook) && hook is ICallable load
                    ? state.Ctx.Runtime.Call(load, props, exports, state.Module)
                    : null;
                scope = exports.Child();
                scope.Declare("props", props);
                scope.Declare("data", data);
                state.Loaded?.Invoke(data);
            }

            // <import> elements at the top of the file run first, so everything in the file can use them.
            state.Imports = new HashSet<PageElement>(ReferenceEqualityComparer.Instance);
            foreach (var import in nodes.OfType<PageElement>().Where(e => e.Name == "import"))
            {
                state.Imports.Add(import);
                try
                {
                    state.Ctx.Runtime.Import(state.Module, import, scope, state.Ctx, state.File);
                }
                catch (PageException ex)
                {
                    ex.Location ??= $"{state.File}:{import.Line}";
                    throw;
                }
            }

            var sb = new StringBuilder();
            var explicitRoot = nodes.OfType<PageElement>().FirstOrDefault();
            PageText style = string.IsNullOrWhiteSpace(css) ? null : new PageText { Raw = true, Text = "<style>" + css + "</style>" };
            if (component != null && classFields?.Count > 0 && explicitRoot?.Name == "live" &&
                nodes.All(n => n == explicitRoot || n is PageText t && string.IsNullOrWhiteSpace(t.Text)))
            {
                if (style != null) explicitRoot.Children.Insert(0, style);
                RenderLive(explicitRoot, scope, sb, state, component.LiveId ?? (explicitRoot.HasAttr("id") ? null : ComponentLiveId(component, state.Ctx)), classFields);
            }
            else if (component != null && (component.LiveId != null || UsesLiveFeatures(nodes, state.Ctx)))
            {
                var live = new PageElement { Name = "live", Line = firstLine };
                if (style != null) live.Children.Add(style);
                live.Children.AddRange(nodes);
                RenderLive(live, scope, sb, state, ComponentLiveId(component, state.Ctx), classFields);
            }
            else
            {
                if (style != null) sb.Append(style.Text);
                RenderNodes(nodes, scope, sb, state);
            }
            return sb.ToString();
        }

        private static bool UsesLiveFeatures(IEnumerable<PageNode> nodes, PageContext ctx) =>
            nodes.OfType<PageElement>().Any(el => el.Name != "live" &&
                (el.Name == "state" ||
                 (!PageTemplate.ControlElements.Contains(el.Name) &&
                  el.Attributes.Any(attr => TemplateContract.NeedsLiveOwner(attr.Name)) &&
                  (!PageElementNames.CanBeComponent(el.Name) || ctx.ComponentFile(el.Name) == null)) ||
                 UsesLiveFeatures(el.Children, ctx)));

        private static string ComponentLiveId(ComponentCall component, PageContext ctx)
        {
            if (component.LiveId != null) return component.LiveId;

            var site = (component.File, component.Line, component.Offset, component.Tag);
            int occurrence = ctx.LiveComponentOccurrences.GetValueOrDefault(site) + 1;
            ctx.LiveComponentOccurrences[site] = occurrence;
            string identity = FormattableString.Invariant(
                $"{string.Join("\0", ctx.LiveParents)}\0{component.File}\0{component.Line}\0{component.Offset}\0{component.Tag}\0{occurrence}");
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
            return "component-" + Convert.ToHexString(hash.AsSpan(0, 12)).ToLowerInvariant();
        }

        private static void CheckInputs(List<PageNode> nodes, Scope scope, RenderState state)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prop in nodes.OfType<PageElement>().Where(e => e.Name == "prop"))
            {
                string name = prop.Attr("name");
                string where = $"{state.File}:{prop.Line}";
                if (!TemplateContract.IsPropName(name))
                    throw new PageException("Write a prop name such as title or page-title.") { Location = where };
                string key = TemplateContract.VariableName(name);
                if (!names.Add(key))
                    throw new PageException($"The prop '{name}' is declared more than once.") { Location = where };
                object value = null;
                bool supplied = state.Inputs?.TryGetValue(key, out value) == true;
                if (TemplateContract.IsRequired(prop.HasAttr("required"), prop.Attr("required")) && (!supplied || value == null))
                    throw new PageException($"Pass the required '{name}' prop to {state.File}.") { Location = where };
                scope.Declare(key, value);
            }
        }

        private static void RenderNodes(List<PageNode> nodes, Scope scope, StringBuilder sb, RenderState state)
        {
            // State of the current if / elif / else (or for / else) chain: null when there is no chain.
            bool? chainMatched = null;

            foreach (var node in nodes)
            {
                try
                {
                    if (node is PageText text)
                    {
                        string t = text.Text;
                        if (state.SwallowNewline)
                        {
                            state.SwallowNewline = false;
                            int nl = t.IndexOf('\n');
                            if (nl >= 0 && t.Substring(0, nl).Trim().Length == 0) t = t.Substring(nl + 1);
                        }
                        if (text.Raw) sb.Append(t);
                        else
                        {
                            sb.Append(Interpolate(t, scope, state, state.Markdown ? EscapeMode.Markdown : EscapeMode.Html));
                            if (text.Text.Trim().Length > 0) chainMatched = null;
                        }
                        continue;
                    }

                    var el = (PageElement)node;
                    switch (el.Name)
                    {
                        case "if":
                        {
                            bool ok = Test(el, scope, state);
                            if (ok) RenderNodes(el.Children, scope.Child(), sb, state);
                            chainMatched = ok;
                            continue;
                        }
                        case "elif":
                        {
                            if (chainMatched == null) throw new PageException("<elif> must come right after an <if> or <elif>.");
                            if (chainMatched == false && Test(el, scope, state))
                            {
                                RenderNodes(el.Children, scope.Child(), sb, state);
                                chainMatched = true;
                            }
                            continue;
                        }
                        case "else":
                        {
                            if (chainMatched == null) throw new PageException("<else> must come right after an <if>, <elif> or <for>.");
                            if (chainMatched == false) RenderNodes(el.Children, scope.Child(), sb, state);
                            chainMatched = null;
                            continue;
                        }
                        case "for":
                            chainMatched = RenderFor(el, scope, sb, state);
                            continue;
                    }

                    chainMatched = null;
                    RenderElement(el, scope, sb, state);
                }
                catch (PageException ex)
                {
                    ex.Location ??= $"{state.File}:{node.Line}";
                    throw;
                }
                catch (KScriptException ex)
                {
                    throw new PageException(ex.Message, ex) { Location = $"{state.File}:{node.Line}" };
                }
            }
        }

        private static bool Test(PageElement el, Scope scope, RenderState state)
        {
            string test = el.Attr("test") ?? throw new PageException($"<{el.Name}> needs a condition, e.g. <{el.Name} $count gt 0>.");
            return Values.Truthy(Eval(test, scope, state));
        }

        private static object Eval(string expr, Scope scope, RenderState state) => state.Ctx.Runtime.Evaluate(expr, scope, state.Module);

        private static void RenderElement(PageElement el, Scope scope, StringBuilder sb, RenderState state)
        {
            switch (el.Name)
            {
                case "let":
                case "set":
                    Assign(el, scope, state, declare: el.Name == "let");
                    return;

                case "do":
                    state.Ctx.Runtime.Execute(InnerText(el), scope, state.Module, declare: false);
                    return;

                case "while":
                {
                    int guard = 0;
                    while (Test(el, scope, state))
                    {
                        if (++guard > 100_000) throw new PageException("<while> ran more than 100,000 times. Is the test ever false?");
                        RenderNodes(el.Children, scope.Child(), sb, state);
                    }
                    return;
                }

                case "form" when el.HasAttr("model-update"):
                    RenderModelForm(el, scope, sb, state);
                    return;

                case "match":
                    RenderMatch(el, scope, sb, state);
                    return;

                case "case":
                case "default":
                    throw new PageException($"<{el.Name}> must be inside <match>.");

                case "import":
                    if (state.Imports != null && state.Imports.Contains(el)) return;
                    throw new PageException("<import> must be at the top level of the page, not inside another element.");

                case "live":
                    RenderLive(el, scope, sb, state);
                    return;

                case "state":
                    // Handled by the enclosing <live>.
                    if (state.LiveScope == null) throw new PageException("<state> must be inside a <live> block.");
                    return;

                case "placeholder":
                    throw new PageException("<placeholder> belongs directly inside a lazy or deferred <live> block.");

                case "layout":
                {
                    string src = el.Attr("path") ?? throw new PageException(el.HasAttr("src") ? "<layout src> was renamed: write <layout path=\"_layout.html\">." : "<layout> needs a path attribute, e.g. <layout path=\"_layout.html\">.");
                    var inner = scope.Child();
                    var body = new StringBuilder();
                    RenderNodes(el.Children, inner, body, state);
                    var layoutScope = scope.Child();
                    var inputs = BindTemplateInputs(el, scope, layoutScope, state);
                    AppendIndented(sb, RenderFileInScope(state.Ctx, Interpolate(src, scope, state, EscapeMode.None), layoutScope, body.ToString(), inputs), state);
                    return;
                }

                case "prop":
                    return;

                case "slot":
                    if (state.Slot != null) AppendIndented(sb, state.Slot, state);
                    else RenderNodes(el.Children, scope.Child(), sb, state);
                    return;

                case "include":
                {
                    string src = el.Attr("path") ?? throw new PageException(el.HasAttr("src") ? "<include src> was renamed: write <include path=\"...\" />." : "<include> needs a path attribute.");
                    var incScope = scope.Child();
                    var inputs = BindTemplateInputs(el, scope, incScope, state);
                    AppendIndented(sb, RenderFileInScope(state.Ctx, Interpolate(src, scope, state, EscapeMode.None), incScope, null, inputs), state);
                    return;
                }

                case "markdown":
                {
                    var md = new StringBuilder();
                    RenderNodes(el.Children, scope.Child(), md, state.With(markdown: true));
                    sb.Append(PageMarkdown.ToHtml(PageMarkdown.Dedent(md.ToString())));
                    return;
                }

                case "respond":
                {
                    var result = new PageResult();
                    if (el.Attr("status") is string status) result.Status = (int)Values.ToNumber(Eval(status, scope, state), "<respond status>");
                    if (el.Attr("redirect") is string redirect)
                    {
                        if (el.Attr("status") == null) result.Status = 302;
                        result.Body = string.Empty;
                        result.Headers["Location"] = Interpolate(redirect, scope, state, EscapeMode.None);
                    }
                    else if (el.Attr("json") is string json)
                    {
                        result.ContentType = "application/json; charset=utf-8";
                        result.Body = Values.ToJson(Eval(json, scope, state), indented: true);
                    }
                    else
                    {
                        var body = new StringBuilder();
                        RenderNodes(el.Children, scope.Child(), body, state);
                        result.Body = body.ToString().Trim();
                        if (el.Attr("type") is string type) result.ContentType = Interpolate(type, scope, state, EscapeMode.None);
                    }
                    foreach (var a in el.Attributes.Where(a => a.Name.StartsWith("header-", StringComparison.Ordinal)))
                        result.Headers[a.Name.Substring(7)] = Interpolate(a.Value ?? string.Empty, scope, state, EscapeMode.None);
                    throw new PageResponseSignal(result);
                }
            }

            // One way to end a request from a page: <respond>. The old element says so instead of becoming HTML.
            if (el.Name == "redirect" && el.Attr("to") is string oldTo)
                throw new PageException($"<redirect> was removed. Use <respond redirect=\"{oldTo}\" />.");

            if (PageElementNames.CanBeComponent(el.Name) && TryComponent(el, scope, sb, state)) return;

            RenderHtmlElement(el, scope, sb, state);
        }

        /// <summary>
        /// Writes slot content at the slot's indentation, so layouts and components produce tidy HTML.
        /// Content with &lt;pre&gt; or &lt;textarea&gt; is left exactly as it is, since whitespace matters there.
        /// </summary>
        private static void AppendIndented(StringBuilder sb, string content, RenderState state)
        {
            int lineStart = 0;
            for (int i = sb.Length - 1; i >= 0; i--) { if (sb[i] == '\n') { lineStart = i + 1; break; } }
            string indent = sb.ToString(lineStart, sb.Length - lineStart);
            bool ownLine = indent.Trim().Length == 0;

            if (ownLine && content.Trim().Length == 0)
            {
                // An empty slot on its own line leaves no blank line behind.
                sb.Length = lineStart;
                state.SwallowNewline = true;
                return;
            }

            if (!ownLine || content.Contains("<pre", StringComparison.OrdinalIgnoreCase) || content.Contains("<textarea", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append(content.Trim('\n'));
                return;
            }

            string dedented = PageMarkdown.Dedent(content);
            sb.Append(string.Join("\n" + indent, dedented.Split('\n').Select(l => l.TrimEnd())));
        }

        private static Dictionary<string, object> BindTemplateInputs(PageElement element, Scope caller, Scope target, RenderState state)
        {
            var inputs = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (PageAttribute attribute in element.Attributes.Where(a => a.Name != "path"))
            {
                string name = TemplateContract.VariableName(attribute.Name);
                object value = AttributeValue(attribute, caller, state);
                inputs[name] = value;
                target.Declare(name, value);
            }
            return inputs;
        }

        private static bool TryComponent(PageElement el, Scope scope, StringBuilder sb, RenderState state)
        {
            string path = state.Ctx.ComponentFile(el.Name);
            if (path == null) return false;

            var body = new StringBuilder();
            RenderNodes(el.Children, scope.Child(), body, state);

            // Components only see their own attributes (and $request), not the variables of the page using them.
            var root = scope;
            while (root.Parent != null) root = root.Parent;
            var componentScope = root.Child();
            var inputs = new Dictionary<string, object>(StringComparer.Ordinal);
            Action<object> loaded = null;
            string liveId = null;
            foreach (var a in el.Attributes)
            {
                if (a.Name == "live-id")
                {
                    liveId = Values.ToStr(AttributeValue(a, scope, state));
                    continue;
                }
                object value = AttributeValue(a, scope, state);
                if (TemplateContract.IsLoadCallback(a.Name))
                {
                    if (value is not ICallable callback) throw new PageException("onLoad needs a function such as {fn(data) => @note_loaded($data)}.");
                    if (loaded != null) throw new PageException("Supply one onLoad callback per component.");
                    loaded = data => state.Ctx.Runtime.Call(callback, data, scope, state.Module);
                    continue;
                }
                string name = TemplateContract.VariableName(a.Name);
                inputs[name] = value;
                componentScope.Declare(name, value);
            }

            var call = new ComponentCall(state.File, el.Line, el.Offset, el.Name, liveId);
            if (global::KScript.Syntax.Markup.ScriptFiles.IsScript(path))
            {
                if (loaded != null) throw new PageException("onLoad is available on components with companion load functions.");
                state.Ctx.IncludeDepth++;
                try
                {
                    if (state.Ctx.IncludeDepth > 32)
                        throw new PageException($"Components are nested more than 32 deep (at {path}). Does one include itself?");
                    var component = state.Ctx.Runtime.RenderComponent(state.Ctx, path, el.Name, inputs, out var classFields, out string css);
                    var componentState = NewState(state.Ctx, path, body.ToString(), false);
                    componentState.Module = component.Module;
                    componentState.RenderScope = component.Scope;
                    var templateScope = component.Scope.Child();
                    if (!templateScope.TryGet("request", out object request) || request == null)
                        templateScope.Declare("request", state.Ctx.Request);
                    AppendIndented(sb, RenderSource(component.Html, component.FirstLine, componentState, templateScope, call, classFields, css), state);
                }
                finally
                {
                    state.Ctx.IncludeDepth--;
                }
            }
            else
            {
                string companion = TemplateContract.CompanionPath(path);
                if (companion != null && !state.Ctx.SiteFileExists(companion)) companion = null;
                AppendIndented(sb, RenderFileInScope(state.Ctx, path, componentScope, body.ToString(), inputs,
                    companion == null ? null : state.Ctx.ResolveSitePath(companion, "component script"), loaded, call), state);
            }
            return true;
        }

        private static void RenderModelForm(PageElement el, Scope scope, StringBuilder sb, RenderState state)
        {
            state.Ctx.ContainsModelForm = true;
            string action = ModelFormPath.For(el.Attr("model-update"));
            string key = el.Attr("key") ?? throw new PageException("<form model-update> needs the record's key.");
            if (el.HasAttr("action") || el.HasAttr("method"))
                throw new PageException("<form model-update> chooses its POST action from its binding.");

            var form = new PageElement { Name = "form", Line = el.Line };
            form.Attributes.Add(new PageAttribute { Name = "method", Value = "post" });
            form.Attributes.Add(new PageAttribute { Name = "action", Value = action });
            form.Attributes.Add(new PageAttribute { Name = "data-ks-model-form" });
            if (el.HasAttr("autosave"))
            {
                string value = el.Attr("autosave");
                object delay = value == null ? true : TryWholeExpression(value, out string expr, out _) ? Eval(expr, scope, state) : value;
                if (delay is not (null or false))
                {
                    double ms = delay is true ? 500 : Duration.Seconds(delay, "autosave") * 1000;
                    if (!double.IsFinite(ms) || ms < 0 || ms > int.MaxValue)
                        throw new PageException("autosave needs a nonnegative delay within the browser timer range.");
                    form.Attributes.Add(new PageAttribute { Name = "data-ks-autosave", Value = Values.ToStr(Math.Round(ms)) });
                }
            }
            form.Attributes.AddRange(el.Attributes.Where(a => a.Name is not ("key" or "model-update" or "autosave")));
            var request = state.Ctx.Request;
            string back = request.TryGetValue("url", out object url) || request.TryGetValue("path", out url) ? Values.ToStr(url) : "/";
            string Hidden(string name, string value) => $"<input type=\"hidden\" name=\"{name}\" value=\"{Values.HtmlEscape(value)}\">";
            form.Children.Add(new PageText
            {
                Raw = true,
                Text = Hidden("_key", Interpolate(key, scope, state, EscapeMode.None))
                    + Hidden("_token", state.Ctx.Runtime.CsrfToken()) + Hidden("_return", back),
            });
            form.Children.AddRange(el.Children);
            form.Children.Add(new PageText { Raw = true, Text = "<span data-ks-save-status role=\"status\"></span>" });
            RenderHtmlElement(form, scope, sb, state);
        }

        private static bool RenderFor(PageElement el, Scope scope, StringBuilder sb, RenderState state)
        {
            string each = el.Attr("each") ?? throw new PageException("<for> needs each and in attributes, e.g. <for each=\"p\" in=\"$people\">.");
            string inExpr = el.Attr("in") ?? throw new PageException("<for> needs an in attribute, e.g. <for each=\"p\" in=\"$people\">.");
            string indexName = el.Attr("at");
            var names = each.Split(',').Select(n => n.Trim().TrimStart('$')).ToArray();

            object source = Eval(inExpr, scope, state);
            IEnumerable<(object item, object key)> items = source switch
            {
                null => Enumerable.Empty<(object, object)>(),
                List<object> list => list.Select(x => (x, (object)null)),
                Dictionary<string, object> map => map.Select(kv => (names.Length > 1 ? kv.Value : new Dictionary<string, object> { ["key"] = kv.Key, ["value"] = kv.Value }, (object)kv.Key)),
                double n => Enumerable.Range(0, Math.Max(0, (int)n)).Select(x => ((object)(double)x, (object)null)),
                string s => s.Select(ch => ((object)ch.ToString(), (object)null)),
                _ => throw new PageException($"<for> can't loop over {Values.Describe(source)}."),
            };

            int index = 0;
            foreach (var (item, key) in items)
            {
                var iter = scope.Child();
                if (names.Length > 1 && key != null)
                {
                    iter.Declare(names[0], key);
                    iter.Declare(names[1], item);
                }
                else
                {
                    iter.Declare(names[0], item);
                }
                if (indexName != null) iter.Declare(indexName.TrimStart('$'), (double)index);
                iter.Declare("loop", new Dictionary<string, object> { ["index"] = (double)index, ["first"] = index == 0 });
                RenderNodes(el.Children, iter, sb, state);
                index++;
            }
            return index > 0;
        }

        private static void RenderMatch(PageElement el, Scope scope, StringBuilder sb, RenderState state)
        {
            string valueExpr = el.Attr("value") ?? throw new PageException("<match> needs a value attribute.");
            object value = Eval(valueExpr, scope, state);
            var matchScope = scope.Child();
            matchScope.Declare("it", value);

            foreach (var c in el.Children.OfType<PageElement>())
            {
                bool hit;
                if (c.Name == "default") hit = true;
                else if (c.Name == "case")
                {
                    string isExpr = c.Attr("is"), when = c.Attr("when");
                    if (isExpr == null && when == null) throw new PageException("<case> needs an is or when attribute.");
                    hit = (isExpr == null || state.Ctx.Runtime.EvaluateList(isExpr, matchScope, state.Module).Any(o => Values.LooseEquals(o, value)))
                        && (when == null || Values.Truthy(Eval(when, matchScope, state)));
                }
                else throw new PageException($"Only <case> and <default> can go inside <match>, not <{c.Name}>.");

                if (hit)
                {
                    RenderNodes(c.Children, matchScope.Child(), sb, state);
                    return;
                }
            }
        }

        private static string InnerText(PageElement el) =>
            string.Concat(el.Children.Select(c => c is PageText t ? t.Text : throw new PageException($"<{el.Name}> can only contain text, not <{((PageElement)c).Name}>.")));

        private static void Assign(PageElement el, Scope scope, RenderState state, bool declare)
        {
            string name = el.Attr("name");
            if (name == null)
            {
                string statements = InnerText(el);
                if (statements.Trim().Length == 0) throw new PageException($"<{el.Name}> needs a name and value, e.g. <{el.Name} name=\"count\" value=\"0\" />, or a statement like <{el.Name}>count = 0</{el.Name}>.");
                state.Ctx.Runtime.Execute(statements, scope, state.Module, declare);
                return;
            }

            name = name.TrimStart('$');
            string expr = el.Attr("value");
            if (expr == null)
            {
                string inner = InnerText(el);
                expr = inner.Trim().Length > 0 ? inner : null;
            }
            object value = expr == null ? null : Eval(expr, scope, state);

            string op = el.Attr("op");
            if (op != null && op != "=")
            {
                if (!scope.TryGet(name, out var current)) throw new PageException($"${name} is not defined, so op=\"{op}\" can't update it.");
                value = state.Ctx.Runtime.Combine(current, op, value, state.Module);
            }

            if (declare) scope.Declare(name, value);
            else scope.Assign(name, value);
        }

        internal enum EscapeMode { Html, Markdown, None }

        /// <summary>Replaces <c>{ expr }</c> in text. <c>{{</c> and <c>}}</c> are literal braces; <c>{! expr }</c> is not escaped.</summary>
        private static string Interpolate(string text, Scope scope, RenderState state, EscapeMode mode)
        {
            if (text.IndexOf('{') < 0 && text.IndexOf('}') < 0) return text;
            Func<string, string> escape = mode switch
            {
                EscapeMode.Html => Values.HtmlEscape,
                EscapeMode.Markdown => PageMarkdown.Escape,
                _ => null,
            };
            return state.Ctx.Runtime.Interpolate(text, scope, state.Module, escape);
        }

        /// <summary>Finds the '}' that closes a '{' opened just before <paramref name="from"/>, skipping strings and nested braces.</summary>
        private static int FindClose(string text, int from)
        {
            int depth = 0;
            char quote = '\0';
            for (int i = from; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    if (Quotes.IsEscape(text, i, text.Length, quote)) i++;
                    else if (c == quote) quote = '\0';
                    continue;
                }
                if (c == '\'' || c == '"') quote = c;
                else if (c == '{') depth++;
                else if (c == '}')
                {
                    if (depth == 0) return i;
                    depth--;
                }
            }
            return -1;
        }
    }
}

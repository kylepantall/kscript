using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using KScript.Output;

namespace KScript.Pages
{
    /// <summary>What a URL maps to in a site folder.</summary>
    public sealed class PageRoute
    {
        public enum RouteKind { Page, Static, NotFound, Stylesheet }

        public RouteKind Kind { get; init; }

        /// <summary>The file, relative to the site folder, with forward slashes.</summary>
        public string File { get; init; }

        public string Path
        {
            get
            {
                if (File == null) return null;
                string stem = File[..^System.IO.Path.GetExtension(File).Length];
                if (stem == "index") return "/";
                if (stem.EndsWith("/index", StringComparison.Ordinal)) stem = stem[..^6];
                return "/" + string.Join("/", stem.Split('/').Select(part =>
                    part.Length > 2 && part[0] == '[' && part[^1] == ']' ? "{" + part[1..^1] + "}" : Uri.EscapeDataString(part)));
            }
        }

        /// <summary>The locale from a /fr/... path prefix, when the site has translations for it.</summary>
        public string Locale { get; init; }

        /// <summary>For a static file from the public folder (serve.public): that folder. Null means the site folder.</summary>
        public string Folder { get; init; }

        /// <summary>Values captured by [name] segments, e.g. people/[id].html.</summary>
        public Dictionary<string, object> Params { get; init; } = new Dictionary<string, object>();
    }

    /// <summary>
    /// File-based routing for a site folder: <c>/people</c> is people.html, people.md or people/index.html;
    /// <c>/people/42</c> can match people/[id].html. Files and folders starting with _ or . are never served,
    /// and KScript sources (.kscript, .ks.xml and any other .xml) and kscript.json are never sent as text.
    /// </summary>
    public sealed class PageSite
    {
        private static readonly string[] PageExtensions = { ".html", ".htm", ".md" };
        private static readonly string[] HiddenExtensions = { ".xml", ".kscript" };

        public PageSite(string root)
        {
            Root = Path.GetFullPath(root);
            if (!Directory.Exists(Root)) throw new DirectoryNotFoundException($"Site folder not found: {root}");
        }

        public string Root { get; }
        public KScript.Runtime.ConfigValue StartupConfig { get; set; }

        /// <summary>
        /// serve.public: a folder whose files are served from the site's root, as they are (/brand/logo.png is
        /// public/brand/logo.png). A file in the site folder wins, and nothing in it is ever run as a page.
        /// </summary>
        public string PublicRoot { get; set; }

        /// <summary>The most bytes of files one request may upload (http.upload_limit in kscript.json; 8 MiB by default).</summary>
        public long UploadLimit { get; set; } = PageServer.DefaultUploadLimit;

        /// <summary>The most bytes a request's body may be when it carries no files (http.body_limit).</summary>
        public long BodyLimit { get; set; } = PageServer.DefaultBodyLimit;

        /// <summary>How long one request may run before it is stopped with a 503 (http.timeout); null for no limit.</summary>
        public TimeSpan? RequestTimeout { get; set; } = KScript.Projects.HttpSettings.DefaultTimeout;

        /// <summary>Which addresses code answering a request may call (http.outbound): private ones only when allowed.</summary>
        public KScript.Runtime.OutboundPolicy Outbound { get; set; } = new KScript.Runtime.OutboundPolicy();

        /// <summary>Headers sent with every response that doesn't set them itself (http.headers).</summary>
        public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The headers every response carries unless the response or http.headers sets its own (an empty value in
        /// http.headers sends none): browsers don't guess a file's type, other sites get only this site's origin as
        /// the referrer, and other sites can't show this one in a frame.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> DefaultHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["X-Content-Type-Options"] = "nosniff",
            ["Referrer-Policy"] = "strict-origin-when-cross-origin",
            ["X-Frame-Options"] = "SAMEORIGIN",
        };

        /// <summary>The headers to send with a response: its own, then http.headers, then <see cref="DefaultHeaders"/>.</summary>
        internal Dictionary<string, string> HeadersFor(PageResult result)
        {
            var headers = new Dictionary<string, string>(result.Headers, StringComparer.OrdinalIgnoreCase);
            foreach (var h in Headers) headers.TryAdd(h.Key, h.Value);
            // A Content-Security-Policy that says who may frame the site is the newer way to say it, and wins.
            bool framing = headers.TryGetValue("Content-Security-Policy", out string policy) && policy != null &&
                policy.Contains("frame-ancestors", StringComparison.OrdinalIgnoreCase);
            foreach (var h in DefaultHeaders)
                if (!(framing && h.Key == "X-Frame-Options")) headers.TryAdd(h.Key, h.Value);
            foreach (string unset in headers.Where(h => string.IsNullOrEmpty(h.Value)).Select(h => h.Key).ToList()) headers.Remove(unset);
            return headers;
        }

        /// <summary>The page for addresses the site has nothing at.</summary>
        public const string NotFoundFile = "_404.html";

        /// <summary>
        /// True in the production environment: an error is answered with a plain 500 page, and its message, file and
        /// line go to the server log only.
        /// </summary>
        public bool HideErrorDetails { get; set; }

        /// <summary>The folder of translation files that /fr/... prefixes are checked against.</summary>
        public string LocalesFolder { get; set; } = "locales";

        private bool IsLocalePrefix(string segment)
        {
            if (segment.Length < 2 || segment.Length > 12 || !segment.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_')) return false;
            if (File.Exists(Path.Combine(Root, segment)) || Directory.Exists(Path.Combine(Root, segment))) return false;
            string folder = Path.Combine(Root, LocalesFolder);
            return Directory.Exists(Path.Combine(folder, segment)) || new[] { ".json", ".yaml", ".yml" }.Any(e => File.Exists(Path.Combine(folder, segment + e)));
        }

        /// <summary>kscript.staging.json, config.json, config.staging.json, and any .yaml, .yml or .env file: never served.</summary>
        internal static bool IsConfigFile(string name)
        {
            string ext = Path.GetExtension(name).ToLowerInvariant();
            if (ext == ".yaml" || ext == ".yml" || ext == ".env") return true;
            return ext == ".json" && (name.StartsWith("config.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("kscript.", StringComparison.OrdinalIgnoreCase));
        }

        private static readonly string[] ProjectFileNames = { "Dockerfile", "Makefile", "package.json", "package-lock.json" };
        private static readonly string[] ProjectFileExtensions = { ".sqlite", ".sqlite3", ".db", ".log" };

        /// <summary>
        /// Dockerfile (and Dockerfile.dev), Makefile, package.json, package-lock.json, and any database (.sqlite,
        /// .sqlite3, .db, with their -wal, -shm and -journal files) or .log file: never served from the site folder.
        /// A file meant to be downloaded goes in the public folder (serve.public), which is served as it is.
        /// </summary>
        internal static bool IsProjectFile(string name)
        {
            if (ProjectFileNames.Contains(name, StringComparer.OrdinalIgnoreCase) || name.StartsWith("Dockerfile.", StringComparison.OrdinalIgnoreCase)) return true;
            foreach (string suffix in new[] { "-wal", "-shm", "-journal" })
                if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) name = name[..^suffix.Length];
            return ProjectFileExtensions.Contains(Path.GetExtension(name).ToLowerInvariant());
        }

        /// <summary>
        /// Site-relative folders that are never served, such as the views folder of KScript.Http (views are only
        /// rendered by controllers, with their data).
        /// </summary>
        public HashSet<string> HiddenFolders { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Site-relative private files, including the project's default database.</summary>
        public HashSet<string> HiddenFiles { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether KScript.Http handles this URL itself, including its middleware.</summary>
        public Func<string, bool> IsRoutedPath { get; set; }

        /// <summary>Renders file pages in the host's request and session context.</summary>
        public Func<PageRoute, Dictionary<string, object>, PageResult> RenderPage { get; set; }

        public PageRoute Resolve(string urlPath) => Resolve(urlPath, IsRoutedPath);

        public PageRoute Resolve(string urlPath, Func<string, bool> isRoutedPath) => Contained(Resolve(urlPath, isRoutedPath, localePrefix: true));

        /// <summary>
        /// The route, or not found when its file is a link (or inside a linked folder) that leads out of the site's
        /// folder, or to a part of the site that isn't served (_private, kscript.json, the database).
        /// </summary>
        private PageRoute Contained(PageRoute route)
        {
            if (route.File == null || route.Kind == PageRoute.RouteKind.NotFound) return route;
            string folder = route.Folder ?? Root;
            string real = KScript.Runtime.RealPaths.RelativeInside(Path.Combine(folder, route.File), folder);
            if (real == null) return NotFound();
            if (route.Folder == null && real != route.File.Replace('\\', '/'))
            {
                List<string> segments = real.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
                if (IsHidden(segments, real) || IsProjectFile(segments[^1]) || HiddenExtensions.Contains(Path.GetExtension(real).ToLowerInvariant()))
                    return NotFound();
            }
            return route;
        }

        /// <summary>
        /// False for a path with a backslash or an empty part (<c>/\\host</c>, <c>//host/page</c>). Browsers read both
        /// as the start of another site's address, so such a path never names a page or a route: a link or redirect
        /// built from <c>$request.path</c> can't be made to leave the site.
        /// </summary>
        public static bool IsPlainPath(string path) =>
            path != null && path.IndexOf('\\') < 0 && !path.Contains("//", StringComparison.Ordinal);

        private PageRoute Resolve(string urlPath, Func<string, bool> isRoutedPath, bool localePrefix)
        {
            string path = Uri.UnescapeDataString((urlPath ?? "/").Split('?')[0]);
            if (!IsPlainPath(path)) return NotFound();
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();

            string relative = string.Join("/", segments);
            if (IsHidden(segments, relative)) return NotFound();

            // /fr/about is the about page in French when locales/fr.json (or .yaml, or a locales/fr folder) exists.
            // Only the first part of the path is a locale: /fr/fr/about is not another address of the page.
            if (localePrefix && segments.Count > 0 && IsLocalePrefix(segments[0]))
            {
                PageRoute inner = Resolve("/" + string.Join("/", segments.Skip(1)), isRoutedPath, localePrefix: false);
                return new PageRoute { Kind = inner.Kind, File = inner.File, Params = inner.Params, Folder = inner.Folder, Locale = segments[0] };
            }

            // Stylesheets written in KScript are served compiled (theme.css from theme.ks.css), never as written.
            if (segments.Count > 0 && KScript.Style.Stylesheets.IsStylesheet(segments[^1]))
                return NotFound();
            if (segments.Count > 0 && segments[^1].EndsWith(".css", StringComparison.OrdinalIgnoreCase))
            {
                string rel = string.Join("/", segments);
                string source = rel.Substring(0, rel.Length - 4) + ".ks.css";
                if (!File.Exists(Path.Combine(Root, rel)) && File.Exists(Path.Combine(Root, source)))
                    return new PageRoute { Kind = PageRoute.RouteKind.Stylesheet, File = source };
            }

            // Exact file
            if (segments.Count > 0)
            {
                string rel = string.Join("/", segments);
                string full = Path.Combine(Root, rel);
                // What a project is built and run with, and its databases and logs, are not part of the site.
                if (File.Exists(full) && !IsProjectFile(segments[^1]))
                {
                    string ext = Path.GetExtension(full).ToLowerInvariant();
                    if (HiddenExtensions.Contains(ext)) return NotFound();
                    return CheckPageRoute(new PageRoute { Kind = PageExtensions.Contains(ext) ? PageRoute.RouteKind.Page : PageRoute.RouteKind.Static, File = rel }, relative, isRoutedPath);
                }
                if (PublicFile(rel) is PageRoute file && (isRoutedPath == null || !isRoutedPath("/" + rel))) return file;
            }

            return CheckPageRoute(MatchPage(Root, segments, 0, new Dictionary<string, object>()) ?? NotFound(), relative, isRoutedPath);
        }

        /// <summary>A file in the public folder, served as it is, or null.</summary>
        private PageRoute PublicFile(string rel)
        {
            if (PublicRoot == null) return null;
            string full = Path.GetFullPath(Path.Combine(PublicRoot, rel));
            if (!full.StartsWith(Path.GetFullPath(PublicRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return null;
            return File.Exists(full) ? new PageRoute { Kind = PageRoute.RouteKind.Static, File = rel, Folder = PublicRoot } : null;
        }

        private bool IsHidden(IReadOnlyList<string> segments, string relative)
        {
            if (segments.Any(s => s == ".." || s.StartsWith("_", StringComparison.Ordinal) || s.StartsWith(".", StringComparison.Ordinal)))
                return true;
            if (HiddenFiles.Contains(relative) || HiddenFolders.Any(folder => folder == "." ||
                    relative.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
                    relative.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)))
                return true;
            // The project's settings file is not part of the site.
            if (segments.Count > 0 && string.Equals(segments[^1], Projects.ProjectConfig.FileName, StringComparison.OrdinalIgnoreCase))
                return true;
            // Nor are the settings $config reads (kscript.staging.json, config.json), which may hold secrets.
            if (segments.Count > 0 && IsConfigFile(segments[^1]))
                return true;
            // Nor are the packages a project's tools install.
            if (segments.Any(s => s.Equals("node_modules", StringComparison.OrdinalIgnoreCase)))
                return true;
            // Nor are the project's own notes (README.md) and the notes for coding agents (AGENTS.md, CLAUDE.md), with or without .md.
            if (segments.Count == 1 && new[] { "AGENTS", "AGENTS.md", "CLAUDE", "CLAUDE.md", "README", "README.md" }.Contains(segments[0], StringComparer.OrdinalIgnoreCase))
                return true;

            return false;
        }

        /// <summary>Canonical file-backed page patterns, with aliases collapsed and private files excluded.</summary>
        public IEnumerable<(string Path, string File, string[] Parameters)> Pages(Func<string, bool> isRoutedPath)
        {
            var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            var seen = new HashSet<string>(StringComparer.Ordinal);
            return Walk(Root, Array.Empty<string>());

            IEnumerable<(string Path, string File, string[] Parameters)> Walk(string directory, string[] parents)
            {
                foreach (string file in Directory.EnumerateFiles(directory, "*", options)
                    .Where(file => PageExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
                    .OrderBy(file => Path.GetFileNameWithoutExtension(file).Equals("index", StringComparison.OrdinalIgnoreCase))
                    .ThenBy(file => IsParam(Path.GetFileNameWithoutExtension(file), out _) ? -1 : Array.IndexOf(PageExtensions, Path.GetExtension(file).ToLowerInvariant()))
                    .ThenBy(file => file, StringComparer.Ordinal))
                {
                    string filename = Path.GetFileName(file);
                    string[] parts = parents.Append(filename).ToArray();
                    string relative = string.Join("/", parts);
                    if (IsHidden(parts, relative)) continue;
                    string stem = Path.GetFileNameWithoutExtension(file);
                    parts = stem.Equals("index", StringComparison.OrdinalIgnoreCase) ? parents : parents.Append(stem).ToArray();
                    var names = new List<string>();
                    string[] pattern = parts.Select(part =>
                    {
                        if (!IsParam(part, out string name)) return Uri.EscapeDataString(part);
                        names.Add(name);
                        return "{" + name + "}";
                    }).ToArray();
                    string path = "/" + string.Join("/", pattern);
                    if (names.Count == 0 && (Resolve(path, isRoutedPath) is not { Kind: PageRoute.RouteKind.Page } match || match.File != relative)) continue;
                    string shape = "/" + string.Join("/", parts.Select(part => IsParam(part, out _) ? "{}" : Uri.EscapeDataString(part)));
                    if (seen.Add(shape)) yield return (path, relative, names.ToArray());
                }
                foreach (string child in Directory.EnumerateDirectories(directory, "*", options).OrderBy(dir => dir, StringComparer.Ordinal))
                {
                    string[] parts = parents.Append(Path.GetFileName(child)).ToArray();
                    if (IsHidden(parts, string.Join("/", parts))) continue;
                    foreach (var page in Walk(child, parts)) yield return page;
                }
            }
        }

        private static PageRoute CheckPageRoute(PageRoute page, string relative, Func<string, bool> isRoutedPath)
        {
            if (page.Kind != PageRoute.RouteKind.Page || isRoutedPath == null) return page;
            // A physical page has several URLs. A protected controller owns the page at all of them,
            // including when the legacy /_ks/live endpoint resolves a posted page name.
            string file = "/" + page.File;
            foreach (var (name, value) in page.Params) file = file.Replace("[" + name + "]", value.ToString(), StringComparison.Ordinal);
            string stem = file[..^Path.GetExtension(file).Length];
            string pretty = stem.EndsWith("/index", StringComparison.OrdinalIgnoreCase) ? stem[..^6] : stem;
            var aliases = new[] { "/" + relative, file, stem, pretty.Length == 0 ? "/" : pretty };
            return aliases.Distinct(StringComparer.Ordinal).Any(isRoutedPath) ? NotFound() : page;
        }

        private static PageRoute NotFound() => new PageRoute { Kind = PageRoute.RouteKind.NotFound };

        private PageRoute MatchPage(string dir, List<string> segments, int index, Dictionary<string, object> captured)
        {
            if (index == segments.Count)
            {
                foreach (var ext in PageExtensions)
                {
                    string index_ = Path.Combine(dir, "index" + ext);
                    if (File.Exists(index_)) return Page(index_, captured);
                }
                return null;
            }

            string seg = segments[index];
            bool last = index == segments.Count - 1;

            if (last)
            {
                foreach (var ext in PageExtensions)
                {
                    string file = Path.Combine(dir, seg + ext);
                    if (File.Exists(file)) return Page(file, captured);
                }
            }

            string sub = Path.Combine(dir, seg);
            if (Directory.Exists(sub))
            {
                var found = MatchPage(sub, segments, index + 1, captured);
                if (found != null) return found;
            }

            // Dynamic segments: [name].html or a [name] folder.
            if (last)
            {
                foreach (var file in Directory.GetFiles(dir).OrderBy(f => f, StringComparer.Ordinal))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (IsParam(name, out string param) && PageExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
                        return Page(file, new Dictionary<string, object>(captured) { [param] = seg });
                }
            }
            foreach (var folder in Directory.GetDirectories(dir).OrderBy(f => f, StringComparer.Ordinal))
            {
                if (IsParam(Path.GetFileName(folder), out string param))
                {
                    var found = MatchPage(folder, segments, index + 1, new Dictionary<string, object>(captured) { [param] = seg });
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static bool IsParam(string name, out string param)
        {
            param = null;
            if (name.Length > 2 && name[0] == '[' && name[^1] == ']')
            {
                param = name.Substring(1, name.Length - 2);
                return true;
            }
            return false;
        }

        private PageRoute Page(string fullPath, Dictionary<string, object> captured) => new PageRoute
        {
            Kind = PageRoute.RouteKind.Page,
            File = Path.GetRelativePath(Root, fullPath).Replace('\\', '/'),
            Params = captured,
        };
    }

    /// <summary><c>kscript serve</c>: serves a site folder, rendering KScript pages on each request.</summary>
    public static class PageServer
    {
        public static Task<int> RunAsync(string siteFolder, int port, string host, TextWriter log, CancellationToken stop = default) =>
            RunAsync(new PageSite(siteFolder), port, host, log, handler: null, stop);

        /// <summary>
        /// Serves a site. <paramref name="handler"/> (from KScript.Http) sees each request first; when it returns
        /// null, the request goes to the site's pages and files. <paramref name="onStarted"/> gets the address once the
        /// server is listening.
        /// </summary>
        public static async Task<int> RunAsync(PageSite site, int port, string host, TextWriter log, Func<HttpRequest, Task<PageResult>> handler, CancellationToken stop = default, Action<string> onStarted = null, string reloadRoot = null)
        {
            CliOutput cli = log == null ? null : new CliOutput(log);

            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = site.Root });
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel(o =>
            {
                o.AddServerHeader = false;
                if (host == "localhost") o.ListenLocalhost(port);
                else o.Listen(IPAddress.Parse(host == "*" ? "0.0.0.0" : host), port);
            });

            var app = builder.Build();
            using var reload = reloadRoot == null ? null : new BrowserReload(reloadRoot);
            var types = new FileExtensionContentTypeProvider();

            app.Run(async http =>
            {
                if (reload != null && await reload.TryHandleAsync(http, app.Lifetime.ApplicationStopping)) return;
                var liveStream = LiveActionStream.Negotiate(http);
                string revision = reload?.Revision;
                var started = DateTime.UtcNow;
                var timings = KScript.Runtime.Timing.Timings.Recorder;
                long timedFrom = timings != null ? KScript.Runtime.Timing.TimingRecorder.Now() : 0;
                PageResult result;
                // Everything that answers this request stops when its time runs out (http.timeout).
                using var deadline = KScript.Runtime.RequestDeadline.Start(site.RequestTimeout, http.RequestAborted);
                // ...and may call only public addresses, unless http.outbound.allow lists the host.
                KScript.Runtime.OutboundPolicy.Use(site.Outbound);
                try
                {
                    // The folder kscript serve started in may have been deleted or recreated since: go back to it.
                    KScript.Runtime.WorkingFolder.Check();
                    result = (handler != null ? await handler(http.Request) : null) ?? await HandleAsync(site, http.Request, types);
                }
                catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception) when (deadline?.Expired == true)
                {
                    result = TimedOut(deadline, !site.HideErrorDetails);
                    if (log != null) KScript.Runtime.ErrorReport.Write(log, $"{http.Request.Method} {http.Request.Path} failed.", new PageException(deadline.Message));
                }
                catch (Exception ex)
                {
                    result = ErrorPage(ex, !site.HideErrorDetails);
                    if (log != null) KScript.Runtime.ErrorReport.Write(log, $"{http.Request.Method} {http.Request.Path} failed.", ex);
                }

                // A status or header the server can't send is the page's mistake: say so, instead of an empty 500.
                if (liveStream?.Started != true && ResponseProblem(result) is string problem)
                {
                    var unsendable = new PageException(problem);
                    result = ErrorPage(unsendable, !site.HideErrorDetails);
                    if (log != null) KScript.Runtime.ErrorReport.Write(log, $"{http.Request.Method} {http.Request.Path} failed.", unsendable);
                }

                try
                {
                    if (liveStream?.Started == true) await liveStream.FinishAsync(result);
                    else
                    {
                        if (revision != null) BrowserReload.Inject(result, http.Request, revision);
                        http.Response.StatusCode = result.Status;
                        http.Response.Headers.Server = KScript.Runtime.HttpIdentity.Product;
                        foreach (var h in site.HeadersFor(result)) http.Response.Headers[h.Key] = h.Value;
                        foreach (string cookie in result.Cookies) http.Response.Headers.Append("Set-Cookie", cookie);
                        if (result.Status != 304 && !(result.Status >= 300 && result.Status < 400 && result.Body.Length == 0 && result.BodyBytes == null))
                        {
                            http.Response.ContentType = result.ContentType;
                            if (result.FilePath != null)
                                await http.Response.SendFileAsync(result.FilePath);
                            else if (result.BodyBytes is byte[] bytes)
                                await http.Response.Body.WriteAsync(bytes, http.RequestAborted);
                            else
                                await http.Response.WriteAsync(result.Body, Encoding.UTF8);
                        }
                    }
                }
                catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested) { return; }

                // kscript serve --timings: each request is a span of its own, named by its method and path.
                timings?.Detached(KScript.Runtime.Timing.TimingKind.Request, $"{http.Request.Method} {http.Request.Path}",
                    result.Status.ToString(System.Globalization.CultureInfo.InvariantCulture), timedFrom);

                if (cli != null)
                {
                    // As artisan serve: the time, the request, dots, then how long it took and the status.
                    CliStyle style = cli.Style;
                    string status = result.Status.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    string coloured = result.Status >= 500 ? style.Apply(status, "1;31") : result.Status >= 400 ? style.Apply(status, "1;33") : result.Status >= 300 ? style.Cyan(status) : style.Green(status);
                    cli.TwoColumn($"{style.Gray(DateTime.Now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))} {http.Request.Method} {LogText(http.Request.Path + http.Request.QueryString)}",
                        $"{style.Gray($"~ {(DateTime.UtcNow - started).TotalMilliseconds:0}ms")} {coloured}");
                }
            });

            string url = host == "localhost" ? $"http://localhost:{port}" : $"http://{host}:{port}";
            try
            {
                await app.StartAsync(stop);
                // Only once the port is taken: a server that could not start never says it is serving.
                if (onStarted == null && cli != null)
                {
                    cli.NewLine();
                    cli.Info($"Serving [{site.Root}] on [{url}].");
                    cli.NewLine();
                    cli.Comment("  Press Ctrl+C to stop the server");
                    cli.NewLine();
                }
                onStarted?.Invoke(url);
                await app.WaitForShutdownAsync(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                // Stopped (Ctrl+C) while the server was still starting: that is a normal stop, not an error.
            }
            await app.StopAsync();
            return 0;
        }

        /// <summary>
        /// A request's address for the server log: a control character a request put in it (%1B, a line break) is
        /// shown as its code, so a request can't write colours, cursor moves or made-up lines into the log.
        /// </summary>
        public static string LogText(string text)
        {
            if (!text.Any(char.IsControl)) return text;
            var sb = new StringBuilder(text.Length + 8);
            foreach (char c in text)
            {
                if (char.IsControl(c)) sb.Append("%").Append(((int)c).ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>The 503 for a request that ran out of time: the reason in development, a plain message in production.</summary>
        internal static PageResult TimedOut(KScript.Runtime.RequestDeadline deadline, bool details)
        {
            PageResult page = ErrorPage(new PageException(deadline.Message), details);
            page.Status = 503;
            page.Headers["Retry-After"] = "5";
            return page;
        }

        /// <summary>Handles one request. Separate from Kestrel so it can be tested directly.</summary>
        /// <summary>
        /// A file as it is, with Last-Modified and an ETag from its size and time, so a browser asks
        /// "has it changed?" and gets 304 Not Modified with no body when it hasn't.
        /// </summary>
        internal static PageResult StaticFile(HttpRequest request, string full, string contentType)
        {
            var info = new FileInfo(full);
            DateTimeOffset modified = new DateTimeOffset(info.LastWriteTimeUtc.Ticks - info.LastWriteTimeUtc.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
            string tag = $"\"{info.Length:x}-{modified.ToUnixTimeSeconds():x}\"";
            var result = new PageResult { ContentType = contentType, FilePath = full };
            result.Headers["Last-Modified"] = modified.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            result.Headers["ETag"] = tag;
            string match = request.Headers.IfNoneMatch.ToString();
            bool unchanged = match.Length > 0
                ? match.Split(',').Any(t => t.Trim() == "*" || t.Trim().TrimStart('W', '/') == tag)
                : DateTimeOffset.TryParse(request.Headers.IfModifiedSince.ToString(), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset since) && modified <= since;
            if (unchanged && (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)))
            {
                result.Status = 304;
                result.FilePath = null;
            }
            return result;
        }

        public static async Task<PageResult> HandleAsync(PageSite site, HttpRequest request, FileExtensionContentTypeProvider types = null)
        {
            types ??= new FileExtensionContentTypeProvider();

            if (request.Path.Value == "/_ks/live.js")
                return new PageResult { ContentType = "text/javascript; charset=utf-8", Body = PageLive.Script };

            if (request.Path.Value == "/_ks/live")
            {
                if (!HttpMethods.IsPost(request.Method)) return new PageResult { Status = 405, Body = "POST only" };
                // HttpServer signs every file and controller page for its original URL.
                if (site.RenderPage != null) return new PageResult { Status = 409, Body = "Reload the page to continue." };
                var (built, error) = await ReadPageRequestAsync(request, live: true, site.UploadLimit, site.BodyLimit);
                if (error != null) return error;
                return HandleLive(site, (string)built["body"], built);
            }

            var route = site.Resolve(request.Path.Value);
            bool live = site.RenderPage != null && IsLiveRequest(request);
            // The not-found page can hold live blocks too (a search box in its layout): they post back to the
            // missing address, which renders the same page again.
            bool hostedNotFound = route.Kind == PageRoute.RouteKind.NotFound && site.RenderPage != null &&
                File.Exists(Path.Combine(site.Root, PageSite.NotFoundFile));
            if (live && route.Kind != PageRoute.RouteKind.Page && !hostedNotFound) return new PageResult { Status = 409 };

            switch (route.Kind)
            {
                case PageRoute.RouteKind.Static:
                {
                    string full = Path.Combine(route.Folder ?? site.Root, route.File);
                    if (!types.TryGetContentType(full, out string contentType)) contentType = "application/octet-stream";
                    return StaticFile(request, full, contentType);
                }

                case PageRoute.RouteKind.Stylesheet:
                {
                    try
                    {
                        string css = KScript.Style.Stylesheets.Compile(Path.Combine(site.Root, route.File), null, h =>
                        {
                            h.FileRoot = site.Root;
                            h.FileRootName = "the site folder";
                            h.CanWriteFiles = false;
                        });
                        return new PageResult { ContentType = "text/css; charset=utf-8", Body = css };
                    }
                    catch (KScript.Runtime.KScriptException ex)
                    {
                        // The browser ignores a broken stylesheet, so the error goes into it as a comment too.
                        if (site.HideErrorDetails) throw;
                        return new PageResult { Status = 500, ContentType = "text/css; charset=utf-8", Body = $"/* {KScript.Runtime.ErrorReport.Format(ex).Replace("*/", "* /")} */" };
                    }
                }

                case PageRoute.RouteKind.Page:
                {
                    var (built, error) = await ReadPageRequestAsync(request, live, site.UploadLimit, site.BodyLimit);
                    if (error != null) return error;
                    if (route.Locale != null) built[RequestFields.Locale.Name] = route.Locale;
                    PageResult rendered = site.RenderPage == null
                        ? PageRenderer.RenderFile(new PageContext(site.Root, built) { StartupConfig = site.StartupConfig }, route.File, route.Params)
                        : site.RenderPage(route, built);
                    // A page that started a session (KScript.Auth's @csrf_field(), say) sends its cookie.
                    rendered.Cookies.AddRange(KScript.Runtime.RequestHooks.Finish(built));
                    return rendered;
                }

                default:
                {
                    string notFound = Path.Combine(site.Root, PageSite.NotFoundFile);
                    if (File.Exists(notFound))
                    {
                        var (built, error) = await ReadPageRequestAsync(request, live, site.UploadLimit, site.BodyLimit);
                        if (error != null) return error;
                        if (site.RenderPage == null)
                        {
                            var ctx = new PageContext(site.Root, built) { StartupConfig = site.StartupConfig };
                            var page = PageRenderer.RenderFile(ctx, PageSite.NotFoundFile);
                            page.Status = 404;
                            return page;
                        }
                        PageResult rendered = site.RenderPage(new PageRoute { Kind = PageRoute.RouteKind.Page, File = PageSite.NotFoundFile }, built);
                        // The page itself is a 404. A live block's redraw (or its "expired" answer) keeps its own status.
                        if (!live && rendered.Status == 200) rendered.Status = 404;
                        rendered.Cookies.AddRange(KScript.Runtime.RequestHooks.Finish(built));
                        return rendered;
                    }
                    return new PageResult { Status = 404, Body = $"<!doctype html><title>Not found</title><h1>Not found</h1><p>{KScript.Runtime.Values.HtmlEscape(request.Path.Value)}</p>" };
                }
            }
        }

        /// <summary>Re-renders one &lt;live&gt; block after a browser event.</summary>
        public static PageResult HandleLive(PageSite site, string json, Dictionary<string, object> request)
        {
            string page;
            LiveEvent ev;
            try
            {
                (page, ev) = PageLive.ParseRequest(json);
            }
            catch (LiveExpiredException ex)
            {
                return new PageResult { Status = 409, ContentType = "text/plain; charset=utf-8", Body = ex.Message };
            }

            // Rebuild the page URL and query; the scheme comes from the HTTP request.
            var uri = new Uri(new Uri("http://localhost"), page);
            request[RequestFields.Path.Name] = uri.AbsolutePath;
            request[RequestFields.Url.Name] = uri.PathAndQuery;
            request[RequestFields.Query.Name] = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query)
                .ToDictionary(q => q.Key, q => (object)q.Value.ToString());

            var route = site.Resolve(uri.AbsolutePath);
            if (route.Kind != PageRoute.RouteKind.Page) return new PageResult { Status = 404, Body = "Page not found." };
            if (route.Locale != null) request[RequestFields.Locale.Name] = route.Locale;

            var ctx = new PageContext(site.Root, request) { Live = ev, StartupConfig = site.StartupConfig };
            try
            {
                return PageRenderer.RenderFile(ctx, route.File, route.Params);
            }
            catch (LiveExpiredException ex)
            {
                return new PageResult { Status = 409, ContentType = "text/plain; charset=utf-8", Body = ex.Message };
            }
            catch (PageException ex)
            {
                return new PageResult { Status = 500, ContentType = "text/plain; charset=utf-8", Body = site.HideErrorDetails ? HiddenErrorMessage : KScript.Runtime.ErrorReport.Format(ex) };
            }
        }

        /// <summary>The <c>$request</c> map a page sees.</summary>
        public static Task<Dictionary<string, object>> BuildRequestAsync(HttpRequest request) => BuildRequestAsync(request, null, DefaultUploadLimit, DefaultBodyLimit);

        public const int MaxLiveBodyBytes = 1024 * 1024;

        /// <summary>The most bytes of files one request may upload unless http.upload_limit says otherwise.</summary>
        public const long DefaultUploadLimit = 8 * 1024 * 1024;

        /// <summary>
        /// The most bytes a body without files (a form post, JSON, plain text) may be unless http.body_limit says
        /// otherwise. The whole body is held in memory as $request.body, so a few large ones at once would fill it.
        /// </summary>
        public const long DefaultBodyLimit = 1024 * 1024;
        public const string LiveFilesKey = "__kscriptLiveFiles";

        public static bool IsLiveRequest(HttpRequest request) => HttpMethods.IsPost(request.Method) && request.Headers.ContainsKey("X-KScript-Live");

        /// <summary>
        /// What stops a response being sent, or null: a status that isn't an HTTP status, or a header value with a line
        /// break, a control character or (anywhere but Location) a character outside ASCII. A Location with such
        /// characters is sent percent-encoded, as browsers expect.
        /// </summary>
        internal static string ResponseProblem(PageResult result)
        {
            if (result.Status < 100 || result.Status > 999)
                return $"{result.Status} isn't an HTTP status. Use a status from 100 to 999, such as 200, 302 or 404.";
            if (result.Headers.TryGetValue("Location", out string location) && location != null && !location.Any(char.IsControl))
                result.Headers["Location"] = EncodeNonAscii(location);
            foreach (var header in result.Headers.Append(new KeyValuePair<string, string>("Content-Type", result.ContentType))
                .Concat(result.Cookies.Select(cookie => new KeyValuePair<string, string>("Set-Cookie", cookie))))
            {
                if (header.Key.Length == 0 || header.Key.Any(c => c <= ' ' || c > '~' || c == ':'))
                    return $"'{header.Key}' can't be the name of a response header. Use letters, digits and hyphens.";
                if (header.Value == null) continue;
                if (header.Value.Any(char.IsControl))
                    return $"The {header.Key} response header has a line break or control character in its value, which HTTP doesn't allow.";
                if (header.Value.Any(c => c > '~'))
                    return $"The {header.Key} response header has a character outside ASCII in its value, which HTTP doesn't allow. Encode the value first, for example with ->url_encode().";
            }
            return null;
        }

        private static string EncodeNonAscii(string text)
        {
            // A backslash too: browsers read /\\host as //host, another site.
            if (text.All(c => c is > ' ' and <= '~' and not '\\')) return text;
            var sb = new StringBuilder(text.Length + 16);
            foreach (byte b in Encoding.UTF8.GetBytes(text))
            {
                if (b is > (byte)' ' and <= (byte)'~' and not (byte)'\\') sb.Append((char)b);
                else sb.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        public static async Task<(Dictionary<string, object> Request, PageResult Error)> ReadPageRequestAsync(HttpRequest request, bool live, long uploadLimit = DefaultUploadLimit, long bodyLimit = DefaultBodyLimit)
        {
            try
            {
                return await ReadRequestAsync(request, live, uploadLimit, bodyLimit);
            }
            catch (Exception ex) when (BodyProblem(ex) is int status)
            {
                return (null, BodyError(status));
            }
        }

        /// <summary>
        /// The status for a request whose body could not be read (too large, too many fields, cut short or not what
        /// its Content-Type says), or null for any other error. These are the client's mistakes, not the site's.
        /// </summary>
        internal static int? BodyProblem(Exception ex) => ex switch
        {
            BadHttpRequestException bad => bad.StatusCode,
            InvalidDataException data => data.Message.Contains("limit", StringComparison.OrdinalIgnoreCase) ? 413 : 400,
            IOException => 400,
            _ => null,
        };

        public static string BodyErrorMessage(int status) =>
            status == 413 ? "The request is too large." : "The request body could not be read.";

        internal static PageResult BodyError(int status)
        {
            string reason = Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status);
            string message = BodyErrorMessage(status);
            return new PageResult
            {
                Status = status,
                Body = $"<!doctype html><meta charset=\"utf-8\"><title>{status} {reason}</title><h1>{status} {reason}</h1><p>{message}</p>",
            };
        }

        private static async Task<(Dictionary<string, object> Request, PageResult Error)> ReadRequestAsync(HttpRequest request, bool live, long uploadLimit, long bodyLimit)
        {
            if (!live) return (await BuildRequestAsync(request, null, uploadLimit, bodyLimit), null);
            if (!System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(request.ContentType, out var type))
                return (null, new PageResult { Status = 415 });
            if (string.Equals(type.MediaType, "multipart/form-data", StringComparison.OrdinalIgnoreCase))
                return await ReadLiveUploadAsync(request, uploadLimit);
            if (!string.Equals(type.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                return (null, new PageResult { Status = 415 });
            if (request.ContentLength > MaxLiveBodyBytes) return (null, new PageResult { Status = 413 });

            // Content-Length is optional for HTTP/2 and chunked requests. Bound the bytes before decoding.
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await request.Body.ReadAsync(buffer, request.HttpContext.RequestAborted)) > 0)
            {
                if (bytes.Length + read > MaxLiveBodyBytes) return (null, new PageResult { Status = 413 });
                bytes.Write(buffer, 0, read);
            }
            string body = Encoding.UTF8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
            return (await BuildRequestAsync(request, body, uploadLimit, bodyLimit), null);
        }

        /// <summary>
        /// The text of a body that carries no files, read only as far as <paramref name="limit"/> bytes: a longer one
        /// is refused (413) before it is held in memory.
        /// </summary>
        private static async Task<string> ReadBodyAsync(HttpRequest request, long limit)
        {
            if (request.ContentLength > limit) throw new BadHttpRequestException("The request is too large.", 413);
            var max = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (max != null && !max.IsReadOnly && (max.MaxRequestBodySize == null || max.MaxRequestBodySize > limit))
                max.MaxRequestBodySize = limit;

            // Content-Length is optional for HTTP/2 and chunked requests, so the bytes are counted as they arrive.
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await request.Body.ReadAsync(buffer, request.HttpContext.RequestAborted)) > 0)
            {
                if (bytes.Length + read > limit) throw new BadHttpRequestException("The request is too large.", 413);
                bytes.Write(buffer, 0, read);
            }
            using var reader = new StreamReader(new MemoryStream(bytes.GetBuffer(), 0, (int)bytes.Length), Encoding.UTF8);
            return await reader.ReadToEndAsync();
        }

        /// <summary>Caps the bytes Kestrel accepts for a multipart body: the files, the other fields and some room for the parts' headers.</summary>
        private static long CapMultipartBody(HttpRequest request, long uploadLimit)
        {
            long wireLimit = uploadLimit + MaxLiveBodyBytes + 64 * 1024;
            var max = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (max != null && !max.IsReadOnly && (max.MaxRequestBodySize == null || max.MaxRequestBodySize > wireLimit))
                max.MaxRequestBodySize = wireLimit;
            return wireLimit;
        }

        /// <summary>
        /// A multipart body's files, by input name: a list of <c>{ name, type, size, bytes }</c> for each, where bytes
        /// is base64. Live uploads ($event.files) and ordinary form posts ($request.files) share this shape. Null when
        /// a file has no input name.
        /// </summary>
        private static async Task<Dictionary<string, object>> ReadFilesAsync(HttpRequest request, IFormCollection form)
        {
            var files = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (IFormFile file in form.Files)
            {
                if (string.IsNullOrEmpty(file.Name)) return null;
                // A file input left empty still sends a part with no name and no bytes: it isn't an upload.
                if (file.Length == 0 && string.IsNullOrEmpty(file.FileName)) continue;
                var bytes = new byte[(int)file.Length];
                using (Stream content = file.OpenReadStream())
                    await content.ReadExactlyAsync(bytes, request.HttpContext.RequestAborted);
                if (!files.TryGetValue(file.Name, out object entries)) files[file.Name] = entries = new List<object>();
                ((List<object>)entries).Add(UploadEntry(Path.GetFileName(file.FileName.Replace('\\', '/')), file.ContentType, bytes));
            }
            return files;
        }

        /// <summary>One uploaded file as scripts see it.</summary>
        public static Dictionary<string, object> UploadEntry(string name, string type, byte[] bytes) => new Dictionary<string, object>
        {
            ["name"] = name,
            ["type"] = string.IsNullOrEmpty(type) ? "application/octet-stream" : type,
            ["size"] = (double)bytes.Length,
            ["bytes"] = KScript.Runtime.Base64Type.EncodeBytes(bytes),
        };

        private static async Task<(Dictionary<string, object> Request, PageResult Error)> ReadLiveUploadAsync(HttpRequest request, long uploadLimit)
        {
            long wireLimit = CapMultipartBody(request, uploadLimit);
            if (request.ContentLength > wireLimit) return (null, new PageResult { Status = 413 });

            IFormCollection form;
            try
            {
                form = await new FormFeature(request, new FormOptions
                {
                    MultipartBodyLengthLimit = uploadLimit,
                    ValueCountLimit = 17,
                    ValueLengthLimit = MaxLiveBodyBytes,
                }).ReadFormAsync(request.HttpContext.RequestAborted);
            }
            catch (Exception ex) when (BodyProblem(ex) is int status)
            {
                return (null, new PageResult { Status = status });
            }

            if (form.Count != 1 || !form.TryGetValue("state", out var parts) || parts.Count != 1 || form.Files.Count == 0)
                return (null, new PageResult { Status = 400 });
            string body = parts[0] ?? string.Empty;
            if (Encoding.UTF8.GetByteCount(body) > MaxLiveBodyBytes || form.Files.Sum(file => file.Length) > uploadLimit)
                return (null, new PageResult { Status = 413 });

            var files = await ReadFilesAsync(request, form);
            if (files == null) return (null, new PageResult { Status = 400 });
            var result = await BuildRequestAsync(request, body, uploadLimit, DefaultBodyLimit);
            result[LiveFilesKey] = files;
            return (result, null);
        }

        private static async Task<Dictionary<string, object>> BuildRequestAsync(HttpRequest request, string readBody, long uploadLimit, long bodyLimit)
        {
            var query = request.Query.ToDictionary(q => q.Key, q => RequestValue(q.Value));
            var headers = request.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => (object)h.Value.ToString());
            var cookies = request.Cookies.ToDictionary(c => c.Key, c => (object)c.Value);
            var form = new Dictionary<string, object>();
            var files = new Dictionary<string, object>(StringComparer.Ordinal);
            string body = readBody ?? string.Empty;

            if (readBody == null && request.HasFormContentType && !IsUrlEncodedForm(request))
            {
                // A multipart post: text fields go to $request.form and files to $request.files, within http.upload_limit.
                long wireLimit = CapMultipartBody(request, uploadLimit);
                if (request.ContentLength > wireLimit) throw new BadHttpRequestException("The request is too large.", 413);
                var f = await new FormFeature(request, new FormOptions
                {
                    MultipartBodyLengthLimit = wireLimit,
                    ValueLengthLimit = MaxLiveBodyBytes,
                }).ReadFormAsync(request.HttpContext.RequestAborted);
                foreach (var kv in f) form[kv.Key] = RequestValue(kv.Value);
                if (f.Files.Sum(file => file.Length) > uploadLimit) throw new BadHttpRequestException("The request is too large.", 413);
                files = await ReadFilesAsync(request, f) ?? throw new BadHttpRequestException("A file has no input name.", 400);
            }
            else if (readBody == null && request.HasFormContentType)
            {
                // An ordinary form post: $request.body keeps the text as sent, and the fields are read from it.
                body = await ReadBodyAsync(request, bodyLimit);
                foreach (var kv in UrlEncodedForm(body)) form[kv.Key] = kv.Value;
            }
            else if (readBody == null && (request.ContentLength > 0 || request.Headers.ContainsKey("Transfer-Encoding") ||
                     request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true))
            {
                body = await ReadBodyAsync(request, bodyLimit);
            }

            var built = new Dictionary<string, object>
            {
                [RequestFields.Method.Name] = request.Method,
                [RequestFields.Scheme.Name] = request.Scheme,
                [RequestFields.Path.Name] = request.Path.Value ?? "/",
                [RequestFields.Url.Name] = (request.Path.Value ?? "/") + request.QueryString.Value,
                [RequestFields.Query.Name] = query,
                [RequestFields.Form.Name] = form,
                [RequestFields.Files.Name] = files,
                [RequestFields.Headers.Name] = headers,
                [RequestFields.Cookies.Name] = cookies,
                [RequestFields.Body.Name] = body,
                [RequestFields.Params.Name] = new Dictionary<string, object>(),
                [RequestFields.RouteInfo.Name] = null,
            };
            LiveActionStream.Bind(request, built);
            return built;
        }

        private static bool IsUrlEncodedForm(HttpRequest request) => IsUrlEncodedForm(request.ContentType);

        /// <summary>Whether a Content-Type header names an ordinary form post (application/x-www-form-urlencoded).</summary>
        public static bool IsUrlEncodedForm(string contentType) =>
            System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(contentType, out var type) &&
            string.Equals(type.MediaType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The fields of an ordinary form post body (<c>name=Ann&amp;tag=a&amp;tag=b</c>), as $request.form holds them:
        /// text, or a list of texts for a name sent more than once. kscript serve and in-process @api both read forms here.
        /// </summary>
        public static Dictionary<string, object> UrlEncodedForm(string body)
        {
            var form = new Dictionary<string, object>();
            using var fields = new Microsoft.AspNetCore.WebUtilities.FormReader(body ?? string.Empty);
            foreach (var kv in fields.ReadForm()) form[kv.Key] = RequestValue(kv.Value);
            return form;
        }

        /// <summary>A query or form value: text, or a list of texts when the name was sent more than once (?tag=a&amp;tag=b).</summary>
        internal static object RequestValue(Microsoft.Extensions.Primitives.StringValues values) =>
            values.Count > 1 ? values.Select(v => (object)(v ?? string.Empty)).ToList() : values.ToString();

        /// <summary>
        /// The page for an error: the KScript error (<c>file:line: Type: message</c>), never a .NET stack trace unless
        /// kscript runs with --stack-trace or KSCRIPT_STACK_TRACE.
        /// </summary>
        public static PageResult ErrorPage(Exception ex) => ErrorPage(ex, details: true);

        /// <summary>What a visitor is told about an error in production; the details are in the server log.</summary>
        public const string HiddenErrorMessage = "Something went wrong on our side. Please try again later.";

        /// <summary>
        /// The page for an error. Without <paramref name="details"/> (the production environment) the visitor gets a
        /// plain 500 page; the error's message, file and line are for the server log.
        /// </summary>
        public static PageResult ErrorPage(Exception ex, bool details)
        {
            if (!details)
                return new PageResult
                {
                    Status = 500,
                    Body = "<!doctype html><meta charset=\"utf-8\"><title>500 Internal Server Error</title>" +
                           $"<h1>500 Internal Server Error</h1><p>{HiddenErrorMessage}</p>",
                };
            string text = KScript.Runtime.ErrorReport.Format(ex);
            return new PageResult
            {
                Status = 500,
                Body = "<!doctype html><meta charset=\"utf-8\"><title>KScript error</title>" +
                       "<style>body{font:15px/1.5 system-ui,sans-serif;margin:40px;color:#222}pre{background:#f6f4f1;padding:16px;border-radius:8px;white-space:pre-wrap}</style>" +
                       $"<h1>KScript error</h1><pre>{KScript.Runtime.Values.HtmlEscape(text)}</pre>",
            };
        }
    }
}

using KScript.Auth;
using KScript.Auth.Provider;
using KScript.Pages;
using KScript.Runtime;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace KScript.Http
{
    /// <summary>The OpenID provider's own addresses (http.auth.provider): /auth, /token, /me, /jwks, /session/end and discovery.</summary>
    internal static class ProviderEndpoints
    {
        private const int MaxBodyBytes = 64 * 1024;

        /// <summary>Sets the provider up, and sends account-deletion notices every minute until the server stops.</summary>
        internal static void Start(HttpApp app, TextWriter log, CancellationToken stop)
        {
            OidcProvider provider = OidcProvider.For(app.Auth);
            if (!provider.Clients.Values.Any(c => c.AccountDeletionUri != null)) return;
            _ = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    try { provider.DeliverNotices(m => log?.WriteLine("  " + m)); }
                    catch (Exception ex) when (ex is KScriptException or IOException or InvalidOperationException) { log?.WriteLine("  account deletion notices: " + ex.Message); }
                    try { await Task.Delay(TimeSpan.FromMinutes(1), stop); }
                    catch (TaskCanceledException) { return; }
                }
            }, stop);
        }

        internal static bool Handles(HttpApp app, string path) => app.Settings.Auth.Provider != null && OidcProvider.Handles(path);

        internal static async Task<PageResult> HandleAsync(HttpApp app, HttpRequest request)
        {
            if (request.ContentLength > MaxBodyBytes) return Plain(413, "The request is too large.");
            var limit = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (limit != null && !limit.IsReadOnly && (limit.MaxRequestBodySize == null || limit.MaxRequestBodySize > MaxBodyBytes))
                limit.MaxRequestBodySize = MaxBodyBytes;
            var (map, error) = await PageServer.ReadPageRequestAsync(request, live: false, uploadLimit: 0);
            if (error != null) return error;
            map[RouteRequestFields.Ip.Name] = request.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            return Handle(app, map);
        }

        internal static PageResult Handle(HttpApp app, Dictionary<string, object> request)
        {
            OidcProvider provider = OidcProvider.For(app.Auth);
            string path = Values.ToStr(request["path"]);
            string method = Values.ToStr(request["method"]);
            var headers = request["headers"] as Dictionary<string, object> ?? new Dictionary<string, object>();
            // Apps call /token and /me from their servers, and /auth and /session/end by sending the browser. Only the
            // sign-out confirmation is this site's own form, so another site (a sibling subdomain) may not post it.
            if (path == OidcProvider.EndSessionConfirm && method == "POST" && Values.ToStr(headers.GetValueOrDefault("origin")) is { Length: > 0 } origin &&
                !string.Equals(origin, provider.Issuer, StringComparison.Ordinal))
                return Plain(403, "Forbidden");

            var auth = AuthRequest.For(request, app.Auth);
            ProviderAnswer answer = provider.Handle(auth);
            PageResult result = answer.Page != null ? Render(app, request, answer) : Convert(answer);
            foreach (var header in answer.Headers) result.Headers[header.Key] = header.Value;
            if (answer.Location != null) result.Headers["Location"] = answer.Location;
            result.Cookies.AddRange(answer.Cookies);
            result.Cookies.AddRange(RequestHooks.Finish(request));
            return result;
        }

        private static PageResult Convert(ProviderAnswer answer)
        {
            if (answer.Json != null)
                return new PageResult { Status = answer.Status, ContentType = "application/json; charset=utf-8", Body = Values.ToJson(answer.Json) };
            if (answer.Html != null) return new PageResult { Status = answer.Status, Body = answer.Html };
            return new PageResult { Status = answer.Status, ContentType = "text/plain; charset=utf-8", Body = answer.Text ?? string.Empty };
        }

        /// <summary>One of the site's pages, with the provider's values as variables; a plain page when the site has none.</summary>
        private static PageResult Render(HttpApp app, Dictionary<string, object> request, ProviderAnswer answer)
        {
            PageResult page;
            if (File.Exists(Path.Combine(app.SiteRoot, answer.Page)))
            {
                page = app.RenderProviderPage(answer.Page, request, answer.Values);
                if (page.Status == 200) page.Status = answer.Status;
                return page;
            }
            string code = Values.HtmlEscape(Values.ToStr(answer.Values.GetValueOrDefault("code") ?? string.Empty));
            string body = answer.Values.GetValueOrDefault("form") is string form
                ? $"<!doctype html><meta charset=\"utf-8\"><title>Sign out</title>{form}<p>Sign out?</p><button form=\"op.logoutForm\" name=\"logout\" value=\"yes\">Sign out</button>"
                : code.Length > 0
                    ? $"<!doctype html><meta charset=\"utf-8\"><title>Something went wrong</title><h1>Something went wrong</h1><p><code>{code}</code></p>"
                    : "<!doctype html><meta charset=\"utf-8\"><title>Signed out</title><h1>You're signed out</h1>";
            return new PageResult { Status = answer.Status, Body = body };
        }

        private static PageResult Plain(int status, string text) =>
            new PageResult { Status = status, ContentType = "text/plain; charset=utf-8", Body = text };
    }
}

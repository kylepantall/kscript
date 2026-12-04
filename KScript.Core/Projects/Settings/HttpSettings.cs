using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KScript.Projects
{
    /// <summary>
    /// The "http" section: route files, middleware and its settings, for KScript.Http (routes, controllers and
    /// middleware served by <c>kscript serve</c>).
    /// </summary>
    public sealed class HttpSettings
    {
        /// <summary>A route file and how its routes are mounted.</summary>
        public sealed class RouteFile
        {
            public string File { get; set; }
            public string Prefix { get; set; } = string.Empty;

            /// <summary>True for API routes: errors and missing routes answer with JSON instead of HTML.</summary>
            public bool Api { get; set; }
        }

        /// <summary>The route files, relative to the site folder. Null means the defaults (routes.* and api.*).</summary>
        public List<RouteFile> Routes { get; set; }

        /// <summary>Middleware run for every route, by name, such as log or cors.</summary>
        public List<string> Middleware { get; set; } = new List<string>();

        /// <summary>
        /// http.headers: response headers sent with everything the server answers (pages, files, routes, sign-in), unless
        /// the response sets the header itself. In a value, {client_origins} is the sign-in provider's apps' origins.
        /// </summary>
        public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>http.proxy.secret_env: the environment variable with the secret a reverse proxy sends, so its X-Forwarded-For is believed.</summary>
        public string ProxySecretEnv { get; set; }

        /// <summary>http.proxy.header: the header the proxy sends its secret in.</summary>
        public string ProxyHeader { get; set; } = "X-Proxy-Secret";

        /// <summary>Middleware groups: a name that stands for a list of middleware, such as "admin": ["auth", "log"].</summary>
        public Dictionary<string, List<string>> Groups { get; } = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The folder @view() looks in first, relative to the site folder. It is never served as pages.</summary>
        public string Views { get; set; } = "views";

        /// <summary>The prefix of api.* route files.</summary>
        public string ApiPrefix { get; set; } = "/api";

        /// <summary>False makes controllers and their view actions read-only. Writes never leave the site folder.</summary>
        public bool WriteFiles { get; set; } = true;

        public List<string> CorsOrigins { get; set; } = new List<string> { "*" };
        public List<string> CorsMethods { get; set; } = new List<string> { "GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS" };
        public List<string> CorsHeaders { get; set; } = new List<string> { "Content-Type", "Authorization" };
        public bool CorsCredentials { get; set; }

        /// <summary>The environment variable that holds the bearer token the auth middleware accepts.</summary>
        public string AuthTokenEnv { get; set; } = "API_TOKEN";

        /// <summary>Sign-in settings for KScript.Auth (http.auth in kscript.json).</summary>
        public AuthSettings Auth { get; } = new AuthSettings();

        /// <summary>The most bytes of files one request may upload, for $request.files and live uploads (8 MiB by default).</summary>
        public long UploadLimit { get; set; } = 8 * 1024 * 1024;

        /// <summary>The most bytes a request's body may be when it carries no files: a form post, JSON or plain text.</summary>
        public long BodyLimit { get; set; } = 1024 * 1024;

        /// <summary>How long kscript serve lets one request run before it stops it with a 503 (http.timeout): 30 seconds by default, null for no limit.</summary>
        public TimeSpan? Timeout { get; set; } = DefaultTimeout;

        /// <summary>
        /// http.outbound.allow: hosts that code answering a request may call with @api even though they are inside the
        /// server's network (localhost, 10.x, 192.168.x...). Every other private address is refused.
        /// </summary>
        public List<string> OutboundAllow { get; set; } = new List<string>();

        /// <summary>The request time limit when http.timeout isn't set.</summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

        /// <summary>Requests per window for the throttle middleware, per client address.</summary>
        public int ThrottleLimit { get; set; } = 60;
        public double ThrottleSeconds { get; set; } = 60;

        /// <summary>Where the throttle middleware counts requests: memory (this process), file or database (shared by every server).</summary>
        public string ThrottleStore { get; set; } = "memory";

        public static readonly string[] DefaultRouteNames = { "routes", "api", "routes/web", "routes/api" };

        /// <summary>The <c>http.openapi</c> section: the OpenAPI document made from the routes.</summary>
        public OpenApiSettings OpenApi { get; } = new OpenApiSettings();
    }
}

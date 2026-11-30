using KScript.Metadata;
using KScript.Runtime;

namespace KScript.Http
{
    /// <summary>
    /// What a controller or middleware answers with: a status, headers, a content type and a body. Made by
    /// <c>@response()</c>, <c>@view()</c> and <c>@redirect()</c>, and by <c>$next($request)</c> in middleware, which
    /// can change it with <c>->with_header()</c> and <c>->with_status()</c> before passing it on.
    /// </summary>
    public sealed class HttpResponse : IKObject
    {
        public HttpResponse(int status = 200, string body = "", string contentType = "text/html; charset=utf-8")
        {
            Status = status;
            Body = body ?? string.Empty;
            ContentType = contentType;
        }

        public int Status { get; set; }
        public string Body { get; set; }
        public byte[] BodyBytes { get; init; }
        public string ContentType { get; set; }
        public Dictionary<string, object> Headers { get; } = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        public string TypeName => KType.HttpResponse;

        public string ToText() => Body;

        public override string ToString() => $"{Status} {ContentType}";

        /// <summary>A response holding JSON.</summary>
        public static HttpResponse Json(object value, int status = 200) =>
            new HttpResponse(status, Values.ToJson(value), "application/json; charset=utf-8");

        public static HttpResponse Text(string text, int status = 200) =>
            new HttpResponse(status, text, "text/plain; charset=utf-8");

        /// <summary>
        /// Turns what a controller returned into a response: a response stays as it is, nothing is 204 No Content,
        /// text is HTML, and maps, lists, numbers and yes/no are JSON.
        /// </summary>
        public static HttpResponse From(object value) => Values.Unwrap(value) switch
        {
            HttpResponse r => r,
            null => new HttpResponse(204, string.Empty, null),
            string s => new HttpResponse(200, s),
            IKObject o => new HttpResponse(200, o.ToText()),
            ICallable => throw new KScriptException("A controller returned a function. Return a value, a map (sent as JSON) or @view(...).", ErrorTypes.Http),
            _ => Json(value),
        };

        public bool TryGetMember(string name, out object value)
        {
            value = name switch
            {
                "status" => (double)Status,
                "body" => Body,
                "type" => ContentType,
                "headers" => Headers,
                "is_ok" => Status >= 200 && Status < 300,
                _ => null,
            };
            return value != null;
        }

        public bool TryCallMethod(CallContext call, string name, out object result)
        {
            switch (name)
            {
                case "header":
                    result = Headers.TryGetValue(call.Str(0), out object h) ? (Values.Unwrap(h) is List<object> all ? all.FirstOrDefault() : h) : null;
                    return true;
                case "json":
                    result = Values.ParseJson(Body);
                    return true;
                case "with_status":
                    Status = call.Int(0);
                    result = this;
                    return true;
                case "with_header":
                    string header = call.Str(0), text = Values.ToStr(call.Arg(1));
                    // Set-Cookie is the header that repeats: each call adds a cookie rather than replacing the last.
                    if (string.Equals(header, "Set-Cookie", StringComparison.OrdinalIgnoreCase) && Headers.TryGetValue(header, out object set))
                        Headers[header] = Values.Unwrap(set) is List<object> list ? new List<object>(list) { text } : new List<object> { set, text };
                    else Headers[header] = text;
                    result = this;
                    return true;
                case "with_cookie":
                    AddCookie(CookieHeader(call, call.Str(0), Values.ToStr(call.Need(1)), clear: false));
                    result = this;
                    return true;
                case "without_cookie":
                    AddCookie(CookieHeader(call, call.Str(0), string.Empty, clear: true));
                    result = this;
                    return true;
                case "with_etag":
                    bool weak = Values.Truthy(call.Arg(1, "weak"));
                    Headers["ETag"] = call.Arg(0, "value") is object value ? HttpCaching.TagFor(value, weak) : HttpCaching.Tag(this, weak);
                    result = this;
                    return true;
                case "with_cache":
                    Headers["Cache-Control"] = HttpCaching.CacheControl(call.Str(0));
                    result = this;
                    return true;
                case "with_type":
                    ContentType = call.Str(0);
                    result = this;
                    return true;
                default:
                    result = null;
                    return false;
            }
        }

        private void AddCookie(string cookie)
        {
            if (Headers.TryGetValue("Set-Cookie", out object set))
                Headers["Set-Cookie"] = Values.Unwrap(set) is List<object> list ? new List<object>(list) { cookie } : new List<object> { set, cookie };
            else Headers["Set-Cookie"] = cookie;
        }

        /// <summary>
        /// A Set-Cookie header from ->with_cookie(name, value, expires:, path:, domain:, http_only:, secure:, same_site:).
        /// The value is URL-encoded. Cookies are HttpOnly and SameSite=Lax unless told otherwise, and Secure on https
        /// requests (and always with same_site: none, which browsers require).
        /// </summary>
        private static string CookieHeader(CallContext call, string name, string value, bool clear)
        {
            if (name.Length == 0 || name.Any(c => c <= ' ' || c >= 127 || "()<>@,;:\\\"/[]?={}".Contains(c)))
                throw call.Error($"'{name}' can't be a cookie name. Use letters, digits, - and _.", ErrorTypes.Argument);
            int at = clear ? 1 : 2;
            object Option(int offset, string option) => call.Arg(at + offset, option);
            var header = new System.Text.StringBuilder(name).Append('=').Append(Uri.EscapeDataString(value));
            string path = Option(1, "path") is object p && p != null ? Values.ToStr(p) : "/";
            string domain = Option(2, "domain") is object d && d != null ? Values.ToStr(d) : null;
            if (path.Any(c => char.IsControl(c) || c == ';') || (domain != null && domain.Any(c => char.IsControl(c) || c == ';')))
                throw call.Error("A cookie's path and domain can't hold ; or control characters.", ErrorTypes.Argument);
            header.Append("; Path=").Append(path);
            if (domain != null) header.Append("; Domain=").Append(domain);
            if (clear)
            {
                header.Append("; Max-Age=0; Expires=Thu, 01 Jan 1970 00:00:00 GMT");
                return header.ToString();
            }
            if (Option(0, "expires") is object expires && expires != null)
            {
                double seconds = Duration.Seconds(expires, "expires");
                header.Append("; Max-Age=").Append(((long)Math.Max(0, seconds)).ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            bool httpOnly = Option(3, "http_only") is not object h || h == null || Values.Truthy(h);
            if (httpOnly) header.Append("; HttpOnly");
            string sameSite = Option(5, "same_site") is object ss && ss != null ? Values.ToStr(ss).Trim().ToLowerInvariant() : "lax";
            if (sameSite is not ("lax" or "strict" or "none")) throw call.Error($"same_site must be lax, strict or none, not '{sameSite}'.", ErrorTypes.Argument);
            header.Append("; SameSite=").Append(char.ToUpperInvariant(sameSite[0])).Append(sameSite, 1, sameSite.Length - 1);
            bool https = RequestContext.Current(call.Host)?.Request?.GetValueOrDefault("scheme") is string scheme && scheme == "https";
            bool secure = Option(4, "secure") is object sec && sec != null ? Values.Truthy(sec) : https;
            if (secure || sameSite == "none") header.Append("; Secure");
            return header.ToString();
        }

        internal static readonly (string Name, string Type, string Description)[] Fields =
        {
            ("status", KType.Number, "The HTTP status code, such as 200 or 404."),
            ("body", KType.String, "The body as text."),
            ("type", KType.String, "The Content-Type."),
            ("headers", KType.Map, "The headers as a map."),
            ("is_ok", KType.Bool, "True when the status is 2xx."),
        };

        internal static readonly (string Name, string Params, string Description, string Returns)[] Methods =
        {
            ("header", "name", "One header (or null). For Set-Cookie set more than once, the first; .headers has them all.", KType.String),
            ("json", "", "The body read as JSON.", KType.Any),
            ("with_status", "code", "Changes the status code and returns the response.", KType.HttpResponse),
            ("with_header", "name, value", "Sets a header and returns the response: $next($request)->with_header('X-Frame-Options', 'DENY'). Set-Cookie adds a cookie each time instead of replacing the last.", KType.HttpResponse),
            ("with_type", "type", "Changes the Content-Type and returns the response.", KType.HttpResponse),
            ("with_cookie", "name, value, expires?: duration, path?, domain?, http_only?: bool, secure?: bool, same_site?: lax|strict|none", "Sets a cookie and returns the response. The cookie is HttpOnly and SameSite=Lax unless told otherwise, Secure on https, and lasts for the browser session unless expires: is given (such as 30d).", KType.HttpResponse),
            ("without_cookie", "name, path?, domain?", "Tells the browser to delete a cookie and returns the response. Give the path and domain it was set with.", KType.HttpResponse),
            ("with_etag", "value?, weak?: bool", "Sets the ETag: a hash of the value, or of the body without one. Add the etag middleware (or etag=\"true\") to answer If-None-Match with 304.", KType.HttpResponse),
            ("with_cache", "directives", "Sets Cache-Control: ->with_cache('public, max-age=300'), or a number of seconds: ->with_cache(300).", KType.HttpResponse),
        };
    }

    /// <summary>
    /// Thrown by <c>@abort(404)</c>: ends the request with that status. It isn't a KScript error, so
    /// <c>&lt;try&gt;</c> doesn't catch it.
    /// </summary>
    public sealed class HttpAbortSignal : ControlSignal
    {
        public HttpAbortSignal(HttpResponse response) : base("abort") => Response = response;

        public HttpResponse Response { get; }
    }
}

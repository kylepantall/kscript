using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KScript.Projects
{
    public sealed partial class ProjectConfig
    {
        private static void ReadQueue(JsonElement e, ProjectConfig config)
        {
            if (!Object(e, "queue", config)) return;
            QueueSettings queue = config.Queue;
            foreach (var p in e.EnumerateObject())
            {
                string name = "queue." + p.Name;
                switch (p.Name)
                {
                    case "default":
                        queue.Default = String(p.Value, name, config) ?? queue.Default;
                        break;
                    case "queues":
                        List<string> names = p.Value.ValueKind == JsonValueKind.Array && p.Value.EnumerateArray().All(i => i.ValueKind == JsonValueKind.String)
                            ? p.Value.EnumerateArray().Select(i => i.GetString().Trim()).Where(q => q.Length > 0).ToList() : null;
                        if (names == null || names.Count == 0) config.Warnings.Add($"{name} should be a list of queue names, first checked first, e.g. [\"high\", \"default\"].");
                        else
                        {
                            queue.Queues = names;
                            queue.QueuesListed = true;
                        }
                        break;
                    case "connections":
                        if (!Object(p.Value, name, config)) break;
                        foreach (var c in p.Value.EnumerateObject())
                        {
                            string where = $"{name}.{c.Name}";
                            if (!Object(c.Value, where, config)) continue;
                            var connection = new QueueSettings.Connection { Name = c.Name };
                            foreach (var o in c.Value.EnumerateObject())
                            {
                                switch (o.Name)
                                {
                                    case "driver": connection.Driver = String(o.Value, where + ".driver", config)?.Trim().ToLowerInvariant(); break;
                                    case "path": connection.Path = String(o.Value, where + ".path", config); break;
                                    case "connection": connection.Database = String(o.Value, where + ".connection", config); break;
                                    case "url_env": connection.UrlEnv = String(o.Value, where + ".url_env", config); break;
                                    case "auto_create": connection.AutoCreate = Bool(o.Value, where + ".auto_create", config) ?? connection.AutoCreate; break;
                                    case "tables":
                                        if (!Object(o.Value, where + ".tables", config)) break;
                                        foreach (var t in o.Value.EnumerateObject())
                                        {
                                            string table = String(t.Value, $"{where}.tables.{t.Name}", config)?.Trim();
                                            if (table == null) continue;
                                            if (!System.Text.RegularExpressions.Regex.IsMatch(table, "^[A-Za-z_][A-Za-z0-9_]{0,62}$"))
                                            {
                                                config.Warnings.Add($"{where}.tables.{t.Name} should be a table name: letters, digits and _, such as \"jobs\".");
                                                continue;
                                            }
                                            switch (t.Name)
                                            {
                                                case "jobs": connection.JobsTable = table; break;
                                                case "failed": connection.FailedTable = table; break;
                                                case "locks": connection.LocksTable = table; break;
                                                case "batches": connection.BatchesTable = table; break;
                                                default: config.Warnings.Add(SettingsSections.QueueTables.Unknown(t.Name, where + ".tables")); break;
                                            }
                                        }
                                        break;
                                    default: config.Warnings.Add(SettingsSections.QueueConnection.Unknown(o.Name, where)); break;
                                }
                            }
                            if (connection.Driver == null)
                            {
                                config.Warnings.Add($"{where} needs a driver: {string.Join(", ", QueueSettings.Drivers)}.");
                                continue;
                            }
                            if (!QueueSettings.Drivers.Contains(connection.Driver))
                            {
                                config.Warnings.Add(connection.Driver switch
                                {
                                    "redis" => $"{where}: the redis driver isn't available yet. Drivers: {string.Join(", ", QueueSettings.Drivers)}.",
                                    "sqlite" => $"{where}: use the database driver, with \"connection\" naming a sqlite database in database.connections.",
                                    _ => $"{where}: there is no queue driver '{connection.Driver}'. Drivers: {string.Join(", ", QueueSettings.Drivers)}.",
                                });
                                continue;
                            }
                            queue.Connections[c.Name] = connection;
                        }
                        break;
                    case "failed":
                        if (!Object(p.Value, name, config)) break;
                        foreach (var f in p.Value.EnumerateObject())
                        {
                            if (f.Name == "keep") queue.FailedKeep = Duration(f.Value, name + ".keep", config) ?? queue.FailedKeep;
                            else config.Warnings.Add(SettingsSections.QueueFailed.Unknown(f.Name, name));
                        }
                        break;
                    case "worker":
                        if (!Object(p.Value, name, config)) break;
                        foreach (var w in p.Value.EnumerateObject())
                        {
                            switch (w.Name)
                            {
                                case "concurrency":
                                    if (w.Value.ValueKind == JsonValueKind.Number && w.Value.TryGetInt32(out int n) && n >= 1 && n <= 64) queue.WorkerConcurrency = n;
                                    else config.Warnings.Add($"{name}.concurrency should be a whole number from 1 to 64.");
                                    break;
                                case "sleep":
                                    queue.WorkerSleep = Duration(w.Value, name + ".sleep", config) ?? queue.WorkerSleep;
                                    break;
                                default:
                                    config.Warnings.Add(SettingsSections.QueueWorker.Unknown(w.Name, name));
                                    break;
                            }
                        }
                        break;
                    case "env":
                        if (!Object(p.Value, name, config)) break;
                        foreach (var env in p.Value.EnumerateObject())
                        {
                            if (!Object(env.Value, $"{name}.{env.Name}", config)) continue;
                            foreach (var o in env.Value.EnumerateObject())
                            {
                                if (o.Name == "default" && String(o.Value, $"{name}.{env.Name}.default", config) is string d) queue.DefaultByEnvironment[env.Name] = d;
                                else if (o.Name != "default") config.Warnings.Add(SettingsSections.QueueEnvironment.Unknown(o.Name, $"{name}.{env.Name}"));
                            }
                        }
                        break;
                    default:
                        config.Warnings.Add(SettingsSections.Queue.Unknown(p.Name));
                        break;
                }
            }
            if (!queue.Connections.ContainsKey(queue.Default))
                config.Warnings.Add($"queue.default names the connection '{queue.Default}', which isn't in queue.connections.");
        }

        private static void ReadHttp(JsonElement e, ProjectConfig config)
        {
            if (!Object(e, "http", config)) return;
            HttpSettings http = config.Http;
            foreach (var p in e.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "routes":
                        if (p.Value.ValueKind != JsonValueKind.Array)
                        {
                            config.Warnings.Add("http.routes should be a list of route files, e.g. [\"routes.kscript\", { \"file\": \"api.kscript\", \"prefix\": \"/api\", \"api\": true }].");
                            break;
                        }
                        http.Routes = new List<HttpSettings.RouteFile>();
                        foreach (JsonElement item in p.Value.EnumerateArray())
                        {
                            if (item.ValueKind == JsonValueKind.String)
                            {
                                http.Routes.Add(new HttpSettings.RouteFile { File = item.GetString() });
                                continue;
                            }
                            if (item.ValueKind != JsonValueKind.Object)
                            {
                                config.Warnings.Add("http.routes: each entry is a file name or { \"file\", \"prefix\", \"api\" }.");
                                continue;
                            }
                            var route = new HttpSettings.RouteFile();
                            foreach (var f in item.EnumerateObject())
                            {
                                switch (f.Name)
                                {
                                    case "file": route.File = String(f.Value, "http.routes[].file", config); break;
                                    case "prefix": route.Prefix = String(f.Value, "http.routes[].prefix", config) ?? string.Empty; break;
                                    case "api": route.Api = Bool(f.Value, "http.routes[].api", config) ?? false; break;
                                    default: config.Warnings.Add(SettingsSections.HttpRoute.Unknown(f.Name)); break;
                                }
                            }
                            if (string.IsNullOrWhiteSpace(route.File)) config.Warnings.Add("http.routes: an entry has no \"file\".");
                            else http.Routes.Add(route);
                        }
                        break;
                    case "middleware":
                        http.Middleware = Strings(p.Value, "http.middleware", config) ?? http.Middleware;
                        break;
                    case "groups":
                        if (!Object(p.Value, "http.groups", config)) break;
                        foreach (var g in p.Value.EnumerateObject())
                        {
                            List<string> names = Strings(g.Value, $"http.groups.{g.Name}", config);
                            if (names != null) http.Groups[g.Name] = names;
                        }
                        break;
                    case "views":
                        http.Views = String(p.Value, "http.views", config) ?? http.Views;
                        config.httpViewsSet = true;
                        break;
                    case "api_prefix":
                        http.ApiPrefix = String(p.Value, "http.api_prefix", config) ?? http.ApiPrefix;
                        break;
                    case "write_files":
                        http.WriteFiles = Bool(p.Value, "http.write_files", config) ?? http.WriteFiles;
                        break;
                    case "cors":
                        if (!Object(p.Value, "http.cors", config)) break;
                        foreach (var c in p.Value.EnumerateObject())
                        {
                            switch (c.Name)
                            {
                                case "origins": http.CorsOrigins = Strings(c.Value, "http.cors.origins", config) ?? http.CorsOrigins; break;
                                case "methods": http.CorsMethods = Strings(c.Value, "http.cors.methods", config) ?? http.CorsMethods; break;
                                case "headers": http.CorsHeaders = Strings(c.Value, "http.cors.headers", config) ?? http.CorsHeaders; break;
                                case "credentials": http.CorsCredentials = Bool(c.Value, "http.cors.credentials", config) ?? http.CorsCredentials; break;
                                default: config.Warnings.Add(SettingsSections.HttpCors.Unknown(c.Name)); break;
                            }
                        }
                        // A browser sends cookies with any site's request then, so every site could act as whoever is signed in.
                        if (http.CorsCredentials && http.CorsOrigins.Contains("*"))
                            config.Errors.Add("http.cors.credentials is true while http.cors.origins allows every site (\"*\"), so any website could make requests as the person signed in. List the sites that may, such as \"origins\": [\"https://app.example.com\"].");
                        break;
                    case "auth":
                        if (!Object(p.Value, "http.auth", config)) break;
                        foreach (var a in p.Value.EnumerateObject()) ReadAuth(a, http, config);
                        CheckPasskeySettings(http.Auth, config);
                        break;
                    case "throttle":
                        if (!Object(p.Value, "http.throttle", config)) break;
                        foreach (var t in p.Value.EnumerateObject())
                        {
                            switch (t.Name)
                            {
                                case "limit":
                                    if (t.Value.ValueKind == JsonValueKind.Number && t.Value.TryGetInt32(out int limit) && limit > 0) http.ThrottleLimit = limit;
                                    else config.Warnings.Add("http.throttle.limit should be a whole number above 0.");
                                    break;
                                case "seconds":
                                    if (t.Value.ValueKind == JsonValueKind.Number && t.Value.TryGetDouble(out double seconds) && seconds > 0) http.ThrottleSeconds = seconds;
                                    else config.Warnings.Add("http.throttle.seconds should be a number above 0.");
                                    break;
                                case "store":
                                    string store = t.Value.ValueKind == JsonValueKind.String ? t.Value.GetString() : null;
                                    if (store is "memory" or "file" or "database") http.ThrottleStore = store;
                                    else config.Warnings.Add("http.throttle.store should be memory, file or database.");
                                    break;
                                default: config.Warnings.Add(SettingsSections.HttpThrottle.Unknown(t.Name)); break;
                            }
                        }
                        break;
                    case "openapi":
                        ReadOpenApi(p.Value, http.OpenApi, config);
                        break;
                    case "headers":
                        if (p.Value.ValueKind == JsonValueKind.Object && p.Value.EnumerateObject().All(h => h.Value.ValueKind == JsonValueKind.String &&
                                h.Name.Length > 0 && h.Name.All(c => c is > ' ' and <= '~' and not ':') && !h.Value.GetString().Any(char.IsControl)))
                            foreach (var h in p.Value.EnumerateObject()) http.Headers[h.Name] = h.Value.GetString();
                        else config.Warnings.Add("http.headers should map header names to text, such as { \"X-Frame-Options\": \"DENY\" }.");
                        break;
                    case "proxy":
                        if (p.Value.ValueKind != JsonValueKind.Object) { config.Warnings.Add("http.proxy should be an object: { \"secret_env\": \"PROXY_SECRET\" }."); break; }
                        foreach (var x in p.Value.EnumerateObject())
                        {
                            string text = x.Value.ValueKind == JsonValueKind.String ? x.Value.GetString() : null;
                            if (x.Name == "secret_env" && !string.IsNullOrEmpty(text)) http.ProxySecretEnv = text;
                            else if (x.Name == "header" && !string.IsNullOrEmpty(text)) http.ProxyHeader = text;
                            else config.Warnings.Add($"http.proxy.{x.Name} isn't a setting. The settings are secret_env and header, both text.");
                        }
                        break;
                    case "outbound":
                        if (!Object(p.Value, "http.outbound", config)) break;
                        foreach (var o in p.Value.EnumerateObject())
                        {
                            if (o.Name == "allow") http.OutboundAllow = Strings(o.Value, "http.outbound.allow", config) ?? http.OutboundAllow;
                            else config.Warnings.Add(SettingsSections.HttpOutbound.Unknown(o.Name));
                        }
                        break;
                    case "timeout":
                        if (p.Value.ValueKind == JsonValueKind.False) http.Timeout = null;
                        else if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDouble(out double seconds) && seconds > 0 && seconds <= 86400)
                            http.Timeout = TimeSpan.FromSeconds(seconds);
                        else config.Warnings.Add("http.timeout should be a number of seconds from 1 to 86400 (such as 120), or false for no limit.");
                        break;
                    case "body_limit":
                        if (Bytes(p.Value) is long bodyLimit) http.BodyLimit = bodyLimit;
                        else config.Warnings.Add("http.body_limit should be a number of bytes, or text such as \"1MB\" or \"500KB\".");
                        break;
                    case "upload_limit":
                        if (Bytes(p.Value) is long uploadLimit) http.UploadLimit = uploadLimit;
                        else config.Warnings.Add("http.upload_limit should be a number of bytes, or text such as \"8MB\" or \"500KB\".");
                        break;
                    default:
                        config.Warnings.Add(SettingsSections.Http.Unknown(p.Name));
                        break;
                }
            }
        }

        private static void ReadOpenApi(JsonElement e, OpenApiSettings openApi, ProjectConfig config)
        {
            if (e.ValueKind == JsonValueKind.True || e.ValueKind == JsonValueKind.False)
            {
                openApi.Enabled = e.ValueKind == JsonValueKind.True;
                return;
            }
            if (!Object(e, "http.openapi", config)) return;
            foreach (var o in e.EnumerateObject())
            {
                switch (o.Name)
                {
                    case "enabled": openApi.Enabled = Bool(o.Value, "http.openapi.enabled", config) ?? openApi.Enabled; break;
                    case "title": openApi.Title = String(o.Value, "http.openapi.title", config) ?? openApi.Title; break;
                    case "version": openApi.Version = String(o.Value, "http.openapi.version", config) ?? openApi.Version; break;
                    case "description": openApi.Description = String(o.Value, "http.openapi.description", config) ?? openApi.Description; break;
                    case "file": openApi.File = String(o.Value, "http.openapi.file", config) ?? openApi.File; break;
                    case "routes":
                        string routes = String(o.Value, "http.openapi.routes", config);
                        if (routes != null && OpenApiSettings.RouteChoices.Contains(routes)) openApi.Routes = routes;
                        else if (routes != null) config.Warnings.Add($"http.openapi.routes should be {string.Join(", ", OpenApiSettings.RouteChoices)}, not '{routes}'.");
                        break;
                    default:
                        config.Warnings.Add(SettingsSections.HttpOpenApi.Unknown(o.Name));
                        break;
                }
            }
        }

        private static void CheckPasskeySettings(AuthSettings auth, ProjectConfig config)
        {
            if (auth.PasskeyOrigin == null)
            {
                if (auth.PasskeyRpId != null) config.Warnings.Add("http.auth.passkey_rp_id needs http.auth.passkey_origin.");
                return;
            }
            if (!Uri.TryCreate(auth.PasskeyOrigin, UriKind.Absolute, out var origin) ||
                !(origin.Scheme == "https" || (origin.Scheme == "http" && origin.Host == "localhost")) ||
                origin.UserInfo.Length > 0 || origin.HostNameType != UriHostNameType.Dns ||
                origin.AbsolutePath != "/" || origin.Query.Length > 0 || origin.Fragment.Length > 0)
            {
                config.Warnings.Add("http.auth.passkey_origin must be an HTTPS origin such as https://accounts.example.com, or http://localhost with an optional port.");
                auth.PasskeyOrigin = null;
                return;
            }
            auth.PasskeyOrigin = origin.GetLeftPart(UriPartial.Authority);
            if (auth.PasskeyRpId == null) return;
            string rp = auth.PasskeyRpId.ToLowerInvariant();
            if (Uri.CheckHostName(rp) != UriHostNameType.Dns ||
                !(origin.Host == rp || (rp.Contains('.') && origin.Host.EndsWith("." + rp, StringComparison.Ordinal))))
            {
                config.Warnings.Add("http.auth.passkey_rp_id must be the origin's domain or a parent domain.");
                auth.PasskeyOrigin = null;
                return;
            }
            auth.PasskeyRpId = rp;
        }

        private static void ReadAuth(JsonProperty a, HttpSettings http, ProjectConfig config)
        {
            AuthSettings auth = http.Auth;
            string name = "http.auth." + a.Name;
            switch (a.Name)
            {
                case "token_env": http.AuthTokenEnv = String(a.Value, name, config) ?? http.AuthTokenEnv; break;
                case "login": auth.Login = String(a.Value, name, config) ?? auth.Login; break;
                case "home": auth.Home = String(a.Value, name, config) ?? auth.Home; break;
                case "folder": auth.Folder = String(a.Value, name, config) ?? auth.Folder; break;
                case "users": auth.Users = String(a.Value, name, config) ?? auth.Users; break;
                case "passkey_origin": auth.PasskeyOrigin = String(a.Value, name, config); break;
                case "passkey_signup": auth.PasskeySignup = Bool(a.Value, name, config) ?? false; break;
                case "passkey_rp_id": auth.PasskeyRpId = String(a.Value, name, config); break;
                case "cookie": auth.Cookie = String(a.Value, name, config) ?? auth.Cookie; break;
                case "secure": auth.Secure = Bool(a.Value, name, config) ?? auth.Secure; break;
                case "csrf": auth.Csrf = Bool(a.Value, name, config) ?? auth.Csrf; break;
                case "sessions":
                    string kind = String(a.Value, name, config);
                    if (kind is "file" or "memory" or "database") auth.Sessions = kind;
                    else if (kind != null) config.Warnings.Add($"{name} should be file, memory or database.");
                    break;
                case "passkeys":
                    string where = String(a.Value, name, config);
                    if (where is "file" or "database") auth.Passkeys = where;
                    else if (where != null) config.Warnings.Add($"{name} should be file or database.");
                    break;
                case "passkey_remember": auth.PasskeyRemember = Bool(a.Value, name, config) ?? auth.PasskeyRemember; break;
                case "provider": auth.Provider = ReadProvider(a.Value, name, config); break;
                case "sign_in_with": auth.SignInWith = ReadSignInWith(a.Value, name, config); break;
                case "confirm_within": auth.ConfirmWithin = Duration(a.Value, name, config) ?? auth.ConfirmWithin; break;
                case "auto_create": auth.AutoCreate = Bool(a.Value, name, config) ?? auth.AutoCreate; break;
                case "same_site":
                    string site = String(a.Value, name, config);
                    string known = AuthSettings.SameSiteValues.FirstOrDefault(v => string.Equals(v, site, StringComparison.OrdinalIgnoreCase));
                    if (known != null) auth.SameSite = known;
                    else if (site != null) config.Warnings.Add($"{name} should be Lax, Strict or None.");
                    break;
                case "attempts":
                    if (a.Value.ValueKind == JsonValueKind.Number && a.Value.TryGetInt32(out int attempts) && attempts > 0) auth.Attempts = attempts;
                    else config.Warnings.Add($"{name} should be a whole number above 0.");
                    break;
                case "lifetime": auth.Lifetime = Duration(a.Value, name, config) ?? auth.Lifetime; break;
                case "remember": auth.Remember = Duration(a.Value, name, config) ?? auth.Remember; break;
                case "lockout": auth.Lockout = Duration(a.Value, name, config) ?? auth.Lockout; break;
                case "reset_lifetime": auth.ResetLifetime = Duration(a.Value, name, config) ?? auth.ResetLifetime; break;
                case "guest_lifetime": auth.GuestLifetime = Duration(a.Value, name, config) ?? auth.GuestLifetime; break;
                case "guest_cookie": auth.GuestCookie = String(a.Value, name, config) ?? auth.GuestCookie; break;
                case "adopt_guest": auth.AdoptGuest = Bool(a.Value, name, config) ?? auth.AdoptGuest; break;
                default:
                    config.Warnings.Add(SettingsSections.Auth.Unknown(a.Name));
                    break;
            }
        }

        private static ProviderSettings ReadProvider(JsonElement e, string name, ProjectConfig config)
        {
            if (e.ValueKind == JsonValueKind.False || e.ValueKind == JsonValueKind.Null) return null;
            var provider = new ProviderSettings();
            if (e.ValueKind == JsonValueKind.True) return provider;
            if (!Object(e, name, config)) return null;
            foreach (var p in e.EnumerateObject())
            {
                string field = name + "." + p.Name;
                switch (p.Name)
                {
                    case "issuer": provider.Issuer = String(p.Value, field, config)?.TrimEnd('/'); break;
                    case "keys_env": provider.KeysEnv = String(p.Value, field, config) ?? provider.KeysEnv; break;
                    case "clients": provider.Clients = String(p.Value, field, config) ?? provider.Clients; break;
                    case "interaction": provider.Interaction = String(p.Value, field, config)?.TrimEnd('/') ?? provider.Interaction; break;
                    case "logout_page": provider.LogoutPage = String(p.Value, field, config) ?? provider.LogoutPage; break;
                    case "logged_out_page": provider.LoggedOutPage = String(p.Value, field, config) ?? provider.LoggedOutPage; break;
                    case "error_page": provider.ErrorPage = String(p.Value, field, config) ?? provider.ErrorPage; break;
                    case "subject": provider.Subject = String(p.Value, field, config) ?? provider.Subject; break;
                    case "code_lifetime": provider.CodeLifetime = Duration(p.Value, field, config) ?? provider.CodeLifetime; break;
                    case "access_token_lifetime": provider.AccessTokenLifetime = Duration(p.Value, field, config) ?? provider.AccessTokenLifetime; break;
                    case "id_token_lifetime": provider.IdTokenLifetime = Duration(p.Value, field, config) ?? provider.IdTokenLifetime; break;
                    case "interaction_lifetime": provider.InteractionLifetime = Duration(p.Value, field, config) ?? provider.InteractionLifetime; break;
                    case "grant_lifetime": provider.GrantLifetime = Duration(p.Value, field, config) ?? provider.GrantLifetime; break;
                    case "auth_limit":
                        if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out int authLimit) && authLimit >= 0) provider.AuthLimit = authLimit;
                        else config.Warnings.Add($"{field} should be how many requests a minute one address may make to /auth, such as 60, or 0 for no limit.");
                        break;
                    case "ui_locales":
                        if (p.Value.ValueKind == JsonValueKind.Array && p.Value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String))
                            provider.UiLocales = p.Value.EnumerateArray().Select(v => v.GetString()).ToList();
                        else config.Warnings.Add($"{field} should be a list of language tags, such as [\"en-GB\", \"fr\"].");
                        break;
                    case "scopes":
                        if (p.Value.ValueKind == JsonValueKind.Object && p.Value.EnumerateObject().All(s => s.Name != "openid" &&
                            s.Value.ValueKind == JsonValueKind.Array && s.Value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String)))
                            provider.Scopes = p.Value.EnumerateObject().ToDictionary(s => s.Name, s => s.Value.EnumerateArray().Select(v => v.GetString()).ToList());
                        else config.Warnings.Add($"{field} should map each scope but openid to the user fields it gives, such as {{\"profile\": [\"name\"]}}.");
                        break;
                    default:
                        config.Warnings.Add($"{field} isn't a setting. The settings are issuer, keys_env, clients, interaction, logout_page, logged_out_page, error_page, subject, scopes, ui_locales, auth_limit and the *_lifetime ones.");
                        break;
                }
            }
            return provider;
        }

        private static SignInWithSettings ReadSignInWith(JsonElement e, string name, ProjectConfig config)
        {
            if (e.ValueKind == JsonValueKind.Null || !Object(e, name, config)) return null;
            var settings = new SignInWithSettings();
            foreach (var p in e.EnumerateObject())
            {
                string field = name + "." + p.Name;
                switch (p.Name)
                {
                    case "issuer": settings.Issuer = String(p.Value, field, config)?.TrimEnd('/'); break;
                    case "client_id": settings.ClientId = String(p.Value, field, config); break;
                    case "secret_env": settings.SecretEnv = String(p.Value, field, config) ?? settings.SecretEnv; break;
                    case "redirect_uri": settings.RedirectUri = String(p.Value, field, config); break;
                    case "logout_redirect_uri": settings.LogoutRedirectUri = String(p.Value, field, config); break;
                    case "lifetime": settings.Lifetime = Duration(p.Value, field, config) ?? settings.Lifetime; break;
                    case "scopes":
                        if (p.Value.ValueKind == JsonValueKind.Array && p.Value.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String))
                            settings.Scopes = p.Value.EnumerateArray().Select(v => v.GetString()).Where(s => s != "openid").ToList();
                        else config.Warnings.Add($"{field} should be a list of scopes beyond openid, such as [\"profile\"].");
                        break;
                    default:
                        config.Warnings.Add($"{field} isn't a setting. The settings are issuer, client_id, secret_env, redirect_uri, logout_redirect_uri, scopes and lifetime.");
                        break;
                }
            }
            if (!AbsoluteUri(settings.Issuer, localHttp: true)) config.Warnings.Add($"{name}.issuer must be the provider's https address, such as \"https://accounts.example.com\".");
            if (string.IsNullOrWhiteSpace(settings.ClientId)) config.Warnings.Add($"{name}.client_id is needed: the id the provider knows this app by.");
            if (!AbsoluteUri(settings.RedirectUri, localHttp: true)) config.Warnings.Add($"{name}.redirect_uri must be this app's full callback address, such as \"https://app.example.com/auth/callback\".");
            if (settings.LogoutRedirectUri != null && !AbsoluteUri(settings.LogoutRedirectUri, localHttp: true)) config.Warnings.Add($"{name}.logout_redirect_uri must be a full address.");
            return settings;
        }

        /// <summary>An absolute https address, or http for localhost when <paramref name="localHttp"/>.</summary>
        internal static bool AbsoluteUri(string text, bool localHttp) =>
            Uri.TryCreate(text, UriKind.Absolute, out Uri uri) && (uri.Scheme == Uri.UriSchemeHttps || (localHttp && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));

        /// <summary>A size in bytes: a whole number of bytes, or text such as "500KB", "8MB" or "1GB" (each 1024 of the one before). Null if it isn't above 0.</summary>
        public static long? Bytes(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Number) return e.TryGetInt64(out long n) && n > 0 ? n : null;
            if (e.ValueKind != JsonValueKind.String) return null;
            var match = System.Text.RegularExpressions.Regex.Match(e.GetString().Trim(), @"^(\d+(?:\.\d+)?)\s*(B|KB|MB|GB|KIB|MIB|GIB)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!match.Success) return null;
            double scale = match.Groups[2].Value.ToUpperInvariant() switch { "KB" or "KIB" => 1024d, "MB" or "MIB" => 1024d * 1024, "GB" or "GIB" => 1024d * 1024 * 1024, _ => 1 };
            double bytes = double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * scale;
            return bytes >= 1 && bytes < long.MaxValue ? (long)bytes : null;
        }

        /// <summary>A length of time in seconds: a number of seconds, or text such as "500ms", "90s", "15m", "1h30m", "30d" or "1w".</summary>
        private static double? Duration(JsonElement e, string name, ProjectConfig config)
        {
            if (e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out double n) && n > 0) return n;
            if (e.ValueKind == JsonValueKind.String && Seconds(e.GetString()) is double seconds) return seconds;
            config.Warnings.Add($"{name} should be a number of seconds, or text such as \"15m\", \"2h\" or \"30d\".");
            return null;
        }

        /// <summary>
        /// Seconds in text such as "90", "90s", "500ms", "15m" or "1h30m"; null if it isn't a length of time above 0.
        /// Read by the same rule as a duration in a script, so the file and the command line accept what scripts do.
        /// </summary>
        public static double? Seconds(string text) =>
            KScript.Runtime.Duration.TrySeconds(text, out double seconds) && seconds > 0 ? seconds : null;

        private static bool? Bool(JsonElement e, string name, ProjectConfig config)
        {
            if (e.ValueKind == JsonValueKind.True) return true;
            if (e.ValueKind == JsonValueKind.False) return false;
            config.Warnings.Add($"{name} should be true or false.");
            return null;
        }
    }
}

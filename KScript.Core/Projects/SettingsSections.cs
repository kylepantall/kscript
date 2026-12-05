using System;
using System.Collections.Generic;
using System.Linq;

namespace KScript.Projects
{
    /// <summary>
    /// One object in kscript.json and the settings it holds, such as <c>serve</c> with root, port and host. The reader
    /// warns about a key that isn't one of them, naming the ones that are, and the editor schema
    /// (editors/vscode/schemas/kscript.schema.json) lists the same keys, which a test checks.
    /// </summary>
    public sealed class SettingsSection
    {
        public SettingsSection(string path, string schemaPath, params string[] keys)
        {
            Path = path;
            SchemaPath = schemaPath;
            Keys = KScript.Runtime.Conventions.Settings(path, keys.Where(k => !k.StartsWith('$')).ToArray()).Concat(keys.Where(k => k.StartsWith('$'))).ToArray();
        }

        /// <summary>Where the section is in kscript.json, as the warnings name it: <c>http.cors</c>, or empty for the top level.</summary>
        public string Path { get; }

        /// <summary>
        /// Where the section's keys are in the schema: properties are named by <c>/</c>, <c>*</c> is any key of a map
        /// (its additionalProperties) and <c>[]</c> an item of an array. Null when the schema doesn't spell them out.
        /// </summary>
        public string SchemaPath { get; }

        /// <summary>The settings the section holds, in the order the warning lists them.</summary>
        public IReadOnlyList<string> Keys { get; }

        public bool Has(string key) => Keys.Contains(key, StringComparer.Ordinal);

        /// <summary>The warning for a key the section doesn't hold; <paramref name="where"/> names the section when it is one of several (queue.connections.db).</summary>
        public string Unknown(string key, string where = null)
        {
            where ??= Path;
            var shown = Keys.Where(k => !k.StartsWith('$')).ToList();
            string expected = shown.Count == 1 ? shown[0] : string.Join(", ", shown.Take(shown.Count - 1)) + " or " + shown[^1];
            return $"unknown setting '{(where.Length == 0 ? key : where + "." + key)}' (expected {expected}).";
        }
    }

    /// <summary>The sections of kscript.json the reader knows, each with its keys (see <see cref="SettingsSection"/>).</summary>
    public static class SettingsSections
    {
        public static readonly SettingsSection Root = new("", "",
            "$schema", "name", "kscript", "jit", "timezone", "standard", "strict", "packages", "extensions", "natives", "paths", "types", "serve", "http", "queue", "lint", "test", "config", "format", "agents", "make", "app", "library", "libraries");

        public static readonly SettingsSection Agents = new("agents", "agents", "merge");

        public static readonly SettingsSection Make = new("make", "make", "syntax");

        public static readonly SettingsSection App = new("app", "app", "main", "main_function", "name", "id", "version", "icon", "user_config");

        public static readonly SettingsSection Serve = new("serve", "serve", "root", "public", "port", "host", "docs", "docs_port", "docker");

        public static readonly SettingsSection ServeDocker = new("serve.docker", "serve/docker", "enabled", "build", "compose_file", "service", "mount");

        public static readonly SettingsSection Lint = new("lint", "lint", "include", "exclude", "rules", "warnings_as_errors");

        public static readonly SettingsSection Test = new("test", "test", "include", "exclude", "timeout", "packages", "env", "database");

        public static readonly SettingsSection Format = new("format", "format", "enabled", "rules", "indent", "tab_width", "print_width", "max_blank_lines", "end_of_line", "preserve", "include", "exclude");

        public static readonly SettingsSection Http = new("http", "http", "routes", "middleware", "groups", "views", "api_prefix", "write_files", "cors", "auth", "throttle", "upload_limit", "body_limit", "headers", "proxy", "openapi", "timeout", "outbound");

        public static readonly SettingsSection HttpRoute = new("http.routes[]", "http/routes/[]/oneOf1", "file", "prefix", "api");

        public static readonly SettingsSection HttpCors = new("http.cors", "http/cors", "origins", "methods", "headers", "credentials");

        public static readonly SettingsSection HttpOutbound = new("http.outbound", "http/outbound", "allow");

        public static readonly SettingsSection HttpThrottle = new("http.throttle", "http/throttle", "limit", "seconds", "store");

        public static readonly SettingsSection HttpOpenApi = new("http.openapi", "http/openapi/oneOf1", "enabled", "title", "version", "description", "routes", "file");

        public static readonly SettingsSection Queue = new("queue", "queue", "default", "connections", "queues", "failed", "worker", "env");

        public static readonly SettingsSection QueueConnection = new("queue.connections.*", "queue/connections/*", "driver", "path", "connection", "url_env", "tables", "auto_create");

        public static readonly SettingsSection QueueTables = new("queue.connections.*.tables", "queue/connections/*/tables", "jobs", "failed", "locks", "batches");

        public static readonly SettingsSection QueueFailed = new("queue.failed", "queue/failed", "keep");

        public static readonly SettingsSection QueueWorker = new("queue.worker", "queue/worker", "concurrency", "sleep");

        public static readonly SettingsSection QueueEnvironment = new("queue.env.*", "queue/env/*", "default");

        public static readonly SettingsSection Auth = new("http.auth", "http/auth",
            "token_env", "login", "home", "sessions", "auto_create", "folder", "users", "lifetime", "remember", "cookie", "secure", "same_site", "csrf", "attempts", "lockout", "reset_lifetime", "passkey_origin", "passkey_rp_id", "passkey_signup", "passkey_remember", "passkeys", "confirm_within", "provider", "sign_in_with", "guest_lifetime", "guest_cookie", "adopt_guest");

        /// <summary>Every section, for the schema check.</summary>
        public static readonly IReadOnlyList<SettingsSection> All = new[]
        {
            Root, Agents, Make, App, Serve, ServeDocker, Lint, Test, Format, Http, HttpRoute, HttpCors, HttpOutbound, HttpThrottle, HttpOpenApi,
            Queue, QueueConnection, QueueTables, QueueFailed, QueueWorker, QueueEnvironment, Auth,
        };
    }
}

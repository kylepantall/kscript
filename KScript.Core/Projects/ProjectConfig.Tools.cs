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
        private static void ReadServe(JsonElement e, ProjectConfig config)
        {
            if (!Object(e, "serve", config)) return;
            foreach (var p in e.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "root":
                        config.Serve.Root = String(p.Value, "serve.root", config) ?? ".";
                        break;
                    case "public":
                        config.Serve.Public = String(p.Value, "serve.public", config);
                        break;
                    case "port":
                        if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out int port) && port > 0 && port < 65536) config.Serve.Port = port;
                        else config.Warnings.Add($"serve.port should be a number from 1 to 65535.");
                        break;
                    case "host":
                        config.Serve.Host = String(p.Value, "serve.host", config) ?? "localhost";
                        break;
                    case "docs":
                        config.Serve.Docs = Bool(p.Value, "serve.docs", config) ?? false;
                        break;
                    case "docs_port":
                        if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out int docsPort) && docsPort > 0 && docsPort < 65536) config.Serve.DocsPort = docsPort;
                        else config.Warnings.Add($"serve.docs_port should be a number from 1 to 65535.");
                        break;
                    case "docker":
                        ReadDockerServe(p.Value, config);
                        break;
                    default:
                        config.Warnings.Add(SettingsSections.Serve.Unknown(p.Name));
                        break;
                }
            }
        }

        private static void ReadDockerServe(JsonElement value, ProjectConfig config)
        {
            var docker = config.Serve.Docker;
            if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                docker.Enabled = value.GetBoolean();
                return;
            }
            if (value.ValueKind == JsonValueKind.String && value.GetString() == "auto")
            {
                docker.Enabled = null;
                return;
            }
            if (!Object(value, "serve.docker", config)) return;
            docker.Enabled = true;
            foreach (var property in value.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "enabled":
                        docker.Enabled = property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() == "auto"
                            ? null : Bool(property.Value, "serve.docker.enabled", config) ?? false;
                        break;
                    case "build":
                        docker.Build = Bool(property.Value, "serve.docker.build", config) ?? true;
                        break;
                    case "compose_file":
                        docker.ComposeFile = String(property.Value, "serve.docker.compose_file", config);
                        break;
                    case "service":
                        docker.Service = String(property.Value, "serve.docker.service", config) ?? "app";
                        break;
                    case "mount":
                        docker.Mount = property.Value.ValueKind == JsonValueKind.Null
                            ? null : String(property.Value, "serve.docker.mount", config) ?? "/app";
                        break;
                    default:
                        config.Warnings.Add(SettingsSections.ServeDocker.Unknown(property.Name));
                        break;
                }
            }
        }

        /// <summary>
        /// Settings that were renamed (kscript.json keys are snake_case). An old name is an error that says what to
        /// write instead, never a second spelling.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> RetiredSettings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["lint.warningsAsErrors"] = "lint.warnings_as_errors",
            ["format.tabWidth"] = "format.tab_width",
            ["format.printWidth"] = "format.print_width",
            ["format.maxBlankLines"] = "format.max_blank_lines",
            ["format.endOfLine"] = "format.end_of_line",
            ["format.rules.statementPerLine"] = "format.rules.statement_per_line",
            ["format.rules.tidyTags"] = "format.rules.tidy_tags",
            ["format.rules.wrapAttributes"] = "format.rules.wrap_attributes",
            ["format.rules.trimTrailingWhitespace"] = "format.rules.trim_trailing_whitespace",
            ["format.rules.collapseBlankLines"] = "format.rules.collapse_blank_lines",
            ["format.rules.finalNewline"] = "format.rules.final_newline",
            ["format.rules.braceStyle"] = "format.rules.brace_style",
            ["format.rules.wrapStrings"] = "format.rules.wrap_strings",
            ["format.rules.wrapChains"] = "format.rules.wrap_chains",
            ["format.rules.wrapBodies"] = "format.rules.wrap_bodies",
            ["format.rules.wrapComments"] = "format.rules.wrap_comments",
            ["make.format"] = "make.syntax",
        };

        /// <summary>Fails with "x was renamed to y" when <paramref name="setting"/> is an old name.</summary>
        private static void RefuseRetired(string setting)
        {
            if (RetiredSettings.TryGetValue(setting, out string now))
                throw new ProjectConfigException($"'{setting}' was renamed to '{now}'. Settings in kscript.json are written in snake_case.");
        }

        private static void ReadLint(JsonElement e, ProjectConfig config)
        {
            if (!Object(e, "lint", config)) return;
            foreach (var p in e.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "include" when config.readingStandard:
                    case "exclude" when config.readingStandard:
                        config.Warnings.Add($"lint.{p.Name} belongs in the project's kscript.json, not in a standard.");
                        break;
                    case "include":
                        config.Lint.Include = Strings(p.Value, "lint.include", config) ?? config.Lint.Include;
                        config.Set("lint.include");
                        break;
                    case "exclude":
                        config.Lint.Exclude = Strings(p.Value, "lint.exclude", config) ?? config.Lint.Exclude;
                        config.Set("lint.exclude");
                        break;
                    case "warnings_as_errors":
                        if (p.Value.ValueKind == JsonValueKind.True || p.Value.ValueKind == JsonValueKind.False)
                        {
                            config.Lint.WarningsAsErrors = p.Value.GetBoolean();
                            config.Set("lint.warnings_as_errors");
                        }
                        else config.Warnings.Add($"lint.warnings_as_errors should be true or false.");
                        break;
                    case "rules":
                        if (!Object(p.Value, "lint.rules", config)) break;
                        foreach (var rule in p.Value.EnumerateObject())
                        {
                            string value = rule.Value.ValueKind == JsonValueKind.String ? rule.Value.GetString().Trim().ToLowerInvariant() : null;
                            if (value == "information") value = "info";
                            if (value == null || !Severities.Contains(value))
                                config.Warnings.Add($"lint.rules.{rule.Name} should be one of {string.Join(", ", Severities)}.");
                            else if (!Regex.IsMatch(rule.Name, @"^KS\d{0,4}\*?$", RegexOptions.IgnoreCase))
                                config.Warnings.Add($"lint.rules key '{rule.Name}' should be a code such as KS3003, or a prefix such as KS3*.");
                            else
                                config.SetRule(rule.Name, value);
                        }
                        break;
                    default:
                        RefuseRetired("lint." + p.Name);
                        config.Warnings.Add(SettingsSections.Lint.Unknown(p.Name));
                        break;
                }
            }
        }

        private static void ReadTest(JsonElement e, ProjectConfig config)
        {
            if (!Object(e, "test", config)) return;
            foreach (var p in e.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "include":
                        config.Test.Include = Strings(p.Value, "test.include", config) ?? config.Test.Include;
                        break;
                    case "exclude":
                        config.Test.Exclude = Strings(p.Value, "test.exclude", config) ?? config.Test.Exclude;
                        break;
                    case "timeout":
                        if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDouble(out double seconds) && seconds >= 0) config.Test.Timeout = seconds;
                        else config.Warnings.Add("test.timeout should be a number of seconds (0 for no limit).");
                        break;
                    case "packages":
                        config.Test.Packages = Strings(p.Value, "test.packages", config, "[\"KScript.Test\"]", "package names") ?? config.Test.Packages;
                        foreach (string package in config.Test.Packages)
                        {
                            if (!KScript.Runtime.PackageRegistry.Default.IsKnown(package))
                                config.Warnings.Add($"test.packages: there is no package '{package}'.");
                        }
                        break;
                    case "env":
                        if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString().Trim().Length > 0) config.Test.Env = p.Value.GetString().Trim();
                        else config.Warnings.Add("test.env should be the name of an environment, such as \"test\".");
                        break;
                    case "database":
                        string database = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString().Trim() : null;
                        if (TestSettings.DatabaseChoices.Contains(database)) config.Test.Database = database;
                        else config.Warnings.Add("test.database should be memory or config.");
                        break;
                    default:
                        config.Warnings.Add(SettingsSections.Test.Unknown(p.Name));
                        break;
                }
            }
        }

        /// <summary>The "config" section holds the app's own settings ($config), so any names are allowed.</summary>
        private static void ReadConfig(JsonElement e, ProjectConfig config)
        {
            if (!Object(e, "config", config)) return;
            if (OldConfigFiles(e) is string problem)
            {
                // The section is free-form now, so the old list would be read as a value and the files silently skipped.
                config.Warnings.Add(problem);
                config.Errors.Add(problem);
            }
        }

        /// <summary>
        /// The message for the shape before 0.35, <c>"config": { "files": ["config/config.kscript", ".env?"] }</c>, or null.
        /// Only a list of file names counts, so an app's own "files" setting of another shape is left alone.
        /// </summary>
        internal static string OldConfigFiles(JsonElement e)
        {
            if (!e.TryGetProperty("files", out JsonElement files) || files.ValueKind != JsonValueKind.Array || files.GetArrayLength() == 0) return null;
            var names = new List<string>();
            foreach (JsonElement item in files.EnumerateArray())
            {
                string name = item.ValueKind == JsonValueKind.String ? item.GetString().Trim().TrimEnd('?') : null;
                if (string.IsNullOrEmpty(name) || !(name.Contains('.') || name.Contains('/'))) return null;
                names.Add(name);
            }
            var moves = new List<string>();
            foreach (string name in names)
            {
                string file = Path.GetFileName(name.Replace('\\', '/'));
                if (file.StartsWith(".env", StringComparison.Ordinal)) moves.Add($"{name} is read on its own, for @env()");
                else if (file.EndsWith(".kscript", StringComparison.Ordinal) || file.EndsWith(".ks.xml", StringComparison.Ordinal))
                    moves.Add(name is "config.kscript" or "config.ks.xml"
                        ? $"{name} beside kscript.json is read on its own"
                        : $"move {name} beside kscript.json as {(file.EndsWith(".ks.xml", StringComparison.Ordinal) ? "config.ks.xml" : "config.kscript")}");
                else if (file.EndsWith(".yaml", StringComparison.Ordinal) || file.EndsWith(".yml", StringComparison.Ordinal))
                    moves.Add($"YAML config was removed, so move the values in {name} into this \"config\" section");
                else moves.Add($"move the values in {name} into this \"config\" section (or kscript.<env>.json's, for one environment)");
            }
            return $"config.files was removed in 0.35, so none of these files is loaded and the app runs on its defaults: {string.Join("; ", moves)}. Then delete config.files.";
        }


        private static void ReadFormat(JsonElement e, ProjectConfig config)
        {
            if (!Object(e, "format", config)) return;
            foreach (var p in e.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "indent":
                        if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out int size) && size >= 1 && size <= 16)
                        {
                            config.Format.IndentSize = size;
                            config.Format.UseTabs = false;
                            config.Set("format.indent");
                        }
                        else if (p.Value.ValueKind == JsonValueKind.String && string.Equals(p.Value.GetString().Trim(), "tab", StringComparison.OrdinalIgnoreCase))
                        {
                            config.Format.UseTabs = true;
                            config.Set("format.indent");
                        }
                        else config.Warnings.Add("format.indent should be a number of spaces from 1 to 16, or \"tab\".");
                        break;
                    case "tab_width":
                        if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out int tab) && tab >= 1 && tab <= 16) { config.Format.IndentSize = tab; config.Set("format.tab_width"); }
                        else config.Warnings.Add("format.tab_width should be a number from 1 to 16.");
                        break;
                    case "print_width":
                        if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out int width) && width >= 20) { config.Format.PrintWidth = width; config.Set("format.print_width"); }
                        else config.Warnings.Add("format.print_width should be a number of columns (20 or more).");
                        break;
                    case "max_blank_lines":
                        if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out int blank) && blank >= 0) { config.Format.MaxBlankLines = blank; config.Set("format.max_blank_lines"); }
                        else config.Warnings.Add("format.max_blank_lines should be 0 or more.");
                        break;
                    case "end_of_line":
                        string eol = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString().Trim().ToLowerInvariant() : null;
                        if (eol == "auto" || eol == "lf" || eol == "crlf") { config.Format.EndOfLine = eol; config.Set("format.end_of_line"); }
                        else config.Warnings.Add("format.end_of_line should be \"auto\", \"lf\" or \"crlf\".");
                        break;
                    case "enabled":
                        if (p.Value.ValueKind == JsonValueKind.True || p.Value.ValueKind == JsonValueKind.False) { config.Format.Enabled = p.Value.GetBoolean(); config.Set("format.enabled"); }
                        else config.Warnings.Add("format.enabled should be true or false.");
                        break;
                    case "rules":
                        if (!Object(p.Value, "format.rules", config)) break;
                        foreach (var rule in p.Value.EnumerateObject())
                        {
                            bool? on = rule.Value.ValueKind switch
                            {
                                JsonValueKind.True => true,
                                JsonValueKind.False => false,
                                JsonValueKind.String when string.Equals(rule.Value.GetString().Trim(), "on", StringComparison.OrdinalIgnoreCase) => true,
                                JsonValueKind.String when string.Equals(rule.Value.GetString().Trim(), "off", StringComparison.OrdinalIgnoreCase) => false,
                                _ => null,
                            };
                            string known = FormatSettings.RuleNames.FirstOrDefault(n => string.Equals(n, rule.Name, StringComparison.OrdinalIgnoreCase));
                            if (known == null) RefuseRetired("format.rules." + rule.Name);
                            if (known == null)
                                config.Warnings.Add($"format.rules: there is no rule '{rule.Name}'. Rules: {string.Join(", ", FormatSettings.RuleNames)}.");
                            else if (on == null)
                                config.Warnings.Add($"format.rules.{rule.Name} should be true or false (or \"on\" / \"off\").");
                            else
                            {
                                config.Format.Rules[known] = on.Value;
                                config.Set("format.rules." + known);
                            }
                        }
                        break;
                    case "preserve":
                        config.Format.Preserve = Strings(p.Value, "format.preserve", config) ?? config.Format.Preserve;
                        config.Set("format.preserve");
                        break;
                    case "include" when config.readingStandard:
                    case "exclude" when config.readingStandard:
                        config.Warnings.Add($"format.{p.Name} belongs in the project's kscript.json, not in a standard.");
                        break;
                    case "include":
                        config.Format.Include = Strings(p.Value, "format.include", config) ?? config.Format.Include;
                        config.Set("format.include");
                        break;
                    case "exclude":
                        config.Format.Exclude = Strings(p.Value, "format.exclude", config) ?? config.Format.Exclude;
                        config.Set("format.exclude");
                        break;
                    default:
                        RefuseRetired("format." + p.Name);
                        config.Warnings.Add(SettingsSections.Format.Unknown(p.Name));
                        break;
                }
            }
        }
    }
}

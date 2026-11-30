using KScript.Language.Analysis;
using KScript.Language.Rules;
using KScript.Syntax;
using KScript.Syntax.Text;
using KScript.Projects;

namespace KScript.LanguageServer
{
    /// <summary>
    /// <c>kscript check</c>: analyzes files without running them and prints problems, for CI and editors without LSP.
    /// Inside a project, the nearest kscript.json decides which files a folder check covers (lint.include / lint.exclude),
    /// the severity of each rule (lint.rules) and whether warnings fail the check (lint.warnings_as_errors).
    /// </summary>
    public static class CheckCommand
    {
        /// <summary>Returns 0 when there are no errors, 1 when there are errors, 2 for bad usage.</summary>
        /// <param name="json">
        /// Print one JSON document instead of text: <c>{ "files", "errors", "warnings", "problems": [...] }</c>, where
        /// each problem has its file, 1-based line and column range, severity, code, message and fixes, and each fix
        /// has a title and exact text edits. Usage and settings errors are <c>{ "error": "..." }</c>.
        /// </param>
        /// <param name="all">Analyse every file, rather than reuse what the last check found in files nothing has changed for.</param>
        public static int Run(IEnumerable<string> paths, TextWriter output, bool warningsAsErrors = false, bool json = false, bool fix = false, bool all = false)
        {
            if (json)
            {
                var text = new StringWriter();
                var report = new JsonReport();
                int code = Run(paths, text, warningsAsErrors, report, fix, all);
                System.Text.Json.Nodes.JsonArray problems = report.Problems;
                var result = new System.Text.Json.Nodes.JsonObject();
                if (code == 2)
                {
                    // The text report labels its errors ("ERROR  ..."); the label is for a terminal, not for JSON.
                    string message = text.ToString().Trim();
                    if (message.StartsWith("ERROR ", StringComparison.Ordinal)) message = message.Substring(6).TrimStart();
                    result["error"] = message;
                }
                else
                {
                    int errors = problems.Count(p => (string)p["severity"] == "error");
                    int warnings = problems.Count(p => (string)p["severity"] == "warning");
                    result["files"] = report.Files;
                    result["errors"] = errors;
                    result["warnings"] = warnings;
                    result["problems"] = problems;
                }
                output.WriteLine(result.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                return code;
            }
            return Run(paths, output, warningsAsErrors, null, fix, all);
        }

        /// <summary>What a check found, for --output json.</summary>
        private sealed class JsonReport
        {
            public System.Text.Json.Nodes.JsonArray Problems { get; } = new System.Text.Json.Nodes.JsonArray();
            public int Files { get; set; }
        }

        private static int Run(IEnumerable<string> paths, TextWriter output, bool warningsAsErrors, JsonReport report, bool fix = false, bool all = false)
        {
            var cli = new KScript.Output.CliOutput(output);
            List<string> given = paths.ToList();
            var configs = new Dictionary<string, ProjectConfig>(StringComparer.Ordinal);
            var files = new List<(string File, bool Explicit)>();

            try
            {
                if (given.Count == 0)
                {
                    // `kscript check` on its own checks the project the current folder is in.
                    string project = ProjectConfig.Find(KScript.Runtime.WorkingFolder.Current);
                    if (project == null)
                    {
                        output.WriteLine("Usage: kscript check <file-or-folder>...   (or run it in a project with a kscript.json)");
                        return 2;
                    }
                    given.Add(Path.GetRelativePath(KScript.Runtime.WorkingFolder.Current, Path.GetDirectoryName(project)));
                }

                foreach (string path in given)
                {
                    if (Directory.Exists(path))
                    {
                        files.AddRange(FilesIn(path, configs, output).Select(f => (f, false)).ToList());
                    }
                    else if (File.Exists(path))
                    {
                        if (!IsScriptName(path) && !IsPageName(path))
                        {
                            output.WriteLine($"{path} is not a script or a page: scripts end in {KScript.Syntax.Markup.ScriptFiles.Code}, or {KScript.Syntax.Markup.ScriptFiles.Xml} for the XML form, and pages in .html or .md.");
                            return 2;
                        }
                        files.Add((path, true));
                    }
                    else
                    {
                        output.WriteLine($"{path}: file not found");
                        return 2;
                    }
                }
            }
            catch (ProjectConfigException ex)
            {
                KScript.Runtime.ErrorReport.Write(output, ex);
                return 2;
            }

            if (files.Count == 0)
            {
                output.WriteLine($"No KScript files found in {string.Join(", ", given)}. Scripts are .kscript or .ks.xml files; " +
                                 ".html and .md pages are checked in folders with _layout.html, _components/, _layouts/ or kscript.json.");
                return 2;
            }

            int errors = 0;
            int warnings = 0;
            int fixedCount = 0, fixedFiles = 0;
            bool anyWarningsAsErrors = warningsAsErrors;
            var countedConfigs = new HashSet<string>(StringComparer.Ordinal);
            // In a project, a file is analysed again only when it, or something its last analysis read, changed.
            var caches = new Dictionary<string, CheckCache>(StringComparer.Ordinal);
            var settingsKeys = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (file, isExplicit) in files.DistinctBy(f => Path.GetFullPath(f.File)).OrderBy(f => f.File, StringComparer.Ordinal))
            {
                ProjectConfig config;
                try
                {
                    config = ConfigFor(file, configs, output);
                }
                catch (ProjectConfigException ex)
                {
                    KScript.Runtime.ErrorReport.Write(output, ex);
                    return 2;
                }
                anyWarningsAsErrors |= config?.Lint.WarningsAsErrors == true;
                // A setting that stops every script (a package that doesn't exist) is an error of the project, counted once.
                if (config != null && config.Errors.Count > 0 && countedConfigs.Add(config.FilePath))
                {
                    errors += config.Errors.Count;
                    foreach (string problem in config.Errors)
                    {
                        report?.Problems.Add((System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
                        {
                            ["file"] = config.FilePath, ["line"] = 1, ["column"] = 1, ["end_line"] = 1, ["end_column"] = 1,
                            ["severity"] = "error", ["code"] = "", ["message"] = problem, ["fixes"] = new System.Text.Json.Nodes.JsonArray(),
                        });
                    }
                }

                string fileText = File.ReadAllText(file);
                if (fix)
                {
                    // Rewrite the spellings that have one right form, then report what is left.
                    (string fixedText, int count) = Fixer.Apply(fileText, file, isExplicit ? null : config, KScript.Syntax.Markup.CodeParser.IsArmFix);
                    if (count > 0 && fixedText != fileText)
                    {
                        File.WriteAllText(file, fixedText);
                        fileText = fixedText;
                        fixedCount += count;
                        fixedFiles++;
                    }
                }
                CheckCache cache = null;
                string settingsKey = null;
                if (config?.FilePath != null)
                {
                    string root = Path.GetFullPath(config.Directory);
                    if (!caches.TryGetValue(root, out cache)) caches[root] = cache = all ? CheckCache.Empty() : CheckCache.Load(root);
                    if (!settingsKeys.TryGetValue(root, out settingsKey)) settingsKeys[root] = settingsKey = KScript.Runtime.Dependencies.SourceFingerprint.Hash(DescribeConfig(config));
                }
                List<Diagnostic> found = cache != null
                    ? cache.Check(file, fileText, settingsKey, fs => Analyzer.Analyze(fileText, file, fs, rules: DocumentRules.ForProject(config?.Directory, fs)).Diagnostics)
                    : Analyzer.Analyze(fileText, file, rules: DocumentRules.ForProject(config?.Directory)).Diagnostics;
                var source = new SourceText(fileText);
                // A file named on the command line is checked even if lint.exclude covers it.
                LintRules.Apply(found, config, isExplicit ? null : file);
                foreach (Diagnostic d in found.OrderBy(d => d.Span.Start))
                {
                    LinePosition pos = source.GetPosition(d.Span.Start);
                    string severity = d.Severity switch
                    {
                        DiagnosticSeverity.Error => "error",
                        DiagnosticSeverity.Warning => "warning",
                        DiagnosticSeverity.Information => "info",
                        _ => "hint",
                    };
                    string shown = file.StartsWith("./", StringComparison.Ordinal) || file.StartsWith(".\\", StringComparison.Ordinal) ? file.Substring(2) : file;
                    if (report != null)
                    {
                        report.Problems.Add((System.Text.Json.Nodes.JsonNode)ProblemJson(shown.Replace('\\', '/'), source, d, severity));
                    }
                    else
                    {
                        // file(line,col): severity code: message, the shape editors and CI annotations read; coloured at a terminal.
                        string coloured = d.Severity switch
                        {
                            DiagnosticSeverity.Error => cli.Style.Apply(severity, "1;31"),
                            DiagnosticSeverity.Warning => cli.Style.Apply(severity, "1;33"),
                            _ => cli.Style.Cyan(severity),
                        };
                        output.WriteLine($"{cli.Style.Bold(shown)}{cli.Style.Gray($"({pos.Line + 1},{pos.Character + 1}):")} {coloured} {cli.Style.Gray(d.Code + ":")} {d.Message}");
                    }
                    if (d.Severity == DiagnosticSeverity.Error) errors++;
                    else if (d.Severity == DiagnosticSeverity.Warning) warnings++;
                }
            }

            foreach ((string root, CheckCache cache) in caches) cache.Save(root);
            int reused = caches.Values.Sum(c => c.Reused);
            if (report != null) report.Files = files.Count;
            string summary = $"{files.Count} file{(files.Count == 1 ? string.Empty : "s")} checked{(reused > 0 ? $" ({reused} unchanged)" : string.Empty)}: {errors} error{(errors == 1 ? string.Empty : "s")}, {warnings} warning{(warnings == 1 ? string.Empty : "s")}.";
            bool failed = errors > 0 || (anyWarningsAsErrors && warnings > 0);
            if (report != null) output.WriteLine(summary);
            else
            {
                if (fixedCount > 0) cli.Info($"Fixed {fixedCount} spelling{(fixedCount == 1 ? string.Empty : "s")} in {fixedFiles} file{(fixedFiles == 1 ? string.Empty : "s")}.");

                if (errors + warnings > 0) cli.NewLine();
                if (failed) cli.Error(summary);
                else if (warnings > 0) cli.Warn(summary);
                else cli.Success(summary);
            }
            return failed ? 1 : 0;
        }

        /// <summary>A problem as JSON: positions are 1-based, and the end is just past the last character.</summary>
        internal static System.Text.Json.Nodes.JsonObject ProblemJson(string file, SourceText source, Diagnostic d, string severity)
        {
            System.Text.Json.Nodes.JsonObject Range(TextSpan span, System.Text.Json.Nodes.JsonObject into)
            {
                LinePosition start = source.GetPosition(span.Start);
                LinePosition end = source.GetPosition(span.End);
                into["line"] = start.Line + 1;
                into["column"] = start.Character + 1;
                into["end_line"] = end.Line + 1;
                into["end_column"] = end.Character + 1;
                return into;
            }

            var fixes = new System.Text.Json.Nodes.JsonArray();
            foreach (QuickFix fix in d.Fixes)
            {
                var edits = new System.Text.Json.Nodes.JsonArray();
                foreach (TextChange change in fix.Changes)
                {
                    edits.Add((System.Text.Json.Nodes.JsonNode)Range(change.Span, new System.Text.Json.Nodes.JsonObject()).Also(e => e["new_text"] = change.NewText));
                }
                var json = new System.Text.Json.Nodes.JsonObject { ["title"] = fix.Title, ["edits"] = edits };
                if (fix.Files.Count > 0) json["files"] = FileChangesJson(fix.Files);
                fixes.Add((System.Text.Json.Nodes.JsonNode)json);
            }

            var problem = new System.Text.Json.Nodes.JsonObject { ["file"] = file };
            Range(d.Span, problem);
            problem["severity"] = severity;
            problem["code"] = d.Code;
            problem["message"] = d.Message;
            problem["fixes"] = fixes;
            return problem;
        }

        /// <summary>
        /// The other files a fix makes, changes or moves, applied before its own edits: <c>{ "action": "create",
        /// "path", "contents" }</c>, <c>{ "action": "edit", "path", "edits" }</c> or <c>{ "action": "rename", "path", "new_path" }</c>.
        /// </summary>
        private static System.Text.Json.Nodes.JsonArray FileChangesJson(IReadOnlyList<FileChange> files)
        {
            var array = new System.Text.Json.Nodes.JsonArray();
            foreach (FileChange file in files)
            {
                var json = new System.Text.Json.Nodes.JsonObject { ["action"] = file.Kind.ToString().ToLowerInvariant(), ["path"] = file.Path };
                switch (file.Kind)
                {
                    case FileChangeKind.Create:
                        json["contents"] = file.Contents;
                        break;
                    case FileChangeKind.Rename:
                        json["new_path"] = file.NewPath;
                        break;
                    default:
                        if (!File.Exists(file.Path)) continue;
                        var problem = ProblemJson(file.Path, new SourceText(File.ReadAllText(file.Path)),
                            new Diagnostic(default, DiagnosticSeverity.Hint, string.Empty, string.Empty, new[] { new QuickFix(string.Empty, file.Changes.ToArray()) }), "hint");
                        json["edits"] = problem["fixes"][0]["edits"].DeepClone();
                        break;
                }
                array.Add((System.Text.Json.Nodes.JsonNode)json);
            }
            return array;
        }

        /// <summary>
        /// <c>kscript check --print-config [path]</c>: prints the lint and format settings that apply to a file or folder,
        /// after its standards and kscript.json are combined, and where each one came from. Returns 0, or 2 when the
        /// settings can't be read.
        /// </summary>
        public static int PrintConfig(string path, TextWriter output)
        {
            path ??= KScript.Runtime.WorkingFolder.Current;
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                output.WriteLine($"{path}: file not found");
                return 2;
            }

            ProjectConfig config;
            try
            {
                string file = ProjectConfig.Find(path);
                config = file == null ? ProjectConfig.Default(Directory.Exists(path) ? path : Path.GetDirectoryName(Path.GetFullPath(path))) : ProjectConfig.Load(file);
            }
            catch (ProjectConfigException ex)
            {
                KScript.Runtime.ErrorReport.Write(output, ex);
                return 2;
            }

            output.Write(DescribeConfig(config));
            return 0;
        }

        /// <summary>The resolved lint and format settings as text, each with the layer that set it.</summary>
        public static string DescribeConfig(ProjectConfig config)
        {
            var w = new StringWriter();
            string From(string key) => config.Sources.TryGetValue(key, out string source) ? source : "default";

            w.WriteLine(config.FilePath != null ? $"Project: {config.FilePath}" : $"No kscript.json above {config.Directory}: using the defaults.");
            w.WriteLine();
            w.WriteLine("Standards (applied in this order; later ones win, and kscript.json wins over all of them):");
            if (config.AppliedStandards.Count == 0)
            {
                w.WriteLine("  (none: \"standard\": [] in kscript.json)");
            }
            foreach (AppliedStandard s in config.AppliedStandards)
            {
                string extends = s.Extends.Count > 0 ? $"  extends {string.Join(", ", s.Extends)}" : string.Empty;
                string name = s.Name != null && s.Name != s.Label ? $"  \"{s.Name}\"" : string.Empty;
                w.WriteLine($"  {s.Label}{name}{extends}");
                if (!string.IsNullOrEmpty(s.Description)) w.WriteLine($"      {s.Description}");
            }

            var rows = new List<(string Key, string Value, string Source)>();
            rows.Add(("lint.warnings_as_errors", config.Lint.WarningsAsErrors ? "true" : "false", From("lint.warnings_as_errors")));
            if (config.Lint.Rules.Count == 0)
            {
                rows.Add(("lint.rules", "(none: every rule at its built-in severity, style rules KS6xxx off)", "default"));
            }
            foreach (var rule in config.Lint.Rules.OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase))
            {
                rows.Add(($"lint.rules.{rule.Key}", rule.Value, From("lint.rules." + rule.Key)));
            }
            rows.Add(("lint.include", string.Join(", ", config.Lint.Include), From("lint.include")));
            rows.Add(("lint.exclude", string.Join(", ", config.Lint.Exclude), From("lint.exclude")));

            FormatSettings f = config.Format;
            rows.Add(("format.enabled", f.Enabled ? "true" : "false", From("format.enabled")));
            string indent = f.UseTabs == true ? "tab" : f.IndentSize is int size ? size.ToString() : "the editor's tab settings (kscript fmt: 2)";
            rows.Add(("format.indent", indent, config.Sources.ContainsKey("format.indent") ? From("format.indent") : From("format.tab_width")));
            rows.Add(("format.print_width", (f.PrintWidth ?? 80).ToString(), From("format.print_width")));
            rows.Add(("format.max_blank_lines", (f.MaxBlankLines ?? 1).ToString(), From("format.max_blank_lines")));
            rows.Add(("format.end_of_line", f.EndOfLine, From("format.end_of_line")));
            rows.Add(("format.preserve", f.Preserve.Count == 0 ? "(none)" : string.Join(", ", f.Preserve), From("format.preserve")));
            foreach (string rule in FormatSettings.RuleNames)
            {
                bool on = !f.Rules.TryGetValue(rule, out bool value) || value;
                rows.Add(($"format.rules.{rule}", on ? "on" : "off", From("format.rules." + rule)));
            }
            rows.Add(("format.include", string.Join(", ", f.Include), From("format.include")));
            rows.Add(("format.exclude", string.Join(", ", f.Exclude), From("format.exclude")));

            w.WriteLine();
            int keyWidth = rows.Max(r => r.Key.Length);
            int valueWidth = Math.Min(40, rows.Max(r => r.Value.Length));
            foreach (var (key, value, source) in rows)
            {
                w.WriteLine($"  {key.PadRight(keyWidth)}  {value.PadRight(valueWidth)}  {source}");
            }

            if (config.Warnings.Count > 0)
            {
                w.WriteLine();
                foreach (string warning in config.Warnings) w.WriteLine($"warning: {warning}");
            }
            return w.ToString();
        }

        /// <summary>
        /// The files a folder check covers. Files inside a project (below a kscript.json) follow its lint.include and
        /// lint.exclude; other files are scripts, plus .html and .md pages when the folder looks like a site.
        /// </summary>
        private static IEnumerable<string> FilesIn(string folder, Dictionary<string, ProjectConfig> configs, TextWriter output)
        {
            // .html and .md files are pages only in a kscript serve site; elsewhere they are left alone.
            bool site = IsSite(folder);
            var projectByDir = new Dictionary<string, ProjectConfig>(StringComparer.Ordinal);

            foreach (string f in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories))
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(f));
                if (!projectByDir.TryGetValue(dir, out ProjectConfig config))
                {
                    projectByDir[dir] = config = ConfigFor(dir, configs, output);
                }

                if (config != null)
                {
                    if (!config.IsExcluded(f) && config.IsIncluded(f))
                    {
                        yield return f;
                    }
                    continue;
                }

                // _templates/ holds `kscript make` templates ({{ }} placeholders), not runnable files.
                if (Path.GetRelativePath(folder, f).Replace('\\', '/').Split('/').Contains("_templates"))
                {
                    continue;
                }
                if (IsScriptName(f)
                    || (site && (f.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".md", StringComparison.OrdinalIgnoreCase))))
                {
                    yield return f;
                }
            }
        }

        private static ProjectConfig ConfigFor(string path, Dictionary<string, ProjectConfig> cache, TextWriter output)
        {
            string file = ProjectConfig.Find(path);
            if (file == null)
            {
                return null;
            }
            if (!cache.TryGetValue(file, out ProjectConfig config))
            {
                config = ProjectConfig.Load(file);
                cache[file] = config;
                foreach (string warning in config.Warnings)
                {
                    output.WriteLine($"{file}: {(config.Errors.Contains(warning) ? "error" : "warning")} {warning}");
                }
            }
            return config;
        }

        /// <summary>The same markers the editor extension uses to spot a kscript serve site.</summary>
        private static readonly string[] SiteMarkers = { "_components", "_layouts", "_layout.html", ProjectConfig.FileName };

        private static bool IsSite(string folder) =>
            SiteMarkers.Any(m => Directory.Exists(Path.Combine(folder, m)) || File.Exists(Path.Combine(folder, m)));

        private static bool IsScriptName(string f) => KScript.Syntax.Markup.ScriptFiles.IsScript(f);

        private static bool IsPageName(string f) =>
            f.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

        private static System.Text.Json.Nodes.JsonObject Also(this System.Text.Json.Nodes.JsonObject o, Action<System.Text.Json.Nodes.JsonObject> set)
        {
            set(o);
            return o;
        }
    }
}

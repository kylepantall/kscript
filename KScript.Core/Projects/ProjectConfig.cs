using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KScript.Projects
{
    /// <summary>A problem with a kscript.json file that makes it unusable, such as invalid JSON.</summary>
    public sealed class ProjectConfigException : Exception, KScript.Runtime.IKScriptError
    {
        public ProjectConfigException(string message) : base(message) { }

        public KScript.Runtime.KScriptException ToKScriptError() => new KScript.Runtime.KScriptException(Message, KScript.Runtime.ErrorTypes.Config, this);
    }

    public sealed partial class ProjectConfig
    {
        public const string FileName = "kscript.json";

        public static readonly string[] Severities = { "off", "hint", "info", "warning", "error" };

        /// <summary>The kscript.json file, or null for the defaults.</summary>
        public string FilePath { get; private set; }

        /// <summary>The project folder (where kscript.json is).</summary>
        public string Directory { get; private set; }

        public string Name { get; set; }

        /// <summary>
        /// The KScript release the project is written for, from kscript.json's "kscript" setting: "0.51.0", or "0.51"
        /// for the newest 0.51.x. The installed kscript runs this release for every command in the project (KScript.Cli's
        /// VersionSwitch reads the setting itself), and editors that fetch KScript for the project use it too. Null when not set.
        /// </summary>
        public string KScriptVersion { get; private set; }

        /// <summary>
        /// kscript.json's "jit" setting: true runs scripts on the JIT runtime too, false keeps kscript serve in the
        /// installed kscript. Null when not set. KScript.Cli's JitHandover reads the setting itself, before the project loads.
        /// </summary>
        public bool? Jit { get; private set; }

        /// <summary>Accepted "kscript" settings: 1, 1.2 or 1.2.3, with an optional v and pre-release suffix.</summary>
        public static readonly System.Text.RegularExpressions.Regex KScriptVersionPattern =
            new(@"^v?\d+(\.\d+){0,2}(-[0-9A-Za-z.-]+)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>The time zone the project's stored dates are in, by its IANA name. Europe/London when not set.</summary>
        public string TimeZone { get; private set; } = DefaultTimeZone;

        /// <summary><see cref="TimeZone"/> as a zone.</summary>
        public TimeZoneInfo Zone { get; private set; } = DefaultZone;

        public const string DefaultTimeZone = "Europe/London";

        /// <summary>Europe/London: from the computer's own time zone data, or by its rule where there is none (a bare container).</summary>
        public static TimeZoneInfo DefaultZone { get; } = FindZone(DefaultTimeZone) ?? London();

        /// <summary>The zone with an IANA name such as Europe/Paris or America/New_York (or UTC), or null when there is none.</summary>
        public static TimeZoneInfo FindZone(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(name.Trim());
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException || ex is InvalidTimeZoneException || ex is System.Security.SecurityException || ex is ArgumentException)
            {
                return string.Equals(name.Trim(), "UTC", StringComparison.OrdinalIgnoreCase) ? TimeZoneInfo.Utc : null;
            }
        }

        // London's rule since 1996: an hour ahead from 01:00 UTC on the last Sunday of March to 01:00 UTC on the last Sunday of October.
        private static TimeZoneInfo London()
        {
            var start = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 1, 0, 0), 3, 5, DayOfWeek.Sunday);
            var end = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 10, 5, DayOfWeek.Sunday);
            var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1), start, end);
            return TimeZoneInfo.CreateCustomTimeZone(DefaultTimeZone, TimeSpan.Zero, DefaultTimeZone, "GMT", "BST", new[] { rule });
        }

        public ServeSettings Serve { get; } = new ServeSettings();
        public LintSettings Lint { get; } = new LintSettings();
        public TestSettings Test { get; } = new TestSettings();

        /// <summary>Project-relative Markdown files to include in generated AGENTS.md, in order.</summary>
        public IReadOnlyList<string> AgentMarkdown { get; private set; } = Array.Empty<string>();

        /// <summary>
        /// The options $config uses for scripts in this project: kscript.json's "config" section, kscript.&lt;env&gt;.json
        /// and config.kscript beside it. <paramref name="environment"/> (from kscript --env) wins over KSCRIPT_ENV.
        /// </summary>
        public KScript.Runtime.ConfigOptions ConfigOptions(string environment = null) => new KScript.Runtime.ConfigOptions
        {
            Environment = environment ?? System.Environment.GetEnvironmentVariable("KSCRIPT_ENV"),
            Root = FilePath == null ? null : Directory,
            UserFolder = App.UserConfig ? KScript.Runtime.AppFolders.Folder(AppName, "config") : null,
        };

        /// <summary>The app's name for its folders (KScript.Storage): app.name, else name, else the project folder's name.</summary>
        public string AppName => App.Name ?? Name ?? Path.GetFileName(Directory?.TrimEnd(Path.DirectorySeparatorChar)) ?? "kscript";
        public FormatSettings Format { get; } = new FormatSettings();
        public AppSettings App { get; } = new AppSettings();
        public MakeSettings Make { get; } = new MakeSettings();
        public HttpSettings Http { get; } = new HttpSettings();
        public QueueSettings Queue { get; } = new QueueSettings();

        /// <summary>
        /// The recommended folder for each kind of file, which <c>kscript make</c> writes to. kscript.json's "paths"
        /// section moves any of them, relative to the site folder: <c>"paths": { "controllers": "app/controllers" }</c>.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> DefaultPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["routes"] = "routes",
            ["controllers"] = "controllers",
            ["middleware"] = "middleware",
            ["requests"] = "requests",
            ["views"] = "views",
            ["components"] = "_components",
            ["layouts"] = "_layouts",
            ["partials"] = "_partials",
            ["styles"] = "styles",
            ["lib"] = "lib",
            ["types"] = "types",
            ["models"] = "models",
            ["migrations"] = "database/migrations",
            ["seeders"] = "database/seeders",
            ["errors"] = "errors",
            ["storage"] = "lib",
            ["jobs"] = "jobs",
            ["policies"] = "policies",
            ["events"] = "events",
            ["listeners"] = "listeners",
            ["windows"] = ".",
            ["documents"] = "documents",
            ["locales"] = "locales",
            ["logging"] = "lib",
            ["data"] = "data",
            ["scripts"] = "scripts",
            ["tests"] = "tests",
        };

        /// <summary>The folders kscript.json's "paths" section sets, by name (see <see cref="DefaultPaths"/>).</summary>
        public Dictionary<string, string> Paths { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The folder for a kind of file: kscript.json's "paths" setting, or the recommended one.</summary>
        public string PathFor(string name) =>
            Paths.TryGetValue(name, out var path) ? path
            : string.Equals(name, "views", StringComparison.OrdinalIgnoreCase) ? Http.Views
            : DefaultPaths.TryGetValue(name, out var folder) ? folder : name;

        /// <summary>
        /// Packages every script in the project imports without an &lt;import&gt;, such as KScript.Terminal.
        /// Names are written as in &lt;import package="..."&gt;; the KScript. prefix is optional.
        /// </summary>
        public List<string> Packages { get; set; } = new List<string>();

        /// <summary>
        /// <c>"strict": true</c>: every script in the project is checked as if it began with <c>strict</c>, so every value
        /// needs a type the checker can prove and a type mistake stops the script before it runs.
        /// </summary>
        public bool Strict { get; set; }

        /// <summary>Source package metadata when this project is published as an installable library.</summary>
        public LibraryManifest Library { get; private set; }

        /// <summary>The relative folder with the package manifest when this project publishes a nested library.</summary>
        public string LibraryFolder { get; private set; }

        /// <summary>The source libraries installed by this project, keyed by directory name.</summary>
        public IReadOnlyDictionary<string, LibraryDependency> Libraries { get; private set; } = System.Collections.ObjectModel.ReadOnlyDictionary<string, LibraryDependency>.Empty;

        /// <summary>
        /// Where the project's extension files are: folders (everything inside, subfolders too) or globs, relative
        /// to kscript.json. Their <c>extend date { fn ... }</c> blocks apply to every script in the project, as if
        /// each one imported them. Null (the setting left out) means the <c>extensions</c> folder.
        /// </summary>
        public List<string> Extensions { get; set; }

        /// <summary>The folder the project reads extensions from when kscript.json doesn't say.</summary>
        public const string DefaultExtensionsFolder = "extensions";

        /// <summary>
        /// Where the project's own native types are: folders or globs, relative to kscript.json, like
        /// <see cref="Extensions"/>. The types, enums and records they declare work in every script in the project
        /// without an import. Null (the setting left out) means the <c>natives</c> folder, where kscript make native writes.
        /// </summary>
        public List<string> Natives { get; set; }

        /// <summary>The folder the project reads native types from when kscript.json doesn't say.</summary>
        public const string DefaultNativesFolder = "natives";

        /// <summary>The project's native type files, full paths in a stable order (see <see cref="Natives"/>).</summary>
        public List<string> NativeFiles(Func<string, bool> directoryExists = null, Func<string, bool> fileExists = null,
            Func<string, IEnumerable<string>> listFiles = null, Func<string, IEnumerable<string>> listDirectories = null) =>
            FilesIn(Natives ?? new List<string> { DefaultNativesFolder }, directoryExists, fileExists, listFiles, listDirectories);

        /// <summary>
        /// The scripts in the models folder (paths.models), full paths in a stable order. KScript.Data finds a model
        /// that another model names there, so two models that link to each other don't have to import each other.
        /// </summary>
        public List<string> ModelFiles(Func<string, bool> directoryExists = null, Func<string, bool> fileExists = null,
            Func<string, IEnumerable<string>> listFiles = null, Func<string, IEnumerable<string>> listDirectories = null) =>
            FilesIn(new List<string> { PathFor("models") }, directoryExists, fileExists, listFiles, listDirectories);

        /// <summary>A script's file name without its .kscript, .ks.xml or .ks ending.</summary>
        public static string ScriptName(string path)
        {
            string name = Path.GetFileName(path);
            string suffix = KScript.Syntax.Markup.ScriptFiles.Extensions.FirstOrDefault(x => name.EndsWith(x, StringComparison.OrdinalIgnoreCase));
            return suffix == null ? name : name.Substring(0, name.Length - suffix.Length);
        }

        /// <summary>
        /// The model file a model's name points to, by the file's name (blog-post.kscript, blog_post.ks.xml and
        /// BlogPost.kscript are all BlogPost), or null.
        /// </summary>
        public static string ModelFileFor(IEnumerable<string> files, string model)
        {
            static string Plain(string s) => new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
            string wanted = Plain(model);
            return files.FirstOrDefault(f =>
            {
                string name = Path.GetFileName(f);
                string suffix = KScript.Syntax.Markup.ScriptFiles.Extensions.FirstOrDefault(x => name.EndsWith(x, StringComparison.OrdinalIgnoreCase));
                return suffix != null && !TestSettings.IsTestFileName(name) && Plain(name.Substring(0, name.Length - suffix.Length)) == wanted;
            });
        }

        private static readonly string[] SkippedFolders = { "node_modules", ".git", "_templates", "bin", "obj" };

        /// <summary>True for a file name that can hold a script's extend blocks (and isn't a test).</summary>
        public static bool IsExtensionFileName(string path)
        {
            string name = Path.GetFileName(path ?? string.Empty);
            return KScript.Syntax.Markup.ScriptFiles.IsScript(name) && !TestSettings.IsTestFileName(name);
        }

        /// <summary>
        /// The project's extension files, full paths in a stable order: every script under each folder of
        /// <see cref="Extensions"/>, and every project file a glob there matches.
        /// </summary>
        public List<string> ExtensionFiles(Func<string, bool> directoryExists = null, Func<string, bool> fileExists = null,
            Func<string, IEnumerable<string>> listFiles = null, Func<string, IEnumerable<string>> listDirectories = null) =>
            FilesIn(Extensions ?? new List<string> { DefaultExtensionsFolder }, directoryExists, fileExists, listFiles, listDirectories);

        private List<string> FilesIn(List<string> entries, Func<string, bool> directoryExists, Func<string, bool> fileExists,
            Func<string, IEnumerable<string>> listFiles, Func<string, IEnumerable<string>> listDirectories)
        {
            directoryExists ??= System.IO.Directory.Exists;
            fileExists ??= File.Exists;
            listFiles ??= System.IO.Directory.EnumerateFiles;
            listDirectories ??= System.IO.Directory.EnumerateDirectories;
            var found = new List<string>();
            if (Directory == null || !directoryExists(Directory)) return found;

            IEnumerable<string> ScriptsUnder(string folder)
            {
                var files = new List<string>();
                var pending = new Stack<string>();
                pending.Push(folder);
                while (pending.Count > 0)
                {
                    string dir = pending.Pop();
                    try
                    {
                        files.AddRange(listFiles(dir).Where(IsExtensionFileName));
                        foreach (string sub in listDirectories(dir))
                        {
                            if (!SkippedFolders.Contains(Path.GetFileName(sub.TrimEnd('/', '\\')), StringComparer.OrdinalIgnoreCase)) pending.Push(sub);
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        // A folder that can't be read has no extensions to give.
                    }
                }
                return files.Select(Path.GetFullPath).OrderBy(f => f, StringComparer.Ordinal);
            }

            foreach (string entry in entries)
            {
                string clean = entry.Trim().Replace('\\', '/').TrimEnd('/');
                if (clean.StartsWith("./", StringComparison.Ordinal)) clean = clean.Substring(2);
                if (clean.Length == 0) continue;
                string full = Path.GetFullPath(Path.Combine(Directory, clean));
                if (directoryExists(full))
                {
                    found.AddRange(ScriptsUnder(full));
                }
                else if (clean.IndexOfAny(new[] { '*', '?' }) >= 0)
                {
                    var whole = new Regex("^" + PathRegex(clean) + "$", OperatingSystem.IsLinux() ? RegexOptions.None : RegexOptions.IgnoreCase);
                    found.AddRange(ScriptsUnder(Directory).Where(f => whole.IsMatch(Path.GetRelativePath(Directory, f).Replace('\\', '/'))));
                }
                else if (fileExists(full))
                {
                    found.Add(full);
                }
            }
            return found.Distinct(StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// The "types" section: defaults for built-in types, used wherever the type is used without arguments of its
        /// own, such as <c>"uuid": { "v": 4 }</c> or <c>"password": { "min": 12 }</c>. Arguments where a type is used
        /// (<c>password(min: 8)</c>) replace these.
        /// </summary>
        public Dictionary<string, Dictionary<string, object>> Types { get; } = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);

        private static void ReadTypes(JsonElement e, ProjectConfig config)
        {
            if (e.ValueKind != JsonValueKind.Object)
            {
                config.Warnings.Add("types should be an object, such as \"types\": { \"uuid\": { \"v\": 4 } }.");
                return;
            }
            foreach (JsonProperty type in e.EnumerateObject())
            {
                string name = type.Name.Trim().ToLowerInvariant();
                if (!KScript.Runtime.Values.IsDeclarable(name) || name is "any" or "fn")
                {
                    config.Warnings.Add($"types: '{type.Name}' isn't a built-in type. Defaults can be set for: {string.Join(", ", KScript.Runtime.Values.DeclarableTypes.Where(t => t is not ("any" or "fn")))}.");
                    continue;
                }
                if (type.Value.ValueKind != JsonValueKind.Object)
                {
                    config.Warnings.Add($"types.{type.Name} should be an object of rules, such as {{ \"min\": 12 }}.");
                    continue;
                }
                var options = (Dictionary<string, object>)KScript.Runtime.Values.FromJson(type.Value);
                KScript.Runtime.TypeRules rules = KScript.Runtime.TypeRules.FromOptions(options, out string error);
                string problem = error ?? rules.ProblemFor(name, $"types.{name}");
                if (problem != null)
                {
                    config.Warnings.Add($"types.{type.Name}: {problem}");
                    continue;
                }
                config.Types[name] = options;
            }
        }

        /// <summary>Unknown keys and values that were ignored.</summary>
        public List<string> Warnings { get; } = new List<string>();

        /// <summary>
        /// The warnings that stop every script in the project from running (a package that doesn't exist), so
        /// kscript check counts them as errors. Each is also in <see cref="Warnings"/>.
        /// </summary>
        public List<string> Errors { get; } = new List<string>();

        /// <summary>The standards kscript.json names in "standard", as written. Unset means kscript:recommended.</summary>
        public List<string> Standard { get; private set; } = new List<string> { Standards.Recommended };

        /// <summary>Every standard that was applied, including the ones they extend, in the order they were applied.</summary>
        public List<AppliedStandard> AppliedStandards { get; } = new List<AppliedStandard>();

        /// <summary>The standard files that were read (not built-in ones), so an editor can notice when one changes.</summary>
        public List<string> StandardFiles { get; } = new List<string>();

        /// <summary>
        /// Where each lint and format setting came from: a key such as <c>lint.rules.KS6*</c> or <c>format.indent</c>
        /// mapped to a standard's label or <c>kscript.json</c>. Settings missing here are the built-in defaults.
        /// </summary>
        public Dictionary<string, string> Sources { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The layer being read: a standard's label, or kscript.json.</summary>
        private string source = FileName;

        /// <summary>True while reading a standard file, where only shareable settings are allowed.</summary>
        private bool readingStandard;

        /// <summary>The site folder <c>kscript serve</c> serves.</summary>
        public string SiteRoot => Path.GetFullPath(Path.Combine(Directory, Serve.Root ?? "."));

        /// <summary>serve.public as a full path, or null when it isn't set.</summary>
        public string PublicRoot => Serve.Public == null ? null : Path.GetFullPath(Path.Combine(Directory, Serve.Public));

        /// <summary>Settings for a folder without a kscript.json: the built-in defaults with kscript:recommended applied.</summary>
        public static ProjectConfig Default(string directory)
        {
            var config = new ProjectConfig { Directory = Path.GetFullPath(directory ?? ".") };
            config.ApplyStandards(config.Standard, config.Directory, new Stack<string>(), File.Exists, File.ReadAllText);
            config.source = FileName;
            return config;
        }

        private static ProjectConfig recommended;

        /// <summary>The settings files outside any project get: kscript:recommended on the built-in defaults.</summary>
        public static ProjectConfig Recommended => recommended ??= Default(".");

        /// <summary>The nearest kscript.json in <paramref name="start"/> (a file or folder) or a parent folder, or null.</summary>
        public static string Find(string start)
        {
            if (string.IsNullOrEmpty(start)) return null;
            string dir;
            try
            {
                string full = Path.GetFullPath(start);
                dir = System.IO.Directory.Exists(full) ? full : Path.GetDirectoryName(full);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return null;
            }

            while (!string.IsNullOrEmpty(dir))
            {
                string candidate = Path.Combine(dir, FileName);
                if (File.Exists(candidate)) return candidate;
                dir = Path.GetDirectoryName(dir);
            }
            return null;
        }

        /// <summary>Loads the nearest kscript.json above <paramref name="start"/>, or returns null when there is none.</summary>
        public static ProjectConfig FindAndLoad(string start)
        {
            string file = Find(start);
            return file == null ? null : Load(file);
        }

        public static ProjectConfig Load(string file) => Parse(File.ReadAllText(file), file);

        /// <summary>
        /// Reads kscript.json text. The standards it names are read with <paramref name="fileExists"/> and
        /// <paramref name="readText"/> (the disk by default; an editor passes its open documents).
        /// </summary>
        public static ProjectConfig Parse(string json, string file, Func<string, bool> fileExists = null, Func<string, string> readText = null)
        {
            string full = Path.GetFullPath(file);
            var config = new ProjectConfig { FilePath = full, Directory = Path.GetDirectoryName(full) };
            fileExists ??= File.Exists;
            readText ??= File.ReadAllText;

            using (JsonDocument doc = ParseJson(json, full))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    throw new ProjectConfigException($"{full}: should hold an object, e.g. {{ \"name\": \"my-site\" }}.");

                // The standards go first, so that everything kscript.json sets itself wins over them.
                if (doc.RootElement.TryGetProperty("standard", out JsonElement standard))
                {
                    List<string> named = StandardList(standard, "standard", config);
                    if (named != null) config.Standard = named;
                }
                try
                {
                    config.ApplyStandards(config.Standard, config.Directory, new Stack<string>(), fileExists, readText);
                }
                catch (ProjectConfigException ex) when (!ex.Message.StartsWith(full, StringComparison.Ordinal))
                {
                    throw new ProjectConfigException($"{full}: {ex.Message}");
                }
                config.source = FileName;

                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    switch (prop.Name)
                    {
                        case "$schema":
                        case "standard":
                            break;
                        case "libraries":
                            config.Libraries = LibraryDependency.ReadAll(doc.RootElement);
                            break;
                        case "name":
                            config.Name = String(prop.Value, "name", config);
                            break;
                        case "kscript":
                            if (String(prop.Value, "kscript", config) is string pinned)
                            {
                                if (KScriptVersionPattern.IsMatch(pinned.Trim())) config.KScriptVersion = pinned.Trim();
                                else config.Warnings.Add($"kscript: '{pinned}' isn't a KScript version. Use a release such as \"0.51.0\", or \"0.51\" for the newest 0.51.x.");
                            }
                            break;
                        case "jit":
                            config.Jit = Bool(prop.Value, "jit", config);
                            break;
                        case "timezone":
                            if (String(prop.Value, "timezone", config) is string zoneName)
                            {
                                if (FindZone(zoneName) is TimeZoneInfo found)
                                {
                                    config.TimeZone = zoneName.Trim();
                                    config.Zone = found;
                                }
                                else config.Errors.Add($"timezone: there is no time zone called '{zoneName}' on this computer. Use a name such as Europe/London, America/New_York or UTC.");
                            }
                            break;
                        case "serve":
                            ReadServe(prop.Value, config);
                            break;
                        case "lint":
                            ReadLint(prop.Value, config);
                            break;
                        case "test":
                            ReadTest(prop.Value, config);
                            break;
                        case "config":
                            ReadConfig(prop.Value, config);
                            break;
                        case "format":
                            ReadFormat(prop.Value, config);
                            break;
                        case "agents":
                            ReadAgents(prop.Value, config);
                            break;
                        case "app":
                            ReadApp(prop.Value, config);
                            break;
                        case "library":
                            config.LibraryFolder = LibraryManifest.ReferencedFolder(doc.RootElement);
                            if (config.LibraryFolder == null) config.Library = LibraryManifest.Read(doc.RootElement);
                            break;
                        case "make":
                            ReadMake(prop.Value, config);
                            break;
                        case "http":
                            ReadHttp(prop.Value, config);
                            break;
                        case "queue":
                            ReadQueue(prop.Value, config);
                            break;
                        case "types":
                            ReadTypes(prop.Value, config);
                            break;
                        case "paths":
                            ReadPaths(prop.Value, config);
                            break;
                        case "strict":
                            config.Strict = Bool(prop.Value, "strict", config) ?? config.Strict;
                            break;
                        case "extensions":
                            config.Extensions = Strings(prop.Value, "extensions", config) ?? config.Extensions;
                            break;
                        case "natives":
                            config.Natives = Strings(prop.Value, "natives", config) ?? config.Natives;
                            break;
                        case "packages":
                            config.Packages = Strings(prop.Value, "packages", config, "[\"KScript.IO\"]", "package names") ?? config.Packages;
                            foreach (string package in config.Packages)
                            {
                                if (KScript.Runtime.PackageRegistry.Default.IsKnown(package)) continue;
                                // Every script imports these, so a wrong name stops them all: an error, not a warning.
                                string unknown = $"packages: there is no package '{package}'. Packages: {string.Join(", ", KScript.Runtime.PackageRegistry.Default.Names.Where(n => n != "KScript.Core"))}.";
                                config.Warnings.Add(unknown);
                                config.Errors.Add(unknown);
                            }
                            break;
                        default:
                            config.Warnings.Add(SettingsSections.Root.Unknown(prop.Name));
                            break;
                    }
                }
            }
            return config;
        }

        internal static JsonDocument ParseJson(string json, string full)
        {
            try
            {
                return JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            }
            catch (JsonException ex)
            {
                string where = ex.LineNumber != null ? $" (line {ex.LineNumber + 1})" : "";
                throw new ProjectConfigException($"{full}{where}: not valid JSON. {FirstSentence(ex.Message)}");
            }
        }

        /// <summary>"standard" or "extends": one name or path, or a list of them (applied in order, so later ones win).</summary>
        private static List<string> StandardList(JsonElement e, string name, ProjectConfig config)
        {
            if (e.ValueKind == JsonValueKind.String) return new List<string> { e.GetString() };
            if (e.ValueKind == JsonValueKind.Array && e.EnumerateArray().All(i => i.ValueKind == JsonValueKind.String))
                return e.EnumerateArray().Select(i => i.GetString()).ToList();
            config.Warnings.Add($"{name} should be a standard's name or path, such as \"{Standards.Recommended}\" or \"./standards/team.json\", or a list of them.");
            return null;
        }

        /// <summary>
        /// Applies standards in order: for each one, first the standards it extends, then its own settings.
        /// <paramref name="chain"/> holds the standards being applied, to report a standard that extends itself.
        /// </summary>
        private void ApplyStandards(IEnumerable<string> references, string baseDirectory, Stack<string> chain, Func<string, bool> fileExists, Func<string, string> readText)
        {
            foreach (string reference in references)
            {
                string resolved = Standards.Resolve(reference, baseDirectory, fileExists);
                if (chain.Contains(resolved, StringComparer.OrdinalIgnoreCase))
                {
                    string loop = string.Join(" -> ", chain.Reverse().Append(resolved).Select(LabelFor));
                    throw new ProjectConfigException($"the standards extend each other in a loop: {loop}.");
                }

                bool builtIn = Standards.IsBuiltInName(resolved);
                string text;
                if (builtIn)
                {
                    text = Standards.BuiltIn[resolved];
                }
                else
                {
                    try
                    {
                        text = readText(resolved);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        throw new ProjectConfigException($"can't read the standard {resolved}: {ex.Message}");
                    }
                    if (!StandardFiles.Contains(resolved)) StandardFiles.Add(resolved);
                }

                chain.Push(resolved);
                ApplyStandard(text, resolved, builtIn, chain, fileExists, readText);
                chain.Pop();
            }
        }

        private void ApplyStandard(string text, string resolved, bool builtIn, Stack<string> chain, Func<string, bool> fileExists, Func<string, string> readText)
        {
            string label = LabelFor(resolved);
            using JsonDocument doc = ParseJson(text, resolved);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ProjectConfigException($"{resolved}: a standard should hold an object, e.g. {{ \"extends\": \"{Standards.Recommended}\", \"lint\": {{ … }} }}.");

            List<string> extends = new List<string>();
            if (root.TryGetProperty("extends", out JsonElement e))
            {
                int before = Warnings.Count;
                extends = StandardList(e, "extends", this) ?? extends;
                PrefixWarnings(before, label);
            }
            string baseDirectory = builtIn ? Directory : Path.GetDirectoryName(resolved);
            ApplyStandards(extends, baseDirectory, chain, fileExists, readText);

            string name = null, description = null;
            int start = Warnings.Count;
            source = label;
            readingStandard = true;
            try
            {
                foreach (var prop in root.EnumerateObject())
                {
                    switch (prop.Name)
                    {
                        case "$schema":
                        case "extends":
                            break;
                        case "name":
                            name = String(prop.Value, "name", this);
                            break;
                        case "description":
                            description = String(prop.Value, "description", this);
                            break;
                        case "lint":
                            ReadLint(prop.Value, this);
                            break;
                        case "format":
                            ReadFormat(prop.Value, this);
                            break;
                        default:
                            Warnings.Add($"unknown setting '{prop.Name}' (a standard holds name, description, extends, lint and format; other settings belong in kscript.json).");
                            break;
                    }
                }
            }
            finally
            {
                readingStandard = false;
            }
            PrefixWarnings(start, label);
            AppliedStandards.Add(new AppliedStandard(label, name, description, builtIn ? null : resolved, extends));
        }

        private void PrefixWarnings(int from, string label)
        {
            for (int i = from; i < Warnings.Count; i++) Warnings[i] = $"standard {label}: {Warnings[i]}";
        }

        /// <summary>How a resolved standard is shown: its built-in name, or its path relative to the project folder.</summary>
        public string LabelFor(string resolved)
        {
            if (Standards.IsBuiltInName(resolved)) return resolved;
            string rel = Path.GetRelativePath(Directory, resolved).Replace('\\', '/');
            return Path.IsPathRooted(rel) ? resolved : rel;
        }

        /// <summary>Records that the layer being read set a setting.</summary>
        private void Set(string key) => Sources[key] = source;

        /// <summary>
        /// Sets a lint rule. A prefix such as KS6* replaces what earlier layers said about the codes it covers, so a
        /// project's "KS6*": "off" turns off a standard's "KS6001": "error" too. In one layer, the longest match wins.
        /// </summary>
        private void SetRule(string key, string severity)
        {
            if (key.EndsWith('*'))
            {
                string prefix = key.Substring(0, key.Length - 1);
                foreach (string other in Lint.Rules.Keys.ToList())
                {
                    if (string.Equals(other, key, StringComparison.OrdinalIgnoreCase) || !other.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    if (Sources.TryGetValue("lint.rules." + other, out string from) && from == source) continue;
                    Lint.Rules.Remove(other);
                    Sources.Remove("lint.rules." + other);
                }
            }
            Lint.Rules.Remove(key); // keep the spelling of the layer that set it last
            Lint.Rules[key] = severity;
            Set("lint.rules." + key);
        }

        /// <summary>True when the file matches format.include and not format.exclude.</summary>
        public bool IsFormatIncluded(string path)
        {
            string rel = Relative(path);
            return rel != null && !IsGenerated(rel) && Format.Include.Any(g => GlobMatches(g, rel)) && !Format.Exclude.Any(g => GlobMatches(g, rel));
        }

        /// <summary>True when the file or folder is under the project folder and matches format.exclude.</summary>
        public bool IsFormatExcluded(string path)
        {
            string rel = Relative(path);
            return rel != null && Format.Exclude.Any(g => GlobMatches(g, rel));
        }

        /// <summary>True when the file matches test.include and not test.exclude.</summary>
        public bool IsTestIncluded(string path)
        {
            string rel = Relative(path);
            return rel != null && !IsGenerated(rel) && Test.Include.Any(g => GlobMatches(g, rel)) && !Test.Exclude.Any(g => GlobMatches(g, rel));
        }

        /// <summary>True when the file or folder is under the project folder and matches test.exclude.</summary>
        public bool IsTestExcluded(string path)
        {
            string rel = Relative(path);
            return rel != null && Test.Exclude.Any(g => GlobMatches(g, rel));
        }

        private static bool Object(JsonElement e, string name, ProjectConfig config)
        {
            if (e.ValueKind == JsonValueKind.Object) return true;
            config.Warnings.Add($"{name} should be an object {{ … }}.");
            return false;
        }

        private static string String(JsonElement e, string name, ProjectConfig config)
        {
            if (e.ValueKind == JsonValueKind.String) return e.GetString();
            config.Warnings.Add($"{name} should be a string.");
            return null;
        }

        private static List<string> Strings(JsonElement e, string name, ProjectConfig config, string example = "[\"drafts/**\"]", string what = "paths")
        {
            if (e.ValueKind == JsonValueKind.Array && e.EnumerateArray().All(i => i.ValueKind == JsonValueKind.String))
                return e.EnumerateArray().Select(i => i.GetString()).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            config.Warnings.Add($"{name} should be a list of {what}, e.g. {example}.");
            return null;
        }

        private static string FirstSentence(string message)
        {
            int i = message.IndexOf(". ", StringComparison.Ordinal);
            return i < 0 ? message : message.Substring(0, i + 1);
        }

        // ---- rules and paths ---------------------------------------------------------------------------------------

        /// <summary>The configured severity for a diagnostic code (off, hint, info, warning, error), or null to keep the default.</summary>
        public string SeverityFor(string code)
        {
            if (string.IsNullOrEmpty(code) || Lint.Rules.Count == 0) return null;
            if (Lint.Rules.TryGetValue(code, out string exact)) return exact;

            // The longest matching prefix wins, so KS30* beats KS3*.
            return Lint.Rules
                .Where(r => r.Key.EndsWith('*') && code.StartsWith(r.Key.Substring(0, r.Key.Length - 1), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.Key.Length)
                .Select(r => r.Value)
                .FirstOrDefault();
        }

        /// <summary>
        /// The folder kscript writes generated files into, such as the agent docs in .kscript/agents. It is never
        /// checked, formatted or tested, whatever lint.include says.
        /// </summary>
        public const string GeneratedFolder = ".kscript";

        private static bool IsGenerated(string relative) => relative.StartsWith(GeneratedFolder + "/", StringComparison.Ordinal) || IsAgentFile(relative);

        /// <summary>
        /// True for the project's notes for coding agents (AGENTS.md and CLAUDE.md at the root): Markdown for tools,
        /// not pages, so they are never checked or served.
        /// </summary>
        public static bool IsAgentFile(string relative) => relative is "AGENTS.md" or "CLAUDE.md";

        /// <summary>
        /// True when the file is under the project folder and matches lint.exclude, or is one kscript generates
        /// (.kscript/, AGENTS.md, CLAUDE.md): the editor and <c>kscript check</c> report nothing for it.
        /// </summary>
        public bool IsExcluded(string path)
        {
            string rel = Relative(path);
            return rel != null && (IsGenerated(rel) || Lint.Exclude.Any(g => GlobMatches(g, rel)));
        }

        /// <summary>True when the file matches lint.include and not lint.exclude.</summary>
        public bool IsIncluded(string path)
        {
            string rel = Relative(path);
            return rel != null && !IsGenerated(rel) && Lint.Include.Any(g => GlobMatches(g, rel)) && !Lint.Exclude.Any(g => GlobMatches(g, rel));
        }

        /// <summary>The path relative to the project folder with / separators, or null when it is outside it.</summary>
        public string Relative(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string rel = Path.GetRelativePath(Directory, Path.GetFullPath(path)).Replace('\\', '/');
            return rel == ".." || rel.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? null : rel;
        }

        /// <summary>
        /// gitignore-style matching: a pattern without a / (such as <c>_templates</c> or <c>*.draft.html</c>) matches a
        /// file or folder of that name anywhere; otherwise it is matched against the whole relative path, where
        /// <c>*</c> matches within one folder, <c>**</c> matches any number of folders, and a folder matches everything in it.
        /// </summary>
        public static bool GlobMatches(string pattern, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(pattern) || string.IsNullOrEmpty(relativePath)) return false;
            string p = pattern.Trim().Replace('\\', '/');
            if (p.StartsWith("./", StringComparison.Ordinal)) p = p.Substring(2);
            p = p.TrimStart('/').TrimEnd('/');
            if (p.Length == 0) return false;

            var options = OperatingSystem.IsLinux() ? RegexOptions.None : RegexOptions.IgnoreCase;
            if (!p.Contains('/'))
            {
                var segment = new Regex("^" + SegmentRegex(p) + "$", options);
                return relativePath.Split('/').Any(s => segment.IsMatch(s));
            }

            var whole = new Regex("^" + PathRegex(p) + "(/.*)?$", options);
            return whole.IsMatch(relativePath);
        }

        private static string SegmentRegex(string p)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in p)
            {
                sb.Append(c switch { '*' => "[^/]*", '?' => "[^/]", _ => Regex.Escape(c.ToString()) });
            }
            return sb.ToString();
        }

        private static string PathRegex(string p)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < p.Length; i++)
            {
                if (p[i] == '*' && i + 1 < p.Length && p[i + 1] == '*')
                {
                    bool slashAfter = i + 2 < p.Length && p[i + 2] == '/';
                    sb.Append(slashAfter ? "(.*/)?" : ".*");
                    i += slashAfter ? 2 : 1;
                }
                else if (p[i] == '*') sb.Append("[^/]*");
                else if (p[i] == '?') sb.Append("[^/]");
                else sb.Append(Regex.Escape(p[i].ToString()));
            }
            return sb.ToString();
        }
    }
}

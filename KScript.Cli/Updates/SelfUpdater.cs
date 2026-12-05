using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;

using KScript.Ide;

namespace KScript.Updates
{
    /// <summary>
    /// <c>kscript update</c>: replaces the running single-file binary with the newest GitHub release.
    /// Release assets are named <c>kscript-&lt;rid&gt;.tar.gz</c> (<c>.zip</c> on Windows), as built by
    /// .github/workflows/release.yml.
    /// </summary>
    /// <summary>What <c>kscript update</c> needs from the machine; tests swap parts of it.</summary>
    internal sealed class UpdateEnvironment
    {
        public string Repository { get; set; } = Environment.GetEnvironmentVariable("KSCRIPT_REPO") ?? SelfUpdater.DefaultRepository;
        public string CurrentVersion { get; set; } = SelfUpdater.CurrentVersion;
        public string RuntimeId { get; set; } = SelfUpdater.RuntimeId();
        public string Token { get; set; } = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        /// <summary>The installed binary to replace, or null when running from a .NET build.</summary>
        public string TargetPath { get; set; } = SelfUpdater.InstalledBinaryPath(SelfUpdater.AssemblyLocation(), Environment.ProcessPath);
        public bool Windows { get; set; } = OperatingSystem.IsWindows();
        private HttpMessageHandler handler;

        /// <summary>How GitHub is reached; made when first used, since every kscript start makes an environment to check its version.</summary>
        public HttpMessageHandler Handler { get => handler ??= new HttpClientHandler(); set => handler = value; }
        /// <summary>Runs a binary with --version: its output, or null when it doesn't start.</summary>
        public Func<string, string> RunVersion { get; set; } = binary => SelfUpdater.RunVersion(binary);

        /// <summary>Reads an environment variable, such as KSCRIPT_USE.</summary>
        public Func<string, string> Variable { get; set; } = Environment.GetEnvironmentVariable;

        /// <summary>The folder kscript was started in, where kscript version looks for the project's kscript.json.</summary>
        public string WorkingDirectory { get; set; } = KScript.Runtime.WorkingFolder.Current;

        /// <summary>Runs another version's kscript with these arguments and returns its exit code (kscript version's switch).</summary>
        public Func<string, IReadOnlyList<string>, string, int> Launch { get; set; } = VersionSwitch.Launch;

        private JitEnvironment jit;

        /// <summary>The JIT runtime kscript serve and --jit hand over to (kscript version and kscript version jit).</summary>
        public JitEnvironment Jit { get => jit ??= new JitEnvironment(); set => jit = value; }

        /// <summary>The versions kept beside the installed kscript, or null when running from a .NET build.</summary>
        public VersionStore Store => TargetPath == null ? null : new VersionStore(VersionsFolder ?? VersionStore.FolderFor(TargetPath), Windows);

        /// <summary>Where the versions are kept, when not beside <see cref="TargetPath"/> (tests).</summary>
        public string VersionsFolder { get; set; }

        private IIdeHost ideHost;

        /// <summary>The editors whose KScript extension is updated too; by default the real machine, using the same GitHub settings.</summary>
        public IIdeHost IdeHost
        {
            get => ideHost ??= new SystemIdeHost(Handler, Repository, CurrentVersion, Token);
            set => ideHost = value;
        }
    }

    public static class SelfUpdater
    {
        public const string DefaultRepository = "kylepantall/kscript";

        /// <summary>The version this binary was built as, e.g. "0.1.0" (release builds pass it from the tag).</summary>
        public static string CurrentVersion
        {
            get
            {
                var assembly = Assembly.GetEntryAssembly() ?? typeof(SelfUpdater).Assembly;
                string informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0";
                int plus = informational.IndexOf('+');
                return plus >= 0 ? informational.Substring(0, plus) : informational;
            }
        }

        /// <summary>The release runtime id for this machine, or null when no release is built for it.</summary>
        public static string RuntimeId(OSPlatform? os = null, Architecture? arch = null)
        {
            Architecture a = arch ?? RuntimeInformation.OSArchitecture;
            bool Is(OSPlatform p) => os.HasValue ? os.Value == p : RuntimeInformation.IsOSPlatform(p);

            if (Is(OSPlatform.Windows))
            {
                // Windows on Arm runs the x64 build under emulation.
                return a == Architecture.X64 || a == Architecture.Arm64 ? "win-x64" : null;
            }

            string cpu = a switch { Architecture.X64 => "x64", Architecture.Arm64 => "arm64", _ => null };
            if (cpu == null)
            {
                return null;
            }

            if (Is(OSPlatform.OSX))
            {
                return "osx-" + cpu;
            }

            return Is(OSPlatform.Linux) ? "linux-" + cpu : null;
        }

        public static string AssetName(string rid) => rid.StartsWith("win-", StringComparison.Ordinal) ? $"kscript-{rid}.zip" : $"kscript-{rid}.tar.gz";

        /// <summary>The release archive holding the single-file kscript that kscript compile builds programs from.</summary>
        public static string RuntimeAssetName(string rid) => AssetName(rid).Replace("kscript-", "kscript-runtime-", StringComparison.Ordinal);

        /// <summary>Parses "v1.2.3", "1.2", "1.2.3-beta.1" (the prerelease part is ignored).</summary>
        public static bool TryParseVersion(string text, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string s = text.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(1);
            }

            int cut = s.IndexOfAny(new[] { '-', '+' });
            if (cut >= 0)
            {
                s = s.Substring(0, cut);
            }

            if (!Version.TryParse(s.Contains('.') ? s : s + ".0", out var v))
            {
                return false;
            }

            version = new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
            return true;
        }

        /// <summary>True when <paramref name="latest"/> is a higher version than <paramref name="current"/>.</summary>
        public static bool IsNewer(string latest, string current) =>
            TryParseVersion(latest, out var l) && (!TryParseVersion(current, out var c) || l > c);

        public static int Run(string[] args, TextWriter output, TextWriter error) => Run(args, output, error, null);

        internal static int Run(string[] args, TextWriter output, TextWriter error, UpdateEnvironment environment)
        {
            bool checkOnly = args.Contains("--check");
            bool force = args.Contains("--force");
            bool ide = !args.Contains("--no-ide");
            for (int i = 0; i < args.Length; i++)
            {
                if (CliFlags.Retired("update", args[i]) is string renamed)
                {
                    // One installed kscript keeps every version now: replacing it with an older one would lose kscript version.
                    error.WriteLine(renamed);
                    return ExitCodes.Usage;
                }
                if (args[i] == "--help" || args[i] == "-h")
                {
                    output.WriteLine(CliReference.Usage("update"));
                    output.WriteLine("  --check           Only report whether a newer release exists.");
                    output.WriteLine("  --force           Reinstall even when already up to date.");
                    output.WriteLine("  --no-ide          Leave the KScript extension in your editors as it is.");
                    output.WriteLine("The KScript extension is updated to the same release in every editor that has it (VS Code, Cursor, VSCodium, Windsurf).");
                    return 0;
                }
                else if (args[i] is not ("--check" or "--force" or "--no-ide"))
                {
                    // A mistyped --check must never go on to install a release.
                    error.WriteLine(CliReference.UnknownOption("update", args[i]));
                    return ExitCodes.Usage;
                }
            }

            try
            {
                return RunAsync(checkOnly, force, ide, output, error, environment ?? new UpdateEnvironment()).GetAwaiter().GetResult();
            }
            catch (HttpRequestException ex)
            {
                KScript.Runtime.ErrorReport.Write(error, "Could not reach GitHub.", ex);
                return 1;
            }
            catch (UnauthorizedAccessException ex)
            {
                KScript.Runtime.ErrorReport.Write(error, "No permission to replace the kscript binary.", ex);
                error.WriteLine((environment?.Windows ?? OperatingSystem.IsWindows())
                    ? "Re-run from a terminal opened as Administrator, or reinstall with install.ps1."
                    : "Re-run with sudo, or reinstall into a folder you own with install.sh.");
                return 1;
            }
        }

        static async Task<int> RunAsync(bool checkOnly, bool force, bool ide, TextWriter output, TextWriter error, UpdateEnvironment env)
        {
            string repo = env.Repository;
            string current = env.CurrentVersion;

            string rid = env.RuntimeId;
            if (rid == null)
            {
                error.WriteLine($"No kscript release is built for {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}).");
                return 1;
            }

            using var releases = new Releases(env);
            Release release;
            try
            {
                release = await releases.LatestAsync();
            }
            catch (ReleaseException ex)
            {
                error.WriteLine(ex.Message);
                return 1;
            }
            string latestTag = release.Tag;
            string assetName = AssetName(rid);
            VersionStore store = env.Store;

            bool newer = IsNewer(latestTag, current);
            if (checkOnly)
            {
                var check = new KScript.Output.CliOutput(output);
                if (newer) check.Info($"kscript {latestTag.TrimStart('v')} is available (you have {current}). Run: kscript update");
                else check.Success($"kscript {current} is up to date (latest release: {latestTag}).");
                return ide ? await IdeCommand.UpdateInstalledAsync(latestTag, force, checkOnly: true, output, error, env.IdeHost) : 0;
            }

            if (!newer && !force)
            {
                // The CLI is current, but an editor may still have an older extension.
                new KScript.Output.CliOutput(output).Success($"kscript {current} is up to date.");
                ClearDefault(store, output);
                return ide ? await IdeCommand.UpdateInstalledAsync(latestTag, force, checkOnly: false, output, error, env.IdeHost) : 0;
            }

            if (release.Url(assetName) == null)
            {
                error.WriteLine($"Release {latestTag} has no {assetName} download.");
                return 1;
            }

            string target = env.TargetPath;
            if (target == null)
            {
                error.WriteLine("This kscript is running from a .NET build, not an installed binary, so it can't update itself.");
                error.WriteLine("Use git pull to update the source, or install a release with install.sh / install.ps1.");
                return 1;
            }

            // Releases from somewhere other than kscript's own repository are named, so a stray KSCRIPT_REPO is seen.
            if (!string.Equals(repo, DefaultRepository, StringComparison.OrdinalIgnoreCase))
                new KScript.Output.CliOutput(output).Info($"Using releases from {repo} (KSCRIPT_REPO).");
            new KScript.Output.CliOutput(output).Info($"Downloading kscript {latestTag} ({assetName})...");
            string dir = Path.GetDirectoryName(target);
            string staged = Path.Combine(dir, $".kscript-update-{Guid.NewGuid():N}" + (env.Windows ? ".exe" : ""));
            MemoryStream archive;

            try
            {
                try
                {
                    archive = new MemoryStream(await releases.DownloadAsync(release, assetName, new KScript.Output.CliOutput(output).Info));
                }
                catch (ReleaseException ex)
                {
                    error.WriteLine(ex.Message);
                    return 1;
                }
                ExtractBinary(archive, assetName, staged);

                if (!env.Windows && !OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(staged, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }

                string stagedVersion = env.RunVersion(staged);
                if (stagedVersion == null)
                {
                    error.WriteLine("The downloaded binary didn't start, so the installed kscript was left as it was.");
                    return 1;
                }

                ReplaceBinary(staged, target, env.Windows);

                // The native libraries the desktop UI needs ship beside kscript (Native AOT can't embed them).
                archive.Position = 0;
                try
                {
                    ExtractCompanions(archive, assetName, dir);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    KScript.Runtime.ErrorReport.Write(error, "kscript was updated, but its UI libraries couldn't be replaced. Close any running kscript apps and run: kscript update --force", ex);
                }
            }
            finally
            {
                TryDelete(staged);
            }

            new KScript.Output.CliOutput(output).Success($"Updated kscript {current} -> {latestTag.TrimStart('v')} ([{target}])");
            ClearDefault(store, output);
            return ide ? await IdeCommand.UpdateInstalledAsync(latestTag, force, checkOnly: false, output, error, env.IdeHost) : 0;
        }

        /// <summary>
        /// kscript update moves this computer to the newest release, so a default chosen with kscript version use goes.
        /// A project's own version, in its kscript.json, stays.
        /// </summary>
        static void ClearDefault(VersionStore store, TextWriter output)
        {
            if (store?.Default is not string chosen) return;
            store.Default = null;
            new KScript.Output.CliOutput(output).Info($"This computer ran KScript {chosen} (kscript version use {chosen}); it runs the installed kscript again now.");
        }

        /// <summary>Where kscript's own assembly is on disk: empty in a single-file or Native AOT build, which is how those are told apart.</summary>
        [UnconditionalSuppressMessage("SingleFile", "IL3000", Justification = "An empty location is the signal: it means kscript is one binary.")]
        internal static string AssemblyLocation() => typeof(SelfUpdater).Assembly.Location;

        /// <summary>The path of the running single-file binary, or null when running as a framework-dependent dll.</summary>
        internal static string InstalledBinaryPath(string assemblyLocation, string path)
        {
            // A single-file app's assemblies have no location on disk.
            if (!string.IsNullOrEmpty(assemblyLocation) || path == null)
            {
                return null;
            }

            // Follow a symlink (e.g. /usr/local/bin/kscript -> ~/.kscript/bin/kscript) so the real file is replaced.
            var info = new FileInfo(path);
            if (info.LinkTarget != null)
            {
                var resolved = info.ResolveLinkTarget(returnFinalTarget: true);
                if (resolved != null)
                {
                    path = resolved.FullName;
                }
            }

            return path;
        }

        /// <summary>
        /// The file name of an archive entry at the top of the archive (<c>kscript</c>, <c>./libSkiaSharp.dylib</c>),
        /// or null for a folder or anything inside one.
        /// </summary>
        internal static string TopLevelName(string entryName)
        {
            string name = entryName.Replace('\\', '/');
            while (name.StartsWith("./", StringComparison.Ordinal)) name = name.Substring(2);
            return name.Length == 0 || name.Contains('/') ? null : name;
        }

        /// <summary>
        /// Writes the other files of a release archive (the desktop UI's native libraries) into <paramref name="dir"/>,
        /// each staged and then moved into place. Returns their names; older releases have none.
        /// </summary>
        internal static List<string> ExtractCompanions(Stream archive, string assetName, string dir)
        {
            var written = new List<string>();
            void Write(string name, Action<string> extract)
            {
                // Only files at the top of the archive sit beside kscript. Anything in a folder (such as a macOS
                // KScript.dsym bundle, whose DWARF/KScript would land on kscript on a case-insensitive disk) is skipped,
                // and so is any name that differs from kscript only in case.
                name = TopLevelName(name);
                if (name == null || string.Equals(name, "kscript", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "kscript.exe", StringComparison.OrdinalIgnoreCase)) return;
                string staged = Path.Combine(dir, $".kscript-update-{Guid.NewGuid():N}-{name}");
                try
                {
                    extract(staged);
                    File.Move(staged, Path.Combine(dir, name), overwrite: true);
                    written.Add(name);
                }
                finally
                {
                    TryDelete(staged);
                }
            }

            if (assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
                foreach (ZipArchiveEntry entry in zip.Entries) Write(entry.FullName, path => entry.ExtractToFile(path, overwrite: true));
                return written;
            }

            using var gzip = new GZipStream(archive, CompressionMode.Decompress, leaveOpen: true);
            using var tar = new TarReader(gzip);
            TarEntry e;
            while ((e = tar.GetNextEntry()) != null)
            {
                if (e.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                {
                    TarEntry current = e;
                    Write(current.Name, path => current.ExtractToFile(path, overwrite: true));
                }
            }
            return written;
        }

        internal static void ExtractBinary(Stream archive, string assetName, string destination)
        {
            if (assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
                var entry = zip.Entries.FirstOrDefault(e => string.Equals(TopLevelName(e.FullName), "kscript.exe", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"{assetName} has no kscript.exe inside.");
                entry.ExtractToFile(destination, overwrite: true);
                return;
            }

            using var gzip = new GZipStream(archive, CompressionMode.Decompress, leaveOpen: true);
            using var tar = new TarReader(gzip);
            TarEntry e;
            while ((e = tar.GetNextEntry()) != null)
            {
                if ((e.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile) && TopLevelName(e.Name) == "kscript")
                {
                    e.ExtractToFile(destination, overwrite: true);
                    return;
                }
            }

            throw new InvalidDataException($"{assetName} has no kscript binary inside.");
        }

        /// <summary>Runs <c>binary --version</c> and returns its output, or null if it fails to start.</summary>
        internal static string RunVersion(string binary, int timeoutMilliseconds = 30000)
        {
            try
            {
                using var p = Process.Start(new ProcessStartInfo(binary, "--version")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                });
                string text = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(timeoutMilliseconds))
                {
                    try { p.Kill(); } catch { }
                    return null;
                }
                return p.ExitCode == 0 ? text.Trim() : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Moves <paramref name="staged"/> over <paramref name="target"/>. On Unix a rename replaces the file even while it
        /// runs. Windows locks a running exe against writes but allows renaming it, so the old exe is moved aside to
        /// <c>kscript.exe.old</c> and removed by <see cref="CleanupPreviousBinary"/> on the next start.
        /// </summary>
        internal static void ReplaceBinary(string staged, string target, bool windows)
        {
            if (!windows)
            {
                File.Move(staged, target, overwrite: true);
                return;
            }

            string old = target + ".old";
            TryDelete(old);
            if (Path.Exists(old))
            {
                // A previous update's exe is still running; pick another name for this one.
                old = target + $".{Guid.NewGuid():N}.old";
            }

            File.Move(target, old);
            try
            {
                File.Move(staged, target);
            }
            catch
            {
                File.Move(old, target);
                throw;
            }
        }

        /// <summary>Deletes exes left behind by an earlier update on Windows. Safe to call on every start.</summary>
        public static void CleanupPreviousBinary() => CleanupPreviousBinary(Environment.ProcessPath, OperatingSystem.IsWindows());

        internal static void CleanupPreviousBinary(string path, bool windows)
        {
            if (!windows)
            {
                return;
            }

            try
            {
                string dir = Path.GetDirectoryName(path);
                if (dir == null)
                {
                    return;
                }

                foreach (var file in Directory.EnumerateFiles(dir, Path.GetFileName(path) + ".*old"))
                {
                    TryDelete(file);
                }
            }
            catch (Exception)
            {
                // Best effort only.
            }
        }

        internal static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
                // Still locked or already gone.
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using KScript.Output;
using KScript.Projects;

namespace KScript.Updates
{
    /// <summary>Where the version of KScript to run came from.</summary>
    internal enum VersionSource
    {
        /// <summary>Nothing asked for one: the installed kscript runs.</summary>
        Installed,
        /// <summary>The KSCRIPT_USE environment variable.</summary>
        Variable,
        /// <summary>The project's kscript.json, its "kscript" setting.</summary>
        Project,
        /// <summary>This computer's default, from kscript version use.</summary>
        Default,
    }

    /// <summary>The version asked for (0.50.0, 0.50 or latest), and who asked: the file or variable that set it.</summary>
    internal sealed record WantedVersion(string Version, VersionSource Source, string From)
    {
        /// <summary>Who asked, in words: "kscript.json in /home/me/shop".</summary>
        public string Describe() => Source switch
        {
            VersionSource.Variable => $"the {VersionSwitch.VersionVariable} environment variable",
            VersionSource.Project => $"\"kscript\": \"{Version}\" in {From}",
            VersionSource.Default => $"this computer's default (kscript version use {Version})",
            _ => "the installed kscript",
        };
    }

    /// <summary>
    /// Runs the version of KScript a project or this computer asks for. The installed kscript (the one on PATH) reads
    /// KSCRIPT_USE, then the nearest kscript.json's <c>"kscript"</c> setting, then the default set with
    /// <c>kscript version use</c>. When that names another version, it runs that version's kscript, kept in the
    /// versions folder, with the same arguments, downloading it the first time.
    /// </summary>
    public static class VersionSwitch
    {
        /// <summary>Runs one command with another version: KSCRIPT_USE=0.50.0 kscript test. (KSCRIPT_VERSION is the install script's.)</summary>
        public const string VersionVariable = KScript.Runtime.EnvironmentVariables.Use;

        /// <summary>Set for the kscript a switch starts, so it runs the command itself instead of switching again.</summary>
        public const string SwitchedVariable = KScript.Runtime.EnvironmentVariables.Switched;

        /// <summary>The commands the installed kscript always runs itself: they manage the versions.</summary>
        private static readonly string[] OwnCommands = { "version", "update" };

        /// <summary>
        /// Runs <paramref name="args"/> with the version asked for, when that is another version, and returns its exit
        /// code. Null means this kscript runs the command itself.
        /// </summary>
        public static int? Run(string[] args, TextWriter error) => Run(args, error, null);

        internal static int? Run(string[] args, TextWriter error, UpdateEnvironment env)
        {
            env ??= new UpdateEnvironment();
            try
            {
                if (!string.IsNullOrEmpty(env.Variable(SwitchedVariable))) return null;
                if (args.FirstOrDefault(a => !a.StartsWith("-", StringComparison.Ordinal)) is string command && OwnCommands.Contains(command)) return null;
                VersionStore store = env.Store;
                if (store == null) return null;

                WantedVersion wanted = Wanted(env, store);
                if (wanted.Source == VersionSource.Installed) return null;
                if (wanted.Version == null)
                {
                    new CliOutput(error).Error($"{VersionVariable} is '{env.Variable(VersionVariable)}', which isn't a KScript version. Use a release such as 0.50.0, a series such as 0.50, or latest.");
                    return ExitCodes.Usage;
                }

                string version = Pick(wanted.Version, env.CurrentVersion, store);
                if (version == null)
                {
                    using var releases = new Releases(env);
                    Release release = FindAsync(releases, wanted.Version, store).GetAwaiter().GetResult();
                    if (release.Version == env.CurrentVersion) return null;
                    var say = new CliOutput(error);
                    say.Info($"KScript {release.Version} is asked for by {wanted.Describe()}. Downloading it (only this once)...");
                    store.InstallAsync(releases, release, env.RuntimeId, env.RunVersion, say.Info).GetAwaiter().GetResult();
                    version = release.Version;
                }
                if (version == env.CurrentVersion) return null;
                return env.Launch(store.Binary(version), args, version);
            }
            catch (Exception ex) when (ex is ReleaseException || ex is System.Net.Http.HttpRequestException || ex is IOException
                || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is TaskCanceledException)
            {
                if (ex is ReleaseException) KScript.Runtime.ErrorReport.WriteMessage(error, ex.Message);
                else KScript.Runtime.ErrorReport.Write(error, "Could not get the version of KScript asked for.", ex);
                error.WriteLine("kscript version shows which version is asked for and why.");
                return 1;
            }
        }

        /// <summary>The version asked for here, and who asked. Version is null when KSCRIPT_USE isn't a version.</summary>
        internal static WantedVersion Wanted(UpdateEnvironment env, VersionStore store)
        {
            string variable = env.Variable(VersionVariable);
            if (!string.IsNullOrWhiteSpace(variable)) return new WantedVersion(KScriptVersions.Normalize(variable), VersionSource.Variable, VersionVariable);

            if (ProjectPin(env.WorkingDirectory) is (string pinned, string file)) return new WantedVersion(pinned, VersionSource.Project, file);

            string chosen = store?.Default;
            if (chosen != null) return new WantedVersion(chosen, VersionSource.Default, Path.Combine(store.Folder, VersionStore.DefaultFile));
            return new WantedVersion(env.CurrentVersion, VersionSource.Installed, null);
        }

        /// <summary>
        /// The nearest kscript.json's "kscript" setting and the file, or null when there is no project or it sets none.
        /// Only that one setting is read, so a kscript.json with other problems still switches, and the version it
        /// names reports them.
        /// </summary>
        internal static (string Version, string File)? ProjectPin(string folder)
        {
            string file = ProjectConfig.Find(folder);
            if (file == null) return null;
            try
            {
                using JsonDocument json = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (json.RootElement.ValueKind == JsonValueKind.Object
                    && json.RootElement.TryGetProperty("kscript", out JsonElement setting) && setting.ValueKind == JsonValueKind.String
                    && KScriptVersions.Normalize(setting.GetString()) is string version && version != KScriptVersions.Latest)
                {
                    return (version, file);
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
            {
                // kscript.json can't be read: the command reports that itself.
            }
            return null;
        }

        /// <summary>
        /// The newest version on this computer that <paramref name="wanted"/> asks for: this kscript or a kept one.
        /// Null when none is (latest is never answered from the computer: it needs GitHub).
        /// </summary>
        internal static string Pick(string wanted, string current, VersionStore store) =>
            KScriptVersions.Newest(wanted, store.Installed().Append(current));

        /// <summary>The release <paramref name="wanted"/> asks for: the latest, an exact one by its tag, or the newest of a series.</summary>
        internal static async Task<Release> FindAsync(Releases releases, string wanted, VersionStore store)
        {
            if (wanted == KScriptVersions.Latest) return await releases.LatestAsync();
            if (KScriptVersions.IsExact(wanted)) return await releases.TaggedAsync("v" + wanted);
            return (await releases.AllAsync()).FirstOrDefault(r => KScriptVersions.Matches(wanted, r.Version))
                ?? throw new ReleaseException($"There is no KScript {wanted}.x release. kscript version list --available shows the releases there are.");
        }

        /// <summary>Runs a kept kscript with the same arguments, in the same terminal, and returns its exit code.</summary>
        internal static int Launch(string binary, IReadOnlyList<string> args, string version)
        {
            var start = new ProcessStartInfo(binary) { UseShellExecute = false };
            foreach (string arg in args) start.ArgumentList.Add(arg);
            start.Environment[SwitchedVariable] = version;

            // Ctrl+C reaches both: the other kscript stops its work, and this one waits for it to finish.
            ConsoleCancelEventHandler wait = (_, e) => e.Cancel = true;
            Console.CancelKeyPress += wait;
            try
            {
                using Process process = Process.Start(start);
                process.WaitForExit();
                return process.ExitCode;
            }
            finally
            {
                Console.CancelKeyPress -= wait;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using KScript.Output;
using KScript.Projects;

namespace KScript.Updates
{
    /// <summary>
    /// <c>kscript version</c>: which version of KScript runs here and why, and the versions kept on this computer.
    /// <c>use</c> picks this computer's default, <c>pin</c> writes a project's version into its kscript.json,
    /// <c>install</c> and <c>remove</c> add and delete kept versions, and <c>list</c> shows them (with
    /// <c>--available</c>, every release there is). <c>jit</c> gets this version's JIT runtime ahead of time.
    /// </summary>
    public static class VersionCommand
    {
        private static readonly string[] Actions = { "list", "install", "use", "pin", "unpin", "remove", "jit" };

        public static int Run(string[] args, TextWriter output, TextWriter error) => Run(args, output, error, null);

        internal static int Run(string[] args, TextWriter output, TextWriter error, UpdateEnvironment env)
        {
            string action = null, version = null;
            bool available = false;
            foreach (string arg in args)
            {
                if (arg is "--help" or "-h")
                {
                    CliReference.PrintCommand(output, CliReference.Get("version"));
                    return 0;
                }
                if (arg == "--available") available = true;
                else if (arg.StartsWith("-", StringComparison.Ordinal))
                {
                    error.WriteLine(CliReference.UnknownOption("version", arg));
                    return ExitCodes.Usage;
                }
                else if (action == null)
                {
                    if (!Actions.Contains(arg))
                    {
                        string hint = KScriptVersions.Normalize(arg) != null ? $" To switch to it, run: kscript version use {arg}" : "";
                        new CliOutput(error).Error($"kscript version has no '{arg}'. Use list, install, use, pin, unpin, remove or jit.{hint}");
                        return ExitCodes.Usage;
                    }
                    action = arg;
                }
                else if (version == null) version = arg;
                else
                {
                    error.WriteLine(CliReference.Usage("version"));
                    return ExitCodes.Usage;
                }
            }

            if (available && action != "list")
            {
                new CliOutput(error).Error("--available goes with list: kscript version list --available");
                return ExitCodes.Usage;
            }
            bool needsVersion = action is "install" or "use" or "pin" or "remove";
            if (needsVersion && version == null)
            {
                new CliOutput(error).Error($"kscript version {action} needs a version, such as: kscript version {action} {(action == "remove" ? "0.50.0" : "0.50.0 (or latest)")}");
                return ExitCodes.Usage;
            }
            if (!needsVersion && version != null)
            {
                error.WriteLine(CliReference.Usage("version"));
                return ExitCodes.Usage;
            }
            string wanted = version == null ? null : KScriptVersions.Normalize(version);
            if (version != null && (wanted == null || (action == "remove" && !KScriptVersions.IsExact(wanted))))
            {
                new CliOutput(error).Error(action == "remove"
                    ? $"'{version}' isn't one version. Name the version to remove exactly, such as 0.50.0: kscript version list shows the ones kept."
                    : $"'{version}' isn't a KScript version. Use a release such as 0.50.0, a series such as 0.50 (its newest release), or latest.");
                return ExitCodes.Usage;
            }

            env ??= new UpdateEnvironment();
            var context = new Context(env, output, error);
            try
            {
                return action switch
                {
                    null => context.Show(),
                    "list" => available ? context.ListAvailableAsync().GetAwaiter().GetResult() : context.List(),
                    "install" => context.InstallAsync(wanted).GetAwaiter().GetResult(),
                    "use" => context.UseAsync(wanted).GetAwaiter().GetResult(),
                    "pin" => context.PinAsync(wanted).GetAwaiter().GetResult(),
                    "unpin" => context.Unpin(),
                    "jit" => JitHandover.Fetch(output, error, env.Jit),
                    _ => context.Remove(wanted),
                };
            }
            catch (ReleaseException ex)
            {
                KScript.Runtime.ErrorReport.WriteMessage(error, ex.Message);
                return 1;
            }
            catch (System.Net.Http.HttpRequestException ex)
            {
                KScript.Runtime.ErrorReport.Write(error, "Could not reach GitHub.", ex);
                return 1;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
            {
                KScript.Runtime.ErrorReport.Write(error, "Could not change the versions kept on this computer.", ex);
                return 1;
            }
        }

        private sealed class Context
        {
            private readonly UpdateEnvironment env;
            private readonly CliOutput output, error;
            private readonly VersionStore store;

            public Context(UpdateEnvironment env, TextWriter output, TextWriter error)
            {
                this.env = env;
                this.output = new CliOutput(output);
                this.error = new CliOutput(error);
                store = env.Store;
            }

            private string Current => env.CurrentVersion;

            /// <summary>kscript version: the version that runs here, who chose it, and where it is.</summary>
            public int Show()
            {
                WantedVersion wanted = VersionSwitch.Wanted(env, store);
                if (store == null)
                {
                    output.Line($"KScript {Current}");
                    output.Comment("  This kscript runs from a .NET build, so it can't switch versions. Install a release to use kscript version.");
                    output.TwoColumn("JIT compiler", JitHandover.Describe(env.Jit));
                    return 0;
                }

                string running = wanted.Version == null ? null : VersionSwitch.Pick(wanted.Version, Current, store);
                output.Line($"KScript {output.Style.Bold(running ?? wanted.Version ?? "?")}");
                output.TwoColumn("Chosen by", wanted.Describe());
                if (running == null)
                    output.TwoColumn("Runs from", wanted.Version == null ? $"nothing: {VersionSwitch.VersionVariable} isn't a version" : "not on this computer yet: it's downloaded the first time it runs");
                else output.TwoColumn("Runs from", running == Current ? env.TargetPath : store.Binary(running));
                if (wanted.Source != VersionSource.Default && store.Default is string chosen) output.TwoColumn("This computer's default", chosen);
                output.TwoColumn("Installed kscript", $"{Current} ({env.TargetPath})");
                output.TwoColumn("JIT compiler", JitHandover.Describe(env.Jit));
                return 0;
            }

            /// <summary>kscript version list: the installed kscript and every kept version.</summary>
            public int List()
            {
                if (!Installed()) return 1;
                WantedVersion wanted = VersionSwitch.Wanted(env, store);
                string here = wanted.Version == null ? null : VersionSwitch.Pick(wanted.Version, Current, store);
                string chosen = store.Default;
                var versions = store.Installed().Append(Current).Distinct().OrderByDescending(KScriptVersions.Order);
                foreach (string version in versions)
                {
                    var notes = new List<string>();
                    if (version == here) notes.Add(output.Style.Green("runs here"));
                    if (version == chosen) notes.Add("this computer's default");
                    if (version == Current) notes.Add("the installed kscript");
                    output.TwoColumn(version, string.Join(", ", notes));
                }
                output.NewLine();
                output.Comment("  kscript version use <version> switches this computer; kscript version pin <version> sets this project's.");
                return 0;
            }

            /// <summary>kscript version list --available: every release, newest first, marking the ones on this computer.</summary>
            public async Task<int> ListAvailableAsync()
            {
                using var releases = new Releases(env);
                List<Release> all = await releases.AllAsync();
                var kept = new HashSet<string>(store?.Installed() ?? new List<string>()) { Current };
                foreach (Release release in all)
                    output.TwoColumn(release.Version, kept.Contains(release.Version) ? output.Style.Green("on this computer") : "");
                return 0;
            }

            /// <summary>kscript version install: keeps a version on this computer, ready to switch to.</summary>
            public async Task<int> InstallAsync(string wanted)
            {
                if (!Installed()) return 1;
                (string version, bool downloaded) = await EnsureAsync(wanted, offline: false);
                if (!downloaded)
                {
                    output.Success($"KScript {version} is already on this computer.");
                    return 0;
                }
                output.Success($"Installed KScript {version} ([{store.Binary(version)}]). Switch to it with: kscript version use {version}");
                return 0;
            }

            /// <summary>kscript version use: this computer's default version, for every folder without a project version.</summary>
            public async Task<int> UseAsync(string wanted)
            {
                if (!Installed()) return 1;
                (string version, _) = await EnsureAsync(wanted, offline: true);
                store.Default = version == Current ? null : version;
                output.Success($"kscript now runs KScript {version} on this computer.");
                Overridden(VersionSwitch.Wanted(env, store), version);
                return 0;
            }

            /// <summary>kscript version pin: writes the version into the project's kscript.json, and gets it ready.</summary>
            public async Task<int> PinAsync(string wanted)
            {
                if (!Installed()) return 1;
                string file = ProjectConfig.Find(env.WorkingDirectory);
                if (file == null)
                {
                    error.Error("There is no kscript.json here or in a folder above, so there is no project to pin. kscript make project makes one; kscript version use sets this computer's version instead.");
                    return 1;
                }
                (string version, _) = await EnsureAsync(wanted, offline: true);
                // A series stays a series: "0.50" keeps taking the newest 0.50.x. latest is written as the release it is now.
                string pin = wanted == KScriptVersions.Latest || KScriptVersions.IsExact(wanted) ? version : wanted;
                File.WriteAllText(file, KScript.Cli.JsonConfigEdit.SetProperty(File.ReadAllText(file), new[] { "kscript" }, KScript.Cli.JsonConfigEdit.Quote(pin)));
                output.Success($"Pinned the project to KScript {pin} (\"kscript\": \"{pin}\" in [{file}]).{(pin != version ? $" It runs {version} now." : "")}");
                if (!string.IsNullOrWhiteSpace(env.Variable(VersionSwitch.VersionVariable)))
                    output.Info($"{VersionSwitch.VersionVariable} is set, so it still decides the version in this terminal.");
                return 0;
            }

            /// <summary>kscript version unpin: takes the "kscript" setting out of the project's kscript.json.</summary>
            public int Unpin()
            {
                string file = ProjectConfig.Find(env.WorkingDirectory);
                if (file == null || VersionSwitch.ProjectPin(env.WorkingDirectory) == null)
                {
                    output.Info(file == null ? "There is no kscript.json here, so there is nothing to unpin." : $"[{file}] doesn't pin a version.");
                    return 0;
                }
                File.WriteAllText(file, KScript.Cli.JsonConfigEdit.RemoveProperty(File.ReadAllText(file), "kscript"));
                WantedVersion now = store == null ? null : VersionSwitch.Wanted(env, store);
                output.Success($"The project no longer pins a version ([{file}]).{(now == null ? "" : $" It runs {VersionSwitch.Pick(now.Version ?? Current, Current, store) ?? now.Version}, from {now.Describe()}.")}");
                return 0;
            }

            /// <summary>kscript version remove: deletes a kept version.</summary>
            public int Remove(string version)
            {
                if (!Installed()) return 1;
                if (version == Current && !store.Has(version))
                {
                    error.Error($"KScript {version} is the installed kscript ([{env.TargetPath}]), not a kept version. kscript update replaces it.");
                    return 1;
                }
                if (!store.Has(version))
                {
                    error.Error($"KScript {version} isn't on this computer. kscript version list shows the versions that are.");
                    return 1;
                }
                if (store.Default == version)
                {
                    error.Error($"KScript {version} is this computer's default. Switch to another first, such as: kscript version use {Current}");
                    return 1;
                }
                store.Remove(version);
                output.Success($"Removed KScript {version}.");
                if (VersionSwitch.ProjectPin(env.WorkingDirectory) is (string pinned, string file) && KScriptVersions.Matches(pinned, version))
                    output.Info($"This project pins {pinned} ([{file}]), so it's downloaded again the next time kscript runs here.");
                return 0;
            }

            /// <summary>
            /// The exact version <paramref name="wanted"/> asks for, kept on this computer (or the installed kscript), and
            /// whether it was downloaded. <paramref name="offline"/> answers a series from what is already here.
            /// </summary>
            private async Task<(string Version, bool Downloaded)> EnsureAsync(string wanted, bool offline)
            {
                if (KScriptVersions.IsExact(wanted) || offline)
                {
                    string here = VersionSwitch.Pick(wanted, Current, store);
                    if (here != null) return (here, false);
                }
                using var releases = new Releases(env);
                Release release = await VersionSwitch.FindAsync(releases, wanted, store);
                if (release.Version == Current || store.Has(release.Version)) return (release.Version, false);
                output.Info($"Downloading KScript {release.Version} ({SelfUpdater.AssetName(env.RuntimeId)})...");
                await store.InstallAsync(releases, release, env.RuntimeId, env.RunVersion, output.Info);
                return (release.Version, true);
            }

            /// <summary>Says when a project or KSCRIPT_USE still picks another version in this folder.</summary>
            private void Overridden(WantedVersion now, string version)
            {
                if (now.Source is VersionSource.Project or VersionSource.Variable && !KScriptVersions.Matches(now.Version ?? "", version))
                    output.Info($"Here, {now.Describe()} still picks the version.{(now.Source == VersionSource.Project ? " kscript version unpin removes it." : "")}");
            }

            /// <summary>False (with why) when this kscript runs from a .NET build, which keeps no versions.</summary>
            private bool Installed()
            {
                if (store != null && env.RuntimeId != null) return true;
                error.Error(store == null
                    ? "This kscript runs from a .NET build, not an installed release, so it can't keep versions. Install a release with install.sh or install.ps1."
                    : "No KScript release is built for this computer's operating system and CPU.");
                return false;
            }
        }
    }
}

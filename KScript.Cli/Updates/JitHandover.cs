using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

using KScript.Compile;
using KScript.Output;
using KScript.Projects;

namespace KScript.Updates
{
    /// <summary>What kscript may hand over to the JIT runtime.</summary>
    public enum JitWork
    {
        /// <summary>kscript serve: hands over unless asked not to.</summary>
        Serve,
        /// <summary>Running a script: hands over only when asked to.</summary>
        Script,
    }

    /// <summary>What the hand-over to the JIT runtime needs from the machine; tests swap parts of it.</summary>
    internal sealed class JitEnvironment
    {
        /// <summary>
        /// True when this kscript can compile code as it runs (a .NET build, or the JIT runtime itself). The release
        /// kscript is Native AOT, which can't, so its fastest tier (busy loops and functions compiled to .NET methods)
        /// is missing there.
        /// </summary>
        public bool DynamicCode { get; set; } = System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported;

        /// <summary>Reads an environment variable, such as KSCRIPT_JIT.</summary>
        public Func<string, string> Variable { get; set; } = Environment.GetEnvironmentVariable;

        private CompileEnvironment runtimes;

        /// <summary>
        /// Where the runtime comes from: the same cache, release and checks as <c>kscript compile</c>'s runtimes
        /// (~/.kscript/runtimes/&lt;version&gt;/&lt;rid&gt;/kscript, from the release's kscript-runtime-&lt;rid&gt; archive).
        /// </summary>
        public CompileEnvironment Runtimes
        {
            get => runtimes ??= new CompileEnvironment { CurrentBinary = null, Codesign = null };
            set => runtimes = value;
        }

        /// <summary>Runs the runtime with these arguments and extra environment variables, and returns its exit code.</summary>
        public Func<string, IReadOnlyList<string>, IReadOnlyDictionary<string, string>, int> Launch { get; set; } = ProcessHandover.Run;
    }

    /// <summary>
    /// Hands a command over to the JIT runtime. The released kscript is compiled ahead of time, so it starts in
    /// milliseconds, but it can't compile a script's busy loops and functions to .NET methods as they run. The release
    /// also ships the same kscript as a single-file .NET program (kscript-runtime-&lt;rid&gt;, the one kscript compile
    /// builds programs from), which can. kscript serve, which runs for a long time, hands over to it by default; a script
    /// does when asked with --jit, KSCRIPT_JIT=1 or "jit": true in kscript.json. The runtime is downloaded once and kept.
    /// </summary>
    public static class JitHandover
    {
        /// <summary>KSCRIPT_JIT: 1 hands scripts over too, 0 keeps kscript serve in the installed kscript.</summary>
        public const string Variable = KScript.Runtime.EnvironmentVariables.Jit;

        /// <summary>Set for the runtime a hand-over starts, so it runs the command itself instead of handing over again.</summary>
        public const string HandoverVariable = KScript.Runtime.EnvironmentVariables.JitHandover;

        /// <summary>
        /// Whether <paramref name="work"/> runs on the JIT runtime when nothing asks either way. Scripts start about
        /// ten times slower on the runtime (a third of a second instead of a few milliseconds), which most scripts
        /// never win back, so only kscript serve does by default.
        /// </summary>
        internal static bool ByDefault(JitWork work) => work == JitWork.Serve;

        /// <summary>Whether to hand over: --jit or --no-jit, else KSCRIPT_JIT, else kscript.json's "jit", else <see cref="ByDefault"/>.</summary>
        internal static bool Wanted(JitWork work, bool? flag, string variable, bool? setting) =>
            flag ?? Switch(variable) ?? setting ?? ByDefault(work);

        /// <summary>KSCRIPT_JIT as on (1, true), off (0, false), or null when it is unset or neither.</summary>
        internal static bool? Switch(string value) => value?.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "on" or "yes" => true,
            "0" or "false" or "off" or "no" => false,
            _ => null,
        };

        /// <summary>
        /// Runs the command on the JIT runtime when it should, and returns its exit code. Null means this kscript runs
        /// the command itself: it can compile code already, it was started by a hand-over, nothing asks for one, or the
        /// runtime can't be had or started (then a one-line note says why). <paramref name="args"/> are the whole command line.
        /// </summary>
        public static int? Run(JitWork work, bool? flag, string folder, IReadOnlyList<string> args, TextWriter error) =>
            Run(work, flag, folder, args, error, new JitEnvironment());

        internal static int? Run(JitWork work, bool? flag, string folder, IReadOnlyList<string> args, TextWriter error, JitEnvironment env)
        {
            if (env.DynamicCode || !string.IsNullOrEmpty(env.Variable(HandoverVariable))) return null;
            if (!Wanted(work, flag, env.Variable(Variable), ProjectSetting(folder))) return null;

            string runtime = Find(env.Runtimes, error, out string problem);
            if (runtime == null)
            {
                new CliOutput(error).Info($"Running without the JIT runtime: {problem}");
                return null;
            }
            var marks = new Dictionary<string, string>
            {
                [HandoverVariable] = "1",
                // The version is settled: the runtime is this version, so it doesn't look for another one.
                [VersionSwitch.SwitchedVariable] = env.Runtimes.Version,
            };
            try
            {
                return env.Launch(runtime, args, marks);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // The runtime is there but the system won't run it, such as from a folder mounted noexec (a container's
                // tmpfs). Nothing has started, so this kscript carries on as if there were no runtime.
                new CliOutput(error).Info($"Running without the JIT runtime: {runtime} couldn't be started ({ex.Message}).");
                return null;
            }
        }

        /// <summary>
        /// The JIT runtime for this version and computer: the kept one, else downloaded and checked once (saying so on
        /// <paramref name="say"/>). Null, with the reason, when there is none to be had.
        /// </summary>
        internal static string Find(CompileEnvironment env, TextWriter say, out string problem)
        {
            problem = null;
            CompileCommand.Target target = CompileCommand.Targets.FirstOrDefault(t => t.Runtime == env.HostRuntime);
            if (target == null)
            {
                problem = "there is no kscript release for this computer.";
                return null;
            }
            var store = new RuntimeStore(env, TextWriter.Null);
            string kept = store.CachedPath(target);
            if (File.Exists(kept)) return kept;
            if (RuntimeStore.IsDevelopment(env))
            {
                problem = $"this kscript is a development build ({env.Version}), so there is no release to download it from.";
                return null;
            }

            new CliOutput(say).Info($"Downloading the JIT runtime for kscript {env.Version} (once; kept in {env.RuntimeCache})");
            try
            {
                return store.Get(target);
            }
            catch (CompileException ex)
            {
                problem = ex.Message;
            }
            catch (HttpRequestException ex)
            {
                problem = $"it couldn't be downloaded ({ex.Message}).";
            }
            catch (TaskCanceledException)
            {
                problem = "the download took too long.";
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                problem = $"it couldn't be saved in {env.RuntimeCache} ({ex.Message}).";
            }
            return null;
        }

        /// <summary>
        /// The nearest kscript.json's "jit" setting, or null when there is no project or it sets none. Only that one
        /// setting is read, so a kscript.json with other problems still hands over, and the runtime reports them.
        /// </summary>
        internal static bool? ProjectSetting(string folder)
        {
            string file = folder == null ? null : ProjectConfig.Find(folder);
            if (file == null) return null;
            try
            {
                using JsonDocument json = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("jit", out JsonElement setting)
                    && setting.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    return setting.GetBoolean();
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
            {
                // kscript.json can't be read: the command reports that itself.
            }
            return null;
        }

        /// <summary>Where the JIT compiler is for this kscript, for kscript version.</summary>
        internal static string Describe(JitEnvironment env)
        {
            if (env.DynamicCode) return "built in";
            CompileEnvironment runtimes = env.Runtimes;
            CompileCommand.Target target = CompileCommand.Targets.FirstOrDefault(t => t.Runtime == runtimes.HostRuntime);
            if (target == null) return "none: there is no kscript release for this computer";
            string kept = new RuntimeStore(runtimes, TextWriter.Null).CachedPath(target);
            if (File.Exists(kept)) return $"in the JIT runtime ({kept})";
            if (RuntimeStore.IsDevelopment(runtimes)) return "none: a development build has no JIT runtime to download";
            return "in the JIT runtime, downloaded the first time kscript serve runs (kscript version jit gets it now)";
        }

        /// <summary>kscript version jit: gets the JIT runtime now, such as while building a Docker image.</summary>
        internal static int Fetch(TextWriter output, TextWriter error, JitEnvironment env)
        {
            var say = new CliOutput(output);
            if (env.DynamicCode)
            {
                say.Success("This kscript has the JIT compiler built in, so it needs no JIT runtime.");
                return 0;
            }
            string runtime = Find(env.Runtimes, output, out string problem);
            if (runtime == null)
            {
                new CliOutput(error).Error($"Couldn't get the JIT runtime: {problem}");
                return 1;
            }
            say.Success($"The JIT runtime for kscript {env.Runtimes.Version} is ready ([{runtime}]).");
            return 0;
        }
    }
}

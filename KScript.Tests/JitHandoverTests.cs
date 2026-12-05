using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;

using KScript.Compile;
using KScript.Updates;

namespace KScript.Tests;

/// <summary>
/// The release kscript (Native AOT, no JIT compiler) handing kscript serve, and scripts when asked, to the JIT runtime:
/// when it does, where the runtime comes from, and how the command line, exit code and signals get there.
/// </summary>
public sealed class JitHandoverTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("kscript-jit").FullName;

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private sealed class FakeReleases : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        public List<string> Urls { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add(request.RequestUri!.ToString());
            return Task.FromResult(Respond(request));
        }
    }

    private static byte[] TarGz(string name, byte[] data)
    {
        var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip))
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(data) });
        return output.ToArray();
    }

    private string Cache => Path.Combine(dir, "cache");
    private string Kept => Path.Combine(Cache, "0.60.0", "linux-x64", "kscript");
    private string Project => Path.Combine(dir, "project");

    /// <summary>What a hand-over launched: the binary, the arguments and the variables it set.</summary>
    private sealed record Launched(string Binary, string[] Args, IReadOnlyDictionary<string, string> Variables);

    /// <summary>A release kscript 0.60.0 for linux-x64, with no JIT compiler, nothing kept and no variables set.</summary>
    [Fact]
    public void Serve_carries_on_here_when_the_runtime_cannot_be_started()
    {
        KeepRuntime();
        JitEnvironment env = Env();
        env.Launch = (_, _, _) => throw new System.ComponentModel.Win32Exception(13);
        var (code, error) = Run(env, JitWork.Serve, null, "serve");
        Assert.Null(code);
        Assert.Contains(Kept, error);
    }

    private JitEnvironment Env(FakeReleases releases = null, Dictionary<string, string> variables = null, List<Launched> launched = null)
    {
        Directory.CreateDirectory(Project);
        variables ??= new Dictionary<string, string>();
        return new JitEnvironment
        {
            DynamicCode = false,
            Variable = name => variables.TryGetValue(name, out string value) ? value : null,
            Runtimes = new CompileEnvironment
            {
                Version = "0.60.0",
                Repository = "example/kscript",
                HostRuntime = "linux-x64",
                CurrentBinary = null,
                RuntimeCache = Cache,
                Handler = releases ?? new FakeReleases(),
                Codesign = null,
                DevelopmentBuild = false,
            },
            Launch = (binary, args, marks) =>
            {
                (launched ?? throw new InvalidOperationException("Nothing should be launched.")).Add(new Launched(binary, args.ToArray(), marks));
                return 7;
            },
        };
    }

    private void KeepRuntime()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Kept)!);
        File.WriteAllText(Kept, "runtime");
    }

    private void Setting(string json) => File.WriteAllText(Path.Combine(Project, "kscript.json"), json);

    private (int? Code, string Err) Run(JitEnvironment env, JitWork work, bool? flag = null, params string[] args)
    {
        var error = new StringWriter { NewLine = "\n" };
        int? code = JitHandover.Run(work, flag, Project, args, error, env);
        return (code, error.ToString());
    }

    // When it hands over

    [Fact]
    public void Serve_hands_over_by_default_and_scripts_only_when_asked()
    {
        Assert.True(JitHandover.ByDefault(JitWork.Serve));
        Assert.False(JitHandover.ByDefault(JitWork.Script));
        // --jit or --no-jit, then KSCRIPT_JIT, then kscript.json, then the default.
        Assert.True(JitHandover.Wanted(JitWork.Serve, null, null, null));
        Assert.False(JitHandover.Wanted(JitWork.Script, null, null, null));
        Assert.True(JitHandover.Wanted(JitWork.Script, true, "0", false));
        Assert.False(JitHandover.Wanted(JitWork.Serve, false, "1", true));
        Assert.True(JitHandover.Wanted(JitWork.Script, null, "1", false));
        Assert.False(JitHandover.Wanted(JitWork.Serve, null, "0", true));
        Assert.True(JitHandover.Wanted(JitWork.Script, null, null, true));
        Assert.False(JitHandover.Wanted(JitWork.Serve, null, null, false));
        Assert.True(JitHandover.Wanted(JitWork.Serve, null, "maybe", null));
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData(" ON ", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("off", false)]
    [InlineData("", null)]
    [InlineData("sometimes", null)]
    [InlineData(null, null)]
    public void KSCRIPT_JIT_is_on_off_or_not_set(string value, bool? expected) =>
        Assert.Equal(expected, JitHandover.Switch(value));

    [Fact]
    public void Serve_runs_on_the_kept_runtime_with_the_same_arguments_and_its_exit_code()
    {
        KeepRuntime();
        var launched = new List<Launched>();
        var (code, error) = Run(Env(launched: launched), JitWork.Serve, null, "serve", "--port", "3000", "site folder");
        Assert.Equal(7, code);
        Assert.Equal("", error);
        Launched one = Assert.Single(launched);
        Assert.Equal(Kept, one.Binary);
        Assert.Equal(new[] { "serve", "--port", "3000", "site folder" }, one.Args);
        // The runtime never hands over again, and doesn't look for another version of KScript.
        Assert.Equal("1", one.Variables[JitHandover.HandoverVariable]);
        Assert.Equal("0.60.0", one.Variables[VersionSwitch.SwitchedVariable]);
    }

    [Fact]
    public void A_script_runs_on_the_runtime_only_when_asked()
    {
        KeepRuntime();
        var launched = new List<Launched>();
        Assert.Null(Run(Env(launched: launched), JitWork.Script, null, "solve.kscript").Code);
        Assert.Empty(launched);

        Assert.Equal(7, Run(Env(launched: launched), JitWork.Script, true, "--jit", "solve.kscript", "big").Code);
        Assert.Equal(new[] { "--jit", "solve.kscript", "big" }, launched[^1].Args);
        Assert.Equal(7, Run(Env(variables: new() { [JitHandover.Variable] = "1" }, launched: launched), JitWork.Script).Code);
        Setting("{ \"jit\": true }");
        Assert.Equal(7, Run(Env(launched: launched), JitWork.Script).Code);
        Assert.Equal(3, launched.Count);
        // --no-jit wins over the project.
        Assert.Null(Run(Env(launched: launched), JitWork.Script, false).Code);
        Assert.Equal(3, launched.Count);
    }

    [Fact]
    public void Serve_stays_here_when_asked_to()
    {
        KeepRuntime();
        var launched = new List<Launched>();
        Assert.Null(Run(Env(launched: launched), JitWork.Serve, false, "serve", "--no-jit").Code);
        Assert.Null(Run(Env(variables: new() { [JitHandover.Variable] = "0" }, launched: launched), JitWork.Serve).Code);
        Setting("// comments are allowed\n{ \"name\": \"shop\", \"jit\": false, }");
        Assert.Null(Run(Env(launched: launched), JitWork.Serve).Code);
        Assert.Empty(launched);
        // --jit wins over KSCRIPT_JIT and the project.
        Assert.Equal(7, Run(Env(variables: new() { [JitHandover.Variable] = "0" }, launched: launched), JitWork.Serve, true).Code);
    }

    [Fact]
    public void A_project_setting_is_read_from_the_nearest_kscript_json()
    {
        Assert.Null(JitHandover.ProjectSetting(Path.Combine(dir, "nowhere")));
        Directory.CreateDirectory(Path.Combine(Project, "tools"));
        Setting("{ \"jit\": true }");
        Assert.True(JitHandover.ProjectSetting(Path.Combine(Project, "tools")));
        // A kscript.json that can't be read, or a setting that isn't true or false, leaves the default.
        Setting("{ \"jit\": \"yes\" }");
        Assert.Null(JitHandover.ProjectSetting(Project));
        Setting("{ not json");
        Assert.Null(JitHandover.ProjectSetting(Project));
        KeepRuntime();
        var launched = new List<Launched>();
        Assert.Equal(7, Run(Env(launched: launched), JitWork.Serve).Code);
    }

    [Fact]
    public void A_kscript_with_a_JIT_compiler_or_started_by_a_handover_runs_the_command_itself()
    {
        KeepRuntime();
        JitEnvironment jit = Env();
        jit.DynamicCode = true;
        Assert.Null(Run(jit, JitWork.Serve, true).Code);
        Assert.Null(Run(Env(variables: new() { [JitHandover.HandoverVariable] = "1" }), JitWork.Serve, true).Code);
    }

    // Where the runtime comes from

    [Fact]
    public void A_missing_runtime_is_downloaded_once_checked_and_kept()
    {
        byte[] archive = TarGz("kscript", Encoding.UTF8.GetBytes("runtime 0.60.0"));
        string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(archive)).ToLowerInvariant();
        var releases = new FakeReleases
        {
            Respond = r => r.RequestUri!.AbsolutePath.EndsWith("/SHA256SUMS")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{sha}  kscript-runtime-linux-x64.tar.gz\n") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) },
        };
        var launched = new List<Launched>();
        var (code, error) = Run(Env(releases, launched: launched), JitWork.Serve);
        Assert.Equal(7, code);
        Assert.Equal(1, error.Count(c => c == '\n'));
        Assert.Contains($"Downloading the JIT runtime for kscript 0.60.0 (once; kept in {Cache})", error);
        Assert.Equal(new[]
        {
            "https://github.com/example/kscript/releases/download/v0.60.0/kscript-runtime-linux-x64.tar.gz",
            "https://github.com/example/kscript/releases/download/v0.60.0/SHA256SUMS",
        }, releases.Urls);
        Assert.Equal("runtime 0.60.0", File.ReadAllText(Kept));
        Assert.Equal(Kept, launched[0].Binary);

        // The next time it is already here.
        Assert.Equal(7, Run(Env(releases, launched: launched), JitWork.Serve).Code);
        Assert.Equal(2, releases.Urls.Count);
    }

    [Fact]
    public void Without_a_runtime_the_command_runs_here_with_a_one_line_note()
    {
        // No release for this version, a download that fails its check, no network, and a development build.
        var (code, error) = Run(Env(new FakeReleases()), JitWork.Serve);
        Assert.Null(code);
        Assert.StartsWith("INFO", error.Split('\n')[^2].Trim());
        Assert.Contains("Running without the JIT runtime: Couldn't download https://github.com/example/kscript/releases/download/v0.60.0/kscript-runtime-linux-x64.tar.gz (404).", error);

        var wrong = new FakeReleases
        {
            Respond = r => r.RequestUri!.AbsolutePath.EndsWith("/SHA256SUMS")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('0', 64) + "  kscript-runtime-linux-x64.tar.gz\n") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(TarGz("kscript", new byte[] { 1 })) },
        };
        Assert.Contains("Running without the JIT runtime: The checksum of kscript-runtime-linux-x64.tar.gz is wrong", Run(Env(wrong), JitWork.Serve).Err);
        Assert.False(File.Exists(Kept));

        var offline = new FakeReleases { Respond = _ => throw new HttpRequestException("offline") };
        var down = Run(Env(offline), JitWork.Serve);
        Assert.Null(down.Code);
        Assert.Contains("Running without the JIT runtime: it couldn't be downloaded (offline).", down.Err);
        Assert.Equal(2, down.Err.Count(c => c == '\n'));

        var noRequests = new FakeReleases();
        JitEnvironment dev = Env(noRequests);
        dev.Runtimes.Version = "0.0.0-dev";
        var development = Run(dev, JitWork.Serve);
        Assert.Null(development.Code);
        Assert.Contains("Running without the JIT runtime: this kscript is a development build (0.0.0-dev), so there is no release to download it from.", development.Err);
        Assert.Equal(1, development.Err.Count(c => c == '\n'));
        dev.Runtimes.Version = "0.60.0";
        dev.Runtimes.DevelopmentBuild = true;
        Assert.Contains("development build", Run(dev, JitWork.Serve).Err);
        Assert.Empty(noRequests.Urls);

        JitEnvironment elsewhere = Env();
        elsewhere.Runtimes.HostRuntime = null;
        Assert.Contains("Running without the JIT runtime: there is no kscript release for this computer.", Run(elsewhere, JitWork.Serve).Err);
    }

    [Fact]
    public void A_development_build_uses_a_runtime_put_in_the_cache_by_hand()
    {
        KeepRuntime();
        var launched = new List<Launched>();
        JitEnvironment dev = Env(launched: launched);
        dev.Runtimes.DevelopmentBuild = true;
        Assert.Equal(7, Run(dev, JitWork.Serve).Code);
        Assert.Equal(Kept, launched[0].Binary);
    }

    // kscript version jit, and what kscript version says

    private static (int Code, string Out, string Err) Version(JitEnvironment jit, params string[] args)
    {
        var o = new StringWriter { NewLine = "\n" };
        var e = new StringWriter { NewLine = "\n" };
        var env = new UpdateEnvironment { TargetPath = null, Jit = jit, Variable = _ => null, Launch = (_, _, _) => throw new InvalidOperationException() };
        int code = VersionCommand.Run(args, o, e, env);
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public void Version_jit_gets_the_runtime_ahead_of_time()
    {
        byte[] archive = TarGz("kscript", Encoding.UTF8.GetBytes("runtime"));
        string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(archive)).ToLowerInvariant();
        var releases = new FakeReleases
        {
            Respond = r => r.RequestUri!.AbsolutePath.EndsWith("/SHA256SUMS")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{sha}  kscript-runtime-linux-x64.tar.gz\n") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) },
        };
        Assert.Contains("JIT compiler", Version(Env(releases)).Out);
        Assert.Contains("downloaded the first time kscript serve runs (kscript version jit gets it now)", Version(Env(releases)).Out);

        var (code, output, error) = Version(Env(releases), "jit");
        Assert.True(code == 0, error);
        Assert.Contains("Downloading the JIT runtime for kscript 0.60.0", output);
        Assert.Contains($"The JIT runtime for kscript 0.60.0 is ready ([{Kept}]).", output);
        Assert.True(File.Exists(Kept));
        Assert.Contains($"in the JIT runtime ({Kept})", Version(Env(releases)).Out);

        // Asked for explicitly, a runtime that can't be had is an error.
        File.Delete(Kept);
        var failed = Version(Env(new FakeReleases()), "jit");
        Assert.Equal(1, failed.Code);
        Assert.Contains("Couldn't get the JIT runtime: Couldn't download", failed.Err);

        JitEnvironment jit = Env();
        jit.DynamicCode = true;
        Assert.Equal(0, Version(jit, "jit").Code);
        Assert.Contains("has the JIT compiler built in", Version(jit, "jit").Out);
        Assert.Contains("built in", Version(jit).Out);
        Assert.Equal(ExitCodes.Usage, Version(jit, "jit", "0.50.0").Code);
    }

    // The hand-over itself

    [Fact]
    public void The_runtime_gets_this_environment_with_the_hand_over_marked()
    {
        Environment.SetEnvironmentVariable("KSCRIPT_TEST_HANDOVER", "kept");
        try
        {
            List<string> block = ProcessHandover.EnvironmentBlock(new Dictionary<string, string> { [JitHandover.HandoverVariable] = "1" });
            Assert.Contains("KSCRIPT_TEST_HANDOVER=kept", block);
            Assert.Contains("KSCRIPT_JIT_HANDOVER=1", block);
        }
        finally
        {
            Environment.SetEnvironmentVariable("KSCRIPT_TEST_HANDOVER", null);
        }
        if (!OperatingSystem.IsWindows())
        {
            Assert.NotEqual(IntPtr.Zero, ProcessHandover.Libc("execve"));
            Assert.NotEqual(IntPtr.Zero, ProcessHandover.Libc("kill"));
        }
    }

    [Fact]
    public void A_child_runtime_gets_the_arguments_and_variables_and_gives_back_its_exit_code()
    {
        var marks = new Dictionary<string, string> { [JitHandover.HandoverVariable] = "1" };
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(7, ProcessHandover.RunChild("cmd.exe", new[] { "/c", "exit 7" }, marks));
            return;
        }
        string file = Path.Combine(dir, "args.txt");
        int code = ProcessHandover.RunChild("/bin/sh", new[] { "-c", "printf '%s|%s|%s' \"$1\" \"$2\" \"$KSCRIPT_JIT_HANDOVER\" > \"$3\"; exit 7", "sh", "site folder", "--port", file }, marks);
        Assert.Equal(7, code);
        Assert.Equal("site folder|--port|1", File.ReadAllText(file));
    }

    [Fact]
    public void Termination_sent_to_kscript_is_passed_to_the_child_runtime()
    {
        if (OperatingSystem.IsWindows())
        {
            // A Windows console sends its events to the child itself; only Linux and macOS forward signals.
            Assert.False(ProcessHandover.Forward(Environment.ProcessId, PosixSignal.SIGTERM));
            return;
        }
        string ready = Path.Combine(dir, "ready");
        using var child = Process.Start(new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", $"trap 'exit 42' TERM; : > '{ready}'; while :; do sleep 0.05; done" } })!;
        var waited = Stopwatch.StartNew();
        while (!File.Exists(ready) && waited.Elapsed < TimeSpan.FromSeconds(10)) Thread.Sleep(20);
        Assert.True(ProcessHandover.Forward(child.Id, PosixSignal.SIGTERM));
        Assert.True(child.WaitForExit(10000));
        Assert.Equal(42, child.ExitCode);
        // Only termination is forwarded.
        Assert.False(ProcessHandover.Forward(child.Id, PosixSignal.SIGCHLD));
    }

    // The command line

    [Fact]
    public void Jit_flags_go_with_serve_and_scripts()
    {
        var serve = CommandLine.TakeGlobalOptions(new[] { "serve", "site", "--no-jit" });
        Assert.Equal(new[] { "serve", "site" }, serve.Rest);
        Assert.False(serve.Jit);
        var script = CommandLine.TakeGlobalOptions(new[] { "--jit", "solve.kscript", "--no-jit" });
        Assert.Equal(new[] { "solve.kscript", "--no-jit" }, script.Rest);
        Assert.True(script.Jit);
        Assert.True(CommandLine.TakeGlobalOptions(new[] { "run", "--jit", "solve.kscript" }).Jit);
        Assert.Null(CommandLine.TakeGlobalOptions(new[] { "serve" }).Jit);
        var check = Assert.Throws<ArgumentException>(() => CommandLine.TakeGlobalOptions(new[] { "check", "--jit" }));
        Assert.Equal("--jit goes with kscript serve or a script, not kscript check.", check.Message);
        Assert.Contains("--no-jit goes with", Assert.Throws<ArgumentException>(() => CommandLine.TakeGlobalOptions(new[] { "test", "--no-jit" })).Message);
    }

}

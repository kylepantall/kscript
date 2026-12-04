using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using KScript.Updates;

namespace KScript.Tests;

/// <summary>kscript version: keeping versions side by side, switching between them, and pinning a project's.</summary>
public sealed class VersionCommandTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("kscript-versions").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    /// <summary>Answers each URL from a table; anything else is a 404.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        public Dictionary<string, Func<HttpResponseMessage>> Routes { get; } = new();

        public List<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(Routes.TryGetValue(request.RequestUri!.ToString(), out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private const string Api = "https://api.github.com/repos/me/ks/releases";

    private static byte[] Tarball(string version)
    {
        var archive = new MemoryStream();
        using (var gz = new GZipStream(archive, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gz))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./kscript") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes("kscript " + version)) });
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./libSkiaSharp.so") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes("skia " + version)) });
        }
        return archive.ToArray();
    }

    private static string Sha(byte[] data) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();

    /// <summary>A GitHub with these releases, newest first, each with its archive and SHA256SUMS.</summary>
    private static FakeGitHub GitHub(params string[] versions)
    {
        var github = new FakeGitHub();
        var list = new List<string>();
        foreach (string version in versions)
        {
            byte[] archive = Tarball(version);
            string download = $"https://example.test/v{version}/kscript-linux-x64.tar.gz", sums = $"https://example.test/v{version}/SHA256SUMS";
            string json = $"{{ \"tag_name\": \"v{version}\", \"assets\": [ {{ \"name\": \"kscript-linux-x64.tar.gz\", \"browser_download_url\": \"{download}\" }}, {{ \"name\": \"SHA256SUMS\", \"browser_download_url\": \"{sums}\" }} ] }}";
            list.Add(json);
            github.Routes[$"{Api}/tags/v{version}"] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
            github.Routes[download] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) };
            github.Routes[sums] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{Sha(archive)}  kscript-linux-x64.tar.gz\n") };
        }
        if (versions.Length > 0) github.Routes[$"{Api}/latest"] = github.Routes[$"{Api}/tags/v{versions[0]}"];
        github.Routes[$"{Api}?per_page=100&page=1"] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[" + string.Join(", ", list) + "]") };
        return github;
    }

    private string Home => Path.Combine(dir, "home");
    private string Versions => Path.Combine(Home, "versions");
    private string Work => Path.Combine(dir, "work");

    /// <summary>An installed kscript 0.55.0 in home/bin, with nothing kept yet and no variables set.</summary>
    private UpdateEnvironment Env(FakeGitHub github, Dictionary<string, string> variables = null)
    {
        Directory.CreateDirectory(Path.Combine(Home, "bin"));
        Directory.CreateDirectory(Work);
        string target = Path.Combine(Home, "bin", "kscript");
        File.WriteAllText(target, "kscript 0.55.0");
        variables ??= new Dictionary<string, string>();
        return new UpdateEnvironment
        {
            Repository = "me/ks",
            CurrentVersion = "0.55.0",
            RuntimeId = "linux-x64",
            Token = null,
            TargetPath = target,
            Windows = false,
            Handler = github,
            RunVersion = binary => File.ReadAllText(binary),
            Variable = name => variables.TryGetValue(name, out string value) ? value : null,
            WorkingDirectory = Work,
            Launch = (_, _, _) => throw new InvalidOperationException("Nothing should be launched."),
        };
    }

    private static (int Code, string Out, string Err) Version(UpdateEnvironment env, params string[] args)
    {
        var o = new StringWriter { NewLine = "\n" };
        var e = new StringWriter { NewLine = "\n" };
        int code = VersionCommand.Run(args, o, e, env);
        return (code, o.ToString(), e.ToString());
    }

    /// <summary>Runs <paramref name="args"/> through the switch: what was launched, or null when the installed kscript runs them.</summary>
    private static (int? Code, string Binary, string[] Args, string Err) Switch(UpdateEnvironment env, params string[] args)
    {
        string binary = null;
        string[] given = null;
        env.Launch = (path, arguments, _) => { binary = path; given = arguments.ToArray(); return 7; };
        var e = new StringWriter { NewLine = "\n" };
        int? code = VersionSwitch.Run(args, e, env);
        return (code, binary, given, e.ToString());
    }

    private void Keep(params string[] versions)
    {
        foreach (string version in versions)
        {
            Directory.CreateDirectory(Path.Combine(Versions, version));
            File.WriteAllText(Path.Combine(Versions, version, "kscript"), "kscript " + version);
        }
    }

    // Versions as they are written

    [Theory]
    [InlineData("0.50.0", "0.50.0")]
    [InlineData("v0.50.0", "0.50.0")]
    [InlineData(" 0.50 ", "0.50")]
    [InlineData("1", "1")]
    [InlineData("Latest", "latest")]
    [InlineData("1.0.0-beta.1", "1.0.0-beta.1")]
    [InlineData("0.50.x", null)]
    [InlineData("newest", null)]
    [InlineData("", null)]
    public void Versions_are_read_with_or_without_a_v(string text, string normalized) =>
        Assert.Equal(normalized, KScriptVersions.Normalize(text));

    [Theory]
    [InlineData("0.50", "0.50.3", true)]     // a series takes any release in it
    [InlineData("0.50", "0.5.0", false)]     // 0.5 isn't 0.50
    [InlineData("0.50", "0.500.0", false)]
    [InlineData("0", "0.50.3", true)]
    [InlineData("0.50.3", "0.50.3", true)]
    [InlineData("0.50.3", "0.50.30", false)]
    [InlineData("1.0.0-beta.1", "1.0.0", false)] // a pre-release is only itself
    [InlineData("latest", "0.50.0", false)]  // latest needs GitHub to answer
    public void A_series_matches_every_release_in_it(string wanted, string version, bool matches) =>
        Assert.Equal(matches, KScriptVersions.Matches(wanted, version));

    [Fact]
    public void The_newest_of_a_series_is_by_number_not_by_text() =>
        Assert.Equal("0.10.2", KScriptVersions.Newest("0", new[] { "0.9.0", "0.10.2", "0.10.1", "1.0.0" }));

    [Fact]
    public void Versions_are_kept_beside_the_bin_folder()
    {
        string home = Path.Combine(dir, ".kscript");
        Assert.Equal(Path.Combine(home, "versions"), VersionStore.FolderFor(Path.Combine(home, "bin", "kscript")));
        // Windows installs kscript.exe straight into its folder.
        Assert.Equal(Path.Combine(dir, "kscript", "versions"), VersionStore.FolderFor(Path.Combine(dir, "kscript", "kscript.exe")));
        // A kept version uses the folder it is in, not a folder of its own.
        Assert.Equal(Path.Combine(home, "versions"), VersionStore.FolderFor(Path.Combine(home, "versions", "0.50.0", "kscript")));
    }

    // kscript version install, use, list and remove

    [Fact]
    public void Install_keeps_a_checked_release_beside_the_installed_kscript()
    {
        var env = Env(GitHub("0.55.0", "0.50.0"));
        var (code, output, error) = Version(env, "install", "0.50.0");
        Assert.True(code == 0, error);
        Assert.Contains("Installed KScript 0.50.0", output);
        Assert.Contains("kscript version use 0.50.0", output);
        Assert.Equal("kscript 0.50.0", File.ReadAllText(Path.Combine(Versions, "0.50.0", "kscript")));
        // The desktop libraries come with it, and the installed kscript is left alone.
        Assert.Equal("skia 0.50.0", File.ReadAllText(Path.Combine(Versions, "0.50.0", "libSkiaSharp.so")));
        Assert.Equal("kscript 0.55.0", File.ReadAllText(env.TargetPath));

        // Once kept, it isn't downloaded again.
        Assert.Contains("already on this computer", Version(env, "install", "v0.50.0").Out);
    }

    [Fact]
    public void A_series_installs_its_newest_release()
    {
        var env = Env(GitHub("0.55.0", "0.50.2", "0.50.1", "0.49.0"));
        var (code, output, error) = Version(env, "install", "0.50");
        Assert.True(code == 0, error);
        Assert.Contains("Installed KScript 0.50.2", output);
        Assert.Equal(new[] { "0.50.2" }, new VersionStore(Versions, false).Installed());
    }

    [Fact]
    public void A_download_with_the_wrong_checksum_is_not_kept()
    {
        var github = GitHub("0.55.0", "0.50.0");
        github.Routes["https://example.test/v0.50.0/SHA256SUMS"] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('0', 64) + "  kscript-linux-x64.tar.gz\n") };
        var env = Env(github);
        var (code, _, error) = Version(env, "install", "0.50.0");
        Assert.Equal(1, code);
        Assert.Contains("The checksum of kscript-linux-x64.tar.gz is wrong", error);
        Assert.Empty(new VersionStore(Versions, false).Installed());
        Assert.False(Directory.Exists(Versions)); // nothing half-unpacked is left behind
    }

    [Fact]
    public void A_download_that_does_not_start_is_not_kept()
    {
        var env = Env(GitHub("0.55.0", "0.50.0"));
        env.RunVersion = _ => null;
        var (code, _, error) = Version(env, "install", "0.50.0");
        Assert.Equal(1, code);
        Assert.Contains("didn't start on this computer", error);
        Assert.Empty(Directory.GetDirectories(Versions));
    }

    [Fact]
    public void A_release_that_does_not_exist_says_how_to_list_them()
    {
        var env = Env(GitHub("0.55.0"));
        var (code, _, error) = Version(env, "install", "0.9.9");
        Assert.Equal(1, code);
        Assert.Contains("Release v0.9.9 was not found in me/ks", error);
        Assert.Contains("kscript version list --available", error);

        Assert.Contains("There is no KScript 0.48.x release", Version(env, "install", "0.48").Err);
    }

    [Fact]
    public void Use_sets_this_computers_default_and_downloads_it_once()
    {
        var github = GitHub("0.55.0", "0.50.0");
        var env = Env(github);
        var (code, output, error) = Version(env, "use", "0.50.0");
        Assert.True(code == 0, error);
        Assert.Contains("kscript now runs KScript 0.50.0 on this computer.", output);
        Assert.Equal("0.50.0", new VersionStore(Versions, false).Default);

        // Switching to a version already here asks GitHub nothing.
        github.Requests.Clear();
        Version(env, "use", "0.55.0");
        Version(env, "use", "0.50.0");
        Assert.Empty(github.Requests);
    }

    [Fact]
    public void Using_the_installed_version_clears_the_default()
    {
        var env = Env(GitHub("0.55.0", "0.50.0"));
        Keep("0.50.0");
        new VersionStore(Versions, false).Default = "0.50.0";
        Assert.Equal(0, Version(env, "use", "latest").Code);
        Assert.Null(new VersionStore(Versions, false).Default);
        Assert.False(File.Exists(Path.Combine(Versions, "default")));
    }

    [Fact]
    public void Use_says_when_the_project_still_picks_another_version()
    {
        var env = Env(GitHub("0.55.0", "0.50.0"));
        Keep("0.50.0");
        File.WriteAllText(Path.Combine(Work, "kscript.json"), """{ "kscript": "0.55" }""");
        string output = Version(env, "use", "0.50.0").Out;
        Assert.Contains("Here, \"kscript\": \"0.55\" in", output);
        Assert.Contains("kscript version unpin removes it.", output);
    }

    [Fact]
    public void List_shows_the_kept_versions_and_which_one_runs_here()
    {
        var env = Env(GitHub());
        Keep("0.50.0", "0.9.0", "0.51.1");
        new VersionStore(Versions, false).Default = "0.51.1";
        string[] lines = Version(env, "list").Out.Split('\n');
        Assert.StartsWith("  0.55.0 ", lines[0]);
        Assert.Contains("the installed kscript", lines[0]);
        Assert.StartsWith("  0.51.1 ", lines[1]);
        Assert.Contains("runs here, this computer's default", lines[1]);
        Assert.StartsWith("  0.50.0 ", lines[2]);
        Assert.StartsWith("  0.9.0 ", lines[3]); // by number, not by text
    }

    [Fact]
    public void List_available_shows_every_release_and_marks_the_ones_here()
    {
        var env = Env(GitHub("0.55.0", "0.50.0", "0.49.0"));
        Keep("0.50.0");
        string[] lines = Version(env, "list", "--available").Out.Split('\n');
        Assert.Contains("on this computer", lines[0]); // 0.55.0, the installed kscript
        Assert.Contains("on this computer", lines[1]); // 0.50.0, kept
        Assert.DoesNotContain("on this computer", lines[2]);
        Assert.StartsWith("  0.49.0 ", lines[2]);
    }

    [Fact]
    public void Remove_deletes_a_kept_version_but_not_the_default()
    {
        var env = Env(GitHub());
        Keep("0.50.0", "0.49.0");
        new VersionStore(Versions, false).Default = "0.50.0";

        var (code, _, error) = Version(env, "remove", "0.50.0");
        Assert.Equal(1, code);
        Assert.Contains("KScript 0.50.0 is this computer's default. Switch to another first, such as: kscript version use 0.55.0", error);

        Assert.Equal(0, Version(env, "remove", "0.49.0").Code);
        Assert.False(Directory.Exists(Path.Combine(Versions, "0.49.0")));
        Assert.Contains("isn't on this computer", Version(env, "remove", "0.49.0").Err);
        Assert.Contains("is the installed kscript", Version(env, "remove", "0.55.0").Err);
        Assert.Contains("Name the version to remove exactly", Version(env, "remove", "0.50").Err);
    }

    [Fact]
    public void Show_says_which_version_runs_here_and_why()
    {
        var env = Env(GitHub());
        string output = Version(env).Out;
        Assert.StartsWith("KScript 0.55.0", output);
        Assert.Contains("Chosen by", output);
        Assert.Contains("the installed kscript", output);

        Keep("0.50.1");
        File.WriteAllText(Path.Combine(Work, "kscript.json"), """{ "name": "shop", "kscript": "0.50" }""");
        output = Version(env).Out;
        Assert.StartsWith("KScript 0.50.1", output);
        Assert.Contains("\"kscript\": \"0.50\" in " + Path.Combine(Work, "kscript.json"), output);
        Assert.Contains(Path.Combine(Versions, "0.50.1", "kscript"), output);

        File.WriteAllText(Path.Combine(Work, "kscript.json"), """{ "kscript": "0.48.0" }""");
        Assert.Contains("not on this computer yet", Version(env).Out);
    }

    // kscript version pin and unpin

    [Fact]
    public void Pin_writes_the_version_into_kscript_json_and_keeps_its_comments()
    {
        var env = Env(GitHub("0.55.0", "0.50.1"));
        string config = Path.Combine(Work, "kscript.json");
        File.WriteAllText(config, "{\n  // the shop\n  \"name\": \"shop\"\n}\n");
        Directory.CreateDirectory(Path.Combine(Work, "routes"));
        env.WorkingDirectory = Path.Combine(Work, "routes"); // from a folder inside the project

        var (code, output, error) = Version(env, "pin", "0.50");
        Assert.True(code == 0, error);
        Assert.Contains("Pinned the project to KScript 0.50", output);
        Assert.Contains("It runs 0.50.1 now.", output);
        Assert.Equal("{\n  \"kscript\": \"0.50\",\n  // the shop\n  \"name\": \"shop\"\n}\n", File.ReadAllText(config));
        Assert.True(new VersionStore(Versions, false).Has("0.50.1")); // ready before the first run

        // latest is written as the release it is now, so the project doesn't move by itself.
        Assert.Equal(0, Version(env, "pin", "latest").Code);
        Assert.Contains("\"kscript\": \"0.55.0\"", File.ReadAllText(config));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(config), "\"kscript\""));

        Assert.Equal(0, Version(env, "unpin").Code);
        Assert.Equal("{\n  // the shop\n  \"name\": \"shop\"\n}\n", File.ReadAllText(config));
        Assert.Contains("doesn't pin a version", Version(env, "unpin").Out);
    }

    [Fact]
    public void Pin_needs_a_project()
    {
        var env = Env(GitHub("0.55.0"));
        var (code, _, error) = Version(env, "pin", "0.55.0");
        Assert.Equal(1, code);
        Assert.Contains("There is no kscript.json here", error);
        Assert.Contains("kscript version use", error);
    }

    [Theory]
    [InlineData("{ \"kscript\": \"0.5\", \"name\": \"a\" }", "{ \"name\": \"a\" }")]
    [InlineData("{ \"name\": \"a\", \"kscript\": \"0.5\" }", "{ \"name\": \"a\" }")]
    [InlineData("{ \"kscript\": \"0.5\" }", "{ }")]
    [InlineData("{\n  \"name\": \"a\",\n  \"kscript\": \"0.5\", // pinned\n  \"x\": 1\n}", "{\n  \"name\": \"a\",\n  // pinned\n  \"x\": 1\n}")]
    [InlineData("{\n  \"kscript\": \"0.5\",\n  \"x\": { \"kscript\": 1 }\n}", "{\n  \"x\": { \"kscript\": 1 }\n}")]
    [InlineData("{ \"name\": \"a\" }", "{ \"name\": \"a\" }")]
    public void A_setting_is_taken_out_with_its_comma(string json, string expected) =>
        Assert.Equal(expected, KScript.Cli.JsonConfigEdit.RemoveProperty(json, "kscript"));

    // Switching: the installed kscript runs the version asked for

    [Fact]
    public void The_default_runs_every_command_with_the_same_arguments()
    {
        var env = Env(GitHub());
        Keep("0.50.0");
        new VersionStore(Versions, false).Default = "0.50.0";
        var (code, binary, args, _) = Switch(env, "test", "--changed", "it's.kscript");
        Assert.Equal(7, code);
        Assert.Equal(Path.Combine(Versions, "0.50.0", "kscript"), binary);
        Assert.Equal(new[] { "test", "--changed", "it's.kscript" }, args);
    }

    [Fact]
    public void A_project_pin_wins_over_the_default_and_takes_the_newest_of_its_series()
    {
        var env = Env(GitHub());
        Keep("0.50.0", "0.50.2", "0.51.0");
        new VersionStore(Versions, false).Default = "0.51.0";
        File.WriteAllText(Path.Combine(Work, "kscript.json"), "{ /* pinned */ \"kscript\": \"v0.50\", }");
        Assert.Equal(Path.Combine(Versions, "0.50.2", "kscript"), Switch(env, "serve").Binary);
    }

    [Fact]
    public void KSCRIPT_USE_wins_over_the_project()
    {
        var variables = new Dictionary<string, string> { [VersionSwitch.VersionVariable] = "0.51.0" };
        var env = Env(GitHub(), variables);
        Keep("0.50.0", "0.51.0");
        File.WriteAllText(Path.Combine(Work, "kscript.json"), """{ "kscript": "0.50.0" }""");
        Assert.Equal(Path.Combine(Versions, "0.51.0", "kscript"), Switch(env, "run").Binary);

        variables[VersionSwitch.VersionVariable] = "newest";
        var (code, binary, _, error) = Switch(env, "run");
        Assert.Equal(ExitCodes.Usage, code);
        Assert.Null(binary);
        Assert.Contains("KSCRIPT_USE is 'newest', which isn't a KScript version", error);
    }

    [Fact]
    public void The_installed_kscript_runs_when_it_is_the_version_asked_for()
    {
        var github = GitHub();
        var env = Env(github);
        Assert.Null(Switch(env, "run").Code); // nothing asked for

        File.WriteAllText(Path.Combine(Work, "kscript.json"), """{ "kscript": "0.55" }""");
        Keep("0.54.0");
        Assert.Null(Switch(env, "run").Code); // 0.55 is the installed 0.55.0
        Assert.Empty(github.Requests);
    }

    [Fact]
    public void Version_and_update_are_always_run_by_the_installed_kscript()
    {
        var env = Env(GitHub());
        Keep("0.50.0");
        new VersionStore(Versions, false).Default = "0.50.0";
        Assert.Null(Switch(env, "version", "use", "0.55.0").Code);
        Assert.Null(Switch(env, "--no-ansi", "update").Code);
        Assert.Equal(7, Switch(env, "--version").Code); // the version number is the one that runs
    }

    [Fact]
    public void A_kscript_started_by_a_switch_never_switches_again()
    {
        var variables = new Dictionary<string, string> { [VersionSwitch.SwitchedVariable] = "0.50.0" };
        var env = Env(GitHub(), variables);
        Keep("0.50.0");
        new VersionStore(Versions, false).Default = "0.50.0";
        Assert.Null(Switch(env, "run").Code);
    }

    [Fact]
    public void A_dotnet_build_never_switches()
    {
        var env = Env(GitHub());
        env.TargetPath = null;
        File.WriteAllText(Path.Combine(Work, "kscript.json"), """{ "kscript": "0.50.0" }""");
        Assert.Null(Switch(env, "run").Code);
        Assert.Contains("can't keep versions", Version(env, "use", "0.50.0").Err);
    }

    [Fact]
    public void A_project_version_that_is_not_here_is_downloaded_the_first_time()
    {
        var github = GitHub("0.55.0", "0.50.1", "0.50.0");
        var env = Env(github);
        File.WriteAllText(Path.Combine(Work, "kscript.json"), """{ "kscript": "0.50" }""");
        var (code, binary, _, error) = Switch(env, "test");
        Assert.Equal(7, code);
        Assert.Equal(Path.Combine(Versions, "0.50.1", "kscript"), binary);
        Assert.Contains("KScript 0.50.1 is asked for by \"kscript\": \"0.50\"", error);

        github.Requests.Clear();
        Switch(env, "test");
        Assert.Empty(github.Requests); // only the first time
    }

    [Fact]
    public void A_failed_download_says_why_and_runs_nothing()
    {
        var env = Env(GitHub("0.55.0"));
        File.WriteAllText(Path.Combine(Work, "kscript.json"), """{ "kscript": "0.40.0" }""");
        var (code, binary, _, error) = Switch(env, "test");
        Assert.Equal(1, code);
        Assert.Null(binary);
        Assert.Contains("Release v0.40.0 was not found", error);
        Assert.Contains("kscript version shows which version is asked for and why.", error);
    }

    [Fact]
    public void A_kscript_json_that_cannot_be_read_does_not_switch()
    {
        var env = Env(GitHub());
        Keep("0.50.0");
        File.WriteAllText(Path.Combine(Work, "kscript.json"), "{ \"kscript\": ");
        Assert.Null(Switch(env, "run").Code); // the installed kscript reports the broken file
    }

    // kscript update and the default

    [Fact]
    public void Update_clears_the_default_so_the_computer_runs_the_new_release()
    {
        var env = Env(GitHub("0.55.0"));
        env.IdeHost = new KScript.Ide.SystemIdeHost(env.Handler, "me/ks", "0.55.0", null);
        Keep("0.50.0");
        new VersionStore(Versions, false).Default = "0.50.0";
        var o = new StringWriter { NewLine = "\n" };
        var e = new StringWriter { NewLine = "\n" };
        Assert.Equal(0, SelfUpdater.Run(new[] { "--no-ide" }, o, e, env));
        Assert.Contains("kscript 0.55.0 is up to date.", o.ToString());
        Assert.Contains("This computer ran KScript 0.50.0", o.ToString());
        Assert.Null(new VersionStore(Versions, false).Default);
        Assert.True(Directory.Exists(Path.Combine(Versions, "0.50.0"))); // still kept, to switch back to
    }

    // The command line

    [Theory]
    [InlineData("nope")]
    [InlineData("use")]
    [InlineData("use", "0.50.x")]
    [InlineData("list", "0.50.0")]
    [InlineData("use", "0.50.0", "--available")]
    [InlineData("--nope")]
    [InlineData("install", "1", "2")]
    public void A_wrong_command_line_changes_nothing(params string[] args)
    {
        var github = GitHub("0.55.0");
        var env = Env(github);
        Assert.Equal(ExitCodes.Usage, Version(env, args).Code);
        Assert.Empty(github.Requests);
        Assert.False(Directory.Exists(Versions));
    }

    [Fact]
    public void A_version_on_its_own_says_to_use_it()
    {
        var env = Env(GitHub());
        Assert.Contains("To switch to it, run: kscript version use 0.50.0", Version(env, "0.50.0").Err);
    }

    [Fact]
    public void Help_lists_the_actions()
    {
        string help = Version(Env(GitHub()), "--help").Out;
        Assert.Contains("kscript version install|use|pin|remove <version>", help);
        Assert.Contains("--available", help);
    }
}

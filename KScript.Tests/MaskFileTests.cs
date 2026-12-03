using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Language.Rules;
using KScript.LanguageServer;
using KScript.Runtime;
using KScript.Syntax;

namespace KScript.Tests;

/// <summary>
/// Masks as a reader writes them, in KScript: samples/scripts/tests/language/masks.test.kscript and the mask types it
/// imports. The file's own tests must pass, and the editor (the parser and the linter, as VS Code shows them) and
/// kscript check must find nothing in any of them: no error and no warning.
/// </summary>
public class MaskFileTests
{
    private static readonly string Folder = Path.Combine(KScript.Tests.Conventions.CliConventionTests.RepoRoot(), "samples", "scripts", "tests", "language");

    public static IEnumerable<object[]> Files() => new[]
    {
        "masks.test.kscript", "grid-shapes.test.kscript", "types/tree.kscript", "types/block.kscript", "types/ell.kscript", "types/step.kscript",
        "types/quiet-pair.kscript", "types/fork.kscript", "types/gap.kscript", "types/plain-shape.kscript",
    }.Select(f => new object[] { f });

    [Theory]
    [MemberData(nameof(Files))]
    public void The_editor_finds_nothing_wrong(string file)
    {
        string path = Path.Combine(Folder, file.Replace('/', Path.DirectorySeparatorChar));
        var service = new LanguageService();
        DocumentAnalysis analysis = service.Analyze(File.ReadAllText(path), path, rules: DocumentRules.ForProject(Folder));
        var problems = analysis.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .Select(d => $"{file}:{analysis.Source.GetPosition(d.Span.Start).Line}: {d.Code} {d.Message}").ToList();
        Assert.True(problems.Count == 0, "The editor reports:\n" + string.Join("\n", problems));
        Assert.NotEmpty(service.GetSemanticTokens(analysis));
    }

    [Fact]
    public void Kscript_check_finds_nothing_wrong()
    {
        var output = new StringWriter { NewLine = "\n" };
        string[] paths = Files().Select(f => Path.Combine(Folder, ((string)f[0]).Replace('/', Path.DirectorySeparatorChar))).ToArray();
        int code = CheckCommand.Run(paths, output, warningsAsErrors: true);
        Assert.True(code == 0, "kscript check --warnings-as-errors:\n" + output);
    }

    [Fact]
    public void The_mask_tests_pass()
    {
        var output = new StringWriter();
        int code = KScript.Testing.TestCommand.Run(new[] { Path.Combine(Folder, "masks.test.kscript"), Path.Combine(Folder, "grid-shapes.test.kscript") }, output, output, color: false);
        Assert.True(code == 0, output.ToString());
    }

    private const string Fork = """
        type Fork extends Mask {
          layout: ```text
            t~t
            ~t~
            ```
          symbols: { t: '#', '~': any }
        }

        """;

    /// <summary>The spellings the plan removed stop the run with what to write instead (the editor reports them too, so they can't sit in a sample).</summary>
    [Theory]
    [InlineData("echo '#.#'->shapes(like: Fork)", "like: was removed. Write the mask first: ->shapes(Tree)")]
    [InlineData("echo '#.#'->shapes(Fork, of: '#')", "of: doesn't apply to a mask")]
    [InlineData("echo '#.#'->shapes()", "->shapes() needs a mask or a shape")]
    [InlineData("echo '#.#'->shapes(of: '#')", "->shapes() needs a mask or a shape")]
    public void A_removed_or_misplaced_argument_stops_the_run(string call, string message)
    {
        var error = Assert.Throws<KScriptException>(() => ScriptRunner.Run(Fork + call, path: Path.Combine(Path.GetTempPath(), "masks.kscript")));
        Assert.Contains(message, error.Message);
    }
}

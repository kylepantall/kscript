using KScript.Language.Features;
using KScript.Metadata;
using KScript.Runtime;
using KScript.Syntax;

namespace KScript.Tests;

/// <summary>
/// The runtime and the editor look a value's methods up in one order (<see cref="MethodReceivers.CandidatesFor"/>), so
/// a method call the editor accepts runs, and one it reports fails the same way.
/// </summary>
public class MethodReceiverAgreementTests
{
    private static readonly LanguageService Service = new LanguageService();

    private static bool EditorAccepts(string code) =>
        !Service.Analyze(code, "methods.kscript").Diagnostics.Any(d => d.Code is DiagnosticCodes.UnknownMethod or DiagnosticCodes.TypeMismatch);

    private static bool RuntimeRuns(string code)
    {
        try
        {
            ScriptRunner.Run(code, path: Path.Combine(Path.GetTempPath(), "methods.kscript"));
            return true;
        }
        catch (KScriptException)
        {
            return false;
        }
    }

    [Theory]
    [InlineData("echo '42'->round()", true)]
    [InlineData("echo '2.5'->floor()", true)]
    [InlineData("echo 'abc'->round()", false)]
    [InlineData("echo 'abc'->upper()", true)]
    [InlineData("echo 5->upper()", false)]
    [InlineData("echo @today()->upper()", false)]
    [InlineData("fn at(e: email) => $e->contains('@')\necho @at('joan@example.com')", true)]
    [InlineData("fn day(e: email) => $e->to_date()\necho @day('joan@example.com')", false)]
    [InlineData("echo [1, 2]->count()", true)]
    public void The_editor_accepts_a_method_exactly_when_it_runs(string code, bool runs)
    {
        Assert.Equal(runs, RuntimeRuns(code));
        Assert.Equal(runs, EditorAccepts(code));
    }

    [Fact]
    public void Text_has_number_methods_only_when_it_may_hold_a_number()
    {
        Assert.Contains(KType.Number, MethodReceivers.CandidatesFor(KType.String, "round", Interpreter.ReceiverFactsOf("42")));
        Assert.DoesNotContain(KType.Number, MethodReceivers.CandidatesFor(KType.String, "round", Interpreter.ReceiverFactsOf("abc")));
        // The editor can't tell what a string variable holds, so it may be a number.
        Assert.Contains(KType.Number, MethodReceivers.CandidatesFor(KType.String, "round"));
    }

    [Fact]
    public void A_record_has_its_kinds_methods_then_a_maps()
    {
        Assert.Equal(new[] { KType.Record, KType.Map, KType.Any }, MethodReceivers.CandidatesFor(KType.Record, "pick"));
        Assert.Equal(new[] { KType.Record, KType.Map, KType.Any }, MethodReceivers.CandidatesFor(KType.Map, "pick", new ReceiverFacts { RecordKind = KType.Record }));
    }

    [Fact]
    public void A_list_of_one_native_type_has_its_list_methods_first()
    {
        Assert.Equal(new[] { "semver[]", KType.List, KType.Any }, MethodReceivers.CandidatesFor("semver[]", "latest"));
        Assert.Equal(new[] { "semver[]", KType.List, KType.Any }, MethodReceivers.CandidatesFor(KType.List, "latest", new ReceiverFacts { ListItem = "semver" }));
        Assert.Equal(new[] { KType.List, KType.Any }, MethodReceivers.CandidatesFor("int[]", "count"));
    }

    [Fact]
    public void Text_with_a_meaning_of_its_own_keeps_only_some_string_methods()
    {
        Assert.Contains(KType.String, MethodReceivers.CandidatesFor(KType.Uuid, "contains"));
        Assert.DoesNotContain(KType.String, MethodReceivers.CandidatesFor(KType.Uuid, "to_date"));
        Assert.DoesNotContain(KType.Number, MethodReceivers.CandidatesFor(KType.Uuid, "round"));
    }
}

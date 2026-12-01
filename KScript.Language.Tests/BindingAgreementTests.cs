using KScript.Language.Analysis;
using KScript.Language.Catalog;
using KScript.Metadata;
using KScript.Runtime;
using KScript.Syntax;

using static KScript.Language.Tests.TestHelpers;

namespace KScript.Language.Tests
{
    /// <summary>
    /// The runtime and the editor bind arguments with one <see cref="BindingPlan"/>. These tests hold them to it: both
    /// build the same slots from every catalog signature, and a call either side accepts, the other accepts too.
    /// </summary>
    public class BindingAgreementTests
    {
        private static string Describe(BindingSlot s) =>
            $"{s.Name} required={s.Required} variadic={s.Variadic} named_only={s.NamedOnly} raw={s.RawText} values={string.Join("|", s.Values ?? Array.Empty<string>())}";

        [Fact]
        public void Every_catalog_signature_has_the_same_slots_in_the_runtime_and_the_editor()
        {
            var problems = new List<string>();
            foreach (CallableInfo c in LanguageCatalog.Default.Commands.Concat(LanguageCatalog.Default.Methods).Where(c => !c.Planned))
            {
                List<List<string>> editor = Analyzer.SlotsOf(new[] { c }).Select(s => s.Select(p => Describe(p.Plan)).ToList()).ToList();
                List<List<string>> runtime = c.Signatures.Select(s => s.Parameters.Select(p => Describe(ArgumentBinder.Slot.From(p).Plan)).ToList()).ToList();
                for (int i = 0; i < runtime.Count; i++)
                    if (!runtime[i].SequenceEqual(editor[i]))
                        problems.Add($"{c.Name}: runtime [{string.Join("; ", runtime[i])}] but editor [{string.Join("; ", editor[i])}]");
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems));
        }

        [Fact]
        public void Every_catalog_example_call_fits_a_signature()
        {
            // The examples run (the docs tests run them), so the plan both sides use must fit each call in them.
            var problems = new List<string>();
            foreach (CallableInfo c in LanguageCatalog.Default.Commands.Where(c => c.Example != null && !c.Planned && c.Signatures.Count > 0))
            {
                foreach (CommandCallNode call in CallsIn(c.Example, c.Name))
                {
                    List<ArgumentShape> shapes = ShapesOf(call);
                    var signatures = c.Signatures.Select(s => (IReadOnlyList<BindingSlot>)s.Parameters.Select(BindingSlot.From).ToList()).ToList();
                    BindingPlan plan = BindingPlan.Choose(signatures, shapes, new BindingOptions { KeepBare = c.KeepsBareWords, Infers = (_, _) => true }).Plan;
                    if (!plan.Fits) problems.Add($"@{c.Name}: {string.Join(", ", plan.Problems.Select(p => p.Kind + " " + p.Name))} in {c.Example}");
                }
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems));
        }

        private static IEnumerable<CommandCallNode> CallsIn(string example, string name)
        {
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(example, "@" + System.Text.RegularExpressions.Regex.Escape(name) + @"\("))
            {
                int close = KScript.Syntax.Text.TopLevel.MatchingClose(example, m.Index + m.Length - 1);
                if (close < 0) continue;
                ParseResult parsed = ExpressionParser.ParseExpression(example.Substring(m.Index, close + 1 - m.Index));
                if (parsed.Success && parsed.Root is CommandCallNode call && call.Name == name && call.ArgumentList != null) yield return call;
            }
        }

        /// <summary>The call's arguments as the editor sees them: a name no variable has is a bare word.</summary>
        private static List<ArgumentShape> ShapesOf(CommandCallNode call)
        {
            var shapes = new List<ArgumentShape>();
            bool named = false;
            foreach (ArgumentNode a in call.Arguments)
            {
                var bare = Analyzer.BareWord(a);
                if (a.Name != null)
                {
                    named = true;
                    shapes.Add(new ArgumentShape(ArgumentForm.Named, a.Name, bare is (string word, false, _) ? word : null));
                }
                else if (bare is var (w, negated, _))
                    shapes.Add(new ArgumentShape(ArgumentForm.Bare, Word: w, Negated: negated, AfterNamed: named));
                else
                    shapes.Add(new ArgumentShape(named ? ArgumentForm.Late : ArgumentForm.Value));
            }
            return shapes;
        }

        private static bool Runs(string code)
        {
            try
            {
                new Interpreter(KScriptHost.ForText(new StringWriter())).RunText(code, Path.Combine(Path.GetTempPath(), "binding.kscript"));
                return true;
            }
            catch (KScriptException)
            {
                return false;
            }
        }

        private static bool Accepted(string code) =>
            !Analyze(code, "binding.kscript").Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

        [Theory]
        [InlineData("echo 'ab'->pad(5)", true)]
        [InlineData("echo 'ab'->pad(width: 5)", true)]
        [InlineData("echo 'ab'->pad(5, width: 6)", false)]
        [InlineData("echo 'ab'->pad(nope: 5)", false)]
        [InlineData("echo 'ab'->pad(5, '-', start, 'x')", false)]
        [InlineData("echo 'ab'->pad('wide')", false)]
        [InlineData("echo [1]->convert(to: json, indented)", true)]
        [InlineData("echo [1]->convert(to: json, indented: true)", true)]
        [InlineData("echo [1]->convert(to: json, not indented)", true)]
        public void A_call_the_editor_accepts_runs(string code, bool fits)
        {
            Assert.Equal(fits, Runs(code));
            Assert.Equal(fits, Accepted(code));
        }

        [Theory]
        [InlineData("echo 30s->add('soon')")]
        [InlineData("echo 30s->add([1])")]
        public void A_declared_type_is_converted_with_one_message(string call)
        {
            KScriptException error = Assert.Throws<KScriptException>(() =>
                new Interpreter(KScriptHost.ForText(new StringWriter())).RunText(call, Path.Combine(Path.GetTempPath(), "binding.kscript")));
            Assert.Contains("'other' of ->add() needs a duration", error.Message);
        }
    }
}

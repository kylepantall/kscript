using System.Text;
using System.Text.RegularExpressions;

using KScript.Docs;
using KScript.Language.Catalog;
using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// docs/methods/&lt;type&gt;.md explains every built-in method of a type with worked examples. These tests keep the
/// guides whole (a section for every KScript.Core method, and none for a method that doesn't exist) and true: each
/// <c>echo value // result because ...</c> or <c>name = value // result</c> line in an example is run, and the result
/// the comment gives must be what the line gives.
/// </summary>
public class MethodGuideTests
{
    /// <summary>The types whose guide must cover every built-in method.</summary>
    public static readonly string[] Covered = { "list", "map", "number", "set", "string" };

    public static IEnumerable<object[]> Types() => Covered.Select(t => new object[] { t });

    private static MethodGuide Guide(string type) => MethodGuide.For(type) ?? throw new Xunit.Sdk.XunitException($"docs/methods/{type}.md isn't built into KScript.Docs.");

    [Theory]
    [MemberData(nameof(Types))]
    public void Every_built_in_method_has_a_section(string type)
    {
        MethodGuide guide = Guide(type);
        var methods = LanguageCatalog.Default.Methods.Where(m => m.ReceiverType == type && m.Package == "KScript.Core").Select(m => m.Name).Distinct().ToList();
        Assert.Equal(new string[0], methods.Where(m => !guide.Sections.ContainsKey(m)).Select(m => $"->{m}()").ToArray());
        Assert.Empty(guide.Sections.Keys.Where(k => !methods.Contains(k)).Select(k => $"docs/methods/{type}.md has a section for ->{k}(), which {type} doesn't have."));
        Assert.Empty(guide.OtherHeadings.Select(h => $"docs/methods/{type}.md: '{h}' isn't a method heading. Write ## ->name(), once per method."));
        Assert.Equal(guide.Sections.Keys.OrderBy(k => k, StringComparer.Ordinal), guide.Sections.Keys);
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void Every_section_explains_with_an_example(string type)
    {
        foreach ((string name, string section) in Guide(type).Sections)
        {
            Assert.True(section.Contains("```kscript", StringComparison.Ordinal), $"->{name}() in docs/methods/{type}.md has no kscript example.");
            Assert.True(section.Contains($"`->{name}(", StringComparison.Ordinal), $"->{name}() in docs/methods/{type}.md should open by naming the method, such as `->{name}(...)`.");
        }
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void Every_example_gives_what_its_comments_say(string type)
    {
        var problems = new List<string>();
        int claims = 0;
        foreach ((string name, string section) in Guide(type).Sections)
        {
            foreach (Match fence in Fence.Matches(section))
            {
                (string code, List<string> lines) = Claims(fence.Groups[2].Value);
                string output;
                try
                {
                    output = ScriptRunner.Run(code, path: Path.Combine(Path.GetTempPath(), $"method-guide-{type}.kscript"));
                }
                catch (KScriptException e)
                {
                    problems.Add($"->{name}(): the example stops with {e.Message}");
                    continue;
                }
                foreach (Match m in Result.Matches(output))
                {
                    claims++;
                    if (m.Groups[2].Value != m.Groups[3].Value)
                        problems.Add($"->{name}(): {lines[int.Parse(m.Groups[1].Value) - 1]}\n    gives {m.Groups[2].Value}");
                }
            }
        }
        Assert.Empty(problems);
        Assert.True(claims > 0, $"docs/methods/{type}.md has no checked results.");
    }

    private static readonly Regex Fence = new Regex(@"^(`{3,})kscript[^\n]*\n(.*?)^\1[ \t]*$", RegexOptions.Multiline | RegexOptions.Singleline);
    private static readonly Regex Claim = new Regex(@"^(?<indent>[ \t]*)(?:echo (?<expr>.+?)|\$(?<name>[a-z_][a-z0-9_]*) = (?<value>.+?))[ \t]+// (?<claim>.+)$");
    private static readonly Regex ValueStart = new Regex(@"^([\[\{'\-0-9]|true\b|false\b|null\b)");
    private static readonly Regex Result = new Regex(@"@@(\d+)@@(.*?)@@(.*?)@@", RegexOptions.Singleline);

    /// <summary>
    /// The example with each line whose comment opens with a value (<c>// [1, 2] because ...</c>) turned into a check:
    /// the line's value and the comment's, both as JSON, printed side by side.
    /// </summary>
    private static (string Code, List<string> Lines) Claims(string example)
    {
        var code = new StringBuilder();
        var lines = new List<string>();
        foreach (string line in example.Split('\n'))
        {
            Match m = Claim.Match(line);
            string expected = m.Success ? Regex.Split(m.Groups["claim"].Value, " because ")[0].Trim() : null;
            if (expected == null || !ValueStart.IsMatch(expected))
            {
                code.Append(line).Append('\n');
                continue;
            }
            lines.Add(line.Trim());
            int n = lines.Count;
            string indent = m.Groups["indent"].Value;
            if (m.Groups["expr"].Success)
            {
                code.Append($"{indent}$claim_got_{n} = [{m.Groups["expr"].Value}]->convert(to: json)\n");
            }
            else
            {
                code.Append($"{indent}${m.Groups["name"].Value} = {m.Groups["value"].Value}\n");
                code.Append($"{indent}$claim_got_{n} = [${m.Groups["name"].Value}]->convert(to: json)\n");
            }
            code.Append($"{indent}$claim_want_{n} = [{expected}]->convert(to: json)\n");
            code.Append($"{indent}echo \"@@{n}@@{{ $claim_got_{n} }}@@{{ $claim_want_{n} }}@@\"\n");
        }
        return (code.ToString(), lines);
    }
}

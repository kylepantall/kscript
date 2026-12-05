using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

using KScript.Runtime;
using KScript.Syntax;
using KScript.Syntax.Grammar;
using KScript.Syntax.Markup;
using KScript.Metadata;

namespace KScript.Tests.Conventions;

/// <summary>
/// The .kscript editor grammar colours only what the language has: its operators and word operators are compared
/// with the lexer's own lists, so the editor can't present <c>is</c>, <c>++</c> or <c>&amp;&amp;</c> as valid again, and
/// its strings escape only what the language escapes. Its word lists (statements, type names, duration units,
/// rule words and fence languages) are compared with the <see cref="Lexicon"/> and the type tables.
/// </summary>
public sealed class EditorConventionTests
{
    private static JsonElement Grammar(string file = "kscript-code.tmLanguage.json")
    {
        string path = Path.Combine(CliConventionTests.RepoRoot(), "editors", "vscode", "syntaxes", file);
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }

    [Fact]
    public void Every_live_attribute_has_a_directive_scope_in_the_editor()
    {
        var rules = Grammar("kscript-live-attributes.injection.json").GetProperty("patterns").EnumerateArray()
            .SelectMany(p => p.GetProperty("beginCaptures").EnumerateObject()
                .Where(c => c.Value.GetProperty("name").GetString() == "keyword.control.directive.kscript")
                .Select(c => (Pattern: new Regex(p.GetProperty("begin").GetString()!), Group: int.Parse(c.Name))))
            .ToArray();
        foreach (var attribute in KScript.Pages.LiveAttributes.All)
        {
            string name = attribute.Name == "live-use-" ? "live-use-focus" : attribute.Name;
            Assert.Contains(rules, r => r.Pattern.Match(" " + name + ">").Groups[r.Group].Value == name);
            Assert.Contains(rules, r => r.Pattern.Match(" @" + name + "()").Groups[r.Group].Value == "@" + name);
        }
        Assert.DoesNotContain(rules, r => r.Pattern.IsMatch(" live-actino>") || r.Pattern.IsMatch(" @custom()") || r.Pattern.IsMatch(" class="));
    }

    private static IEnumerable<JsonElement> Patterns(string rule) =>
        Grammar().GetProperty("repository").GetProperty(rule).GetProperty("patterns").EnumerateArray();

    private static string[] LexerOperators() =>
        (string[])typeof(Lexer).GetField("Operators", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

    /// <summary>The texts a simple grammar pattern matches: alternatives, an optional last character (x=?) and one [class].</summary>
    internal static List<string> Expand(string pattern)
    {
        var result = new List<string>();
        foreach (string alternative in Regex.Split(pattern, @"(?<!\\)\|"))
        {
            Match set = Regex.Match(alternative, @"^\[(.+)\]$");
            if (set.Success)
            {
                result.AddRange(set.Groups[1].Value.Replace("\\", string.Empty).Select(c => c.ToString()));
                continue;
            }
            Match optional = Regex.Match(alternative, @"^(.*)(\\?.)\?$");
            if (optional.Success)
            {
                result.Add(Unescape(optional.Groups[1].Value));
                result.Add(Unescape(optional.Groups[1].Value + optional.Groups[2].Value));
                continue;
            }
            result.Add(Unescape(alternative));
        }
        return result;
    }

    private static string Unescape(string text) => Regex.Replace(text, @"\\(.)", "$1");

    [Fact]
    public void Expanding_a_pattern_gives_each_text_it_matches()
    {
        Assert.Equal(new[] { "->", "|>", "?", "?=" }, Expand(@"->|\|>|\?=?"));
        Assert.Equal(new[] { "??", "??=", "**", "-", "+", "%" }, Expand(@"\?\?=?|\*\*|[-+%]"));
    }

    [Fact]
    public void Every_operator_the_grammar_colours_is_one_the_lexer_has()
    {
        string[] lexer = LexerOperators();
        var coloured = Patterns("operators")
            .Where(p => p.GetProperty("name").GetString() is "keyword.operator.kscript" or "storage.type.function.arrow.kscript")
            .SelectMany(p => Expand(p.GetProperty("match").GetString())).Distinct().ToList();
        Assert.True(coloured.Count >= 20, "The grammar's operator patterns were not found.");
        var unknown = coloured.Where(op => !lexer.Contains(op)).ToList();
        Assert.True(unknown.Count == 0, "The grammar colours operators the language doesn't have: " + string.Join(" ", unknown));

        // The other way round: every operator of more than one character that the parser accepts is coloured.
        // && and || are read only to say "use and / or", so they are not.
        var notColoured = lexer.Where(op => op.Length > 1 && op is not ("&&" or "||")).Where(op => !coloured.Contains(op)).ToList();
        Assert.True(notColoured.Count == 0, "The grammar doesn't colour these operators: " + string.Join(" ", notColoured));
        foreach (string gone in new[] { "++", "--", "&&", "||" }) Assert.DoesNotContain(gone, coloured);
    }

    /// <summary>The comparison words of an XML script, where a raw &lt; can't be written. A .kscript file uses the symbols.</summary>
    private static readonly string[] XmlSpellings = { "eq", "ne", "lt", "le", "gt", "ge" };

    [Fact]
    public void Every_word_operator_and_constant_the_grammar_colours_is_a_keyword_of_the_lexer()
    {
        string[] operators = Patterns("operators").Where(p => p.GetProperty("name").GetString() == "keyword.operator.word.kscript")
            .SelectMany(p => Regex.Match(p.GetProperty("match").GetString(), @"\(((?:[a-z]+\|)*[a-z]+)\)").Groups[1].Value.Split('|')).ToArray();
        // Logic and "in" are words; comparisons are symbols in a .kscript file (eq, lt and the rest are the XML
        // spellings, which KS6012 reports there). "is" is the word of a match arm (case is ...), read by the code parser.
        Assert.Equal(new[] { "and", "in", "is", "not", "or", "step" }, operators.OrderBy(w => w, StringComparer.Ordinal));
        Assert.All(operators.Where(w => w != "is"), w => Assert.Contains(w, Lexer.Keywords));

        string constants = Patterns("constants").Single(p => p.GetProperty("name").GetString() == "constant.language.kscript").GetProperty("match").GetString();
        string[] values = Regex.Match(constants, @"\(((?:[a-z]+\|)+[a-z]+)\)").Groups[1].Value.Split('|');
        Assert.Equal(new[] { "false", "null", "true" }, values.OrderBy(w => w, StringComparer.Ordinal));
        Assert.All(values, w => Assert.Contains(w, Lexer.Keywords));

        // Every keyword of the lexer is coloured somewhere in the grammar.
        string all = Grammar().GetRawText();
        Assert.All(Lexer.Keywords.Where(k => !XmlSpellings.Contains(k)), k => Assert.Matches(@"[(|]" + k + @"[|)]", all));
        Assert.All(XmlSpellings, k => Assert.Contains(k, Lexer.Keywords));
    }

    [Fact]
    public void Strings_escape_only_what_the_language_escapes()
    {
        JsonElement repository = Grammar().GetProperty("repository");
        static string[] Escapes(JsonElement rule) => rule.GetProperty("patterns").EnumerateArray()
            .Where(p => p.TryGetProperty("name", out JsonElement n) && n.GetString() == "constant.character.escape.kscript")
            .Select(p => p.GetProperty("match").GetString()).ToArray();

        // 'Single quotes' keep text as written; "double quotes" escape only \" and \\ (Quotes.IsEscape).
        Assert.Empty(Escapes(repository.GetProperty("string")));
        string[] inDouble = Escapes(repository.GetProperty("text"));
        Assert.Equal(new[] { @"\\[\""\\]" }, inDouble);
        var escape = new Regex(inDouble[0]);
        foreach (char c in "\"\\nt'$ {0")
        {
            string text = "\"a\\" + c + "\"";
            Assert.Equal(KScript.Syntax.Text.Quotes.IsEscape(text, 2, text.Length, '"'), escape.IsMatch("\\" + c));
            Assert.False(KScript.Syntax.Text.Quotes.IsEscape("'a\\" + c + "'", 2, 5, '\''));
        }
    }

    /// <summary>The words of the first <c>(a|b|c)</c> alternation in <paramref name="pattern"/> that holds <paramref name="anchor"/>.</summary>
    private static string[] Words(string pattern, string anchor) =>
        Regex.Matches(pattern, @"\((?:\?:)?((?:[a-z_0-9]+\|)+[a-z_0-9]+)\)").Select(m => m.Groups[1].Value.Split('|'))
            .FirstOrDefault(words => words.Contains(anchor)) ?? throw new Xunit.Sdk.XunitException($"No alternation with {anchor} in {pattern}");

    private static string Match(JsonElement rule) =>
        rule.TryGetProperty("match", out JsonElement m) ? m.GetString() : rule.GetProperty("begin").GetString();

    private static void Same(IEnumerable<string> grammar, IEnumerable<string> code, string what)
    {
        var g = grammar.ToHashSet(StringComparer.Ordinal);
        var c = code.ToHashSet(StringComparer.Ordinal);
        var missing = c.Except(g).OrderBy(w => w, StringComparer.Ordinal).ToList();
        var extra = g.Except(c).OrderBy(w => w, StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0 && extra.Count == 0,
            $"The grammar's {what} differ from the code's. Not coloured: {string.Join(", ", missing)}. Coloured but not in the language: {string.Join(", ", extra)}.");
    }

    [Fact]
    public void The_grammar_colours_every_flow_statement_of_the_lexicon()
    {
        string flow = Patterns("keywords").Select(p => p.TryGetProperty("name", out JsonElement n) && n.GetString() == "keyword.control.flow.kscript" ? Match(p) : null)
            .First(m => m != null && m.Contains("if|", StringComparison.Ordinal));
        Same(Words(flow, "if"), Lexicon.FlowWords, "flow keywords");

        // An element is name(...): a statement word never starts one.
        foreach (JsonElement element in Patterns("element"))
        {
            string[] notElements = Words(Match(element), "if");
            var starters = Lexicon.FlowWords.Concat(new[] { "fn", "const", "import", "echo" });
            Assert.All(starters, w => Assert.Contains(w, notElements));
        }
    }

    [Fact]
    public void The_grammar_colours_strict_and_never_reads_it_as_an_element()
    {
        Assert.Contains(Patterns("keywords"), p => Match(p) is string m && Regex.IsMatch("strict", m) && Regex.IsMatch("  strict // types", m) && !Regex.IsMatch("$strict = 1", m));
        foreach (JsonElement element in Patterns("element"))
            Assert.Contains("strict", Words(Match(element), "if"));
    }

    [Fact]
    public void The_grammar_colours_every_type_declaration_of_the_lexicon()
    {
        var declared = Patterns("typeDeclaration").SelectMany(p => Regex.Match(Match(p), @"^\\b\(((?:[a-z_]+\|)*[a-z_]+)\)").Groups[1].Value.Split('|'))
            .Where(w => w.Length > 0);
        Same(declared, Lexicon.Statements.Where(s => s.DeclaresType).Select(s => s.Word), "type declaration keywords");
    }

    [Fact]
    public void The_grammar_colours_every_built_in_type_name()
    {
        // The basic types, then every native type that ships (a package's or a test's own native type isn't listed).
        var names = new[] { "any" }.Concat(KType.BasicNames).Concat(NativeTypeRegistry.BuiltIn.Select(t => t.Name)).ToList();
        JsonElement repository = Grammar().GetProperty("repository");
        Same(Words(Match(repository.GetProperty("typeName").GetProperty("patterns")[0]), "string"), names, "type names (typeName)");
        Same(Words(repository.GetProperty("typeAnnotation").GetProperty("match").GetString(), "string"), names, "type names (typeAnnotation)");
        Same(Words(repository.GetProperty("namedArgument").GetProperty("match").GetString(), "string"), names, "type names (namedArgument)");
        // Field(type: string): a named argument whose value is a type name.
        string typedArgument = repository.GetProperty("element").GetProperty("patterns")[0].GetProperty("patterns")[0].GetProperty("match").GetString();
        Same(Words(typedArgument, "string"), names, "type names (element typed argument)");
    }

    [Fact]
    public void The_grammar_colours_quoted_natives_with_the_language_servers_pattern()
    {
        // 'application/octet-stream' is coloured as a native by the grammar and by the language server alike.
        foreach (JsonElement rule in Grammar().GetProperty("repository").GetProperty("nativeString").GetProperty("patterns").EnumerateArray())
        {
            string match = rule.GetProperty("match").GetString();
            string quote = match.Substring(1, 1);
            Assert.Equal("(" + quote + ")(" + KScript.Language.Features.NativeLiterals.Pattern + ")(" + quote + ")", match);
        }
    }

    [Fact]
    public void The_grammar_colours_duration_units_and_rule_words_as_the_language_reads_them()
    {
        string duration = Patterns("constants").Single(p => p.GetProperty("name").GetString() == "constant.numeric.duration.kscript").GetProperty("match").GetString();
        Same(Words(duration, "ms"), Lexicon.DurationUnitWords, "duration units");
        foreach ((string unit, double seconds) in Lexicon.DurationUnits)
            Assert.Equal(seconds, KScript.Runtime.Duration.Seconds("1" + unit, "x"), 6);

        string rule = Grammar().GetProperty("repository").GetProperty("typeRule").GetProperty("match").GetString();
        Same(Words(rule, "min"), Lexicon.TypeRuleWords, "type rule words");
    }

    [Fact]
    public void The_grammar_has_a_fence_for_every_language_a_text_block_names()
    {
        var fenced = new List<string>();
        foreach (JsonElement block in Patterns("textBlock"))
        {
            string language = Regex.Match(block.GetProperty("begin").GetString(), @"^\(`\{3,\}\)\[ \\t\]\*\((.*)\)\[ \\t\]\*\$$").Groups[1].Value;
            // ((?:md|markdown)?), (ya?ml), (ks\.css): spell out each language the pattern names.
            language = language.Replace("(?:", string.Empty).Replace(")?", string.Empty).Replace(")", string.Empty);
            if (language.Contains('<') || language.Contains('[')) continue;
            foreach (string alternative in language.Split('|'))
            {
                if (alternative == "ya?ml") fenced.AddRange(new[] { "yaml", "yml" });
                else fenced.Add(Unescape(alternative));
            }
        }
        Same(fenced.Concat(Lexicon.PlainFenceLanguages), Lexicon.FenceLanguages, "fence languages");
        Assert.Same(Lexicon.FenceLanguages, KScript.Syntax.Text.StringBlock.Languages);
    }
}

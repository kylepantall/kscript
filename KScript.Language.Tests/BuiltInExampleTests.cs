using KScript.Language.Analysis;
using KScript.Language.Catalog;
using KScript.Language.Features;
using KScript.Language.Formatting;
using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Tests
{
    /// <summary>
    /// Kyle (30 November 2026): hover and completion examples must read like the code someone writes today and be
    /// highlighted as the editor highlights it, and Enter on an element or argument must write the value in the form its
    /// type takes. These sweep every built-in, so a new one can't ship with an example in old syntax or a snippet that
    /// puts "" where a list goes.
    /// </summary>
    public class BuiltInExampleTests
    {
        private static readonly LanguageCatalog Catalog = LanguageCatalog.Default;

        /// <summary>Examples are fragments: they may use variables, functions and files from around them.</summary>
        private static readonly string[] Contextual =
        {
            DiagnosticCodes.UndefinedVariable, DiagnosticCodes.SetUndeclared, DiagnosticCodes.UndefinedFunction, DiagnosticCodes.ImportNotFound,
        };

        public static IEnumerable<object[]> Examples()
        {
            foreach (ElementInfo e in Catalog.Elements.Where(e => !e.Planned && e.Example != null && e.Context != ElementContext.Page).OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                yield return new object[] { "element " + e.Name };
            }
            foreach (CallableInfo c in Catalog.Commands.Concat(Catalog.Methods).Where(c => !c.Planned && !string.IsNullOrWhiteSpace(c.Example))
                .GroupBy(Key).Select(g => g.First()).OrderBy(Key, StringComparer.Ordinal))
            {
                yield return new object[] { Key(c) };
            }
            foreach (ValueFieldInfo f in Catalog.Fields.Where(f => f.Example != null).OrderBy(f => f.Receiver + "." + f.Name, StringComparer.Ordinal))
            {
                yield return new object[] { $"field {f.Receiver}.{f.Name}" };
            }
        }

        private static string Key(CallableInfo c) => c.Kind == CallableKind.Method ? $"method {c.ReceiverType}->{c.Name}" : "command @" + c.Name;

        private static (string Example, string Package) Find(string key)
        {
            string[] parts = key.Split(' ', 2);
            switch (parts[0])
            {
                case "element":
                    ElementInfo e = Catalog.GetElement(parts[1]);
                    return (e.Example, e.Package);
                case "field":
                    ValueFieldInfo f = Catalog.Fields.First(x => x.Receiver + "." + x.Name == parts[1]);
                    return (f.Example, null);
                default:
                    CallableInfo c = Catalog.Commands.Concat(Catalog.Methods).First(x => Key(x) == key);
                    return (c.Example, c.Package);
            }
        }

        /// <summary>The language a fenced block is tagged with, whatever the fence's length, or null when it isn't one.</summary>
        private static string FenceLanguage(string block)
        {
            if (block == null) return null;
            int fence = block.TakeWhile(c => c == '`').Count();
            int end = block.IndexOf('\n');
            return fence < 3 || end < 0 ? null : block[fence..end];
        }

        [Theory]
        [MemberData(nameof(Examples))]
        public void ExampleIsCleanCurrentKScript(string key)
        {
            (string example, string package) = Find(key);

            // An example holding a ```csv block gets a longer fence (````), so the block stays inside it.
            string xml = LanguageService.ExampleBlock(example, code: false);
            string xmlLanguage = FenceLanguage(xml);
            Assert.True(xmlLanguage is "kscript" or "html" or "kscript-css",
                $"{key}: in a .ks.xml file the example should be a ```kscript block:\n{xml}");

            string block = LanguageService.ExampleBlock(example, code: true);
            Assert.True(block != null, $"{key}: the example doesn't convert to .kscript cleanly, so a .kscript file shows no example:\n{example}");
            string language = FenceLanguage(block);
            if (language is "html" or "kscript-css")
            {
                // A page's HTML or a stylesheet: shown as that file is, in both kinds of script.
                Assert.Equal(block, xml);
                return;
            }
            Assert.Equal("kscript-code", language);
            int fence = block.TakeWhile(c => c == '`').Count();
            Assert.EndsWith("\n" + new string('`', fence), block, StringComparison.Ordinal);
            string code = block[(fence + language.Length + 1)..^(fence + 1)];

            // It reads back without errors (names from around the fragment aside).
            string imports = package != null && package != "KScript.Core" && !code.Contains("import " + package, StringComparison.Ordinal) ? $"import {package}\n\n" : string.Empty;
            DocumentAnalysis analysis = TestHelpers.Analyze(imports + code, "example.kscript");
            // A route action's last line (return @view(...)) is shown without the fn around it.
            List<Diagnostic> errors = analysis.Errors.Where(d => !Contextual.Contains(d.Code)
                && !(d.Code == DiagnosticCodes.MisplacedElement && d.Message.StartsWith("'return' only works", StringComparison.Ordinal))
                && !d.Message.Contains("Declare it with fn", StringComparison.Ordinal)).ToList();
            Assert.True(errors.Count == 0, $"{key}: the example has errors:\n{TestHelpers.Describe(analysis)}\n{code}");

            // Arguments hold text in 'single quotes' unless something in it is filled in.
            string needless = NeedlessDoubleQuotes(code).FirstOrDefault();
            Assert.True(needless == null, $"{key}: {needless} fills nothing in, so it is written in single quotes:\n{code}");

            // And it is laid out as Format Document lays it out.
            FormatResult formatted = CodeFormatter.Format(code + "\n");
            Assert.True(formatted.Text == code + "\n", $"{key}: the example isn't formatted:\n{code}\n--- formatted ---\n{formatted.Text}");
        }

        /// <summary>"text" inside a call's brackets with no $name or { } in it.</summary>
        private static IEnumerable<string> NeedlessDoubleQuotes(string code)
        {
            int depth = 0;
            foreach (Token t in Lexer.Tokenize(code))
            {
                if (t.Is("(")) depth++;
                else if (t.Is(")")) depth = Math.Max(0, depth - 1);
                else if (t.Kind == TokenKind.String && depth > 0 && code[t.Span.Start] == '"')
                {
                    string raw = code[t.Span.Start..t.Span.End];
                    if (raw.IndexOfAny(new[] { '$', '{', '}', '\'', '\\' }) < 0) yield return raw;
                }
            }
        }

        public static IEnumerable<object[]> ElementsWithArguments() =>
            Catalog.Elements.Where(e => !e.Planned && e.Attributes.Any(a => a.Required)).OrderBy(e => e.Name, StringComparer.Ordinal).Select(e => new object[] { e.Name });

        [Theory]
        [MemberData(nameof(ElementsWithArguments))]
        public void EnterWritesEachArgumentInTheFormItsTypeTakes(string name)
        {
            ElementInfo e = Catalog.GetElement(name);
            string snippet = LanguageService.CodeElementSnippet(e);
            if (snippet == null) return;
            Assert.DoesNotContain("\"", snippet, StringComparison.Ordinal);
            foreach (AttributeInfo a in e.Attributes.Where(a => a.Required))
            {
                string written = ArgumentSnippets.Argument(a, 1);
                if (a.Kind == AttributeKind.Bool) Assert.Equal(a.Name, written);
                else if (a.ListWords is { Count: > 0 } || KScript.Syntax.Markup.CodeArguments.IsList(a.Kind, a)) Assert.StartsWith(a.Name + ": [", written, StringComparison.Ordinal);
                else if (a.Kind == AttributeKind.Enum) Assert.StartsWith(a.Name + ": ${1|", written, StringComparison.Ordinal);
                else if (a.Type == "slash_path") Assert.Equal(a.Name + ": /$1", written);
                else if (KScript.Syntax.Markup.CodeArguments.IsText(a.Kind) && !a.IsName) Assert.Equal(a.Name + ": '$1'", written);
            }
        }

        [Fact]
        public void StatementSnippetsUseSingleQuotes()
        {
            foreach (var s in KScript.Syntax.Grammar.Lexicon.Statements.Where(s => s.Snippet != null))
            {
                Assert.False(s.Snippet.Contains("\"$", StringComparison.Ordinal), $"{s.Word}: {s.Snippet} writes empty text in double quotes; write '$0'.");
            }
        }
    }
}

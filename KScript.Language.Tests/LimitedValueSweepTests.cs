using KScript.Language.Features;
using KScript.Metadata;

namespace KScript.Language.Tests
{
    /// <summary>
    /// Kyle's rule (30 November 2026): wherever a value can only be one of a limited set, the editor suggests that set
    /// and the checker reports anything else. This sweeps every built-in element's arguments that take one of a fixed
    /// set of words, and checks completion offers each word at every caret position someone types in: an empty value,
    /// a started word, inside quotes, and after a comma and space in a list of them.
    /// </summary>
    public class LimitedValueSweepTests
    {
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "kscript-limited-values");
        private static readonly LanguageService Service = new LanguageService(files: new MemoryFiles());

        public static IEnumerable<object[]> Arguments() =>
            Service.Catalog.Elements
                // fn's surface is written fn render(window) in .kscript, not as an argument.
                .Where(e => e.Package != null && !e.Planned && e.Name != "fn")
                .SelectMany(e => e.Attributes.Where(a => a.Kind == AttributeKind.Enum && a.Options.Count > 0).Select(a => new object[] { e.Name, a.Name }))
                .OrderBy(x => (string)x[0], StringComparer.Ordinal).ThenBy(x => (string)x[1], StringComparer.Ordinal);

        [Theory]
        [MemberData(nameof(Arguments))]
        public void OffersEveryWordWhereTheValueIsLimited(string element, string attribute)
        {
            ElementInfo info = Service.Catalog.GetElement(element);
            AttributeInfo a = info.GetAttribute(attribute);
            string[] words = a.Options.ToArray();
            string head = (info.Package == "KScript" ? string.Empty : $"import {info.Package}\n\n") + element + "(";
            var failures = new List<string>();
            void Check(string value, string trigger, IEnumerable<string> expected)
            {
                string text = head + attribute + ": " + value + ")\n";
                (string source, int offset) = TestHelpers.WithCaret(text);
                List<string> got = Service.GetCompletions(Service.Analyze(source, Path.Combine(Folder, "main.kscript")), offset, trigger).Select(i => i.Label).ToList();
                string[] missing = expected.Where(w => !got.Contains(w)).ToArray();
                if (missing.Length > 0) failures.Add($"{attribute}: {value} misses [{string.Join(", ", missing)}], got [{string.Join(", ", got.Take(12))}]");
            }
            Check("‸", null, words);
            // Typing the space after the colon shows them too.
            Check("‸", " ", words);
            Check(words[0].Substring(0, 1) + "‸", null, words.Where(w => w.StartsWith(words[0][0])));
            if (!a.IsNameList) Check("'‸'", "'", words);
            if (a.IsNameList && words.Length > 1)
            {
                Check("[‸]", "[", words);
                Check("[" + words[0] + ", ‸]", " ", words.Skip(1));
            }
            Assert.True(failures.Count == 0, element + "(" + string.Join("; ", failures) + ")");
        }
    }
}

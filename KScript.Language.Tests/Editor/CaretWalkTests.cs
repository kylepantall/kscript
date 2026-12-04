using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Language.Rules;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// Walks the caret through every script in samples/scripts, the ones that are right and the sad-path ones that are
    /// wrong on purpose, and asks the editor what VS Code would ask at each place:
    /// <list type="bullet">
    /// <item>suggestions and hover answer at every offset without throwing, with the trigger character VS Code sends
    /// for the character before the caret;</item>
    /// <item>every name the checker linked to a declaration hovers with that name in its text;</item>
    /// <item>while typing a line, the <c>{</c> that opens a block (<c>fn my_function() {</c>) and the spaces after it
    /// open no suggestions, so Enter starts the block's first line rather than writing <c>echo</c>;</item>
    /// <item>a space typed in a <c>//</c> comment opens no suggestions.</item>
    /// </list>
    /// The typing checks rebuild the line up to the caret, with the rest of the file below it, each spacing variant
    /// tried: the brace as written, then one, several and tab-and-space after it.
    /// </summary>
    public abstract class CaretWalkTests
    {
        /// <summary>The scripts are split into four classes, which xUnit runs side by side.</summary>
        private const int Shards = 4;

        protected static IEnumerable<object[]> Shard(int shard) =>
            Scripts().Where((_, i) => i % Shards == shard);

        private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "samples", "scripts");

        /// <summary>The characters VS Code sends as the trigger of a completion request (the server's triggerCharacters).</summary>
        private const string Triggers = "<$@>!.\"'/{(,[ ";

        private static readonly string[] BraceSpacings = { "", " ", "    ", "\t ", " \t " };

        public static IEnumerable<object[]> Scripts() =>
            Directory.EnumerateFiles(Root, "*.kscript", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(Root, p).Replace('\\', '/'))
                .OrderBy(p => p, StringComparer.Ordinal)
                .Select(p => new object[] { p });

        protected static void Walk(string script)
        {
            string path = Path.Combine(Root, script);
            string text = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
            List<string> problems = new List<string>();

            Walker walker = new Walker(path, text);
            for (int offset = 0; offset <= text.Length; offset++)
            {
                // Where a person pauses: after a trigger character, at the end of a word, and at the start of a line.
                // Hover is asked at the start of each word.
                bool afterTrigger = offset > 0 && Triggers.Contains(text[offset - 1]);
                bool wordEnds = offset > 0 && Lexer.IsIdentChar(text[offset - 1]) && (offset == text.Length || !Lexer.IsIdentChar(text[offset]));
                bool wordStarts = offset < text.Length && Lexer.IsIdentChar(text[offset]) && (offset == 0 || !Lexer.IsIdentChar(text[offset - 1]));
                bool lineStarts = offset == 0 || text[offset - 1] == '\n';
                if (!afterTrigger && !wordEnds && !wordStarts && !lineStarts) continue;
                try
                {
                    if (afterTrigger || wordEnds || lineStarts)
                        walker.Service.GetCompletions(walker.Analysis, offset, afterTrigger ? text[offset - 1].ToString() : null);
                    if (wordStarts) walker.Service.GetHover(walker.Analysis, offset);
                }
                catch (Exception e)
                {
                    problems.Add($"{Where(text, offset)}: asking at the caret threw {e.GetType().Name}: {e.Message}");
                }
            }

            foreach (SymbolReference reference in walker.Analysis.References.Where(r => r.Span.Length > 0 && r.Span.End <= text.Length && r.Symbol?.Name is { Length: > 0 }))
            {
                string written = text.Substring(reference.Span.Start, reference.Span.Length).TrimStart('$', '@', '.');
                if (written != reference.Symbol.Name) continue;
                HoverResult hover = walker.Service.GetHover(walker.Analysis, reference.Span.Start + reference.Span.Length / 2);
                if (hover == null || !hover.Markdown.Contains(reference.Symbol.Name, StringComparison.Ordinal))
                    problems.Add($"{Where(text, reference.Span.Start)}: hovering {written} shows {(hover == null ? "nothing" : "'" + Short(hover.Markdown) + "'")}, not its name");
            }

            for (int offset = 1; offset <= text.Length; offset++)
            {
                if (text[offset - 1] == '{' && OpensBlock(text, offset - 1))
                {
                    foreach (string spacing in BraceSpacings)
                        problems.AddRange(QuietWhileTyping(path, text, offset, spacing, spacing.Length == 0 ? "{" : " ", "a block's opening brace"));
                }
                else if (text[offset - 1] == ' ' && InComment(text, offset - 1) && text[offset - 2] != ' ')
                {
                    problems.AddRange(QuietWhileTyping(path, text, offset, string.Empty, " ", "a space in a comment"));
                }
            }

            Assert.True(problems.Count == 0, $"{script}: {problems.Count} problem(s)\n" + string.Join("\n", problems.Distinct().Take(40)));
        }

        /// <summary>
        /// The line typed up to <paramref name="offset"/> (and <paramref name="spacing"/> after it), with the rest of the
        /// line not yet written and the lines below as they are: VS Code must show nothing.
        /// </summary>
        private static IEnumerable<string> QuietWhileTyping(string path, string text, int offset, string spacing, string trigger, string what)
        {
            int lineEnd = text.IndexOf('\n', offset);
            string rest = lineEnd < 0 ? string.Empty : text.Substring(lineEnd);
            string typed = text.Substring(0, offset) + spacing;
            int caret = typed.Length;
            Walker walker = new Walker(path, typed + rest);
            List<string> shown;
            try
            {
                shown = Expect.ShownInEditor(walker.Text, caret, walker.Service.GetCompletions(walker.Analysis, caret, trigger));
            }
            catch (Exception e)
            {
                return new[] { $"{Where(text, offset)}: typing after {what} threw {e.GetType().Name}: {e.Message}" };
            }
            return shown.Count == 0
                ? Array.Empty<string>()
                : new[] { $"{Where(text, offset)}: after {what} and '{spacing.Replace("\t", "\\t")}', VS Code shows {string.Join(", ", shown.Take(8))}{(shown.Count > 8 ? ", ..." : string.Empty)}: Enter would pick the first" };
        }

        /// <summary>
        /// True for the <c>{</c> of a block written at the end of its line (<c>fn f() {</c>, <c>if $x {</c>,
        /// <c>} else {</c>): it follows a <c>)</c> or a word, and nothing but spaces comes after it. A map literal
        /// (<c>= {</c>, <c>: {</c>, <c>[{</c>) is not a block.
        /// </summary>
        private static bool OpensBlock(string text, int brace)
        {
            int lineEnd = text.IndexOf('\n', brace);
            string after = text.Substring(brace + 1, (lineEnd < 0 ? text.Length : lineEnd) - brace - 1);
            if (after.Trim().Length > 0) return false;
            int before = brace - 1;
            while (before >= 0 && text[before] is ' ' or '\t') before--;
            if (before < 0 || InComment(text, brace) || InString(text, brace)) return false;
            return text[before] == ')' || char.IsLetterOrDigit(text[before]) || text[before] == '_';
        }

        /// <summary>True when <paramref name="at"/> is after a <c>//</c> on its line that is not inside a string.</summary>
        private static bool InComment(string text, int at)
        {
            int lineStart = text.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
            char quote = '\0';
            for (int i = lineStart; i < at; i++)
            {
                char c = text[i];
                if (quote != '\0') { if (c == '\\') i++; else if (c == quote) quote = '\0'; continue; }
                if (c is '\'' or '"') quote = c;
                else if (c == '/' && i + 1 < at && text[i + 1] == '/' && (i == lineStart || text[i - 1] is ' ' or '\t')) return true;
            }
            return false;
        }

        private static bool InString(string text, int at)
        {
            int lineStart = text.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
            char quote = '\0';
            for (int i = lineStart; i < at; i++)
            {
                char c = text[i];
                if (quote != '\0') { if (c == '\\') i++; else if (c == quote) quote = '\0'; continue; }
                if (c is '\'' or '"') quote = c;
            }
            return quote != '\0';
        }

        private static string Where(string text, int offset)
        {
            int line = 1, column = 1;
            for (int i = 0; i < offset && i < text.Length; i++)
            {
                if (text[i] == '\n') { line++; column = 1; }
                else column++;
            }
            int start = text.LastIndexOf('\n', Math.Max(0, Math.Min(offset, text.Length) - 1)) + 1;
            int end = text.IndexOf('\n', start);
            string lineText = text.Substring(start, (end < 0 ? text.Length : end) - start);
            return $"{line}:{column} `{lineText.Trim()}`";
        }

        private static string Short(string markdown)
        {
            string flat = markdown.Replace('\n', ' ');
            return flat.Length > 80 ? flat.Substring(0, 80) + "…" : flat;
        }

        /// <summary>One script, analysed as the editor analyses it: in its project, with the text as typed.</summary>
        private sealed class Walker
        {
            public Walker(string path, string text)
            {
                Text = text;
                OverlayFiles files = new OverlayFiles(DiskFileSystem.Instance, path, text);
                Service = new LanguageService(files: files);
                Analysis = Service.Analyze(text, path, rules: DocumentRules.ForProject(Root, files));
            }

            public string Text { get; }
            public LanguageService Service { get; }
            public DocumentAnalysis Analysis { get; }
        }
    }

    public class CaretWalkCoverageTests
    {
        [Fact]
        public void TheWalkCoversRightAndWrongScripts()
        {
            List<string> scripts = CaretWalkTests.Scripts().Select(s => (string)s[0]).ToList();
            Assert.Contains(scripts, s => s.Contains("/sad-path/", StringComparison.Ordinal));
            Assert.Contains(scripts, s => !s.Contains("/sad-path/", StringComparison.Ordinal));
        }
    }

    public class CaretWalkTests0 : CaretWalkTests
    {
        public static IEnumerable<object[]> Scripts0() => Shard(0);

        [Theory]
        [MemberData(nameof(Scripts0))]
        public void CaretWalk(string script) => Walk(script);
    }

    public class CaretWalkTests1 : CaretWalkTests
    {
        public static IEnumerable<object[]> Scripts1() => Shard(1);

        [Theory]
        [MemberData(nameof(Scripts1))]
        public void CaretWalk(string script) => Walk(script);
    }

    public class CaretWalkTests2 : CaretWalkTests
    {
        public static IEnumerable<object[]> Scripts2() => Shard(2);

        [Theory]
        [MemberData(nameof(Scripts2))]
        public void CaretWalk(string script) => Walk(script);
    }

    public class CaretWalkTests3 : CaretWalkTests
    {
        public static IEnumerable<object[]> Scripts3() => Shard(3);

        [Theory]
        [MemberData(nameof(Scripts3))]
        public void CaretWalk(string script) => Walk(script);
    }
}

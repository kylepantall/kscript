using System.Text.RegularExpressions;

using KScript.Language.Analysis;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    /// <summary>A built-in name in a document that has a docs page: what a Cmd-click on it shows.</summary>
    /// <param name="Name">What to look the docs up by: <c>@now</c>, <c>list->count</c>, <c>echo</c>, <c>Shape</c>, <c>string</c>.</param>
    /// <param name="Span">The name as written.</param>
    public sealed record DocsTarget(string Name, TextSpan Span);

    public sealed partial class LanguageService
    {
        // What the last hover's "Open docs" link was for. Hovers run on one thread at a time per server, but the
        // field is per thread so a test running hovers in parallel can't see another's.
        [ThreadStatic] private static string docsSearch;

        /// <summary>
        /// The built-in name at <paramref name="offset"/> that has docs, or null: a command, method, statement,
        /// element, built-in type or built-in error type. A name the project declares itself is not one, so a
        /// Cmd-click on it still goes to its source. It is the name a hover there links to the docs for.
        /// </summary>
        public DocsTarget GetDocsTarget(DocumentAnalysis analysis, int offset)
        {
            docsSearch = null;
            HoverResult hover = GetHover(analysis, offset);
            string search = docsSearch;
            docsSearch = null;
            return hover != null && !string.IsNullOrEmpty(search) ? new DocsTarget(search, hover.Span) : null;
        }

        private static readonly Regex Word = new Regex(@"(?:->|@)?[A-Za-z_][A-Za-z0-9_]*", RegexOptions.Compiled);

        /// <summary>
        /// Every built-in name in the document that has docs, once per place, for the links a Cmd-click follows.
        /// Only words that could be a built-in are looked at: what a script declares itself never is.
        /// </summary>
        public IReadOnlyList<DocsTarget> GetDocsTargets(DocumentAnalysis analysis)
        {
            HashSet<string> names = BuiltInNames();
            string text = analysis.Source.Text;
            var found = new List<DocsTarget>();
            var seen = new HashSet<TextSpan>();
            foreach (Match m in Word.Matches(text))
            {
                string word = m.Value.StartsWith("->", StringComparison.Ordinal) ? m.Value.Substring(2) : m.Value.TrimStart('@');
                if (!names.Contains(word)) continue;
                // Part of a longer name ($echo, .echo, my.echo) is never the built-in.
                if (m.Index > 0 && text[m.Index - 1] is '$' or '.' && !m.Value.StartsWith("->", StringComparison.Ordinal)) continue;
                int at = m.Index + m.Length - word.Length;
                if (GetDocsTarget(analysis, at + 1) is DocsTarget target && seen.Add(target.Span)) found.Add(target);
            }
            return found;
        }

        private HashSet<string> builtInNames;

        /// <summary>Every name a built-in can have: commands, methods, elements and statements, types and error types.</summary>
        private HashSet<string> BuiltInNames()
        {
            if (builtInNames != null) return builtInNames;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in Catalog.Commands) names.Add(c.Name);
            foreach (var m in Catalog.Methods) names.Add(m.Name);
            foreach (var e in Catalog.Elements) names.Add(e.Name);
            foreach (var statement in KScript.Syntax.Grammar.Lexicon.Statements) names.Add(statement.Word);
            foreach (string word in KScript.Syntax.Grammar.Lexicon.HeaderWords.Keys) names.Add(word);
            foreach (string t in KScript.Runtime.Values.DeclarableTypes) names.Add(t);
            foreach (var t in KScript.Metadata.NativeTypes.All) names.Add(t.Name);
            foreach (var e in KScript.Runtime.ErrorTypes.BuiltIn.Values) names.Add(e.Name);
            return builtInNames = names;
        }
    }
}

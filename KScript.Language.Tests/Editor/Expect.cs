using KScript.Language.Features;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Tests.Editor
{
    /// <summary>The checks a scenario can make, each written as what a person expects to see.</summary>
    public static class Expect
    {
        private static List<string> Labels(EditorContext c) =>
            c.Service.GetCompletions(c.Analysis, c.RequireCaret())
                .OrderBy(i => i.SortText ?? i.Label, StringComparer.Ordinal)
                .Select(i => i.Label)
                .ToList();

        private static string Show(IEnumerable<string> labels)
        {
            List<string> list = labels.ToList();
            return list.Count == 0 ? "nothing" : $"{list.Count}: " + string.Join(", ", list.Take(25)) + (list.Count > 25 ? ", ..." : string.Empty);
        }

        /// <summary>Completion offers exactly these, in any order.</summary>
        public static EditorCheck CompletesOnly(params string[] labels) => c =>
        {
            List<string> got = Labels(c);
            return got.ToHashSet().SetEquals(labels) ? null : $"expected only [{string.Join(", ", labels)}], got {Show(got)}";
        };

        /// <summary>Completion offers each of these.</summary>
        public static EditorCheck Completes(params string[] labels) => c =>
        {
            List<string> got = Labels(c);
            string[] missing = labels.Where(l => !got.Contains(l)).ToArray();
            return missing.Length == 0 ? null : $"missing [{string.Join(", ", missing)}] from {Show(got)}";
        };

        /// <summary>The first suggestions (as sorted) are these, in any order.</summary>
        public static EditorCheck CompletesFirst(params string[] labels) => c =>
        {
            List<string> got = Labels(c);
            List<string> first = got.Take(labels.Length).ToList();
            return first.ToHashSet().SetEquals(labels) ? null : $"expected [{string.Join(", ", labels)}] first, got {Show(got)}";
        };

        /// <summary>Completion offers none of these.</summary>
        public static EditorCheck CompletesNone(params string[] labels) => c =>
        {
            List<string> got = Labels(c);
            string[] present = labels.Where(got.Contains).ToArray();
            return present.Length == 0 ? null : $"should not offer [{string.Join(", ", present)}]";
        };

        /// <summary>
        /// Completion offers each of these when the editor asks after typing <paramref name="trigger"/> (the character just
        /// before the caret), as it does for <c>,</c> and the space after it.
        /// </summary>
        public static EditorCheck CompletesAfterTyping(string trigger, params string[] labels) => c =>
        {
            List<string> got = c.Service.GetCompletions(c.Analysis, c.RequireCaret(), trigger).Select(i => i.Label).ToList();
            string[] missing = labels.Where(l => !got.Contains(l)).ToArray();
            return missing.Length == 0 ? null : $"after typing '{trigger}': missing [{string.Join(", ", missing)}] from {Show(got)}";
        };

        /// <summary>
        /// What VS Code shows after typing <paramref name="trigger"/> (null when asked with Ctrl+Space): it filters the
        /// server's items with the text from each item's range start to the caret, leading spaces skipped, against
        /// its filter text. A quote at the range start that the filter text lacks hides the item.
        /// </summary>
        internal static List<string> ShownInEditor(EditorContext c, string trigger)
        {
            int caret = c.RequireCaret();
            return ShownInEditor(c.Text, caret, c.Service.GetCompletions(c.Analysis, caret, trigger));
        }

        /// <summary>The labels VS Code shows from <paramref name="items"/> with the caret at <paramref name="caret"/> in <paramref name="text"/>.</summary>
        internal static List<string> ShownInEditor(string text, int caret, IEnumerable<CompletionItem> items) =>
            items.Where(i =>
            {
                int start = i.ReplaceSpan.Start;
                if (start > caret) return false;
                string typed = text.Substring(start, caret - start).TrimStart(' ', '\t');
                return Fuzzy(typed, i.FilterText ?? i.Label);
            }).OrderBy(i => i.SortText ?? i.Label, StringComparer.Ordinal).Select(i => i.Label).ToList();

        /// <summary>VS Code's match: the typed letters in order, the first one at the start of the word or of a part of it.</summary>
        private static bool Fuzzy(string typed, string word)
        {
            if (typed.Length == 0) return true;
            string p = typed.ToLowerInvariant(), w = word.ToLowerInvariant();
            for (int s = 0; s < w.Length; s++)
            {
                if (w[s] != p[0] || s > 0 && char.IsLetterOrDigit(word[s - 1]) && !(char.IsUpper(word[s]) && char.IsLower(word[s - 1]))) continue;
                int j = 1;
                for (int k = s + 1; k < w.Length && j < p.Length; k++) if (w[k] == p[j]) j++;
                if (j == p.Length) return true;
            }
            return false;
        }

        /// <summary>VS Code shows each of these after typing <paramref name="trigger"/> (see <see cref="ShownInEditor"/>).</summary>
        public static EditorCheck ShowsAfterTyping(string trigger, params string[] labels) => c =>
        {
            List<string> got = ShownInEditor(c, trigger);
            string[] missing = labels.Where(l => !got.Contains(l)).ToArray();
            return missing.Length == 0 ? null : $"after typing '{trigger}', VS Code shows {Show(got)}: missing [{string.Join(", ", missing)}]";
        };

        /// <summary>VS Code shows exactly these after typing <paramref name="trigger"/>, in any order.</summary>
        public static EditorCheck ShowsOnly(string trigger, params string[] labels) => c =>
        {
            List<string> got = ShownInEditor(c, trigger);
            return got.ToHashSet().SetEquals(labels) ? null : $"after typing '{trigger}', expected VS Code to show only [{string.Join(", ", labels)}], got {Show(got)}";
        };

        /// <summary>
        /// VS Code opens no suggestions after typing <paramref name="trigger"/>, so Enter writes a new line rather than
        /// picking one (see <see cref="ShownInEditor"/>).
        /// </summary>
        public static EditorCheck ShowsNothingAfterTyping(string trigger) => c =>
        {
            List<string> got = ShownInEditor(c, trigger);
            return got.Count == 0 ? null : $"after typing '{trigger}', VS Code shows {Show(got)}: Enter would pick the first instead of a new line";
        };

        /// <summary>VS Code lists these first (as sorted), in this order, after typing <paramref name="trigger"/>.</summary>
        public static EditorCheck ShowsFirst(string trigger, params string[] labels) => c =>
        {
            List<string> got = ShownInEditor(c, trigger);
            return got.Take(labels.Length).SequenceEqual(labels) ? null : $"expected [{string.Join(", ", labels)}] first, got {Show(got)}";
        };

        /// <summary>
        /// VS Code shows the item labelled <paramref name="label"/> after typing <paramref name="trigger"/>, and Enter on
        /// it writes exactly <paramref name="snippet"/> (a snippet: $1 is where the caret lands).
        /// </summary>
        public static EditorCheck EnterWrites(string trigger, string label, string snippet) => c =>
        {
            if (!ShownInEditor(c, trigger).Contains(label)) return $"after typing '{trigger}', VS Code doesn't show '{label}'";
            CompletionItem item = c.Service.GetCompletions(c.Analysis, c.RequireCaret(), trigger).First(i => i.Label == label);
            string written = item.InsertText ?? item.Label;
            return written == snippet ? null : $"Enter on '{label}' writes '{written}', expected '{snippet}'";
        };

        /// <summary>After Enter on <paramref name="label"/>, the editor opens suggestions again for the value (columns, a table).</summary>
        public static EditorCheck EnterSuggestsAgain(string label) => c =>
            c.Service.GetCompletions(c.Analysis, c.RequireCaret()).FirstOrDefault(i => i.Label == label) is { SuggestAgain: true } ? null
                : $"Enter on '{label}' should open suggestions for its value";

        /// <summary>Picking the item labelled <paramref name="label"/> also makes an edit with this text, such as the import it needs.</summary>
        public static EditorCheck PickAdds(string label, string text) => c =>
        {
            CompletionItem item = c.Service.GetCompletions(c.Analysis, c.RequireCaret()).FirstOrDefault(i => i.Label == label);
            if (item == null) return $"'{label}' isn't offered";
            return item.AdditionalEdits?.Any(e => e.NewText.Contains(text, StringComparison.Ordinal)) == true ? null
                : $"picking '{label}' should add '{text}', it adds {(item.AdditionalEdits == null ? "nothing" : string.Join(" | ", item.AdditionalEdits.Select(e => e.NewText.Trim())))}";
        };

        /// <summary>Picking the item labelled <paramref name="label"/> inserts only itself: no import or other edit.</summary>
        public static EditorCheck PickAddsNothing(string label) => c =>
        {
            CompletionItem item = c.Service.GetCompletions(c.Analysis, c.RequireCaret()).FirstOrDefault(i => i.Label == label);
            if (item == null) return $"'{label}' isn't offered";
            return item.AdditionalEdits is not { Count: > 0 } ? null : $"picking '{label}' should add nothing, it adds {string.Join(" | ", item.AdditionalEdits.Select(e => e.NewText.Trim()))}";
        };

        /// <summary>The item labelled <paramref name="label"/> is preselected, so Enter picks it.</summary>
        public static EditorCheck Preselects(string label) => c =>
        {
            List<CompletionItem> items = c.Service.GetCompletions(c.Analysis, c.RequireCaret());
            CompletionItem chosen = items.FirstOrDefault(i => i.Preselect);
            return chosen?.Label == label ? null : $"expected '{label}' preselected, got {chosen?.Label ?? "none"}";
        };

        /// <summary>Completion offers at most this many items: the position knows what goes there.</summary>
        public static EditorCheck CompletesAtMost(int count) => c =>
        {
            List<string> got = Labels(c);
            return got.Count <= count ? null : $"expected at most {count} suggestions, got {Show(got)}";
        };

        /// <summary>A diagnostic with this code (and severity, and text in its message) is reported on the caret's line, or anywhere when there is no caret.</summary>
        public static EditorCheck Reports(string code, DiagnosticSeverity? severity = null, string message = null) => c =>
        {
            bool Matches(Diagnostic d) => d.Code == code && (severity == null || d.Severity == severity)
                && (message == null || d.Message.Contains(message, StringComparison.Ordinal))
                && (c.Offset < 0 || c.LineOf(d.Span.Start) == c.LineOf(c.Offset));
            return c.Analysis.Diagnostics.Any(Matches) ? null
                : $"expected {severity?.ToString() ?? "a"} {code}{(message != null ? $" saying '{message}'" : string.Empty)}{(c.Offset >= 0 ? $" on line {c.LineOf(c.Offset)}" : string.Empty)}, got {c.DescribeDiagnostics()}";
        };

        /// <summary>An error (any code) is reported on the caret's line.</summary>
        public static EditorCheck ReportsError(string message = null) => c =>
        {
            int line = c.LineOf(c.RequireCaret());
            return c.Analysis.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error && c.LineOf(d.Span.Start) == line
                && (message == null || d.Message.Contains(message, StringComparison.Ordinal)))
                ? null : $"expected an error{(message != null ? $" saying '{message}'" : string.Empty)} on line {line}, got {c.DescribeDiagnostics()}";
        };

        /// <summary>No diagnostics at all.</summary>
        public static EditorCheck ReportsNothing() => c =>
            c.Analysis.Diagnostics.Count == 0 ? null : $"expected no diagnostics, got {c.DescribeDiagnostics()}";

        /// <summary>No errors (warnings such as an unused import are fine).</summary>
        public static EditorCheck ReportsNoErrors() => c =>
            c.Analysis.Diagnostics.All(d => d.Severity != DiagnosticSeverity.Error) ? null : $"expected no errors, got {c.DescribeDiagnostics()}";

        /// <summary>Exactly this many diagnostics: one mistake gets one report, not a cascade.</summary>
        public static EditorCheck ReportsCount(int count) => c =>
            c.Analysis.Diagnostics.Count == count ? null : $"expected {count} diagnostics, got {c.DescribeDiagnostics()}";

        /// <summary>No diagnostic with this code.</summary>
        public static EditorCheck DoesNotReport(string code) => c =>
            c.Analysis.Diagnostics.Any(d => d.Code == code) ? $"should not report {code}, got {c.DescribeDiagnostics()}" : null;

        /// <summary>
        /// Hover at the caret shows <paramref name="text"/> and ends with the "Open docs" link that opens the docs on
        /// <paramref name="search"/>, as it does in VS Code (which gives the server its docs command).
        /// </summary>
        public static EditorCheck HoverLinksDocs(string text, string search) => c =>
        {
            c.Service.DocsCommand = "kscript.openDocs";
            HoverResult hover = c.Service.GetHover(c.Analysis, c.RequireCaret());
            string link = "[Open docs](command:kscript.openDocs?" + Uri.EscapeDataString("[\"" + search + "\"]") + ")";
            return hover != null && hover.Markdown.Contains(text, StringComparison.Ordinal) && hover.Markdown.TrimEnd().EndsWith(link, StringComparison.Ordinal) ? null
                : $"expected the hover to show '{text}' and end with {link}, got {(hover == null ? "nothing" : "'" + hover.Markdown.Replace("\n", " ") + "'")}";
        };

        /// <summary>Hover at the caret shows this text.</summary>
        public static EditorCheck Hovers(string text) => c =>
        {
            HoverResult hover = c.Service.GetHover(c.Analysis, c.RequireCaret());
            return hover != null && hover.Markdown.Contains(text, StringComparison.Ordinal) ? null
                : $"expected the hover to show '{text}', got {(hover == null ? "nothing" : "'" + hover.Markdown.Replace("\n", " ") + "'")}";
        };

        /// <summary>Hover at the caret shows none of this text.</summary>
        public static EditorCheck HoverOmits(string text) => c =>
        {
            HoverResult hover = c.Service.GetHover(c.Analysis, c.RequireCaret());
            return hover != null && hover.Markdown.Contains(text, StringComparison.Ordinal) ? $"the hover shouldn't show '{text}': '{hover.Markdown.Replace("\n", " ")}'" : null;
        };

        /// <summary>Go to definition lands in this file (relative to the project) on this line (from 1).</summary>
        public static EditorCheck Defines(string file, int line) => c =>
        {
            List<SourceLocation> found = c.Service.GetDefinition(c.Analysis, c.RequireCaret());
            string Describe(SourceLocation l) => $"{c.Relative(l.Path ?? c.Path)}:{(l.HasLinePositions ? l.Start.Line + 1 : LineIn(c, l))}";
            return found.Any(l => Describe(l) == $"{file}:{line}") ? null
                : $"expected the definition at {file}:{line}, got {(found.Count == 0 ? "nothing" : string.Join(", ", found.Select(Describe)))}";
        };

        private static int LineIn(EditorContext c, SourceLocation l)
        {
            string text = l.Path == null || string.Equals(Path.GetFullPath(l.Path), c.Path, StringComparison.Ordinal) ? c.Text : c.Files.ReadText(l.Path) ?? string.Empty;
            return new SourceText(text).GetPosition(Math.Min(l.Span.Start, text.Length)).Line + 1;
        }

        /// <summary>Go to definition (Cmd+click) at the caret finds nothing: the text there is not a link.</summary>
        public static EditorCheck DefinesNothing() => c =>
        {
            List<SourceLocation> found = c.Service.GetDefinition(c.Analysis, c.RequireCaret());
            return found.Count == 0 ? null : $"expected no definition, got {found.Count}";
        };

        /// <summary>Rename at the caret to <paramref name="newName"/> leaves this whole line in the file.</summary>
        public static EditorCheck RenameRewrites(string newName, string line) => c =>
        {
            RenameResult rename = c.Service.Rename(c.Analysis, c.RequireCaret(), newName);
            if (rename.Error != null) return $"rename refused: {rename.Error}";
            string text = c.Text;
            foreach (TextChange change in rename.Changes.OrderByDescending(ch => ch.Span.Start))
                text = text.Substring(0, change.Span.Start) + change.NewText + text.Substring(change.Span.End);
            return text.Split('\n').Contains(line) ? null : $"expected the line '{line}' after the rename, got:\n{text}";
        };

        /// <summary>Find references at the caret, the declaration included, finds at least this many places in the project, as the editor's search does.</summary>
        public static EditorCheck FindsReferences(int atLeast) => c =>
        {
            int found = c.Service.GetProjectReferences(c.Analysis, c.RequireCaret(), includeDeclaration: true).Count;
            return found >= atLeast ? null : $"expected at least {atLeast} references, got {found}";
        };

        /// <summary>Rename at the caret works and changes at least this many places, in this file and others.</summary>
        public static EditorCheck Renames(int atLeast) => c =>
        {
            RenameResult rename = c.Service.Rename(c.Analysis, c.RequireCaret(), "renamed");
            if (rename.Error != null) return $"rename refused: {rename.Error}";
            int count = rename.Changes.Count + rename.OtherFiles.Count;
            return count >= atLeast ? null : $"expected at least {atLeast} edits, got {count}";
        };

        /// <summary>Signature help at the caret shows this text.</summary>
        public static EditorCheck SignatureShows(string text) => c =>
        {
            SignatureHelpResult help = c.Service.GetSignatureHelp(c.Analysis, c.RequireCaret());
            string labels = help == null ? null : string.Join(" || ", help.Signatures.Select(s => s.Label));
            return labels != null && labels.Contains(text, StringComparison.Ordinal) ? null : $"expected signature help showing '{text}', got {labels ?? "nothing"}";
        };

        /// <summary>
        /// Signature help at the caret is open and highlights the parameter named <paramref name="parameter"/>, or none
        /// when it is null.
        /// </summary>
        public static EditorCheck SignatureHighlights(string parameter) => c =>
        {
            SignatureHelpResult help = c.Service.GetSignatureHelp(c.Analysis, c.RequireCaret());
            if (help == null || help.Signatures.Count == 0) return "signature help closed";
            SignatureInfo sig = help.Signatures[help.ActiveSignature];
            string active = help.ActiveParameter >= 0 && help.ActiveParameter < sig.Parameters.Count ? sig.Parameters[help.ActiveParameter].Label : null;
            string name = active == null ? null : new string(active.TakeWhile(ch => char.IsLetterOrDigit(ch) || ch == '_').ToArray());
            return name == parameter ? null : $"expected {(parameter == null ? "no parameter" : parameter)} highlighted, got {active ?? "none"}";
        };

        /// <summary>A quick fix or refactor with this title is offered at the caret.</summary>
        public static EditorCheck Offers(string title) => c =>
        {
            int at = c.RequireCaret();
            List<string> titles = Actions(c, new TextSpan(at, 0));
            return titles.Contains(title) ? null : $"expected the action '{title}', got {Show(titles)}";
        };

        /// <summary>The quick fix with this title, offered at the caret, turns the caret's line into <paramref name="line"/>.</summary>
        public static EditorCheck FixWrites(string title, string line) => c =>
        {
            int at = c.RequireCaret();
            QuickFix fix = c.Service.GetQuickFixes(c.Analysis, new TextSpan(at, 0)).Select(f => f.Fix).FirstOrDefault(f => f.Title == title);
            if (fix == null) return $"expected the quick fix '{title}', got {Show(Actions(c, new TextSpan(at, 0)))}";
            string text = c.Text;
            foreach (TextChange change in fix.Changes.OrderByDescending(ch => ch.Span.Start))
                text = text.Substring(0, change.Span.Start) + change.NewText + text.Substring(change.Span.End);
            int start = c.Text.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
            int end = text.IndexOf('\n', start);
            string written = end < 0 ? text.Substring(start) : text.Substring(start, end - start);
            return written == line ? null : $"'{title}' should write '{line}', it writes '{written}'";
        };

        /// <summary>What the light bulb lists for a range, as the language server builds it: quick fixes, then refactors.</summary>
        private static List<string> Actions(EditorContext c, TextSpan span) =>
            c.Service.GetQuickFixes(c.Analysis, span).Select(f => f.Fix.Title)
                .Concat(c.Service.GetCodeActions(c.Analysis, span).Select(f => f.Title)).ToList();

        /// <summary>No quick fix with text containing this is offered on any diagnostic.</summary>
        public static EditorCheck NeverOffers(string text) => c =>
        {
            List<string> titles = c.Analysis.Diagnostics.SelectMany(d => Actions(c, d.Span)).ToList();
            string bad = titles.FirstOrDefault(t => t.Contains(text, StringComparison.Ordinal));
            return bad == null ? null : $"shouldn't offer '{bad}'";
        };

        /// <summary>The first piece of this text on the caret's line (or anywhere) is coloured as this token type.</summary>
        public static EditorCheck Colours(string text, SemanticTokenType type) => c =>
        {
            int from = c.Offset >= 0 ? c.Text.LastIndexOf('\n', Math.Max(0, c.Offset - 1)) + 1 : 0;
            int at = c.Text.IndexOf(text, from, StringComparison.Ordinal);
            if (at < 0) return $"'{text}' isn't in the document";
            List<SemanticToken> tokens = c.Service.GetSemanticTokens(c.Analysis).Where(t => t.Span.Start <= at && at < t.Span.End).ToList();
            return tokens.Count == 1 && tokens[0].Type == type ? null
                : $"expected '{text}' coloured {type}, got {(tokens.Count == 0 ? "no token" : string.Join(", ", tokens.Select(t => t.Type)))}";
        };

        /// <summary>No two semantic tokens overlap (the protocol doesn't allow it, and editors drop them).</summary>
        public static EditorCheck TokensDoNotOverlap() => c =>
        {
            List<SemanticToken> tokens = c.Service.GetSemanticTokens(c.Analysis).OrderBy(t => t.Span.Start).ToList();
            for (int i = 1; i < tokens.Count; i++)
            {
                if (tokens[i].Span.Start < tokens[i - 1].Span.End)
                    return $"tokens overlap on line {c.LineOf(tokens[i].Span.Start)}: '{c.Text.Substring(tokens[i - 1].Span.Start, tokens[i - 1].Span.Length)}' and '{c.Text.Substring(tokens[i].Span.Start, tokens[i].Span.Length)}'";
            }
            return null;
        };

        /// <summary>An inlay hint with exactly this label is shown on the caret's line.</summary>
        public static EditorCheck Hints(string label) => c =>
        {
            int line = c.LineOf(c.RequireCaret());
            List<string> got = c.Service.GetInlayHints(c.Analysis).Where(h => c.LineOf(h.Offset) == line).Select(h => h.Label).ToList();
            return got.Contains(label) ? null : $"expected the hint '{label}' on line {line}, got {Show(got)}";
        };

        /// <summary>No inlay hint on the caret's line.</summary>
        public static EditorCheck HintsNothing() => c =>
        {
            int line = c.LineOf(c.RequireCaret());
            List<string> got = c.Service.GetInlayHints(c.Analysis).Where(h => c.LineOf(h.Offset) == line).Select(h => h.Label).ToList();
            return got.Count == 0 ? null : $"expected no hints on line {line}, got {Show(got)}";
        };

        /// <summary>Every check passes.</summary>
        public static EditorCheck All(params EditorCheck[] checks) => c =>
        {
            foreach (EditorCheck check in checks)
            {
                string failure = check(c);
                if (failure != null) return failure;
            }
            return null;
        };
    }
}

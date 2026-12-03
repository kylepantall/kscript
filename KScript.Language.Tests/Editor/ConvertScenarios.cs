using KScript.Syntax;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// <c>->convert(from:, to:)</c> as VS Code shows it: the retired one-method-per-format spellings (<c>->json()</c>,
    /// <c>->to_csv()</c>, ...) reported with a fix that writes the <c>->convert()</c>, at every caret position and in
    /// every spacing; the format words offered after <c>from:</c> and <c>to:</c>; and <c>as:</c> types.
    /// </summary>
    public static class ConvertScenarios
    {
        private const string File = "lib/scratch.kscript";
        private const string Data = "type Price {\n  fruit: string\n  price: int\n}\n\n$reply = '[{\"fruit\": \"apple\", \"price\": 3}]'\n$basket = [{ fruit: 'apple', price: 3 }]\n";

        /// <summary>The ways the space inside a call's brackets is written.</summary>
        private static readonly (string Name, string Open, string Close)[] Spacings =
        {
            ("tight", "(", ")"),
            ("spaced", "( ", " )"),
            ("wide", "(   ", "   )"),
            ("tab", "(\t", "\t)"),
        };

        /// <summary>The ways the space after a named argument's colon is written.</summary>
        private static readonly (string Name, string Colon)[] Colons =
        {
            ("tight", ":"),
            ("spaced", ": "),
            ("wide", ":   "),
            ("tab", ":\t"),
        };

        private static EditorScenario Script(string id, string body, EditorCheck check) => new EditorScenario(id, File, null, Data + body + "\necho [$reply, $basket]\n", check);

        /// <summary>Each caret position in <paramref name="text"/> marked with |, as a separate case.</summary>
        private static IEnumerable<(int Index, string Text)> Carets(string text)
        {
            string[] parts = text.Split('|');
            for (int i = 1; i < parts.Length; i++)
                yield return (i, string.Concat(parts.Take(i)) + "‸" + string.Concat(parts.Skip(i)));
        }

        /// <summary>The fix, applied: the document's text after its one change.</summary>
        private static EditorCheck FixWrites(string title, string expected) => c =>
        {
            QuickFix fix = c.Analysis.Diagnostics.SelectMany(d => d.Fixes ?? Array.Empty<QuickFix>()).FirstOrDefault(f => f.Title == title);
            if (fix == null) return $"no '{title}' fix";
            TextChange change = fix.Changes.Single();
            string text = c.Text.Substring(0, change.Span.Start) + change.NewText + c.Text.Substring(change.Span.End);
            return text.Contains(expected, StringComparison.Ordinal) ? null : $"the fix wrote: {text}";
        };

        public static IEnumerable<EditorScenario> All()
        {
            // Each retired spelling: what's written, its name, its arguments (or none), and what the fix writes.
            var retired = new (string Receiver, string Name, string Args, string Title, string Fixed)[]
            {
                ("$reply", "json", "", "Change to ->convert(from: json)", "$reply->convert(from: json)"),
                ("$reply", "json", "as: Price[]", "Change to ->convert(from: json, ...)", "$reply->convert(from: json, as: Price[]"),
                ("$reply", "yaml", "", "Change to ->convert(from: yaml)", "$reply->convert(from: yaml)"),
                ("$reply", "csv", "not header", "Change to ->convert(from: csv, ...)", "$reply->convert(from: csv, not header"),
                ("$basket", "to_json", "", "Change to ->convert(to: json)", "$basket->convert(to: json)"),
                ("$basket", "to_yaml", "", "Change to ->convert(to: yaml)", "$basket->convert(to: yaml)"),
                ("$basket", "to_csv", "headers: ['fruit']", "Change to ->convert(to: csv, ...)", "$basket->convert(to: csv, headers: ['fruit']"),
            };
            foreach ((string receiver, string name, string args, string title, string written) in retired)
            {
                foreach ((string spacing, string open, string close) in Spacings)
                {
                    string call = args.Length == 0 ? open.TrimEnd(' ', '\t') + close.TrimStart(' ', '\t') : open + args + close;
                    string half = name.Substring(0, name.Length / 2);
                    foreach ((int at, string text) in Carets($"echo {receiver}->|{half}|{name.Substring(half.Length)}|{call}"))
                        yield return Script($"convert-retired-{name}-{(args.Length == 0 ? "bare" : "args")}-{spacing}-{at}", text, Expect.All(
                            Expect.Reports("KS5003", DiagnosticSeverity.Error, $"->{name}() is no longer part of KScript. Use ->convert("),
                            Expect.ReportsCount(1),
                            Expect.Offers(title),
                            FixWrites(title, written)));
                }
            }

            foreach ((string spacing, string colon) in Colons)
            {
                yield return Script($"convert-from-words-{spacing}", $"echo $reply->convert(from{colon}‸)",
                    Expect.All(Expect.Completes("json", "yaml", "csv", "markdown", "latex"), Expect.CompletesNone("html")));
                yield return Script($"convert-to-words-{spacing}", $"echo $basket->convert(to{colon}‸)",
                    Expect.Completes("json", "yaml", "csv", "html", "markdown", "latex"));
                yield return Script($"convert-from-shortcut-words-{spacing}", $"echo $reply->from(type{colon}‸)",
                    Expect.All(Expect.Completes("json", "yaml", "csv"), Expect.CompletesNone("html")));
                yield return Script($"convert-to-shortcut-words-{spacing}", $"echo $basket->to(type{colon}‸)",
                    Expect.Completes("json", "csv", "html"));
                yield return Script($"convert-as-type-{spacing}", $"echo $reply->convert(from{colon}json, as{colon}‸)",
                    Expect.Completes("Price"));
                yield return Script($"convert-as-list-clean-{spacing}", $"$rows = $reply->convert(from{colon}json, as{colon}Price[])\necho $rows[0].pri‸ce",
                    Expect.ReportsNoErrors());
                yield return Script($"convert-unknown-format-{spacing}", $"echo $reply->convert(from{colon}jso‸n_x)",
                    Expect.ReportsError());
            }

            yield return Script("convert-methods-after-arrow", "echo $reply->‸", Expect.ShowsAfterTyping(">", "convert", "from", "to"));
            yield return Script("convert-methods-filtered", "echo $reply->conv‸", Expect.ShowsFirst("v", "convert"));
            yield return Script("convert-no-old-spellings-offered", "echo $basket->‸", Expect.CompletesNone("to_json", "to_yaml", "to_csv", "json", "yaml", "csv"));
            yield return Script("convert-hover", "echo $reply->conv‸ert(from: json)", Expect.Hovers("Changes the value's format"));
            yield return Script("convert-hover-example", "echo $reply->conv‸ert(from: json)", Expect.Hovers("// 'apple': the json text is read into a list of maps"));
            yield return Script("convert-list-type-not-a-value", "echo $reply->json(as: Price‸[])",
                Expect.All(Expect.ReportsCount(1), Expect.NeverOffers("Quote as")));
        }
    }
}

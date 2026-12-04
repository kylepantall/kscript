using KScript.Syntax;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// A call's argument slots as VS Code shows them: after a comma, only what that slot can take (the names and flags
    /// left, and values only where a value fits); one entry a flag, with its not form only after <c>not </c>; nothing
    /// already written offered again; and signature help open from <c>(</c> to <c>)</c>, highlighting the parameter the
    /// slot fills. Each case runs in every spacing, with the caret at every place in the words it sits in.
    /// </summary>
    public static class ArgumentSlotScenarios
    {
        private const string File = "lib/scratch.kscript";
        private const string Garden = "$garden = ```text\n  #.#\n  ..#\n  ```\n$plot = $garden->grid()\n";

        /// <summary>
        /// The ways the gap after a comma is written, and the character VS Code asks after (null when only
        /// Ctrl+Space opens the list, as after a tab or a new line).
        /// </summary>
        private static readonly (string Name, string Gap, string Trigger)[] Gaps =
        {
            ("tight", "", ","),
            ("spaced", " ", " "),
            ("wide", "   ", " "),
            ("tab", "\t", null),
            ("newline", "\n      ", null),
        };

        /// <summary>The ways the space before a comma is written.</summary>
        private static readonly (string Name, string Before)[] BeforeComma = { ("none", ""), ("spaced", " "), ("tab", "\t") };

        /// <summary>The ways the gap after not is written: never none, which would be one word.</summary>
        private static readonly (string Name, string Gap)[] AfterNot = { ("spaced", " "), ("wide", "   "), ("tab", "\t") };

        /// <summary>What ->shapes() has left once square and rotated are written: the names with values, and the flags (the mask goes first, so it is not named here).</summary>
        private static readonly string[] LeftAfterSquareRotated = { "of:", "size:", "radius:", "distance:", "blank:", "rectangle", "line", "circle", "repeated" };

        /// <summary>What is never offered where only names and flags fit: the script's values, and other spellings of a flag.</summary>
        private static readonly string[] NeverInANamedSlot = { "$plot", "$garden", "$env", "@env", "@decrypt", "true", "false", "rotated:", "not rotated", "rotated", "square" };

        private static EditorScenario Script(string id, string body, EditorCheck check) => new EditorScenario(id, File, null, Garden + body + "\n", check);

        /// <summary>Each caret position in <paramref name="text"/> marked with |, as a separate case.</summary>
        private static IEnumerable<(int Index, string Text)> Carets(string text)
        {
            string[] parts = text.Split('|');
            for (int i = 1; i < parts.Length; i++)
                yield return (i, string.Concat(parts.Take(i)) + "‸" + string.Concat(parts.Skip(i)));
        }

        /// <summary>VS Code shows none of these after typing <paramref name="trigger"/>.</summary>
        private static EditorCheck Hides(string trigger, params string[] labels) => c =>
        {
            string[] shown = labels.Where(Expect.ShownInEditor(c, trigger).Contains).ToArray();
            return shown.Length == 0 ? null : $"after typing '{trigger}', VS Code shows [{string.Join(", ", shown)}]";
        };

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string gap, string after, string trigger) in Gaps)
            {
                foreach ((string space, string before) in BeforeComma)
                {
                    string id = $"{gap}-{space}";

                    // After a flag, only the names and flags left: no variables, no functions, no true/false, and
                    // nothing already written. The helper shows the square's form, where blank: is all that's left.
                    yield return Script($"slot-after-flags-{id}", $"echo $plot->shapes(square{before}, rotated{before},{after}‸, of: '#')", Expect.All(
                        Expect.ShowsOnly(trigger, LeftAfterSquareRotated.Except(new[] { "of:" }).ToArray()),
                        Expect.SignatureHighlights("blank")));

                    // As in a chain one call a line, inside a function, with the closing bracket still to come. The
                    // helper shows the square's form, where of: and blank: are left, so it highlights neither.
                    yield return Script($"slot-in-chain-{id}",
                        $"fn tree_count(input: string) {{\n  return $input\n    ->grid()\n    ->shapes(square{before}, rotated{before},{after}‸\n    ->count()\n}}\necho @tree_count('#')",
                        Expect.All(Expect.ShowsOnly(trigger, LeftAfterSquareRotated), Hides(trigger, NeverInANamedSlot), Expect.SignatureHighlights(null)));

                    // A name given earlier isn't offered again, and its neighbours still are. The helper shows the
                    // square's form, where rotated and blank: are left, so it highlights neither.
                    yield return Script($"slot-after-name-{id}", $"echo $plot->shapes(square{before}, of: '#'{before},{after}‸)", Expect.All(
                        Expect.ShowsOnly(trigger, "size:", "radius:", "distance:", "blank:", "rectangle", "line", "circle", "rotated", "repeated"),
                        Expect.SignatureHighlights(null)));

                    // Every argument written: nothing to offer, and the helper is still there.
                    yield return Script($"slot-all-given-{id}",
                        $"echo $plot->shapes(square, rectangle, line, circle, rotated, repeated, mask: 1, of: '#', size: 3, radius: 4, distance: steps, blank: '?'{before},{after}‸)",
                        Expect.All(Expect.ShowsNothingAfterTyping(trigger), Expect.SignatureHighlights(null)));

                    // Where a value fits (an optional number in its place), values are offered, the name first.
                    yield return Script($"slot-value-fits-{id}", $"echo @round(1.5{before},{after}‸)", Expect.All(
                        Expect.ShowsFirst(trigger, "digits:"), Expect.ShowsAfterTyping(trigger, "$plot"), Expect.SignatureHighlights("digits")));

                    // A required parameter's place keeps its values first.
                    yield return Script($"slot-required-{id}", $"echo @char_of('a'{before},{after}‸)", Expect.SignatureShows("@char_of("));
                }

                // A named argument's value: only after name:, the values its type takes.
                yield return Script($"slot-named-value-{gap}", $"echo $plot->shapes(square, of: '#', distance:{after}‸)", Expect.All(
                    Expect.ShowsOnly(trigger == "," ? ":" : trigger, "straight", "steps", "moves"), Expect.SignatureHighlights("distance")));
                yield return Script($"slot-named-number-{gap}", $"echo $plot->shapes(circle, of: '#', radius:{after}‸)", Expect.All(
                    Hides(trigger == "," ? ":" : trigger, "rotated", "size:", "not rotated"), Expect.SignatureHighlights("radius")));
            }

            // One entry a flag: rotated, never rotated: beside it, and not rotated only once not is typed. The caret
            // can sit anywhere in the word; the helper highlights the flag's own parameter.
            foreach ((int at, string text) in Carets("echo $plot->shapes(square, of: '#', |r|ot|ated|)"))
            {
                yield return Script($"flag-one-entry-{at}", text, Expect.All(Expect.CompletesNone("rotated:", "not rotated"), Expect.SignatureShows("->shapes(")));
            }
            yield return Script("flag-typed-shows-itself", "echo $plot->shapes(square, of: '#', rotated‸)", Expect.All(
                Expect.ShowsOnly("d", "rotated"), Expect.SignatureHighlights("rotated")));
            yield return Script("flag-half-typed", "echo $plot->shapes(square, of: '#', rot‸)", Expect.All(
                Expect.ShowsOnly("t", "rotated"), Expect.SignatureShows("->shapes(")));
            yield return Script("flag-caret-inside", "echo $plot->shapes(square, of: '#', rot‸ated)", Expect.SignatureHighlights("rotated"));
            yield return Script("flag-not-caret-inside", "echo $plot->shapes(square, of: '#', not rot‸ated)", Expect.SignatureHighlights("rotated"));
            foreach ((string gap, string after) in AfterNot)
            {
                // not ‸: the flags left, each as its bare word, and nothing else.
                yield return Script($"flag-after-not-{gap}", $"echo $plot->shapes(square, of: '#', not{after}‸)", Expect.All(
                    Expect.ShowsOnly(" ", "rectangle", "line", "circle", "rotated", "repeated"), Hides(" ", "$plot", "of:", "radius:", "not rotated")));
                yield return Script($"flag-after-not-typed-{gap}", $"echo $plot->shapes(square, of: '#', not{after}rot‸)", Expect.ShowsOnly("t", "rotated"));
            }
            // A not form fills its flag too, so it isn't offered again.
            yield return Script("flag-not-given", "echo $plot->shapes(square, not rotated, ‸, of: '#')", Expect.All(
                Expect.ShowsOnly(" ", "size:", "radius:", "distance:", "blank:", "rectangle", "line", "circle", "repeated"), Expect.SignatureHighlights("blank")));

            // An empty slot is one problem, at its comma, with the fix that removes it; it gives no argument twice.
            yield return Script("slot-empty-middle-problems", "echo $plot->shapes(square, rotated, ‸, of: '#')", Expect.All(
                Expect.Reports("KS2001", DiagnosticSeverity.Error, "Nothing comes before this comma. Remove it: each comma follows an item."), Expect.ReportsCount(1)));
            yield return Script("slot-empty-last-problems", "echo $plot->shapes(square, rotated, of: '#', ‸)", Expect.All(
                Expect.Reports("KS2001", DiagnosticSeverity.Error), Expect.ReportsCount(1), Expect.Offers("Remove the comma")));

            // The helper is open at every caret from ( to ), highlighting each argument while the caret is in it.
            foreach ((int at, string text) in Carets("echo $plot->shapes(|sq|uare|,| |rot|ated|,| |radius|:| |2|,| |of|:| |'#'|)"))
            {
                yield return Script($"helper-open-{at}", text, Expect.SignatureShows("->shapes("));
            }
            yield return Script("helper-flag", "echo $plot->shapes(squ‸are, of: '#')", Expect.SignatureHighlights("square"));
            yield return Script("helper-named", "echo $plot->shapes(circle, of: '#', radius: 2‸)", Expect.SignatureHighlights("radius"));
            // The first argument is the mask, so it's what an empty call highlights.
            yield return Script("helper-empty", "echo $plot->shapes(‸)", Expect.SignatureHighlights("mask"));
            yield return Script("helper-last-left", "echo $plot->shapes(square, rectangle, line, circle, repeated, mask: 1, of: '#', size: 3, radius: 4, distance: steps, blank: '?', ‸)",
                Expect.All(Expect.ShowsOnly(" ", "rotated"), Expect.SignatureHighlights("rotated")));
            yield return Script("helper-positional", "echo @round(1.5, 2‸)", Expect.SignatureHighlights("digits"));
        }
    }
}

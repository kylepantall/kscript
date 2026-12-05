using KScript.Language.Features;
using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// <c>throw</c> where a value goes (<c>_ =&gt; throw Validation "..."</c>, <c>$user ?? throw NotFound "..."</c>) and match
    /// arms that hold a block of statements (<c>_ =&gt; { throw ...; return null }</c>). In every spacing of the arrow and
    /// of the words after throw, the editor must report nothing for a correct arm, colour, hover and suggest inside it,
    /// and report mistakes where they are, as VS Code shows them.
    /// </summary>
    public static class ThrowValueScenarios
    {
        private const string File = "lib/microwave.kscript";

        /// <summary>The ways a match arm's arrow is spaced: a name, then the text.</summary>
        public static readonly (string Name, string Arrow)[] Arrows =
        {
            ("tight", "=>"),
            ("spaced", " => "),
            ("space-before", " =>"),
            ("space-after", "=> "),
            ("wide", "    =>    "),
            ("tab", "\t=>\t"),
        };

        /// <summary>The ways the words after throw are spaced: a name, then what goes between throw, the type and the message.</summary>
        public static readonly (string Name, string Gap)[] Gaps =
        {
            ("one", " "),
            ("many", "    "),
            ("tab", "\t"),
        };

        /// <summary>A function whose match ends with <paramref name="arm"/>, as a microwave's buttons might, and a call that handles what it throws.</summary>
        private static string Press(string arm) =>
            "fn press(display: int, button: string): int {\n  return match $button {\n    '[oct]' => $display * 8\n    " + arm + "\n  }\n}\n$shown = @press(4, '[oct]') catch => 0\necho $shown\n";

        private static EditorScenario Script(string id, string text, EditorCheck check) => new EditorScenario(id, File, null, text, check);

        public static IEnumerable<EditorScenario> All()
        {
            foreach ((string spacing, string arrow) in Arrows)
            {
                string id = "throw-value-" + spacing;
                string message = "\"Implement press for { $display } and { $button }\"";
                yield return Script($"{id}-clean", Press($"_{arrow}throw Validation {message}‸"), ReportsNothing());
                yield return Script($"{id}-clean-message-only", Press($"_{arrow}throw \"No such button‸\""), ReportsNothing());
                yield return Script($"{id}-clean-made-error", Press($"_{arrow}throw NotFound(message: 'No such button')‸"), ReportsNothing());
                yield return Script($"{id}-keyword-colour", Press($"_{arrow}thr‸ow Validation {message}"), Colours("throw", SemanticTokenType.Keyword));
                yield return Script($"{id}-type-colour", Press($"_{arrow}throw Valid‸ation {message}"), Colours("Validation", SemanticTokenType.Type));
                yield return Script($"{id}-hover-in-message", Press($"_{arrow}throw Validation \"Implement press for {{ $disp‸lay }}\""), Hovers("$display: int"));
                yield return Script($"{id}-types-after-throw", Press($"_{arrow}throw ‸"), ShowsAfterTyping(" ", "Validation", "NotFound"));
                yield return Script($"{id}-variables-in-message", Press($"_{arrow}throw Validation \"{{ $‸ }}\""), ShowsAfterTyping("$", "display", "button"));
                yield return Script($"{id}-unknown-type", Press($"_{arrow}throw Validaton‸ {message}"), Reports("KS5011", DiagnosticSeverity.Warning, "Did you mean Validation?"));
                yield return Script($"{id}-unknown-variable", Press($"_{arrow}throw Validation \"{{ $nope‸ }}\""), Reports("KS4001", DiagnosticSeverity.Error));
                yield return Script($"{id}-single-quotes", Press($"_{arrow}throw Validation 'No such button'‸"), ReportsError("Write the message in double quotes"));
                yield return Script($"{id}-colours-dont-overlap", Press($"_{arrow}throw Validation {message}‸"), TokensDoNotOverlap());

                // _ => { statements }: the second screenshot.
                string block = $"_{arrow}{{\n      throw Validation {message}\n      return null\n    }}";
                yield return Script($"{id}-block-clean", Press(block.Replace("return null", "return null‸")), ReportsNothing());
                yield return Script($"{id}-block-no-squiggle-on-type", Press(block.Replace("Validation", "Valid‸ation")), ReportsNothing());
                yield return Script($"{id}-block-unknown-type", Press(block.Replace("Validation", "Validaton‸")), Reports("KS5011", DiagnosticSeverity.Warning, "Did you mean Validation?"));
                yield return Script($"{id}-block-hover", Press(block.Replace("$display", "$disp‸lay")), Hovers("$display: int"));
                yield return Script($"{id}-block-statement-keywords", Press($"_{arrow}{{\n      ret‸\n    }}"), ShowsAfterTyping(null, "return"));
                yield return Script($"{id}-block-error-in-statement", Press($"_{arrow}{{\n      return $nope‸\n    }}"), Reports("KS4001", DiagnosticSeverity.Error));
                yield return Script($"{id}-block-one-line", Press($"_{arrow}{{ throw Validation {message} }}‸"), ReportsNothing());
                yield return Script($"{id}-block-empty", Press($"_{arrow}{{\n    }}‸"), ReportsNothing());
                yield return Script($"{id}-map-still-map", "$person = match 1 {\n  1" + arrow + "{ name: 'Ada' }\n  _" + arrow + "{ name: 'Grace' }\n}\necho $person.na‸me\n", ReportsNothing());
                yield return Script($"{id}-block-colours-dont-overlap", Press(block.Replace("return null", "return null‸")), TokensDoNotOverlap());
            }

            foreach ((string spacing, string gap) in Gaps)
            {
                string id = "throw-value-gap-" + spacing;
                yield return Script($"{id}-clean", Press($"_ => throw{gap}Validation{gap}\"Unknown {{ $button }}\"‸"), ReportsNothing());
                yield return Script($"{id}-type-colour", Press($"_ => throw{gap}Valid‸ation{gap}\"Unknown {{ $button }}\""), Colours("Validation", SemanticTokenType.Type));
                yield return Script($"{id}-nullish", "fn find(name: string?): string {\n  return $name ??" + gap + "throw" + gap + "NotFound" + gap + "\"No name\"‸\n}\n$found = @find('Ada') catch => 'nobody'\necho $found\n", ReportsNothing());
                yield return Script($"{id}-conditional", "fn size(count: int): string {\n  return $count > 0 ?" + gap + "'some' :" + gap + "throw" + gap + "Validation \"Below one\"‸\n}\n$size = @size(2) catch => 'none'\necho $size\n", ReportsNothing());
            }

            // Where else a throw value goes, and what it can't be.
            yield return Script("throw-value-rethrow", "fn load() {\n  return 1\n}\n$value = @load() catch => throw‸\necho $value\n", ReportsNothing());
            yield return Script("throw-value-caught-error", "fn load() {\n  return 1\n}\n$value = @load() catch as e => throw $e‸\necho $value\n", ReportsNothing());
            yield return Script("throw-value-escapes", "fn find(id: int): string {\n  return match $id {\n    1 => 'one'\n    _ => throw NotFound \"No { $id }\"\n  }\n}\necho @fi‸nd(1)\n", Reports("KS5016", DiagnosticSeverity.Warning, "NotFound"));
            yield return Script("throw-value-handled", "fn find(id: int): string {\n  return match $id {\n    1 => 'one'\n    _ => throw NotFound \"No { $id }\"\n  }\n}\n$name = @find(1) catch NotFound => 'nobody'‸\necho $name\n", ReportsNothing());
            yield return Script("throw-value-keyword-offered", "$value = null\n$name = $value ?? thr‸\necho $name\n", ShowsAfterTyping(null, "throw"));
            yield return Script("throw-value-as-key", "$options = { throw: true }‸\necho $options.throw\n", ReportsNothing());
        }
    }
}

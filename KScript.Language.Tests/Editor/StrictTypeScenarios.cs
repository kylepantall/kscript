using KScript.Language.Features;
using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// Strict types: <c>strict</c> at the top of a file. Where it may go, the type checks it turns into errors, every
    /// kind of value whose type it asks to be proven (KS5019) and the ones it proves on its own, typed lambda
    /// parameters (<c>fn(n: int) =&gt; ...</c>), and how the editor offers, colours and explains the word.
    /// </summary>
    public static class StrictTypeScenarios
    {
        private const string File = "lib/scratch.kscript";

        private const string Types = "type Repo {\n  name: string\n  license?: string\n}\n\n"
            + "fn find(name: string): Repo? {\n  return $name == 'kscript' ? Repo(name: $name) : null\n}\n\n";

        /// <summary>A strict file: <c>strict</c>, then the types, then the body.</summary>
        private static EditorScenario Strict(string id, string body, EditorCheck check) =>
            new EditorScenario(id, File, null, "strict\n\n" + Types + (body.Contains('‸') ? body : body + "‸\n"), check);

        /// <summary>The same body in a file that isn't strict.</summary>
        private static EditorScenario Loose(string id, string body, EditorCheck check) =>
            new EditorScenario(id, File, null, Types + (body.Contains('‸') ? body : body + "‸\n"), check);

        private static EditorScenario Raw(string id, string text, EditorCheck check) => new EditorScenario(id, File, null, text, check);

        private static EditorCheck Unproven(string message) => Reports("KS5019", DiagnosticSeverity.Error, message);

        private static EditorCheck StrictError(string code) => c =>
        {
            Diagnostic found = c.Analysis.Diagnostics.FirstOrDefault(d => d.Code == code && c.LineOf(d.Span.Start) == c.LineOf(c.RequireCaret()));
            if (found == null) return $"expected {code} on line {c.LineOf(c.Offset)}, got {c.DescribeDiagnostics()}";
            return found.Severity == DiagnosticSeverity.Error && found.Strict ? null : $"expected {code} to be a strict error, got {found.Severity} (strict: {found.Strict})";
        };

        private static EditorCheck IsStrict(bool strict) => c =>
            c.Analysis.IsStrict == strict ? null : $"expected the file {(strict ? "to be" : "not to be")} strict";

        public static IEnumerable<EditorScenario> All()
        {
            // Where strict goes.
            yield return Raw("strict-first-line", "strict\n$n = 1\necho $n‸\n", Expect.All(IsStrict(true), ReportsNoErrors()));
            yield return Raw("strict-after-import", "import KScript.Math\nstrict\n$n = 1\necho $n‸\n", Expect.All(IsStrict(true), DoesNotReport("KS3007")));
            yield return Raw("strict-after-comment", "// Prices for the shop.\nstrict\n$n = 1\necho $n‸\n", Expect.All(IsStrict(true), ReportsNoErrors()));
            yield return Raw("strict-after-statement", "$n = 1\nstrict‸\necho $n\n", Reports("KS3007", DiagnosticSeverity.Error, "strict goes at the top of the file"));
            yield return Raw("strict-in-block", "if true {\n  strict‸\n}\n", Reports("KS3007", DiagnosticSeverity.Error, "strict goes at the top of the file"));
            yield return Raw("strict-absent", "$n = 1\necho $n‸\n", IsStrict(false));
            yield return new EditorScenario("strict-xml", "lib/scratch.ks.xml", null, "<kscript>\n  <strict />\n  <let name=\"n\" value=\"[]\" />‸\n  <echo value=\"$n\" />\n</kscript>\n",
                Expect.All(IsStrict(true), Unproven("items of $n")));
            yield return new EditorScenario("strict-xml-misplaced", "lib/scratch.ks.xml", null,
                "<kscript>\n  <let name=\"n\" value=\"1\" />\n  <strict />‸\n</kscript>\n", Reports("KS3007", DiagnosticSeverity.Error, "<strict /> goes at the top of <kscript>"));

            // The type checks a strict file turns into errors.
            yield return Strict("strict-mismatch-is-error", "$name = 'Joan'\necho $name - 1‸\n", StrictError("KS5005"));
            yield return Loose("loose-mismatch-is-warning", "$name = 'Joan'\necho $name - 1‸\n", Reports("KS5005", DiagnosticSeverity.Warning));
            yield return Strict("strict-unknown-field-is-error", "$repo = Repo(name: 'a')\necho $repo.nmae‸\n", StrictError("KS5010"));
            yield return Strict("strict-unknown-method-is-error", "$n = 3\necho $n->frobnicate()‸\n", StrictError("KS5003"));
            yield return Strict("strict-maybe-null-is-error", "$repo = @find('x')\necho $repo.name‸\n", StrictError("KS5018"));
            yield return Loose("loose-maybe-null-is-warning", "$repo = @find('x')\necho $repo.name‸\n", Reports("KS5018", DiagnosticSeverity.Warning));
            yield return Strict("strict-typed-item-is-error", "$scores: int[] = [1, 'high']‸\necho $scores\n", StrictError("KS5012"));
            yield return Strict("strict-untyped-parameter-is-error", "fn shout(text) => $text->upper()‸\necho @shout('a')\n", StrictError("KS6007"));
            yield return Strict("strict-wrong-argument-is-error", "fn shout(text: string) => $text->upper()\necho @shout(1)‸\n", StrictError("KS5005"));

            // Values whose type a strict file asks to be written.
            yield return Strict("strict-empty-list", "$names = []‸\n$names = $names->push('a')\necho $names\n", Unproven("write the item type, such as $names: string[] = []"));
            yield return Strict("strict-mixed-list", "$things = [1, 'two']‸\necho $things\n", Unproven("items of $things"));
            yield return Strict("strict-starts-null", "$found = null‸\necho $found\n", Unproven("$found starts as null"));
            yield return Strict("strict-several-types", "$n = 1‸\n$n = 'one'\necho $n\n", Unproven("$n is given values of different types"));
            yield return Strict("strict-unknown-source", "$data = '{\"a\": 1}'->convert(from: json)\n$a = $data.a‸\necho $a\n", Unproven("can't tell what $a holds"));
            yield return Strict("strict-untyped-field", "type Point {\n  x: int\n  label‸\n}\necho Point(x: 1, label: 'a')\n", Unproven("Give Point's label field a type"));
            yield return Strict("strict-unknown-result", "fn first‸(items: list) {\n  return $items[0]\n}\necho @first([1])\n", Unproven("can't tell what first gives back"));
            yield return Strict("strict-untyped-lambda", "$double = fn(n) => $n * 2‸\necho $double(2)\n", Unproven("can't tell what n is here"));
            yield return Strict("strict-null-default", "fn greet(who = null) => 'hi'‸\necho @greet()\n", Unproven("Give who a type"));

            // Values a strict file proves on its own.
            yield return Strict("strict-literals", "$n = 1\n$s = 'a'\n$ok = true\n$list = [1, 2]\n$map = { name: 'Joan' }\necho \"{ $n }{ $s }{ $ok }{ $list }{ $map }\"\n", DoesNotReport("KS5019"));
            yield return Strict("strict-typed-empty-list", "$names: string[] = []\n$names = $names->push('a')\necho $names\n", DoesNotReport("KS5019"));
            yield return Strict("strict-typed-null", "$found: Repo? = null\necho $found\n", DoesNotReport("KS5019"));
            yield return Strict("strict-any-written", "$data: any = '{\"a\": 1}'->convert(from: json)\necho $data\n", DoesNotReport("KS5019"));
            yield return Strict("strict-typed-from-unknown", "$data: any = '{\"a\": 1}'->convert(from: json)\n$a: int = $data.a\necho $a\n", DoesNotReport("KS5019"));
            yield return Strict("strict-function", "fn area(w: number, h: number) => $w * $h\necho @area(2, 3)\n", ReportsNoErrors());
            yield return Strict("strict-declared-result", "fn first(items: int[]): int {\n  return $items[0]\n}\necho @first([1])\n", ReportsNoErrors());
            yield return Strict("strict-no-result", "fn hello(name: string) {\n  echo \"hi { $name }\"\n}\n@hello('a')\n", ReportsNoErrors());
            yield return Strict("strict-default-parameter", "fn greet(who = 'world') => \"hi { $who }\"\necho @greet()\n", ReportsNoErrors());
            yield return Strict("strict-record", "$repo = Repo(name: 'a')\necho $repo.name\n", ReportsNoErrors());
            yield return Strict("strict-loop", "$total = 0\nfor n in [1, 2, 3] {\n  $total += $n\n}\nfor i in 0..3 {\n  $total += $i\n}\necho $total\n", ReportsNoErrors());
            yield return Strict("strict-list-lambda", "echo [1, 2]->map(fn(x) => $x * 2)\n", ReportsNoErrors());
            yield return Strict("strict-typed-lambda", "$double = fn(n: number) => $n * 2\necho $double(2)\n", ReportsNoErrors());
            yield return Strict("strict-checked-null", "$repo = @find('x')\nif $repo == null => exit\necho $repo.name\n", ReportsNoErrors());

            // Typed lambda parameters, in any file.
            yield return Loose("lambda-typed-completes", "$shout = fn(s: string) => $s->‸", Completes("upper", "trim"));
            yield return Loose("lambda-typed-number-completes", "$half = fn(n: number) => $n->‸", Expect.All(Completes("round"), CompletesNone("upper")));
            yield return Loose("lambda-typed-hover", "$shout = fn(s: string) => $‸s->upper()\necho $shout('a')\n", Hovers("string"));
            yield return Loose("lambda-typed-mismatch", "$shout = fn(n: number) => $n->upper()‸\necho $shout(1)\n", Reports("KS5005", message: "declared as a number"));
            yield return Loose("lambda-type-typo", "$shout = fn(s: strnig) => $s‸\necho $shout('a')\n", ReportsError());

            // The word itself.
            yield return Raw("strict-completes", "‸\n$n = 1\n", Completes("strict"));
            yield return Raw("strict-hover", "str‸ict\n$n = 1\necho $n\n", Hovers("strict types"));
        }
    }
}

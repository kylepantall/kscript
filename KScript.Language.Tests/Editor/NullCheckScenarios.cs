using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// Values that may be null (KS5018): a function declared <c>: Repo?</c>, a parameter or variable typed <c>Repo?</c>,
    /// a field declared <c>license?</c>. Reading a field of one, or calling a method on it, is a warning unless something
    /// checks it first; every check the editor understands has a case here, as has each source of null.
    /// </summary>
    public static class NullCheckScenarios
    {
        private const string File = "lib/scratch.kscript";

        private const string Types = "type Repo {\n  name: string\n  license?: string\n  tags?: string[]\n  stars: int = 0\n}\n\n"
            + "fn find(name: string): Repo? {\n  return $name == 'kscript' ? Repo(name: $name) : null\n}\n\n";

        private static EditorScenario Script(string id, string body, EditorCheck check) => new EditorScenario(id, File, null, Types + (body.Contains('‸') ? body : body + "‸\n"), check);

        private static EditorCheck Warns(string message) => Reports("KS5018", DiagnosticSeverity.Warning, message);

        public static IEnumerable<EditorScenario> All()
        {
            // Where null comes from.
            yield return Script("null-function-result", "$repo = @find('x')\necho $repo.name‸\n", Warns("$repo may be null (@find() returns Repo?)"));
            yield return Script("null-function-result-direct", "echo @find('x').name‸\n", Warns("@find('x') may be null (@find() returns Repo?), and .name on null stops the script. Keep it in a variable"));
            yield return Script("null-method-call", "$repo = @find('x')\necho $repo->keys()‸\n", Warns("->keys() on null"));
            yield return Script("null-parameter", "fn show(repo: Repo?) {\n  return $repo.name‸\n}\necho @show(null)\n", Warns("$repo is declared Repo?"));
            yield return Script("null-optional-field", "$repo = Repo(name: 'a')\n$other = $repo\necho $other.license->upper()‸\n", Warns("Repo.license is string?"));

            // What is never null.
            yield return Script("null-plain-function", "fn make(): Repo {\n  return Repo(name: 'a')\n}\necho @make().name\n", DoesNotReport("KS5018"));
            yield return Script("null-field-with-default", "$repo = Repo(name: 'a')\necho $repo.stars->to_string()\n", DoesNotReport("KS5018"));
            yield return Script("null-optional-list", "$repo = Repo(name: 'a')\necho $repo.tags->count()\n", DoesNotReport("KS5018"));
            yield return Script("null-field-given", "$repo = Repo(name: 'a', license: 'MIT')\necho $repo.license->upper()\n", DoesNotReport("KS5018"));
            yield return Script("null-reassigned", "$repo = @find('x')\n$repo = Repo(name: 'b')\necho $repo.name\n", DoesNotReport("KS5018"));
            yield return Script("null-takes-null", "$repo = @find('x')\necho $repo->or('none')\n", DoesNotReport("KS5018"));

            // The checks.
            yield return Script("null-if-not-null", "$repo = @find('x')\nif $repo != null {\n  echo $repo.name\n}\n", DoesNotReport("KS5018"));
            yield return Script("null-if-truthy", "$repo = @find('x')\nif $repo {\n  echo $repo.name\n}\n", DoesNotReport("KS5018"));
            yield return Script("null-if-is", "$repo = @find('x')\nif $repo is Repo {\n  echo $repo.name\n}\n", DoesNotReport("KS5018"));
            yield return Script("null-early-return", "fn name(): string {\n  $repo = @find('x')\n  if $repo == null => return ''\n  return $repo.name\n}\necho @name()\n", DoesNotReport("KS5018"));
            yield return Script("null-early-exit-block", "$repo = @find('x')\nif not $repo {\n  exit\n}\necho $repo.name\n", DoesNotReport("KS5018"));
            yield return Script("null-else", "$repo = @find('x')\nif $repo == null {\n  echo 'none'\n} else {\n  echo $repo.name\n}\n", DoesNotReport("KS5018"));
            yield return Script("null-while", "$repo = @find('x')\nwhile $repo != null {\n  echo $repo.name\n  $repo = null\n}\n", DoesNotReport("KS5018"));
            yield return Script("null-and", "$repo = @find('x')\necho $repo and $repo.name == 'a'\n", DoesNotReport("KS5018"));
            yield return Script("null-or", "$repo = @find('x')\necho $repo == null or $repo.name == ''\n", DoesNotReport("KS5018"));
            yield return Script("null-conditional", "$repo = @find('x')\necho $repo ? $repo.name : 'none'\n", DoesNotReport("KS5018"));
            yield return Script("null-safe-dot", "$repo = @find('x')\necho $repo?.name ?? 'none'\n", DoesNotReport("KS5018"));
            yield return Script("null-field-checked", "$repo = Repo(name: 'a')\n$other = $repo\nif $other.license != null {\n  echo $other.license->upper()\n}\n", DoesNotReport("KS5018"));

            // A check that doesn't cover the use.
            yield return Script("null-if-without-exit", "$repo = @find('x')\nif $repo == null {\n  echo 'none'\n}\necho $repo.name‸\n", Warns("$repo may be null"));
            yield return Script("null-wrong-branch", "$repo = @find('x')\nif $repo == null {\n  echo $repo.name‸\n}\n", Warns("$repo may be null"));
            yield return Script("null-check-outside-function", "$repo = @find('x')\nif $repo != null {\n  fn later(r: Repo?) => $r.name‸\n  echo @later($repo)\n}\n", Warns("$r may be null"));
        }
    }
}

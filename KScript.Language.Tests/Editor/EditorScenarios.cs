using KScript.Language.Features;
using KScript.Syntax;

using static KScript.Language.Tests.Editor.Expect;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// What the editor must do while someone works in the fixture project (Fixtures/project), from the editor audit
    /// of 30 November 2026. Each scenario edits one file (‸ is the caret) and checks what completion, diagnostics,
    /// hover, navigation, colours or quick fixes then give. Pending ones still fail and name the change that fixes them;
    /// <see cref="EditorScenarioTests"/> fails when one starts passing, so its Until can be removed.
    /// </summary>
    public static class EditorScenarios
    {
        private const string Post = "models/post.kscript";
        private const string Comment = "models/comment.kscript";
        private const string Lib = "lib/posts.kscript";
        private const string Controller = "controllers/posts.kscript";
        private const string Routes = "routes/web.kscript";
        private const string Card = "_components/post-card.kscript";
        private const string View = "views/posts.html";
        private const string Tests = "tests/posts.test.kscript";
        private const string Migration = "database/migrations/2026_11_30_090000_create_posts.kscript";
        private const string Config = "config.kscript";
        private const string Tag = "types/tag.kscript";


        private static readonly string[] StatusValues = { "draft", "published", "archived" };
        private static readonly string[] QuotedStatusValues = { "'draft'", "'published'", "'archived'" };

        private static EditorScenario S(string id, string file, string find, string replace, EditorCheck check) =>
            new EditorScenario(id, file, find, replace, check);

        /// <summary>A script of its own in the project (a scratch file next to lib/), with the fixture's types imported.</summary>
        private static EditorScenario Script(string id, string body, EditorCheck check) =>
            new EditorScenario(id, "lib/scratch.kscript", null,
                "import KScript.Data\nimport \"../models/post.kscript\"\nimport \"../types/status.kscript\"\nimport \"../types/tag.kscript\"\n\n" + body + "\n", check);

        /// <summary>The fixture migration with these steps after its CreateTables.</summary>
        private static EditorScenario Migration2(string id, string steps, EditorCheck check) =>
            S(id, Migration, "    Index(columns: [post_id])\n  }\n", "    Index(columns: [post_id])\n  }\n  " + steps + "\n", check);

        /// <summary>The fixture migration with its status column taking its words from the Status enum, imported as st.</summary>
        private static EditorScenario EnumColumn(string id, string values, string defaultValue, EditorCheck check) =>
            new EditorScenario(id, Migration, null,
                File.ReadAllText(System.IO.Path.Combine(EditorContext.Root, Migration)).Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Replace("import KScript.Data\n", "import KScript.Data\nimport \"../../types/status.kscript\" as st\n", StringComparison.Ordinal)
                    .Replace("values: [draft, published, archived],\n      default: 'draft'", $"values: {values},\n      default: {defaultValue}", StringComparison.Ordinal),
                check);

        /// <summary>A script of its own in the project that imports nothing: names from other files have to be imported.</summary>
        private static EditorScenario Bare(string id, string body, EditorCheck check) =>
            new EditorScenario(id, "lib/scratch.kscript", null, body + "\n", check);

        /// <summary>The fixture migration with its status column's values: written as given, and nothing imported.</summary>
        private static EditorScenario EnumColumnBare(string id, string values, EditorCheck check) =>
            new EditorScenario(id, Migration, null,
                File.ReadAllText(System.IO.Path.Combine(EditorContext.Root, Migration)).Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Replace("values: [draft, published, archived]", "values: " + values, StringComparison.Ordinal),
                check);

        private const string ImportStatus = "import \"../types/status.kscript\"";
        private const string ImportStatusAs = "import \"../types/status.kscript\" as st\n\n";

        /// <summary>
        /// .name: a member of whatever the place expects. An enum's value in a typed slot, the record's own field or
        /// method inside its methods, each item's field in a function slot, and an error anywhere else.
        /// </summary>
        private static IEnumerable<EditorScenario> DotMembers() => new[]
        {
            // Errors and quick fixes.
            Script("dot-argument-is-clean", DotMark + "echo @mark(s: .published‸)", ReportsNoErrors()),
            Script("dot-argument-typo", DotMark + "echo @mark(s: .publshed‸)", Expect.All(ReportsError("Status has no 'publshed'"), Offers("Change to published"))),
            Script("dot-argument-hover", DotMark + "echo @mark(s: .publi‸shed)", Hovers("Status.published")),
            Script("dot-default-is-clean", "type Note {\n  status: Status = .draft‸\n}", ReportsNoErrors()),
            Script("dot-default-typo", "type Note {\n  status: Status = .drat‸\n}", Expect.All(ReportsError("Status has no 'drat'"), Offers("Change to draft"))),
            Script("dot-list-default-typo", "type Note {\n  seen: Status[] = [.draft, .archivd‸]\n}", ReportsError("Status has no 'archivd'")),
            Script("dot-compare-typo", "$s = Status.draft\necho $s == .publishd‸", ReportsError("Status has no 'publishd'")),
            Script("dot-match-arm-typo", "$s = Status.draft\n$x = match $s {\n  .draft => 1\n  .archivd‸ => 2\n  _ => 3\n}\necho $x", ReportsError("Status has no 'archivd'")),
            Script("dot-return-typo", "fn first(): Status => .drfat‸\necho @first()", ReportsError("Status has no 'drfat'")),
            Script("dot-needs-a-type", "$s = .draft‸\necho $s", Expect.All(ReportsError(".draft needs a type here"), Offers("Change to Status.draft"))),
            Script("dot-text-slot-needs-a-type", "fn shout(x: string) => $x\necho @shout(x: .draft‸)", ReportsError(".draft needs a type here")),
            Script("dot-built-in-words-bare", "$x = @known_folder(.downloads‸)\necho $x", Expect.All(ReportsError("without the dot"), Offers("Change to downloads"))),
            Script("dot-own-members-clean", DotNote + "  fn label() => .text->upper()‸\n  fn urgent() => .status == .published\n  fn add() {\n    .count += 1\n    .status = .archived\n  }\n  fn twice() {\n    .add()\n    .add()\n    return .count\n  }\n}", ReportsNoErrors()),
            Script("dot-own-field-missing", DotNote + "  fn label() => .titel‸\n}", ReportsError("Note has no field 'titel'")),
            Script("dot-own-assign-typo", DotNote + "  fn reset() {\n    .status = .drat‸\n  }\n}", ReportsError("Status has no 'drat'")),
            Script("dot-slot-first-in-a-method", DotMark + DotNote + "  fn marked() => @mark(s: .draft‸)\n}", Expect.All(ReportsNoErrors(), Hovers("Status.draft"))),
            Script("dot-record-when-the-slot-lacks-it", DotNote + "  fn current(): Status => .status‸\n}", ReportsNoErrors()),
            Script("dot-neither-slot-nor-record", DotMark + DotNote + "  fn marked() => @mark(s: .nope‸)\n}", ReportsError("Status has no 'nope'")),
            Script("dot-item-function-is-clean", "$people = [{ name: 'a', age: 3 }]\necho $people->sort(by: .age)->map(.name‸)", ReportsNoErrors()),

            // Suggestions after a leading dot.
            Script("dot-argument-offers-values", DotMark + "echo @mark(s: ‸)", ShowsAfterTyping(".", StatusValues)),
            Script("dot-argument-offers-only-values", DotMark + "echo @mark(s: .‸)", CompletesOnly(StatusValues)),
            Script("dot-argument-partial", DotMark + "echo @mark(s: .pu‸)", ShowsFirst(null, "published")),
            Script("dot-default-offers-values", "type Note {\n  status: Status = .‸\n}", CompletesOnly(StatusValues)),
            Script("dot-list-default-offers-values", "type Note {\n  seen: Status[] = [.draft, .‸]\n}", CompletesOnly(StatusValues)),
            Script("dot-compare-offers-values", "$s = Status.draft\necho $s == .‸", CompletesOnly(StatusValues)),
            Script("dot-match-arm-offers-values", "$s = Status.draft\n$x = match $s {\n  .‸\n}\necho $x", CompletesOnly(StatusValues)),
            Script("dot-return-offers-values", "fn first(): Status => .‸\necho @first()", CompletesOnly(StatusValues)),
            Script("dot-own-members-offered", DotNote + "  fn label() => .‸\n}", Expect.All(Completes("text", "status", "count", "label"), CompletesNone("draft"))),
            Script("dot-own-field-in-statement", DotNote + "  fn add() {\n    .‸\n  }\n}", Completes("text", "status", "count", "add")),
            Script("dot-slot-wins-when-offering", DotMark + DotNote + "  fn marked() => @mark(s: .‸)\n}", CompletesOnly(StatusValues)),
            Script("dot-item-fields-offered", "$people = [{ name: 'a', age: 3 }]\necho $people->map(.‸)", Completes("name", "age")),

            // Inside its methods a record's fields are .name: the older spellings are errors with a fix.
            Script("own-field-dollar-retired", DotNote + "  fn label() => $text‸\n}", Expect.All(ReportsError("Write .text for the record's own field"), Offers("Change to .text"))),
            Script("own-field-assign-retired", DotNote + "  fn reset() {\n    cou‸nt = 0\n  }\n}", Expect.All(ReportsError("Write .count = ..."), Offers("Change to .count"))),
            Script("own-field-this-retired", DotNote + "  fn reset() {\n    this.count‸ = 0\n  }\n}", Expect.All(ReportsError("Write .count for the record's own field"), Offers("Change to .count"))),
            Script("own-field-in-text-retired", DotNote + "  fn shout() => \"{$text‸}!\"\n}", Offers("Change to .text")),
            Script("own-field-whole-record-kept", DotNote + "  fn me() => $this‸\n}", ReportsNoErrors()),
            Script("own-field-binding-kept", "import KScript.UI\n\ntype Panel extends Component {\n  open: bool\n\n  fn render(window) {\n    Button(toggle: $open‸) \"Toggle\"\n  }\n}", DoesNotReport("KS6012")),
            Script("own-field-outside-methods-kept", "type Span2 {\n  start: int\n  end: int\n  validate: $end > $start‸, 'ends after it starts'\n}", DoesNotReport("KS6012")),
            // In a for loop .name reads the item: the innermost that has it, then the record. The slot is still tried first.
            Script("dot-loop-item-is-clean", DotRows + "for row in $rows {\n  echo .id‸\n}", Expect.All(ReportsNoErrors(), DoesNotReport("KS6003"))),
            Script("dot-loop-item-typo", DotRows + "for row in $rows {\n  echo .nmae‸\n}", ReportsError("Row has no field 'nmae'")),
            Script("dot-loop-item-chain-typo", DotRows + "for row in $rows {\n  echo .nmae‸->upper()\n}", ReportsError("Row has no field 'nmae'")),
            Script("dot-loop-item-offered", DotRows + "for row in $rows {\n  echo .‸\n}", Expect.All(Completes("id", "name", "tags"), CompletesNone("draft"))),
            Script("dot-loop-item-after-typing", DotRows + "for row in $rows {\n  echo .‸\n}", ShowsAfterTyping(".", "id", "name", "tags")),
            Script("dot-loop-item-partial", DotRows + "for row in $rows {\n  echo .na‸\n}", ShowsFirst(null, "name")),
            Script("dot-loop-item-set", DotRows + "for row in $rows {\n  .name = 'b'‸\n}", ReportsNoErrors()),
            Script("dot-loop-item-set-typo", DotRows + "for row in $rows {\n  .nmae‸ = 'b'\n}", ReportsError("Row has no field 'nmae'")),
            Script("dot-loop-item-in-a-map", DotRows + "fn keep(m: map) => $m\nfor row in $rows {\n  echo @keep({ id: .id‸, name: .name })\n}", ReportsNoErrors()),
            Script("dot-nested-loop-outer-item", DotRows + "for row in $rows {\n  for tag in .tags {\n    echo \"{.label} {.id‸}\"\n  }\n}", ReportsNoErrors()),
            Script("dot-nested-loop-offers-inner-first", DotRows + "for row in $rows {\n  for tag in .tags {\n    echo .‸\n  }\n}", Expect.All(ShowsFirst(null, "label"), Completes("label", "id", "name"))),
            Script("dot-nested-loop-typo", DotRows + "for row in $rows {\n  for tag in .tags {\n    echo .lable‸\n  }\n}", ReportsError("Tag has no field 'lable'")),
            Script("dot-loop-slot-first", DotMark + DotRows + "for row in $rows {\n  echo @mark(s: .draft‸)\n}", Expect.All(ReportsNoErrors(), Hovers("Status.draft"))),
            Script("dot-loop-slot-offers-values", DotMark + DotRows + "for row in $rows {\n  echo @mark(s: .‸)\n}", CompletesOnly(StatusValues)),
            Script("dot-loop-item-function-slot", DotRows + "for row in $rows {\n  echo .tags->map(.label‸)\n}", ReportsNoErrors()),
            Script("dot-loop-in-a-method-item-then-record", DotRows + DotNote + "  fn list(rows: Row[]) {\n    for row in $rows {\n      echo \"{.id} {.text‸}\"\n    }\n  }\n}", ReportsNoErrors()),
            Script("dot-loop-in-a-method-offers-both", DotRows + DotNote + "  fn list(rows: Row[]) {\n    for row in $rows {\n      echo .‸\n    }\n  }\n}", Expect.All(ShowsFirst(null, "id"), Completes("id", "name", "text", "status", "list"))),
            Script("own-field-in-loop-with-the-same-name", DotRows + "type Board {\n  name: string\n\n  fn list(rows: Row[]) {\n    for row in $rows {\n      echo $name‸\n    }\n  }\n}", Expect.All(ReportsError("Write $this.name for the record's own field"), Offers("Change to $this.name"))),
            Script("own-field-in-loop-without-the-name", DotRows + DotNote + "  fn list(rows: Row[]) {\n    for row in $rows {\n      echo $text‸\n    }\n  }\n}", Offers("Change to .text")),
            Script("dot-while-loop-has-no-item", "$n = 0\nwhile $n < 3 {\n  echo .id‸\n  $n += 1\n}", ReportsError("Write it on a value, such as $row.id")),
            Script("dot-after-a-value-is-a-field", "$s = Status.draft\necho $s == .draft\n$p = { name: 'a' }\necho $p.‸", CompletesNone("draft", "published")),
        };

        private const string DotRows = "type Tag {\n  label: string\n}\n\ntype Row {\n  id: int\n  name: string\n  tags: Tag[] = []\n}\n\n$rows: Row[] = [Row(id: 1, name: 'a')]\n";
        private const string DotMark = "fn mark(s: Status): string => $s\n";
        private const string DotNote = "type Note {\n  text: string = ''\n  status: Status = .draft\n  count: int = 0\n\n";

        /// <summary>Names from other files of the project: picking one writes its import (or uses an alias already there).</summary>
        private static IEnumerable<EditorScenario> ImportOnEnter() => new[]
        {
            Bare("import-expression-offers", "fn f() {\n  $s = Sta‸\n}", Expect.All(ShowsAfterTyping(null, "Status"), PickAdds("Status", ImportStatus))),
            Bare("import-type-offers", "fn f(s: Sta‸) {\n}", Expect.All(ShowsAfterTyping(null, "Status"), PickAdds("Status", ImportStatus))),
            Bare("import-exact-preselected", "fn f() {\n  $s = Status‸\n}", Expect.All(Preselects("Status"), PickAdds("Status", ImportStatus))),
            Bare("import-dot-lists-words", "fn f() {\n  $s = Status.‸\n}", Expect.All(ShowsAfterTyping(".", StatusValues), PickAdds("draft", ImportStatus))),
            Bare("import-dot-partial-word", "fn f() {\n  $s = Status.pu‸\n}", Expect.All(ShowsAfterTyping(null, "published"), PickAdds("published", ImportStatus))),
            Bare("import-error-names-file", "fn f() {\n  $s = Status‸.draft\n  echo $s\n}", Expect.All(ReportsError("Status is declared in types/status.kscript"), Offers("Import types/status.kscript"))),
            Bare("import-type-error-names-file", "fn f(s: Status‸) {\n  echo $s\n}", Expect.All(ReportsError("Status is declared in types/status.kscript"), Offers("Import types/status.kscript"))),
            Bare("import-alias-offers-member", ImportStatusAs + "fn f() {\n  $s = Sta‸\n}", Expect.All(ShowsAfterTyping(null, "st.Status"), PickAddsNothing("st.Status"), CompletesNone("Status"))),
            Bare("import-alias-error-says-alias", ImportStatusAs + "fn f() {\n  $s = Status‸.draft\n  echo $s\n}", Expect.All(ReportsError("imported as st: write st.Status"), Offers("Change to st.Status"))),
            Bare("import-alias-never-imports-twice", ImportStatusAs + "fn f() {\n  $s = Status‸.draft\n  echo $s\n}", NeverOffers("Import types/status.kscript")),
            Bare("import-alias-dot-words", ImportStatusAs + "fn f() {\n  $s = Status.‸\n}", Expect.All(ShowsAfterTyping(".", StatusValues), PickAdds("draft", "st.Status"))),
            Bare("import-script-type-error-names-file", "const $x: puzzle_entry‸ = puzzle_entry(value: 'a')\necho $x", Expect.All(ReportsError("puzzle_entry is declared in lib/puzzle-input.kscript"), Offers("Import lib/puzzle-input.kscript"))),
            Bare("import-script-type-offers", "fn f(e: puzzle_e‸) {\n}", Expect.All(ShowsAfterTyping(null, "puzzle_entry"), PickAdds("puzzle_entry", "import \"puzzle-input.kscript\""))),
            Bare("import-script-type-is-clean", "import \"puzzle-input.kscript\"\n\nconst $x: puzzle_entry = puzzle_entry(value: 'a')\necho $x", ReportsNoErrors()),
            Bare("import-plain-is-clean", ImportStatus + "\n\nfn f(): Status => Status.draft\necho @f()", ReportsNothing()),
            EnumColumnBare("import-migration-values-offers", "Sta‸", Expect.All(ShowsAfterTyping(null, "Status"), PickAdds("Status", "import \"../../types/status.kscript\""))),
            EnumColumnBare("import-migration-values-empty", "‸", ShowsAfterTyping(" ", "Status")),
            EnumColumnBare("import-migration-values-error", "Status‸", Expect.All(ReportsError("Status is declared in types/status.kscript"), Offers("Import types/status.kscript"))),
            EnumColumn("import-migration-values-alias", "Sta‸", "'draft'", Expect.All(ShowsAfterTyping(null, "st.Status"), PickAddsNothing("st.Status"))),
        };

        /// <summary>The suggestions audit of 30 November 2026: what VS Code shows at each caret, and the checks that match it.</summary>
        private static IEnumerable<EditorScenario> SuggestionsAudit() => new[]
        {
            // An enum column can take its words from an enum (values: st.Status); default: offers and checks them.
            EnumColumn("enum-column-from-enum-is-clean", "st.Status", "'draft'", ReportsNothing()),
            EnumColumn("enum-column-from-enum-default-offers", "st.Status", "'‸'", ShowsAfterTyping("'", StatusValues)),
            EnumColumn("enum-column-from-enum-default-typo", "st.Status", "'drafty'‸", ReportsError("'drafty' isn't one of this column's values")),
            EnumColumn("enum-column-unknown-member", "st.Statu‸", "'draft'", ReportsError("The import 'st' has no enum 'Statu'")),
            EnumColumn("enum-column-listed-default-offers", "[draft, published, archived]", "‸", ShowsAfterTyping(" ", StatusValues)),
            EnumColumn("enum-column-listed-default-quoted", "[draft, published, archived]", "'‸'", ShowsAfterTyping("'", StatusValues)),

            // Quoted values and the space after a separator.
            Script("quoted-argument-shows-values", "fn mark(s: Status) => $s\n$x = @mark(s: '‸')\necho $x", ShowsAfterTyping("'", StatusValues)),
            Script("space-after-equals-shows-values", "$s: Status = ‸\necho $s", ShowsAfterTyping(" ", StatusValues)),
            Script("space-after-catch-shows-errors", "$x = @files('.') catch ‸ => []\necho $x", ShowsAfterTyping(" ", "Validation", "FileNotFound")),
            Script("return-type-offers-types", "fn total(): ‸ => 1\necho @total()", ShowsFirst(null, "string", "int", "number", "bool", "date", "email")),
            S("field-types-common-first", Post, "  title: string(max: 200) = ''", "  title: ‸", ShowsFirst(null, "string", "int", "number", "bool", "date", "email")),

            // Names of fields, wherever an argument names them.
            Script("replicate-except-offers-fields", "$p = Post->find(1)\n$x = $p->replicate(except: [‸])\necho $x", ShowsAfterTyping("[", "author", "title", "body")),
            Script("replicate-except-checks-fields", "$p = Post->find(1)\n$x = $p->replicate(except: [titel‸])\necho $x", ReportsError("Post has no field 'titel'")),
            Script("pick-offers-map-keys", "$m = { a: 1, b: 2 }\n$x = $m->pick([a, ‸])\necho $x", ShowsAfterTyping(" ", "b")),
            Script("pluck-offers-item-keys", "$people = [{ name: 'a', age: 1 }]\n$x = $people->pluck(‸)\necho $x", ShowsAfterTyping("(", "name", "age")),
            Script("fields-in-declared-order", "$p = Post->find(1)\necho $p.‸", ShowsFirst(".", "author", "title", "body")),

            // Text compared with, returned as or matched against an enum.
            Script("enum-compare-offers", "$p = Post->find(1)\n$x = $p.status == '‸'\necho $x", ShowsAfterTyping("'", StatusValues)),
            Script("enum-compare-checks", "$p = Post->find(1)\n$x = $p.status == 'drat'‸\necho $x", ReportsError("'drat' isn't one of $p.status's values")),
            Script("enum-return-offers", "fn pick(): Status {\n  return '‸'\n}\necho @pick()", ShowsAfterTyping("'", StatusValues)),
            Script("match-arms-offer", "$p = Post->find(1)\n$x = match $p.status {\n  ‸\n  _ => 0\n}\necho $x", ShowsAfterTyping(null, StatusValues)),
            Script("match-arms-check", "$p = Post->find(1)\n$x = match $p.status {\n  'drat'‸ => 1\n  _ => 0\n}\necho $x", ReportsError("so this arm never matches")),
            S("component-compare-offers", Card, "      <h2>{$post.title}</h2>", "      <if test=\"$post.status == '‸'\"></if>", ShowsAfterTyping("'", StatusValues)),

            // Routes, views and settings.
            S("route-path-parameter-offers", Routes, "/posts/{author}, to: @posts.index", "/posts/{‸}, to: @posts.index", ShowsAfterTyping("{", "author")),
            S("route-methods-offer", Routes, "Get(path: /posts/{author}, to: @posts.index, name: 'posts')", "Route(path: /p/{author}, methods: [get, ‸], to: @posts.index)", ShowsAfterTyping(" ", "post", "put")),
            S("route-methods-check", Routes, "Get(path: /posts/{author}, to: @posts.index, name: 'posts')", "Route(path: /p/{author}, methods: [gte‸], to: @posts.index)", ReportsError("'gte' isn't a valid methods")),
            S("view-name-offered-bare", Controller, "@view('posts', data: { author: $author, posts: @posts.list($author) })", "@view(‸)", ShowsAfterTyping("(", "posts")),
            S("env-names-offered", Controller, "  $found = @posts.find($author, $id)", "  $key = @env('‸')\n  echo $key\n  $found = @posts.find($author, $id)", ShowsAfterTyping("'", "DATABASE_URL", "APP_KEY")),
            Script("document-paper-in-quotes", "import KScript.Document\n\nDocument(paper: '‸', title: \"T\", to: \"a.pdf\") {\n}", ShowsAfterTyping("'", "a4", "letter")),
            Script("task-cron-offers-schedules", "import KScript.Queue\n\nSchedule {\n  Task(cron: '‸', run: @ping)\n}\n\nfn ping() {\n  echo 'x'\n}", ShowsAfterTyping("'", "@daily", "@hourly")),
            Script("query-methods-common-first", "$x = Post->‸\necho $x", ShowsFirst(">", "where", "find", "create")),
            new EditorScenario("xml-attribute-after-space", "lib/scratch.ks.xml", null, "<kscript>\n  <log ‸>hi</log>\n</kscript>\n", ShowsAfterTyping(" ", "level")),
        };

        /// <summary>
        /// Callbacks: a built-in says what its function is called with (->reduce(fn(total, item), initial?)), the editor
        /// shows that, offers the function itself instead of a fn: name, types its parameters from the list, and reports
        /// a function with the wrong number of parameters or one given by name, at the caret, as VS Code shows it.
        /// </summary>
        private static IEnumerable<EditorScenario> Callbacks()
        {
            const string Nums = "$nums = [3, 7, 7, 9]\n";
            return new List<EditorScenario>
            {
                Bare("callback-signature-shows-the-function", Nums + "echo $nums->reduce(‸)", SignatureShows("->reduce(fn(total, item), initial?)")),
                Bare("callback-signature-map", Nums + "echo $nums->map(‸)", SignatureShows("->map(fn(item, index?))")),
                Bare("callback-named-callback-signature", Nums + "echo $nums->sort(by: ‸)", SignatureShows("by?: fn(item)")),
                Bare("callback-offers-the-function-first", Nums + "echo $nums->reduce(‸)", Expect.All(ShowsFirst("(", "fn(total, item) =>"), CompletesNone("fn:"))),
                Bare("callback-offers-the-function-while-typing", Nums + "echo $nums->map(f‸)", Expect.All(ShowsFirst(null, "fn(item) =>"), CompletesNone("fn:"))),
                Bare("callback-enter-writes-the-function", Nums + "echo $nums->reduce(‸)", EnterWrites("(", "fn(total, item) =>", "fn(${1:total}, ${2:item}) => $0")),
                Bare("callback-second-place-offers-names", Nums + "echo $nums->reduce(fn(t, n) => $t + $n, ‸)", Expect.All(CompletesNone("fn(total, item) =>", "fn:"), Completes("initial:"))),
                Bare("callback-too-many-parameters", Nums + "echo $nums->reduce(fn(total, item, o‸) => $total * $item, 1)",
                    Expect.All(Reports("KS5005", DiagnosticSeverity.Error, "->reduce()'s function is called as fn(total, item), so it gets at most 2, but this one takes 3 parameters."), ReportsCount(2))),
                Bare("callback-too-few-parameters", Nums + "echo $nums->reduce(fn(total‸) => $total, 0)",
                    Reports("KS5005", DiagnosticSeverity.Error, "so it needs at least 2, but this one takes 1 parameter.")),
                Bare("callback-optional-index-is-fine", Nums + "echo $nums->map(fn(n, i‸) => $n * $i)", ReportsNothing()),
                Bare("callback-item-only-is-fine", Nums + "echo $nums->map(fn(n‸) => $n * 2)", ReportsNothing()),
                Bare("callback-by-name-is-an-error", Nums + "echo $nums->map(f‸n: fn(n) => $n)",
                    Expect.All(Reports("KS5008", DiagnosticSeverity.Error, "->map() takes its function in its place, not by name: write ->map(fn(item) => ...)."), Offers("Pass the function in its place"))),
                Bare("callback-no-fn-flag-suggestion", Nums + "echo $nums->map(f‸)", NeverOffers("Change to fn")),
                Bare("callback-item-typed-from-the-list", Nums + "echo $nums->map(fn(n) => $n‸)", Hovers("param $n: number")),
                Bare("callback-total-typed-from-initial", Nums + "echo $nums->reduce(fn(total, item) => $tot‸al * $item, 1)", Hovers("param $total: number")),
                Bare("callback-item-typed-through-common", Nums + "$top = $nums->common(3)\necho $top->reduce(fn(total, item) => $total * $it‸em, 1)", Hovers("param $item: number")),
                Bare("callback-common-keeps-the-item-type", Nums + "to‸p = $nums->common(3)", Hints(": number[]")),
                Bare("callback-combinations-are-lists-of-items", Nums + "pa‸irs = $nums->combinations(2)", Hints(": number[][]")),
                Bare("callback-map-key-is-text", "$stock = { apples: 3 }\necho $stock->map(fn(v, k) => $k‸)", Hovers("param $k: string")),
            };
        }

        /// <summary>->common(count?, least), list ->split() and .member() calls in a function's place.</summary>
        private static IEnumerable<EditorScenario> CommonAndSplit()
        {
            const string Fruit = "$fruit = ['apple', 'pear', 'apple', 'fig']\n";
            const string Rows = "$rows = ['tea', 'milk', '', 'juice']\n";
            const string Nums = "$nums = [3, 7, 7, 9]\n";
            return new List<EditorScenario>
            {
                Bare("common-signature", Fruit + "echo $fruit->common(‸)", SignatureShows("->common(count?: number, least?: bool, by?: fn(item))")),
                Bare("common-least-is-a-bare-flag", Fruit + "echo $fruit->common(1, le‸ast)", ReportsNothing()),
                Bare("common-least-offered-while-typing", Fruit + "echo $fruit->common(1, lea‸)", ShowsAfterTyping(null, "least")),
                Bare("common-keeps-text-items", Fruit + "ra‸rest = $fruit->common(1, least)", Hints(": string[]")),
                Bare("most-common-is-renamed", Fruit + "echo $fruit->most_co‸mmon(2)",
                    Expect.All(Reports("KS5003", DiagnosticSeverity.Error, "->most_common() is no longer part of KScript. Use ->common(count?), or ->common(count?, least) for the rarest first."), Offers("Change to common"))),
                Bare("split-on-a-value", Rows + "$gro‸ups = $rows->split('')\necho $groups", Expect.All(Hints(": string[][]"), ReportsNothing())),
                Bare("split-on-a-dot-check", Rows + "$gro‸ups = $rows->split(.is_empty())\necho $groups", Expect.All(Hints(": string[][]"), ReportsNothing())),
                Bare("split-on-a-function", Rows + "echo $rows->split(fn(row) => $ro‸w == '')", Hovers("param $row: string")),
                Bare("dot-method-call-in-map", Rows + "$si‸zes = $rows->map(.count())\necho $sizes", Expect.All(Hints(": number[]"), ReportsNothing())),
                Bare("dot-in-split-offers-text-methods", Rows + "echo $rows->split(.‸)", ShowsAfterTyping(".", "is_empty", "is_blank", "count", "lines", "upper")),
                Bare("dot-in-split-filters-while-typing", Rows + "echo $rows->split(.is_e‸)", ShowsFirst(null, "is_empty")),
                Bare("dot-in-split-enter-writes-the-call", Rows + "echo $rows->split(.‸)", EnterWrites(".", "is_empty", "is_empty()")),
                Bare("dot-in-map-offers-text-methods", Rows + "echo $rows->map(.‸)", ShowsAfterTyping(".", "lines", "upper", "count")),
                Bare("dot-in-map-no-list-methods-on-text", Rows + "echo $rows->map(.‸)", Expect.All(NeverOffers("flatten"), NeverOffers("cells"))),
                Bare("dot-in-filter-on-numbers", "$nums = [3, 7]\necho $nums->filter(.‸)", ShowsAfterTyping(".", "is_even", "is_odd")),
                Bare("dot-in-sort-by-record-fields", "$people = [{ name: 'Ada', age: 36 }]\necho $people->sort(by: .‸)", ShowsAfterTyping(".", "name", "age")),
                Bare("dot-on-blocks-offers-text-methods", "$text = 'a'\necho $text->blocks()->map(.‸)", ShowsAfterTyping(".", "lines", "numbers", "grid")),
                Bare("dot-on-grid-rows-offers-list-methods", "$text = 'a'\necho $text->grid()->map(.‸)", ShowsAfterTyping(".", "count", "join", "reverse")),
                Bare("dot-chain-after-call", Rows + "echo $rows->map(.lines()->‸)", ShowsAfterTyping(">", "count", "join")),
                Bare("dot-unknown-method-is-an-error", Rows + "echo $rows->map(.lnes‸())", Reports("KS5003", DiagnosticSeverity.Error, null)),
                Bare("dot-field-on-text-is-an-error", Rows + "echo $rows->filter(.is_em‸pty)", ReportsCount(1)),
                Bare("arrow-shorthand-hover-in-callback", Rows + "echo $rows->split(->is_em‸pty())", Hovers("is_empty")),
                Bare("dot-field-hover-in-callback", "$people = [{ name: 'Ada' }]\necho $people->map(.na‸me)", Hovers("name")),
                Bare("lambda-method-hover", Rows + "echo $rows->map(fn(r) => $r->is_em‸pty())", Hovers("is_empty")),
                Bare("dot-split-hover", Rows + "echo $rows->split(.is_em‸pty())", Hovers("is_empty")),
                // The same with spaces around the dot and the brackets.
                Bare("dot-in-split-space-after-bracket", Rows + "echo $rows->split( .‸)", ShowsAfterTyping(".", "is_empty", "count", "lines")),
                Bare("dot-in-split-space-before-bracket", Rows + "echo $rows->split( .is_e‸ )", ShowsFirst(null, "is_empty")),
                Bare("dot-in-map-space-and-chain", Rows + "echo $rows->map( .lines() )->‸", ShowsAfterTyping(">", "flatten", "count")),
                Bare("dot-in-sort-by-space", "$people = [{ name: 'Ada', age: 36 }]\necho $people->sort( by:  .‸ )", ShowsAfterTyping(".", "name", "age")),
                Bare("dot-in-split-space-no-errors", Rows + "$gro‸ups = $rows->split( .is_empty() )\necho $groups", Expect.All(Hints(": string[][]"), ReportsNothing())),
                Bare("dot-hover-with-spaces", Rows + "echo $rows->split( .is_em‸pty() )", Hovers("is_empty")),
                Bare("callback-spaces-in-lambda-params", Nums + "echo $nums->map(fn( n , i ) => $n‸ * $i)", Expect.All(Hovers("param $n: number"), ReportsNothing())),
                Bare("callback-spaces-too-many-params", Nums + "echo $nums->reduce( fn( total , item , o‸ ) => $total , 1 )",
                    Reports("KS5005", DiagnosticSeverity.Error, "->reduce()'s function is called as fn(total, item), so it gets at most 2, but this one takes 3 parameters.")),
                Bare("callback-spaces-offers-function", Nums + "echo $nums->reduce(  ‸)", ShowsFirst("(", "fn(total, item) =>")),
                Bare("callback-spaces-by-name-error", Nums + "echo $nums->map( f‸n : fn(n) => $n )", Reports("KS5008", DiagnosticSeverity.Error, null)),
                Bare("common-least-with-spaces", Fruit + "echo $fruit->common( 1 ,  lea‸ )", ShowsAfterTyping(null, "least")),
                Bare("dot-method-call-in-filter", Rows + "echo $rows->filter(.is_em‸pty())->count()", ReportsNothing()),
            };
        }

        /// <summary>
        /// A leading dot in a plain script, in every place it means something: a loop's item (records, maps, text,
        /// numbers, dates), a type's own members, an enum slot and a callback. Each offers the members .name would
        /// read (fields, methods and enum values), hovers and reports them, with spaces around it too.
        /// </summary>
        private static IEnumerable<EditorScenario> LeadingDotAudit()
        {
            const string Words = "$words = ['tea', 'milk']\n";
            const string Numbers = "$numbers = [3, 8]\n";
            const string Maps = "$people = [{ name: 'Ada', age: 36 }]\n";
            const string Cup = "type Cup {\n  size: int\n  owner: string\n\n  fn is_big() => .size > 3\n";
            const string Cups = Cup + "}\n\n$cups: Cup[] = [Cup(size: 2, owner: 'Ada')]\n";
            const string Paint = "enum Color { red, blue }\n\nfn paint(color: Color) => $color\n";
            return new List<EditorScenario>
            {
                // A loop over text: the item's text methods.
                Bare("audit-loop-text-offers-methods", Words + "for word in $words {\n  echo .‸\n}", ShowsAfterTyping(".", "upper", "lower", "count", "is_empty")),
                Bare("audit-loop-text-partial", Words + "for word in $words {\n  echo .up‸\n}", ShowsFirst(null, "upper")),
                Bare("audit-loop-text-enter-writes-call", Words + "for word in $words {\n  echo .‸\n}", EnterWrites(".", "upper", "upper()")),
                Bare("audit-loop-text-clean", Words + "for word in $words {\n  echo .upper()‸\n}", ReportsNothing()),
                Bare("audit-loop-text-hover", Words + "for word in $words {\n  echo .up‸per()\n}", Hovers("upper")),
                Bare("audit-loop-text-typo", Words + "for word in $words {\n  echo .uper‸()\n}", Reports("KS5003", DiagnosticSeverity.Error, null)),
                Bare("audit-loop-text-chain", Words + "for word in $words {\n  echo .upper()->‸\n}", ShowsAfterTyping(">", "lower", "count")),
                Bare("audit-loop-text-spaces", Words + "for word in $words {\n  echo   .‸\n}", ShowsAfterTyping(".", "upper", "count")),
                Bare("audit-loop-text-in-brackets", Words + "for word in $words {\n  echo ( .‸ )\n}", ShowsAfterTyping(".", "upper", "count")),
                Bare("audit-loop-text-in-assignment", Words + "for word in $words {\n  $shout = .‸\n  echo $shout\n}", ShowsAfterTyping(".", "upper")),
                Bare("audit-loop-text-in-if", Words + "for word in $words {\n  if .‸ {\n    echo 1\n  }\n}", ShowsAfterTyping(".", "is_empty", "contains")),
                Bare("audit-loop-text-in-interpolation", Words + "for word in $words {\n  echo \"{ .‸ }\"\n}", ShowsAfterTyping(".", "upper")),

                Bare("audit-loop-text-in-brackets-hover", Words + "for word in $words {\n  echo ( .up‸per() )\n}", Hovers("upper")),
                Bare("audit-loop-text-in-brackets-typo", Words + "for word in $words {\n  echo ( .uper‸() )\n}", Reports("KS5003", DiagnosticSeverity.Error, null)),
                Bare("audit-loop-map-in-brackets", Maps + "for person in $people {\n  echo ( .‸ )\n}", ShowsAfterTyping(".", "name", "age")),
                Bare("audit-loop-map-in-brackets-hover", Maps + "for person in $people {\n  echo (.na‸me + 'x')\n}", Hovers("name")),
                // A loop over numbers and maps.
                Bare("audit-loop-number-offers-methods", Numbers + "for number in $numbers {\n  echo .‸\n}", ShowsAfterTyping(".", "is_even", "round", "abs")),
                Bare("audit-loop-number-hover", Numbers + "for number in $numbers {\n  echo .is_ev‸en()\n}", Hovers("is_even")),
                Bare("audit-loop-map-offers-fields", Maps + "for person in $people {\n  echo .‸\n}", ShowsAfterTyping(".", "name", "age")),
                Bare("audit-loop-map-fields-first", Maps + "for person in $people {\n  echo .‸\n}", ShowsFirst(".", "age", "name")),
                Bare("audit-loop-map-field-chain", Maps + "for person in $people {\n  echo .name->‸\n}", ShowsAfterTyping(">", "upper", "count")),
                Bare("audit-loop-map-hover", Maps + "for person in $people {\n  echo .na‸me\n}", Hovers("name")),
                Bare("audit-loop-map-typo", Maps + "for person in $people {\n  echo .nmae‸\n}", ReportsCount(1)),

                // A loop over records: fields and the type's methods.
                Bare("audit-loop-record-offers-fields-and-methods", Cups + "for cup in $cups {\n  echo .‸\n}", ShowsAfterTyping(".", "size", "owner", "is_big")),
                Bare("audit-loop-record-method-clean", Cups + "for cup in $cups {\n  echo .is_big()‸\n}", ReportsNothing()),
                Bare("audit-loop-record-method-hover", Cups + "for cup in $cups {\n  echo .is_b‸ig()\n}", Hovers("is_big")),

                // Inside a type: its own fields and methods.
                Bare("audit-own-members", Cup + "  fn label() => .‸\n}", ShowsAfterTyping(".", "size", "owner", "is_big", "label")),
                Bare("audit-own-members-spaces", Cup + "  fn label() =>   .‸\n}", ShowsAfterTyping(".", "size", "owner")),
                Bare("audit-own-field-chain", Cup + "  fn label() => .owner->‸\n}", ShowsAfterTyping(">", "upper", "count")),
                Bare("audit-own-field-hover", Cup + "  fn label() => .own‸er\n}", Hovers("owner")),
                Bare("audit-own-field-typo", Cup + "  fn label() => .ownr‸\n}", ReportsError("Cup has no field 'ownr'")),

                // An enum slot.
                Bare("audit-enum-slot-offers-values", Paint + "echo @paint(color: .‸)", CompletesOnly("red", "blue")),
                Bare("audit-enum-slot-spaces", Paint + "echo @paint( color:  .‸ )", CompletesOnly("red", "blue")),
                Bare("audit-enum-slot-positional", Paint + "echo @paint(.‸)", CompletesOnly("red", "blue")),
                Bare("audit-enum-slot-hover", Paint + "echo @paint(color: .re‸d)", Hovers("Color.red")),
                Bare("audit-enum-slot-typo", Paint + "echo @paint(color: .rd‸)", Expect.All(ReportsError("Color has no 'rd'"), Offers("Change to red"))),
                // An enum with one value per line reads the same.
                Bare("audit-enum-per-line-offers-values", "enum Shade {\n  light\n  dark\n}\n\nfn tint(shade: Shade) => $shade\necho @tint(shade: .‸)", CompletesOnly("light", "dark")),
                Bare("audit-enum-per-line-clean", "enum Shade {\n  light\n  dark\n}\n\nfn tint(shade: Shade) => $shade\necho @tint(shade: .dark‸)", ReportsNoErrors()),
                Bare("audit-enum-per-line-typo", "enum Shade {\n  light\n  dark\n}\n\nfn tint(shade: Shade) => $shade\necho @tint(shade: .drak‸)", Expect.All(ReportsError("Shade has no 'drak'"), Offers("Change to dark"))),
                Bare("audit-enum-per-line-hover", "enum Shade {\n  light\n  dark\n}\n\nfn tint(shade: Shade) => $shade\necho @tint(shade: .da‸rk)", Hovers("Shade.dark")),
                Bare("audit-enum-per-line-twice", "enum Shade {\n  light\n  li‸ght\n}\necho Shade.light", ReportsError("'light' is listed twice")),
                Bare("audit-enum-per-line-bad-word", "enum Shade {\n  light\n  2d‸ark\n}\necho Shade.light", ReportsError("'2dark' can't be an enum value")),
                Bare("audit-enum-per-line-dot-access", "enum Shade {\n  light\n  dark\n}\necho Shade.‸", CompletesOnly("light", "dark")),
                Bare("audit-enum-variable", Paint + "$chosen: Color = .‸\necho $chosen", CompletesOnly("red", "blue")),
            };
        }

        /// <summary>
        /// File paths: ./data/input.txt is a value of its own, and where a command takes a path the editor lists the
        /// files and folders there as it is typed (lib/data holds input.txt, rates.json and days/).
        /// </summary>
        private static IEnumerable<EditorScenario> FilePaths()
        {
            const string Io = "import KScript.IO\n";
            return new List<EditorScenario>
            {
                Bare("path-offers-start", Io + "$lines = @read_lines(‸)\necho $lines", ShowsAfterTyping("(", "./data/", "./posts.kscript")),
                Bare("path-offers-start-spaced", Io + "$lines = @read_lines( ‸ )\necho $lines", ShowsFirst(" ", "./data/")),
                Bare("path-offers-start-named", Io + "$lines = @read_lines(path: ‸)\necho $lines", ShowsFirst(" ", "./data/")),
                Bare("path-dot-offers-starts", Io + "$lines = @read_lines(.‸)\necho $lines", ShowsAfterTyping(".", "./", "../")),
                Bare("path-offers-script-folder", Io + "$lines = @read_lines(./‸)\necho $lines", ShowsAfterTyping("/", "./data/", "./posts.kscript")),
                Bare("path-folders-first", Io + "$lines = @read_lines(./‸)\necho $lines", ShowsFirst("/", "./data/")),
                Bare("path-offers-folder-contents", Io + "$lines = @read_lines(./data/‸)\necho $lines", ShowsAfterTyping("/", "./data/days/", "./data/input.txt", "./data/rates.json")),
                Bare("path-filters-by-name", Io + "$lines = @read_lines(./data/in‸)\necho $lines", ShowsFirst(null, "./data/input.txt")),
                Bare("path-folder-picks-again", Io + "$lines = @read_lines(./data/‸)\necho $lines", EnterSuggestsAgain("./data/days/")),
                Bare("path-nested-folder", Io + "$lines = @read_lines(./data/days/‸)\necho $lines", ShowsAfterTyping("/", "./data/days/day1.txt")),
                Bare("path-up-a-folder", Io + "$lines = @read_lines(../‸)\necho $lines", ShowsAfterTyping("/", "../models/", "../types/", "../kscript.json")),
                Bare("path-spaces-inside-brackets", Io + "$lines = @read_lines( ./‸ )\necho $lines", ShowsAfterTyping("/", "./data/")),
                Bare("path-spaces-before-folder", Io + "$lines = @read_lines(  ./data/‸  )\necho $lines", ShowsAfterTyping("/", "./data/input.txt")),
                Bare("path-named-argument", Io + "$text = @read_text(path: ./data/‸)\necho $text", ShowsAfterTyping("/", "./data/input.txt")),
                Bare("path-named-argument-spaced", Io + "$text = @read_text( path:  ./data/‸ )\necho $text", ShowsAfterTyping("/", "./data/input.txt")),
                Bare("path-second-argument", Io + "@copy(./data/input.txt, ./data/‸)", ShowsAfterTyping("/", "./data/days/")),
                Bare("path-typed-variable", Io + "$p: file_path = ./data/‸\necho $p", ShowsAfterTyping("/", "./data/input.txt")),
                Bare("path-hidden-files-later", Io + "$lines = @read_lines(./‸)\necho $lines", NeverOffers("./.env")),
                Bare("path-two-dots-offers-up", Io + "$lines = @read_lines(..‸)\necho $lines", ShowsAfterTyping(".", "../")),
                Bare("path-quoted-offers-files", Io + "$lines = @read_lines('./data/‸')\necho $lines", ShowsAfterTyping("/", "./data/input.txt")),
                Bare("path-not-offered-elsewhere", "$x = 1 + ./‸", NeverOffers("./data/")),
                Bare("path-variable-not-offered-for-text", "$x: string = ./‸", NeverOffers("./data/")),
                Bare("path-clean", Io + "$lines = @read_lines(./data/input.txt)\necho $lines‸", ReportsNothing()),
                Bare("path-clean-spaced", Io + "$lines = @read_lines( ./data/input.txt )\necho $lines‸", ReportsNothing()),
                Bare("path-clean-filled-in", Io + "$day = 1\n$lines = @read_lines(./data/days/day{ $day }.txt)\necho $lines‸", ReportsNothing()),
                Bare("path-clean-quoted", Io + "$lines = @read_lines('./data/input.txt')\necho $lines‸", ReportsNothing()),
                Bare("path-clean-chained", Io + "$total = @read_lines(./data/input.txt)->map(.to_number())->sum()\necho $total‸", ReportsNothing()),
                Bare("path-empty-is-an-error", Io + "$lines = @read_lines('')‸\necho $lines", Reports("KS5012", DiagnosticSeverity.Error, "'' isn't a file_path: it is empty.")),
                Bare("path-hover-type", "$p = ./data/inp‸ut.txt\necho $p", Hovers("file_path")),
                Bare("path-fields", "$p = ./data/input.txt\necho $p.‸", ShowsAfterTyping(".", "name", "stem", "extension", "folder")),
                Bare("path-field-hover", "$p = ./data/input.txt\necho $p.ext‸ension", Hovers("extension")),
                Bare("path-field-typo", "$p = ./data/input.txt\necho $p.extention‸", Reports("KS5010", DiagnosticSeverity.Error, "A file_path has no field 'extention'.")),
                Bare("path-field-typo-fix", "$p = ./data/input.txt\necho $p.extention‸", Offers("Change to extension")),
                Bare("path-signature", Io + "$lines = @read_lines(‸)\necho $lines", SignatureShows("file_path")),
                Bare("path-coloured", "$p = ./data/input.txt‸\necho $p", Colours("./data/input.txt", SemanticTokenType.String)),
                Bare("path-dot-member-untouched", "type Cup {\n  size: int\n\n  fn big() => .size‸ > 3\n}", ReportsNoErrors()),
                Bare("negative-number-method-hover", "echo -5->ab‸s()", Hovers("abs")),
                Bare("negative-number-methods", "echo -5->‸", ShowsAfterTyping(">", "abs", "round")),
                Bare("negative-number-methods-spaced", "echo  -2.5->‸", ShowsAfterTyping(">", "abs", "round")),
                Bare("negative-number-clean", "echo -4->is_even()‸", ReportsNothing()),
                Bare("negative-number-typo", "echo -4->is_evn()‸", Reports("KS5003", DiagnosticSeverity.Error, null)),
                Bare("path-range-untouched", "$nums = [1, 2, 3]\necho $nums[0..1]‸", ReportsNothing()),
            };
        }

        public static IReadOnlyList<EditorScenario> All { get; } = SuggestionsAudit().Concat(FilePaths()).Concat(ImportOnEnter()).Concat(DotMembers()).Concat(Callbacks()).Concat(OperatorScenarios.All()).Concat(CommonAndSplit()).Concat(LeadingDotAudit()).Concat(OperatorScenarios.Particular()).Concat(OperatorScenarios.Chains()).Concat(OperatorScenarios.Ranges()).Concat(OperatorScenarios.Foreign()).Concat(new List<EditorScenario>
        {
            // The project itself is clean: no false errors anywhere.
            S("clean-model", Post, null, null, ReportsNothing()),
            S("clean-lib", Lib, null, null, ReportsNothing()),
            S("clean-controller", Controller, null, null, ReportsNothing()),
            S("clean-routes", Routes, null, null, ReportsNothing()),
            S("clean-component", Card, null, null, ReportsNothing()),
            S("clean-tests", Tests, null, null, ReportsNothing()),
            S("clean-migration", Migration, null, null, ReportsNothing()),
            S("clean-config", Config, null, null, ReportsNothing()),
            S("clean-comment", Comment, null, null, ReportsNothing()),
            S("clean-view", View, null, null, ReportsNothing()),

            // Completion: values a declared type allows.
            S("enum-field-default", Post, "status: Status = 'draft'", "status: Status = ‸", CompletesOnly(StatusValues)),
            S("enum-param-default", Card, "fn mark(status: Status = draft)", "fn mark(status: Status = ‸)", CompletesOnly(StatusValues)),
            S("enum-argument-quoted", Lib, "status: 'draft')->update", "status: '‸')->update", CompletesOnly(StatusValues)),
            S("enum-argument-own-function", Tests, "status: 'published')", "status: '‸')", CompletesOnly(StatusValues)),
            S("enum-argument-bare", Tests, "status: 'published')", "status: ‸)", CompletesFirst(StatusValues)),
            S("record-keys-in-list-default", Post, "tags: Tag[] = []", "tags: Tag[] = [{ ‸ }]", CompletesOnly("name:", "pinned:")),
            S("model-keys-in-list-default", Post, "comments: Comment[]", "comments: Comment[] = [{‸}]", CompletesNone("$tags", "$links", "$comments")),
            S("record-keys-in-push", Lib, "->push({ name: $name, pinned: false })", "->push({ ‸ })", Completes("name:", "pinned:")),
            S("record-constructor-fields", Lib, "Link(id: @uuid(), label: $label->trim(), url: $url->trim())", "Link(‸)", CompletesOnly("id:", "label:", "url:")),
            S("record-constructor-signature", Lib, "Link(id: @uuid(), label: $label->trim(), url: $url->trim())", "Link(‸)", SignatureShows("url")),
            S("update-columns", Lib, "$post->update(score: @score($post.id))", "$post->update(‸)", Completes("title:", "body:", "status:", "tags:")),
            S("create-skips-generated-columns", Lib, "    rank: $top + 1\n", "    rank: $top + 1,\n    ‸\n", All(Completes("body:", "tags:"), CompletesNone("id:", "created_at:", "deleted_at:"))),
            S("where-columns-first", Lib, "Post->where(author: $author)->order_by(rank)", "Post->where(‸)->order_by(rank)", CompletesFirst("author:", "title:", "body:", "rank:", "score:", "status:", "tags:", "links:", "id:", "created_at:", "updated_at:", "deleted_at:")),
            S("lambda-item-in-find-index", Lib, "fn(t) => $t.name == $name", "fn(t) => $t.‸ == $name", CompletesOnly("name", "pinned")),
            S("config-keys", Controller, "  $found = @posts.find($author, $id)", "  $name = $config.‸\n  $found = @posts.find($author, $id)", Completes("app", "features", "database", "cache")),
            S("view-names", Controller, "@view('posts',", "@view('‸',", CompletesOnly("posts")),
            S("catch-error-types", Tests, "catch ModelNotFound =>", "catch ‸ =>", All(Completes("ModelNotFound", "Validation"), CompletesNone("$ann", "@posts"))),
            S("routes-block-statements", Routes, "  Group(middleware: csrf) {", "  ‸\n  Group(middleware: csrf) {", All(Completes("Get", "Post", "Group"), CompletesNone("echo", "enum", "import", "model"))),
            S("test-block-statements", Tests, "  expect(Post->count(), equals: 2)", "  expect(Post->count(), equals: 2)\n  ‸", CompletesNone("test", "describe", "model", "Migration", "import")),
            S("migration-block-statements", Migration, "    Index(columns: [author])", "    ‸\n    Index(columns: [author])", CompletesOnly("Field", "Index", "Key")),
            S("model-methods-first", Lib, "$post->update(score:", "$post->‸update(score:", CompletesFirst("update", "save", "delete")),
            S("enum-is-not-a-map", Card, "Status->keys()", "Status->‸", CompletesNone("set", "merge", "deep_merge")),
            S("component-tag-props", Card, "    <article class=\"card\"", "    <post-card ‸ />\n    <article class=\"card\"", Completes("author", "post-id")),
            S("component-call-target", Card, "@on-dblclick(call: $toggle)", "@on-dblclick(call: $‸)", Completes("$toggle", "$mark")),
            S("event-fields", Card, "@on-dblclick(call: $toggle)", "@on-click(set: $open, to: $event.‸)", Completes("x", "y")),
            S("config-default-connection", Config, "      connections: {", "      default: '‸'\n      connections: {", Completes("main")),
            S("expect-snippet-positional", Tests, "  expect($found, equals: 'missing')", "  exp‸", c =>
            {
                CompletionItem item = c.Service.GetCompletions(c.Analysis, c.RequireCaret()).FirstOrDefault(i => i.Label == "expect");
                return item?.InsertText?.Contains("value:", StringComparison.Ordinal) == true ? $"the snippet names the first argument: {item.InsertText}" : null;
            }),

            // Completion that already works and must keep working.
            S("field-access", Lib, "$post.links->count()", "$post.‸links->count()", Completes("title", "status", "tags", "links")),
            S("route-handlers", Routes, "to: @posts.index,", "to: @posts.‸,", CompletesOnly("index", "show")),
            S("middleware-names", Routes, "Group(middleware: csrf)", "Group(middleware: ‸)", Completes("auth", "csrf", "guest")),
            S("index-columns", Post, "index: [author]", "index: [‸]", Completes("author", "title", "rank")),
            S("for-loop-item", Card, "@class(pinned: $t.pinned)", "@class(pinned: $t.‸)", CompletesOnly("name", "pinned")),

            // Errors that must be reported.
            S("enum-field-default-wrong", Post, "status: Status = 'draft'", "status: Status = 'r‸'", Reports(DiagnosticCodes.InvalidTypedValue, DiagnosticSeverity.Error)),
            S("number-field-default-below-min", Post, "rank: int(min: 0) = 1", "rank: int(min: 0) = -5‸", ReportsError()),
            S("number-field-default-text", Post, "score: number(min: 0) = 0", "score: number(min: 0) = 'abc'‸", ReportsError()),
            S("record-unknown-key-in-default", Post, "tags: Tag[] = []", "tags: Tag[] = [{ nmae: 'x' }]‸", Reports(DiagnosticCodes.UnknownField, message: "Did you mean name?")),
            S("enum-param-default-wrong", Card, "fn mark(status: Status = draft)", "fn mark(status: Status = drat‸)", ReportsError()),
            S("enum-argument-wrong", Tests, "status: 'published')", "status: 'publshed')‸", Reports(DiagnosticCodes.InvalidArgumentValue)),
            Script("record-for-number", "$first: Tag = 5‸\necho $first", ReportsError()),
            S("text-for-a-list-parameter", Lib, "  $post = @find($author, $id)\n  $tags =", "  $post = @find($author, $id)\n  @link($author, $id, 42)\n  $bad = @tag($author, $id, [1])‸\n  $tags =", ReportsError()),
            S("wrong-return-type", Lib, "fn score(seed: int) => ($seed * 7) % 10", "fn score(seed: int): Status => 'nope'‸", ReportsError()),
            Script("unknown-enum-member", "echo Status.publishd‸", ReportsError()),
            S("instance-update-column", Lib, "$post->update(score: @score($post.id))", "$post->update(scor: @score($post.id))‸", Reports(DiagnosticCodes.UnknownColumn)),
            S("missing-view", Controller, "@view('posts',", "@view('post',‸", ReportsError()),
            S("route-parameter-mismatch", Routes, "Get(path: /posts/{author}/{id}, to: @posts.show)", "Get(path: /posts/{author}/{post_id}, to: @posts.show)‸", ReportsError()),
            S("component-unknown-prop", View, "post-id=\"{$p.id}\" />", "post-idd=\"{$p.id}\" />‸", ReportsError("Did you mean post-id?")),
            // post_id: int defaults to 0 when it isn't passed, as at run time, so leaving it out isn't an error.
            S("component-int-prop-defaults", View, " post-id=\"{$p.id}\" />", " />‸", DoesNotReport(DiagnosticCodes.MissingAttribute)),
            S("type-rule-unknown", Tag, "name: string(min: 1, max: 40)", "name: string(min: 1, maxx: 40)‸", ReportsError()),
            S("type-rule-wrong-kind", Tag, "name: string(min: 1, max: 40)", "name: string(min: 'a', max: 40)‸", ReportsError()),
            S("migration-default-type", Migration, "Field(name: 'score', type: number, default: 0)", "Field(name: 'score', type: number, default: 'abc')‸", ReportsError()),
            S("migration-enum-default", Migration, "      default: 'draft'\n", "      default: 'red'‸\n", ReportsError()),
            // A migration's enum column holds what the model's enum holds (Post.status: Status = draft, published, archived).
            S("migration-enum-extra-value", Migration, "values: [draft, published, archived]", "values: [draft, published, archived, deleted]‸", Reports(DiagnosticCodes.TypeMismatch, DiagnosticSeverity.Error, "'deleted' isn't a Status value, so Post.status can't hold it.")),
            S("migration-enum-missing-value", Migration, "values: [draft, published, archived]", "values: [draft, published]‸", Reports(DiagnosticCodes.TypeMismatch, DiagnosticSeverity.Error, "Add archived: Post.status is Status")),
            S("migration-enum-typo-value", Migration, "values: [draft, published, archived]", "values: [draft, publshed‸, archived]", All(Reports(DiagnosticCodes.TypeMismatch, DiagnosticSeverity.Error, "Did you mean published?"), ReportsCount(1), Offers("Change to published"))),
            S("migration-enum-default-in-model", Migration, "values: [draft, published, archived],\n      default: 'draft'", "values: [draft, published, archived, deleted‸],\n      default: 'deleted'", Reports(DiagnosticCodes.TypeMismatch, DiagnosticSeverity.Error, "'deleted' isn't a Status value")),
            // A column's type is the one its model field needs (Post.score: number).
            S("migration-type-not-the-models", Migration, "Field(name: 'score', type: number, default: 0)", "Field(name: 'score', type: int‸, default: 0)", All(Reports(DiagnosticCodes.TypeMismatch, DiagnosticSeverity.Error, "Post.score is number, so its column is type: number, not int."), Offers("Change to number"))),
            S("migration-enum-for-text-field", Migration, "Field(name: 'author', type: string, max: 80)", "Field(name: 'author', type: enum‸, values: [ada])", Reports(DiagnosticCodes.TypeMismatch, DiagnosticSeverity.Error, "Post.author is string, so its column is type: string, not enum.")),
            S("migration-unknown-table", Migration, "references: 'posts'", "references: 'post'‸", Reports(DiagnosticCodes.UnknownColumn)),
            // Kyle's reports of 30 November 2026: values the checker limits are offered while typing them.
            S("migration-references-in-quotes", Migration, "references: 'posts'", "references: '‸'", CompletesOnly("comments", "posts")),
            S("migration-references-partial", Migration, "references: 'posts'", "references: 'po‸'", Completes("posts")),
            S("migration-references-bare", Migration, "references: 'posts'", "references: ‸", c =>
            {
                CompletionItem item = c.Service.GetCompletions(c.Analysis, c.RequireCaret()).FirstOrDefault(i => i.Label == "posts");
                return item?.InsertText == "'posts'" ? null : $"expected posts written in quotes, got {item?.InsertText ?? "nothing"}";
            }),
            S("migration-references-hover-type", Migration, "references: 'posts'", "references: 'posts'‸", SignatureShows("references?: table")),
            Migration2("migration-step-table", "AddIndex(table: '‸', columns: [author])", CompletesOnly("comments", "posts")),
            Migration2("migration-drop-table", "DropTable(name: '‸')", CompletesOnly("comments", "posts")),
            Migration2("migration-rename-table", "RenameTable(from: '‸', to: 'articles')", CompletesOnly("comments", "posts")),
            Migration2("migration-step-unknown-table", "DropTable(name: 'po‸stz')", All(Reports(DiagnosticCodes.UnknownColumn, DiagnosticSeverity.Error, "Did you mean posts?"), Offers("Change to posts"))),
            Migration2("migration-table-dropped-above", "DropTable(name: 'comments')\n  AddField(table: 'comments'‸, name: 'x', type: int)", Reports(DiagnosticCodes.UnknownColumn)),
            Migration2("migration-table-after-sql", "Sql(up: 'CREATE TABLE logs (id int)')\n  DropTable(name: 'logs')‸", DoesNotReport(DiagnosticCodes.UnknownColumn)),
            S("db-table-names", Lib, "  $post = @find($author, $id)\n  $tags =", "  $post = @find($author, $id)\n  $rows = @db('‸')\n  echo $rows\n  $tags =", CompletesOnly("comments", "posts")),
            S("db-table-names-partial", Lib, "  $post = @find($author, $id)\n  $tags =", "  $post = @find($author, $id)\n  $rows = @db('po‸')\n  echo $rows\n  $tags =", Completes("posts")),
            Script("enum-argument-after-colon-space", "echo Post->where(status: ‸)", CompletesAfterTyping(" ", StatusValues)),
            S("migration-enum-values-empty", Migration, "values: [draft, published, archived]", "values: [‸]", CompletesOnly(StatusValues)),
            S("migration-enum-values-bracket-typed", Migration, "values: [draft, published, archived]", "values: [‸]", CompletesAfterTyping("[", StatusValues)),
            Migration2("migration-change-field-values", "ChangeField(table: 'posts', name: 'status', type: enum, values: [‸])", CompletesAfterTyping("[", StatusValues)),
            new EditorScenario("migration-later-file-values", "database/migrations/2026_12_01_000000_audit.kscript", null,
                "import KScript.Data\n\nMigration {\n  ChangeField(table: 'posts', name: 'status', type: enum, values: [‸])\n}\n", CompletesAfterTyping("[", StatusValues)),
            S("migration-enum-values-after-comma", Migration, "values: [draft, published, archived]", "values: [draft, published, ‸]", CompletesOnly("archived")),
            S("migration-enum-values-partial", Migration, "values: [draft, published, archived]", "values: [draft, published, arch‸]", CompletesOnly("archived")),
            S("migration-enum-values-hover", Migration, "values: [draft, published, archived]", "val‸ues: [draft, published, archived]", Hovers("Here: Post.status is Status, so the values are [draft, published, archived].")),
            S("argument-names-after-comma", Migration, "Field(name: 'likes', type: int, default: 0)", "Field(name: 'likes', type: int,‸)", CompletesAfterTyping(",", "default", "optional", "references")),
            S("argument-names-after-comma-space", Migration, "Field(name: 'likes', type: int, default: 0)", "Field(name: 'likes', type: int, ‸)", CompletesAfterTyping(" ", "default", "optional", "references")),
            S("argument-names-after-bracket-space", Migration, "Field(name: 'likes', type: int, default: 0)", "Field( ‸)", CompletesAfterTyping(" ", "name", "type")),
            S("trailing-comma-one-line", Migration, "Field(name: 'likes', type: int, default: 0)", "Field(name: 'likes', type: int, default: 0‸,)", All(Reports(DiagnosticCodes.MarkupSyntax, DiagnosticSeverity.Error, "Nothing follows this comma"), Offers("Remove the comma"))),
            S("trailing-comma-wrapped-list", Migration, "      default: 'draft'\n", "      default: 'draft',\n", ReportsNothing()),
            Script("trailing-comma-call", "echo 'a'->pad(5,)‸", ReportsError("Nothing follows this comma")),
            Script("trailing-comma-wrapped-call", "echo 'a'->pad(\n  5,\n)", DoesNotReport(DiagnosticCodes.ExpressionSyntax)),
            S("migration-field-twice", Migration, "    Field(name: 'likes', type: int, default: 0)\n", "    Field(name: 'likes', type: int, default: 0)\n    Field(name: 'likes', type: int)‸\n", Reports(DiagnosticCodes.DuplicateDeclaration)),
            S("number-compared-with-text", Tests, "expect($second.rank, equals: $first.rank + 1)", "expect($second.rank == '2'‸, equals: true)", Reports(DiagnosticCodes.TypeMismatch)),
            S("config-unknown-key", Controller, "  $found = @posts.find($author, $id)", "  $name = $config.app.nmae‸\n  echo $name\n  $found = @posts.find($author, $id)", Reports(DiagnosticCodes.UnknownField)),

            // No false, noisy or misleading reports.
            S("one-severity-for-unknown-fields", Lib, "$post->update(score: @score($post.id))", "$post->update(score: @score($post.idd))‸", Reports(DiagnosticCodes.UnknownField, DiagnosticSeverity.Error)),
            S("date-method-is-an-error", Lib, "  $post = @find($author, $id)\n  $tags =", "  $post = @find($author, $id)\n  $later = @now()->is(@today())‸\n  echo $later\n  $tags =", Reports(DiagnosticCodes.UnknownMethod, DiagnosticSeverity.Error, "A date has no ->is(). Did you mean")),
            S("middleware-typo", Routes, "Group(middleware: csrf)", "Group(middleware: crsf)‸", ReportsError("Did you mean csrf?")),
            S("middleware-typo-wording", Routes, "Group(middleware: csrf)", "Group(middleware: crsf)", c => c.Analysis.Diagnostics.Any(d => d.Message.Contains("Declare it with fn", StringComparison.Ordinal)) ? "suggests declaring a function for a middleware name" : null),
            S("bad-import-no-cascade", Lib, "import \"../types/link.kscript\"", "import \"../types/lnk.kscript\"", ReportsCount(1)),
            S("unknown-type-names-its-file", Post, "status: Status = 'draft'", "status: Statsu = 'draft'‸", Reports(DiagnosticCodes.InvalidAttributeValue, message: "Did you mean Status")),
            S("unknown-type-no-cascade", Post, "status: Status = 'draft'", "status: Statsu = 'draft'", ReportsCount(1)),
            S("retired-length-one-message", Lib, "$post.links->count()", "$post.links->length", ReportsCount(1)),
            S("half-typed-if-no-cascade", Lib, "  if $found != null and $found >= 0 {", "  if \n  if $found != null and $found >= 0 {", ReportsCount(1)),
            S("unrouted-controller-actions", "controllers/drafts.kscript", null, "import KScript.Http\n\n/// GET /drafts\nfn index() => 'drafts'\n\n/// POST /drafts\nfn store() => 'stored'\n", All(Reports(DiagnosticCodes.UnusedFunction, message: "No route reaches index yet"), NeverOffers("Remove the function"))),

            // Hover, definition, references and rename.
            S("hover-migration-name-is-string", Migration, "Field(name: 'author'", "Field(na‸me: 'author'", Hovers("**name** (string, required)")),
            S("hover-migration-values-is-a-list", Migration, "      values: [", "      val‸ues: [", Hovers("**values** (string[])")),
            S("hover-function", Lib, "$post->update(score: @score($post.id))", "$post->update(score: @sc‸ore($post.id))", Hovers("@score(seed: int)")),
            S("definition-function", Lib, "$post->update(score: @score($post.id))", "$post->update(score: @sc‸ore($post.id))", Defines(Lib, 35)),
            S("definition-enum", Post, "status: Status", "status: Sta‸tus", Defines("types/status.kscript", 2)),
            Script("hover-declared-enum", "fn pick(): Status => Status.draft\nc‸ = @pick()\necho $c", Hovers("Status")),
            S("hover-model-field-types", Lib, "  $post = @find($author, $id)\n  $tags =", "  $post = @find($author, $id)\n  echo $po‸st\n  $tags =", All(Hovers("status: Status"), Hovers("rank: int"))),
            S("hover-field", Lib, "$post.links->count()", "$post.li‸nks->count()", Hovers("links: Link[]")),
            S("definition-field", Lib, "$post.links->count()", "$post.li‸nks->count()", Defines(Post, 15)),
            S("definition-query-column", Lib, "Post->where(author: $author)->order_by(rank)", "Post->where(aut‸hor: $author)->order_by(rank)", Defines(Post, 8)),
            S("references-model-field", Post, "  title: string(max: 200)", "  ti‸tle: string(max: 200)", FindsReferences(3)),
            S("rename-model-field", Post, "  rank: int(min: 0)", "  ra‸nk: int(min: 0)", Renames(4)),
            S("hover-native-type", Tag, "name: string(min: 1", "name: str‸ing(min: 1", Hovers("string")),
            S("rename-function", Lib, "fn score(seed: int)", "fn sc‸ore(seed: int)", Renames(2)),

            // Enter writes each argument in the form its type takes (30 November 2026: Index wrote columns: "").
            S("enter-index-writes-a-list", Migration, "    Index(columns: [author])\n", "    Index(columns: [author])\n    Inde‸\n", Expect.All(EnterWrites(null, "Index", "Index(columns: [$1])"), EnterSuggestsAgain("Index"))),
            S("enter-key-writes-a-list", Migration, "    Index(columns: [author])\n", "    Index(columns: [author])\n    Ke‸\n", EnterWrites(null, "Key", "Key(columns: [$1])")),
            S("enter-field-writes-text-and-type-choice", Migration, "    Index(columns: [author])\n", "    Index(columns: [author])\n    Fiel‸\n",
                EnterWrites(null, "Field", "Field(name: '$1', type: ${2|string,int,number,bool,date,email,handle,uuid,password,json,enum|})")),
            S("enter-drop-table-writes-single-quotes", Migration, "  CreateTable(name: 'comments') {", "  DropT‸\n  CreateTable(name: 'comments') {", EnterWrites(null, "DropTable", "DropTable(name: '$1')")),
            S("enter-columns-argument-writes-a-list", Migration, "    Index(columns: [author])", "    Index(col‸)", Expect.All(EnterWrites(null, "columns", "columns: [$1]"), EnterSuggestsAgain("columns"))),
            S("enter-columns-argument-after-paren", Migration, "    Index(columns: [author])", "    Index(‸)", EnterWrites("(", "columns", "columns: [$1]")),
            S("enter-unique-flag-is-bare", Migration, "    Index(columns: [author])", "    Index(columns: [author], ‸)", EnterWrites(" ", "unique", "unique")),
            S("enter-unique-flag-while-typing", Migration, "    Index(columns: [author])", "    Index(columns: [author], uni‸)", EnterWrites(null, "unique", "unique")),
            S("enter-type-argument-offers-a-choice", Migration, "Field(name: 'rank', type: int, default: 1)", "Field(name: 'rank', ty‸)", EnterWrites(null, "type", "type: ${1|string,int,number,bool,date,email,handle,uuid,password,json,enum|}")),
            S("enter-references-argument-single-quotes", Migration, "Field(name: 'likes', type: int, default: 0)", "Field(name: 'likes', type: int, refer‸)", Expect.All(EnterWrites(null, "references", "references: '$1'"), EnterSuggestsAgain("references"))),
            S("enter-route-path-is-a-slash-path", Routes, "  Group(middleware: csrf) {", "  Ge‸\n  Group(middleware: csrf) {", EnterWrites(null, "Get", "Get(path: /$1) {\n\t$0\n}")),

            // Hover examples are written as the file is, and highlighted by the file's own grammar.
            S("hover-index-example-is-current-code", Migration, "    Index(columns: [author])", "    Ind‸ex(columns: [author])",
                Expect.All(Hovers("```kscript-code\nimport KScript.Data\n\nMigration {\n  CreateTable(name: 'orders') {"), Hovers("Field(name: 'status', type: string)"), HoverOmits("\"orders\""), HoverOmits("```kscript\n"))),
            new EditorScenario("hover-index-example-in-xml-is-xml", "lib/scratch.ks.xml", null,
                "<kscript>\n  <import package=\"KScript.Data\" />\n  <KScript.Migration>\n    <CreateTable name=\"a\">\n      <Field name=\"id\" type=\"int\" />\n      <Ind‸ex columns=\"id\" />\n    </CreateTable>\n  </KScript.Migration>\n</kscript>\n",
                Expect.All(Hovers("```kscript\n<KScript.Migration>"), HoverOmits("```xml"))),

            // Colours.
            S("named-argument-colour", Lib, "fn list(author: string) => Post->where(author: $author)", "fn list(author: string) => Post->where(‸author: $author)", Colours("author: $author", SemanticTokenType.Property)),
            S("model-receiver-colour", Lib, "fn list(author: string) => Post->where", "fn list(author: string) => ‸Post->where", Colours("Post", SemanticTokenType.Type)),
            S("tokens-never-overlap", Controller, null, null, TokensDoNotOverlap()),
            S("migration-enum-type-coloured", Migration, "      type: enum,", "      ‸type: enum,", Colours("enum", SemanticTokenType.Type)),
            S("migration-number-type-coloured", Migration, "Field(name: 'score', type: number", "‸Field(name: 'score', type: number", Colours("number", SemanticTokenType.Type)),
            S("migration-calls-coloured", Migration, "    Index(columns: [author])", "    ‸Index(columns: [author])", Colours("Index", SemanticTokenType.Function)),

            // Inlay hints.
            S("no-hint-on-typed-field", Post, "  tags: Tag[] = []", "  ta‸gs: Tag[] = []", HintsNothing()),
            S("hint-spells-lists-like-the-code", Lib, "  $tags = $post.tags", "  ta‸gs = $post.tags", Hints(": Tag[]")),

            // Quick fixes.
            S("fix-typo-enum", Tests, "status: 'published')", "status: 'publshed‸')", Offers("Change to published")),
            S("fix-add-import", Lib, "import \"../types/link.kscript\"\n", "", c => c.Analysis.Diagnostics.Any(d => d.Fixes?.Any(f => f.Title.Contains("link.kscript", StringComparison.Ordinal)) == true) ? null : "no fix imports types/link.kscript"),
        }).ToList();
    }
}

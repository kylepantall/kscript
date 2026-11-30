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

        private const string Typed = "PR 1: typed core";
        private const string ExpectedType = "PR 2: expected-type map";
        private const string Completion = "PR 3: completion by context";
        private const string Policy = "PR 4: diagnostic policy";
        private const string Members = "PR 5: fields as symbols";
        private const string Colours = "PR 6: colours from the analysis";
        private const string DataConfig = "PR 8: migrations and config";

        private static readonly string[] StatusValues = { "draft", "published", "archived" };
        private static readonly string[] QuotedStatusValues = { "'draft'", "'published'", "'archived'" };

        private static EditorScenario S(string id, string file, string find, string replace, EditorCheck check) =>
            new EditorScenario(id, file, find, replace, check);

        /// <summary>A script of its own in the project (a scratch file next to lib/), with the fixture's types imported.</summary>
        private static EditorScenario Script(string id, string body, EditorCheck check) =>
            new EditorScenario(id, "lib/scratch.kscript", null,
                "import KScript.Data\nimport \"../models/post.kscript\"\nimport \"../types/status.kscript\"\nimport \"../types/tag.kscript\"\n\n" + body + "\n", check);

        public static IReadOnlyList<EditorScenario> All { get; } = new List<EditorScenario>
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
            S("enum-param-default", Card, "fn mark(status: Status = draft)", "fn mark(status: Status = ‸)", CompletesOnly(StatusValues)).Until(ExpectedType),
            S("enum-argument-quoted", Lib, "status: 'draft')->update", "status: '‸')->update", CompletesOnly(StatusValues)).Until(ExpectedType),
            S("enum-argument-own-function", Tests, "status: 'published')", "status: '‸')", CompletesOnly(StatusValues)).Until(ExpectedType),
            S("enum-argument-bare", Tests, "status: 'published')", "status: ‸)", CompletesFirst(StatusValues)).Until(Completion),
            S("record-keys-in-list-default", Post, "tags: Tag[] = []", "tags: Tag[] = [{ ‸ }]", CompletesOnly("name:", "pinned:")).Until(ExpectedType),
            S("model-keys-in-list-default", Post, "comments: Comment[]", "comments: Comment[] = [{‸}]", CompletesNone("$tags", "$links", "$comments")).Until(ExpectedType),
            S("record-keys-in-push", Lib, "->push({ name: $name, pinned: false })", "->push({ ‸ })", Completes("name:", "pinned:")).Until(ExpectedType),
            S("record-constructor-fields", Lib, "Link(id: @uuid(), label: $label->trim(), url: $url->trim())", "Link(‸)", CompletesOnly("id:", "label:", "url:")).Until(Completion),
            S("record-constructor-signature", Lib, "Link(id: @uuid(), label: $label->trim(), url: $url->trim())", "Link(‸)", SignatureShows("url")).Until(Completion),
            S("update-columns", Lib, "$post->update(score: @score($post.id))", "$post->update(‸)", Completes("title:", "body:", "status:", "tags:")).Until(ExpectedType),
            S("create-skips-generated-columns", Lib, "    rank: $top + 1\n", "    rank: $top + 1,\n    ‸\n", All(Completes("body:", "tags:"), CompletesNone("id:", "created_at:", "deleted_at:"))).Until(ExpectedType),
            S("where-columns-first", Lib, "Post->where(author: $author)->order_by(rank)", "Post->where(‸)->order_by(rank)", CompletesFirst("author:", "title:", "body:", "rank:", "score:", "status:", "tags:", "links:", "id:", "created_at:", "updated_at:", "deleted_at:")).Until(Completion),
            S("lambda-item-in-find-index", Lib, "fn(t) => $t.name == $name", "fn(t) => $t.‸ == $name", CompletesOnly("name", "pinned")).Until(Typed),
            S("config-keys", Controller, "  found = @posts.find($author, $id)", "  name = $config.‸\n  found = @posts.find($author, $id)", Completes("app", "features", "database", "cache")).Until(DataConfig),
            S("view-names", Controller, "@view('posts',", "@view('‸',", CompletesOnly("posts")).Until(Completion),
            S("catch-error-types", Tests, "catch ModelNotFound =>", "catch ‸ =>", All(Completes("ModelNotFound", "Validation"), CompletesNone("$ann", "@posts"))).Until(Completion),
            S("routes-block-statements", Routes, "  Group(middleware: csrf) {", "  ‸\n  Group(middleware: csrf) {", All(Completes("Get", "Post", "Group"), CompletesNone("echo", "enum", "import", "model"))).Until(Completion),
            S("test-block-statements", Tests, "  expect(Post->count(), equals: 2)", "  expect(Post->count(), equals: 2)\n  ‸", CompletesNone("test", "describe", "model", "Migration", "import")).Until(Completion),
            S("migration-block-statements", Migration, "    Index(columns: [author])", "    ‸\n    Index(columns: [author])", CompletesOnly("Field", "Index", "Key")),
            S("model-methods-first", Lib, "$post->update(score:", "$post->‸update(score:", CompletesFirst("update", "save", "delete")).Until(Completion),
            S("enum-is-not-a-map", Card, "Status->keys()", "Status->‸", CompletesNone("set", "merge", "deep_merge")).Until(Typed),
            S("component-tag-props", Card, "    <article class=\"card\"", "    <post-card ‸ />\n    <article class=\"card\"", Completes("author", "post-id")),
            S("component-call-target", Card, "@on-dblclick(call: $toggle)", "@on-dblclick(call: $‸)", Completes("toggle", "mark")).Until(Completion),
            S("event-fields", Card, "@on-dblclick(call: $toggle)", "@on-click(set: $open, to: $event.‸)", Completes("x", "y")).Until(Completion),
            S("config-driver-values", Config, "cache: { store: $testing ? 'memory' : 'file', ttl: 5m }", "cache: { store: '‸', ttl: 5m }", Completes("memory", "file")).Until(DataConfig),
            S("expect-snippet-positional", Tests, "  expect($found, equals: 'missing')", "  exp‸", c =>
            {
                CompletionItem item = c.Service.GetCompletions(c.Analysis, c.RequireCaret()).FirstOrDefault(i => i.Label == "expect");
                return item?.InsertText?.Contains("value:", StringComparison.Ordinal) == true ? $"the snippet names the first argument: {item.InsertText}" : null;
            }).Until(Policy),

            // Completion that already works and must keep working.
            S("field-access", Lib, "$post.links->count()", "$post.‸links->count()", Completes("title", "status", "tags", "links")),
            S("route-handlers", Routes, "to: @posts.index,", "to: @posts.‸,", CompletesOnly("index", "show")),
            S("middleware-names", Routes, "Group(middleware: csrf)", "Group(middleware: ‸)", Completes("auth", "csrf", "guest")),
            S("index-columns", Post, "index: [author]", "index: [‸]", Completes("author", "title", "rank")),
            S("for-loop-item", Card, "@class(pinned: $t.pinned)", "@class(pinned: $t.‸)", CompletesOnly("name", "pinned")),

            // Errors that must be reported.
            S("enum-field-default-wrong", Post, "status: Status = 'draft'", "status: Status = 'r‸'", Reports(DiagnosticCodes.InvalidTypedValue, DiagnosticSeverity.Error)).Until(ExpectedType),
            S("number-field-default-below-min", Post, "rank: int(min: 0) = 1", "rank: int(min: 0) = -5‸", ReportsError()).Until(ExpectedType),
            S("number-field-default-text", Post, "score: number(min: 0) = 0", "score: number(min: 0) = 'abc'‸", ReportsError()).Until(ExpectedType),
            S("record-unknown-key-in-default", Post, "tags: Tag[] = []", "tags: Tag[] = [{ nmae: 'x' }]‸", Reports(DiagnosticCodes.UnknownField, message: "Did you mean name?")).Until(ExpectedType),
            S("enum-param-default-wrong", Card, "fn mark(status: Status = draft)", "fn mark(status: Status = drat‸)", ReportsError()).Until(ExpectedType),
            S("enum-argument-wrong", Tests, "status: 'published')", "status: 'publshed')‸", Reports(DiagnosticCodes.InvalidArgumentValue)).Until(ExpectedType),
            Script("record-for-number", "first: Tag = 5‸\necho $first", ReportsError()).Until(Typed),
            S("text-for-a-list-parameter", Lib, "  post = @find($author, $id)\n  tags =", "  post = @find($author, $id)\n  @link($author, $id, 42)\n  bad = @tag($author, $id, [1])‸\n  tags =", ReportsError()).Until(Typed),
            S("wrong-return-type", Lib, "fn score(seed: int) => ($seed * 7) % 10", "fn score(seed: int): Status => 'nope'‸", ReportsError()).Until(Typed),
            Script("unknown-enum-member", "echo Status.publishd‸", ReportsError()).Until(Typed),
            S("instance-update-column", Lib, "$post->update(score: @score($post.id))", "$post->update(scor: @score($post.id))‸", Reports(DiagnosticCodes.UnknownColumn)).Until(ExpectedType),
            S("missing-view", Controller, "@view('posts',", "@view('post',‸", ReportsError()).Until(ExpectedType),
            S("route-parameter-mismatch", Routes, "Get(path: /posts/{author}/{id}, to: @posts.show)", "Get(path: /posts/{author}/{post_id}, to: @posts.show)‸", ReportsError()).Until(ExpectedType),
            S("component-unknown-prop", View, "post-id=\"{$p.id}\" />", "post-idd=\"{$p.id}\" />‸", ReportsError()).Until(ExpectedType),
            S("component-missing-prop", View, " post-id=\"{$p.id}\" />", " />‸", ReportsError()).Until(ExpectedType),
            S("type-rule-unknown", Tag, "name: string(min: 1, max: 40)", "name: string(min: 1, maxx: 40)‸", ReportsError()).Until(ExpectedType),
            S("type-rule-wrong-kind", Tag, "name: string(min: 1, max: 40)", "name: string(min: 'a', max: 40)‸", ReportsError()).Until(ExpectedType),
            S("migration-default-type", Migration, "Field(name: 'score', type: number, default: 0)", "Field(name: 'score', type: number, default: 'abc')‸", ReportsError()).Until(DataConfig),
            S("migration-enum-default", Migration, "      default: 'draft'\n", "      default: 'red'‸\n", ReportsError()).Until(DataConfig),
            S("migration-unknown-table", Migration, "references: 'posts'", "references: 'post'‸", Reports(DiagnosticCodes.UnknownColumn)).Until(DataConfig),
            S("migration-field-twice", Migration, "    Field(name: 'likes', type: int, default: 0)\n", "    Field(name: 'likes', type: int, default: 0)\n    Field(name: 'likes', type: int)‸\n", Reports(DiagnosticCodes.DuplicateDeclaration)).Until(DataConfig),
            S("number-compared-with-text", Tests, "expect($second.rank, equals: $first.rank + 1)", "expect($second.rank == '2'‸, equals: true)", Reports(DiagnosticCodes.TypeMismatch)).Until(Typed),
            S("config-unknown-key", Controller, "  found = @posts.find($author, $id)", "  name = $config.app.nmae‸\n  echo $name\n  found = @posts.find($author, $id)", Reports(DiagnosticCodes.UnknownField)).Until(DataConfig),

            // No false, noisy or misleading reports.
            S("one-severity-for-unknown-fields", Lib, "$post->update(score: @score($post.id))", "$post->update(score: @score($post.idd))‸", Reports(DiagnosticCodes.UnknownField, DiagnosticSeverity.Error)).Until(Policy),
            S("date-method-is-an-error", Lib, "  post = @find($author, $id)\n  tags =", "  post = @find($author, $id)\n  later = @now()->add(days: 1)‸\n  echo $later\n  tags =", Reports(DiagnosticCodes.UnknownMethod, DiagnosticSeverity.Error, "add_days")).Until(Policy),
            S("middleware-typo", Routes, "Group(middleware: csrf)", "Group(middleware: crsf)‸", ReportsError("Did you mean csrf?")).Until(Policy),
            S("middleware-typo-wording", Routes, "Group(middleware: csrf)", "Group(middleware: crsf)", c => c.Analysis.Diagnostics.Any(d => d.Message.Contains("Declare it with fn", StringComparison.Ordinal)) ? "suggests declaring a function for a middleware name" : null).Until(Policy),
            S("bad-import-no-cascade", Lib, "import \"../types/link.kscript\"", "import \"../types/lnk.kscript\"", ReportsCount(1)).Until(Policy),
            S("unknown-type-names-its-file", Post, "status: Status = 'draft'", "status: Statsu = 'draft'‸", Reports(DiagnosticCodes.InvalidAttributeValue, message: "Did you mean Status")).Until(Policy),
            S("unknown-type-no-cascade", Post, "status: Status = 'draft'", "status: Statsu = 'draft'", ReportsCount(1)).Until(Policy),
            S("retired-length-one-message", Lib, "$post.links->count()", "$post.links->length", ReportsCount(1)).Until(Policy),
            S("half-typed-if-no-cascade", Lib, "  if $found != null and $found >= 0 {", "  if \n  if $found != null and $found >= 0 {", ReportsCount(1)).Until(Policy),
            S("controller-actions-are-used", "controllers/drafts.kscript", null, "import KScript.Http\n\n/// GET /drafts\nfn index() => 'drafts'\n\n/// POST /drafts\nfn store() => 'stored'\n", All(DoesNotReport(DiagnosticCodes.UnusedFunction), NeverOffers("Remove the function"))).Until(Policy),

            // Hover, definition, references and rename.
            S("hover-function", Lib, "$post->update(score: @score($post.id))", "$post->update(score: @sc‸ore($post.id))", Hovers("@score(seed: int)")),
            S("definition-function", Lib, "$post->update(score: @score($post.id))", "$post->update(score: @sc‸ore($post.id))", Defines(Lib, 35)),
            S("definition-enum", Post, "status: Status", "status: Sta‸tus", Defines("types/status.kscript", 2)),
            Script("hover-declared-enum", "fn pick(): Status => Status.draft\nc‸ = @pick()\necho $c", Hovers("Status")).Until(Typed),
            S("hover-model-field-types", Lib, "  post = @find($author, $id)\n  tags =", "  post = @find($author, $id)\n  echo $po‸st\n  tags =", All(Hovers("status: Status"), Hovers("rank: int"))).Until(Typed),
            S("hover-field", Lib, "$post.links->count()", "$post.li‸nks->count()", Hovers("links: Link[]")).Until(Typed),
            S("definition-field", Lib, "$post.links->count()", "$post.li‸nks->count()", Defines(Post, 15)).Until(Members),
            S("definition-query-column", Lib, "Post->where(author: $author)->order_by(rank)", "Post->where(aut‸hor: $author)->order_by(rank)", Defines(Post, 8)).Until(Members),
            S("references-model-field", Post, "  title: string(max: 200)", "  ti‸tle: string(max: 200)", FindsReferences(3)).Until(Members),
            S("rename-model-field", Post, "  rank: int(min: 0)", "  ra‸nk: int(min: 0)", Renames(4)).Until(Members),
            S("hover-native-type", Tag, "name: string(min: 1", "name: str‸ing(min: 1", Hovers("string")).Until(Members),
            S("rename-function", Lib, "fn score(seed: int)", "fn sc‸ore(seed: int)", Renames(2)),

            // Colours.
            S("named-argument-colour", Lib, "fn list(author: string) => Post->where(author: $author)", "fn list(author: string) => Post->where(‸author: $author)", Colours("author: $author", SemanticTokenType.Parameter)).Until(Colours),
            S("model-receiver-colour", Lib, "fn list(author: string) => Post->where", "fn list(author: string) => ‸Post->where", Colours("Post", SemanticTokenType.Type)).Until(Colours),
            S("tokens-never-overlap", Controller, null, null, TokensDoNotOverlap()).Until(Colours),
            S("migration-calls-coloured", Migration, "    Index(columns: [author])", "    ‸Index(columns: [author])", Colours("Index", SemanticTokenType.Function)).Until(Colours),

            // Inlay hints.
            S("no-hint-on-typed-field", Post, "  tags: Tag[] = []", "  ta‸gs: Tag[] = []", HintsNothing()).Until(Typed),
            S("hint-spells-lists-like-the-code", Lib, "  tags = $post.tags", "  ta‸gs = $post.tags", Hints(": Tag[]")).Until(Typed),

            // Quick fixes.
            S("fix-typo-enum", Tests, "status: 'published')", "status: 'publshed‸')", Offers("Change to published")).Until(ExpectedType),
            S("fix-add-import", Lib, "import \"../types/link.kscript\"\n", "", c => c.Analysis.Diagnostics.Any(d => d.Fixes?.Any(f => f.Title.Contains("link.kscript", StringComparison.Ordinal)) == true) ? null : "no fix imports types/link.kscript"),
        };
    }
}

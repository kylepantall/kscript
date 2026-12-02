using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Tests
{
    /// <summary>Fixes and renames that reach other files: moving a type to its own file, importing project types, renaming files.</summary>
    public sealed class FileOperationTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "kscript-file-ops-" + Guid.NewGuid().ToString("N"));
        private readonly LanguageService service = new LanguageService();

        public FileOperationTests() => Write("kscript.json", "{}");

        public void Dispose() => Directory.Delete(root, recursive: true);

        private string Write(string name, string text)
        {
            string path = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
            return path;
        }

        private DocumentAnalysis Analyze(string name) => service.Analyze(File.ReadAllText(Path.Combine(root, name)), Path.Combine(root, name));

        private static string Apply(string text, IEnumerable<TextChange> changes)
        {
            foreach (TextChange c in changes.OrderByDescending(c => c.Span.Start))
                text = text.Substring(0, c.Span.Start) + c.NewText + text.Substring(c.Span.End);
            return text;
        }

        [Fact]
        public void A_second_type_moves_to_its_own_file_and_every_user_imports_it()
        {
            string order = "import KScript.Data\n\nmodel Order {\n  status: OrderStatus = 'open'\n}\n\n/// Where an order is.\nenum OrderStatus { open, paid }\n";
            Write("models/order.kscript", order);
            Write("main.kscript", "import \"models/order.kscript\"\n\necho OrderStatus.paid\n");
            Write("other.kscript", "echo 'nothing'\n");

            DocumentAnalysis a = Analyze("models/order.kscript");
            Diagnostic d = Assert.Single(a.Diagnostics, x => x.Code == DiagnosticCodes.OneTypePerFile);
            (Diagnostic _, QuickFix fix) = Assert.Single(service.GetQuickFixes(a, d.Span));
            Assert.Equal("Move OrderStatus to types/order-status.kscript", fix.Title);

            FileChange created = Assert.Single(fix.Files, f => f.Kind == FileChangeKind.Create);
            Assert.Equal(Path.Combine(root, "types", "order-status.kscript"), created.Path);
            // The new file keeps only the imports it uses: an enum needs no KScript.Data.
            Assert.Equal("/// Where an order is.\nenum OrderStatus { open, paid }\n", created.Contents);

            string left = Apply(order, fix.Changes);
            Assert.Equal("import KScript.Data\nimport \"../types/order-status.kscript\"\n\nmodel Order {\n  status: OrderStatus = 'open'\n}\n", left);

            FileChange user = Assert.Single(fix.Files, f => f.Kind == FileChangeKind.Edit);
            Assert.Equal(Path.Combine(root, "main.kscript"), user.Path);
            Assert.Equal("import \"models/order.kscript\"\nimport \"types/order-status.kscript\"\n\necho OrderStatus.paid\n", Apply(File.ReadAllText(user.Path), user.Changes));
        }

        [Fact]
        public void A_type_inside_a_component_can_move_out_and_a_file_that_needs_it_can_ask()
        {
            string card = "import KScript.Web\n\ntype NoteCard extends Component {\n  construct({ draft: Draft })\n\n  type Draft {\n    title: string\n  }\n\n  fn render() => ```html\n    <p>{$draft.title}</p>\n    ```\n}\n";
            Write("_components/note-card.kscript", card);
            DocumentAnalysis a = Analyze("_components/note-card.kscript");
            QuickFix move = Assert.Single(service.GetCodeActions(a, new TextSpan(card.IndexOf("Draft {", StringComparison.Ordinal), 1)), f => f.Moves == "Draft");
            Assert.Equal("Move Draft to types/draft.kscript", move.Title);
            Assert.Equal("type Draft {\n  title: string\n}\n", Assert.Single(move.Files, f => f.Kind == FileChangeKind.Create).Contents);
            Assert.Contains("import \"../types/draft.kscript\"", Apply(card, move.Changes));
            Assert.DoesNotContain("type Draft", Apply(card, move.Changes));

            Write("main.kscript", "import \"_components/note-card.kscript\"\n\n$d = Draft({ title: 'x' })\necho $d.title\n");
            DocumentAnalysis user = Analyze("main.kscript");
            Diagnostic d = Assert.Single(user.Diagnostics, x => x.Message.Contains("inside the component NoteCard", StringComparison.Ordinal));
            QuickFix fix = d.Fixes.First();
            Assert.Equal("Move Draft to types/draft.kscript", fix.Title);
            Assert.Equal(Path.Combine(root, "_components", "note-card.kscript"), Assert.Single(fix.Files, f => f.Kind == FileChangeKind.Edit).Path);
            Assert.Contains("import \"types/draft.kscript\"", Apply(File.ReadAllText(Path.Combine(root, "main.kscript")), fix.Changes));
        }

        [Fact]
        public void A_project_type_that_is_not_imported_has_an_import_fix_and_completes_with_its_import()
        {
            Write("models/post.kscript", "import KScript.Data\n\nmodel Post {\n  title: string\n}\n");
            Write("controllers/posts.kscript", "fn show(post: Post) => $post.title\n");
            DocumentAnalysis a = Analyze("controllers/posts.kscript");
            QuickFix fix = a.Diagnostics.SelectMany(d => d.Fixes).First(f => f.Title.StartsWith("Import", StringComparison.Ordinal));
            Assert.Equal("Import models/post.kscript", fix.Title);
            Assert.Equal("import \"../models/post.kscript\"\n\nfn show(post: Post) => $post.title\n", Apply(File.ReadAllText(Path.Combine(root, "controllers/posts.kscript")), fix.Changes));

            string text = "$x = Po";
            string path = Write("main.kscript", text);
            var items = service.GetCompletions(service.Analyze(text, path), text.Length);
            CompletionItem post = Assert.Single(items, i => i.Label == "Post");
            Assert.Equal("import \"models/post.kscript\"\n\n", Assert.Single(post.AdditionalEdits).NewText);
        }

        [Fact]
        public void A_package_command_completes_with_its_import()
        {
            string text = "$x = @";
            string path = Write("main.kscript", text);
            CompletionItem read = Assert.Single(service.GetCompletions(service.Analyze(text, path), text.Length), i => i.Label == "read_text");
            Assert.Equal("import KScript.IO\n", Assert.Single(read.AdditionalEdits).NewText);
        }

        [Fact]
        public void Moving_a_file_updates_the_imports_that_point_at_it_and_out_of_it()
        {
            Write("lib/money.kscript", "import \"../types/rate.kscript\"\n\nfn total() => 1\n");
            Write("types/rate.kscript", "type Rate {\n  value: number\n}\n");
            Write("main.kscript", "import \"lib/money.kscript\"\n\necho @total()\n");
            var edits = service.RenameFileEdits(new[] { (Path.Combine(root, "lib/money.kscript"), Path.Combine(root, "lib/finance/money.kscript")) });
            Assert.Contains(edits, e => e.Path == Path.Combine(root, "main.kscript") && e.Change.NewText == "lib/finance/money.kscript");
            Assert.Contains(edits, e => e.Path == Path.Combine(root, "lib", "money.kscript") && e.Change.NewText == "../../types/rate.kscript");
            Assert.Equal(2, edits.Count);
        }

        [Fact]
        public void Renaming_a_type_renames_its_file_and_a_component_s_tags()
        {
            string card = "import KScript.Web\n\ntype NoteCard extends Component {\n  fn render() => ```html\n    <p>Hi</p>\n    ```\n}\n";
            Write("_components/note-card.kscript", card);
            Write("index.html", "<note-card></note-card>\n<note-card />\n");
            DocumentAnalysis a = Analyze("_components/note-card.kscript");
            RenameResult result = service.Rename(a, card.IndexOf("NoteCard", StringComparison.Ordinal), "MemoCard");
            Assert.Null(result.Error);
            Assert.Equal((Path.Combine(root, "_components", "note-card.kscript"), Path.Combine(root, "_components", "memo-card.kscript")), Assert.Single(result.FileRenames));
            Assert.Equal(3, result.OtherFileChanges.Count(c => c.Path == Path.Combine(root, "index.html") && c.Change.NewText == "memo-card"));

            Write("types/order-status.kscript", "enum OrderStatus { open, paid }\n");
            string main = "import \"types/order-status.kscript\"\n\necho OrderStatus.paid\n";
            Write("main.kscript", main);
            RenameResult renamed = service.Rename(Analyze("main.kscript"), main.IndexOf("OrderStatus", StringComparison.Ordinal), "State");
            Assert.Equal(Path.Combine(root, "types", "state.kscript"), Assert.Single(renamed.FileRenames).NewPath);
            Assert.Contains(renamed.Changes, c => c.NewText == "types/state.kscript");
        }
    }
}

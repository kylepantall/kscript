using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Syntax;

namespace KScript.Language.Tests
{
    /// <summary>
    /// Method chains keep their type: <c>@db('posts')->find(1)</c> is a row of posts, so the editor offers a row's
    /// methods and fields after it, and flags a date method called on it.
    /// </summary>
    public class ChainTypingTests
    {
        private static readonly LanguageService Service = new LanguageService();

        private const string Posts = "import KScript.Data\n\nmodel Post {\n  title: string\n  views: int\n}\n\n";

        private static List<CompletionItem> Complete(string textWithCaret, string path = "test.kscript", string trigger = null)
        {
            (string text, int offset) = TestHelpers.WithCaret(textWithCaret);
            return Service.GetCompletions(Service.Analyze(text, path), offset, trigger);
        }

        private static List<string> Labels(string textWithCaret, string trigger, string path = "test.kscript") =>
            Complete(textWithCaret, path, trigger).Select(i => i.Label).ToList();

        private static List<Diagnostic> Problems(string text, string path = "test.kscript") =>
            Service.Analyze(text, path).Diagnostics.Where(d => d.Code != "KS6003").ToList();

        [Fact]
        public void A_row_from_a_table_query_offers_map_methods_not_every_types()
        {
            List<string> labels = Labels("import KScript.Data\n@db('posts')->find(1)->‸", ">");

            Assert.Contains("keys", labels);
            Assert.Contains("has", labels);
            Assert.Contains("convert", labels);
            Assert.DoesNotContain("start_of", labels);
            Assert.DoesNotContain("upper", labels);
            Assert.DoesNotContain("where", labels);
        }

        [Fact]
        public void A_row_has_the_columns_of_the_model_whose_table_it_is()
        {
            List<CompletionItem> fields = Complete(Posts + "@db('posts')->find(1).‸", trigger: ".");

            Assert.Contains(fields, f => f.Label == "title" && f.Detail == "string");
            Assert.Contains(fields, f => f.Label == "views");
            Assert.Contains(fields, f => f.Label == "id");
            Assert.Contains("title", Labels(Posts + "@db('posts')->where(views: 1)->first().‸", "."));
            Assert.Contains("title", Labels(Posts + "for p in @db('posts')->get() {\n  echo $p.‸\n}", "."));
        }

        [Fact]
        public void A_model_with_its_own_table_name_types_that_table()
        {
            const string Text = "import KScript.Data\n\nmodel Note(table: 'board_notes') {\n  body: string\n}\n\n@db('board_notes')->find(1).‸";

            Assert.Contains("body", Labels(Text, "."));
        }

        [Fact]
        public void One_column_of_a_row_has_that_columns_type()
        {
            Assert.Contains("upper", Labels(Posts + "@db('posts')->value(title)->‸", ">"));
            Assert.DoesNotContain("upper", Labels(Posts + "@db('posts')->value(views)->‸", ">"));
            Assert.Contains("upper", Labels(Posts + "@db('posts')->pluck(title)->first()->‸", ">"));
        }

        [Fact]
        public void A_table_of_no_known_columns_still_gives_maps()
        {
            Assert.Empty(Complete("import KScript.Data\n@db('posts')->find(1).‸", trigger: "."));
            Diagnostic wrong = Assert.Single(Problems("import KScript.Data\n$x = @db('posts')->find(1)->is_same(@today())\n"));
            Assert.Equal(DiagnosticCodes.TypeMismatch, wrong.Code);
            Assert.Contains("works on dates, but this value is a map", wrong.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void Model_methods_on_a_row_are_flagged()
        {
            Diagnostic wrong = Assert.Single(Problems(Posts + "$x = @db('posts')->first()->save()\n"));
            Assert.Equal(DiagnosticCodes.TypeMismatch, wrong.Code);
            Assert.Contains("this value is a map", wrong.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void A_call_of_no_known_type_offers_only_what_every_value_has()
        {
            List<string> labels = Labels("import KScript.Data\n@sql('select 1')->‸", ">");

            Assert.Contains("convert", labels);
            Assert.DoesNotContain("start_of", labels);
            Assert.DoesNotContain("upper", labels);
            // A variable of no known type holds whatever the script puts in it, so it keeps every method.
            Assert.Contains("upper", Labels("fn f(x) {\n  $x->‸\n}", ">"));
        }

        [Fact]
        public void Model_queries_keep_their_records()
        {
            List<string> labels = Labels(Posts + "Post->find(1)->‸", ">");

            Assert.Contains("save", labels);
            Assert.DoesNotContain("start_of", labels);
        }

        [Fact]
        public void A_blank_table_name_is_an_error()
        {
            Diagnostic blank = Assert.Single(Problems("import KScript.Data\n$x = @db('')\n"));
            Assert.Equal(DiagnosticCodes.TypeMismatch, blank.Code);
            Assert.Equal(DiagnosticSeverity.Error, blank.Severity);
            Assert.Empty(Problems("import KScript.Data\n$x = @db()\n$y = @db(connection: reports)\n$t = 'posts'\n$z = @db($t)\n"));
        }

        [Fact]
        public void A_table_no_migration_or_model_makes_is_a_warning_in_a_project()
        {
            string root = Path.Combine(Path.GetTempPath(), "kscript-db-tables-" + Guid.NewGuid().ToString("N"));
            try
            {
                string migrations = Path.Combine(root, "database", "migrations");
                Directory.CreateDirectory(Path.Combine(root, "models"));
                Directory.CreateDirectory(migrations);
                File.WriteAllText(Path.Combine(root, "kscript.json"), "{ \"name\": \"tables\" }");
                File.WriteAllText(Path.Combine(root, "models", "author.kscript"), "import KScript.Data\n\nmodel Author {\n  name: string\n}\n");
                File.WriteAllText(Path.Combine(migrations, "2026_01_01_000000_notes.kscript"),
                    "import KScript.Data\n\nMigration {\n  CreateTable(name: 'notes') {\n    Field(name: 'id', type: int, key, auto)\n    Field(name: 'body', type: string)\n  }\n}\n");
                string path = Path.Combine(root, "app.kscript");
                File.WriteAllText(path, string.Empty);
                var disk = new LanguageService(files: DiskFileSystem.Instance);

                List<Diagnostic> problems = disk.Analyze("import KScript.Data\n$x = @db('nots')\n$y = @db('notes')\n$z = @db('authors')\n", path)
                    .Diagnostics.Where(d => d.Code != "KS6003").ToList();
                Diagnostic typo = Assert.Single(problems);
                Assert.Equal(DiagnosticCodes.UnknownColumn, typo.Code);
                Assert.Equal(DiagnosticSeverity.Warning, typo.Severity);
                Assert.Contains("Did you mean notes?", typo.Message, StringComparison.Ordinal);
                Assert.Equal("Change to notes", Assert.Single(typo.Fixes).Title);

                // The migrations' columns type the rows, and the models' tables too.
                (string text, int offset) = TestHelpers.WithCaret("import KScript.Data\n@db('notes')->find(1).‸");
                Assert.Contains(disk.GetCompletions(disk.Analyze(text, path), offset, "."), i => i.Label == "body");
                (text, offset) = TestHelpers.WithCaret("import KScript.Data\n@db('authors')->first().‸");
                Assert.Contains(disk.GetCompletions(disk.Analyze(text, path), offset, "."), i => i.Label == "name");

                // In a migration's Run block, the steps above it count.
                string later = Path.Combine(migrations, "2026_01_02_000000_tags.kscript");
                const string Migration = "import KScript.Data\n\nMigration {\n  CreateTable(name: 'tags') {\n    Field(name: 'label', type: string)\n  }\n  Run {\n    echo @db('tags')->first().‸\n  }\n}\n";
                File.WriteAllText(later, Migration.Replace("‸", "label", StringComparison.Ordinal));
                (text, offset) = TestHelpers.WithCaret(Migration);
                Assert.Contains(disk.GetCompletions(disk.Analyze(text, later), offset, "."), i => i.Label == "label");
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}

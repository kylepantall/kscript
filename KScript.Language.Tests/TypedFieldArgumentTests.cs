using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Syntax;

namespace KScript.Language.Tests
{
    /// <summary>
    /// Named values that are fields of something: a user's fields in <c>@register</c> and <c>->update</c> (the model
    /// http.auth.users names), and a table's <c>columns:</c> (the fields of its rows).
    /// </summary>
    public sealed class TypedFieldArgumentTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "kscript-typed-fields-" + Guid.NewGuid().ToString("N"));
        private readonly LanguageService service = new LanguageService();

        private const string UserModel = "import KScript.Data\n\nmodel User(unique: [email], hidden: [password]) {\n  name: string\n  email: email\n  password: password\n  age?: int\n}\n";

        public TypedFieldArgumentTests()
        {
            Write("kscript.json", "{ \"http\": { \"auth\": { \"users\": \"User\" } } }");
            Write("models/user.kscript", UserModel);
        }

        public void Dispose() => Directory.Delete(root, recursive: true);

        private string Write(string name, string text)
        {
            string path = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
            return path;
        }

        private DocumentAnalysis Analyze(string text, string name = "main.kscript") => service.Analyze(text, Write(name, text));

        private List<CompletionItem> CompleteAt(string marked)
        {
            int at = marked.IndexOf('‸');
            string text = marked.Remove(at, 1);
            return service.GetCompletions(Analyze(text), at);
        }

        [Fact]
        public void Register_reads_its_named_values_against_the_users_model()
        {
            DocumentAnalysis a = Analyze("import KScript.Auth\n\n$user = @register('bea@example.test', 'correct-horse-9', nmae: 'Bea')\n");
            Diagnostic d = Assert.Single(a.Diagnostics, x => x.Code == DiagnosticCodes.UnknownColumn);
            Assert.Equal("User has no field 'nmae'. Did you mean name?", d.Message);
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Equal("nmae", a.Source.Text.Substring(d.Span.Start, d.Span.Length));
        }

        [Fact]
        public void A_value_that_cant_be_the_fields_type_is_an_error()
        {
            DocumentAnalysis a = Analyze("import KScript.Auth\n\n$user = @register('bea@example.test', 'correct-horse-9', name: 'Bea', age: 'old')\n");
            Assert.DoesNotContain(a.Diagnostics, x => x.Code == DiagnosticCodes.UnknownColumn);
            Diagnostic d = Assert.Single(a.Diagnostics, x => x.Code == DiagnosticCodes.InvalidTypedValue);
            Assert.Contains("User.age", d.Message);
        }

        [Fact]
        public void Update_reads_its_named_values_too_and_takes_a_new_email()
        {
            DocumentAnalysis a = Analyze("import KScript.Auth\n\n@users()->update(1, email: 'new@example.test', nmae: 'Bea')\n");
            Diagnostic d = Assert.Single(a.Diagnostics, x => x.Code == DiagnosticCodes.UnknownColumn);
            Assert.Contains("'nmae'", d.Message);
        }

        [Fact]
        public void The_password_is_not_a_field_a_user_is_given()
        {
            DocumentAnalysis a = Analyze("import KScript.Auth\n\n@users()->update(1, password: 'x')\n");
            Assert.Contains(a.Diagnostics, x => x.Code == DiagnosticCodes.UnknownColumn);
        }

        [Fact]
        public void Users_kept_as_files_take_any_fields()
        {
            Write("kscript.json", "{}");
            DocumentAnalysis a = Analyze("import KScript.Auth\n\n$user = @register('bea@example.test', 'correct-horse-9', nmae: 'Bea')\n");
            Assert.DoesNotContain(a.Diagnostics, x => x.Code == DiagnosticCodes.UnknownColumn);
        }

        [Fact]
        public void Register_completes_the_users_fields()
        {
            var labels = CompleteAt("import KScript.Auth\n\n$user = @register('bea@example.test', 'correct-horse-9', ‸)\n").Select(i => i.Label).ToList();
            Assert.Contains("name:", labels);
            Assert.Contains("age:", labels);
            Assert.DoesNotContain("password:", labels);
        }

        [Fact]
        public void A_tables_columns_are_the_fields_of_its_rows()
        {
            DocumentAnalysis a = Analyze("import KScript.Terminal\n\n$people = [{ name: 'Joan', age: 82 }, { name: 'Sam', age: 9 }]\ntable(rows: $people, columns: ['name', 'agee'])\n");
            Diagnostic d = Assert.Single(a.Diagnostics, x => x.Code == DiagnosticCodes.UnknownColumn);
            Assert.Equal("A row has no field 'agee'. Did you mean age?", d.Message);
            Assert.Equal("agee", a.Source.Text.Substring(d.Span.Start, d.Span.Length));

            a = Analyze("import KScript.Terminal\n\n$people = [{ name: 'Joan', age: 82 }]\ntable(rows: $people, columns: { Name: 'name', Age: 'agee' })\n");
            Assert.Single(a.Diagnostics, x => x.Code == DiagnosticCodes.UnknownColumn);

            a = Analyze("import KScript.Terminal\n\n$people = [{ name: 'Joan', age: 82 }]\ntable(rows: $people, columns: ['name', 'age'])\n");
            Assert.DoesNotContain(a.Diagnostics, x => x.Code == DiagnosticCodes.UnknownColumn);
        }

        [Fact]
        public void A_models_records_say_every_column_a_document_table_can_show()
        {
            Write("models/post.kscript", "import KScript.Data\n\nmodel Post {\n  title: string\n  views: int\n}\n");
            DocumentAnalysis a = Analyze("import KScript.Data\nimport KScript.Document\nimport \"models/post.kscript\"\n\n$posts = Post->all()\nKScript.Document(title: 'Posts', to: 'posts.pdf') {\n  Table(rows: $posts, columns: ['title', 'veiws'])\n}\n");
            Diagnostic d = Assert.Single(a.Diagnostics, x => x.Code == DiagnosticCodes.UnknownColumn);
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Contains("Did you mean views?", d.Message);
        }

        [Fact]
        public void A_tables_columns_complete_the_fields_of_its_rows()
        {
            var items = CompleteAt("import KScript.Terminal\n\n$people = [{ name: 'Joan', age: 82 }]\ntable(rows: $people, columns: [‸])\n");
            CompletionItem name = Assert.Single(items, i => i.Label == "name");
            Assert.Equal("'name'", name.InsertText);
            Assert.Contains(items, i => i.Label == "age");
        }
    }
}

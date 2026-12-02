using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Syntax;

namespace KScript.Language.Tests
{
    /// <summary>Types made from other types in the editor: Post.fields, Post.title, .item, Self, draft|live and int|uuid.</summary>
    public class DerivedTypeAnalysisTests
    {
        private static readonly LanguageService Service = new LanguageService(files: EmptyFileSystem.Instance);

        private static string Folder => AnalyzerCoverageTests.Folder;

        private static DocumentAnalysis Code(string text) =>
            TestHelpers.WithoutUnused(Analyzer.Analyze(text, Path.Combine(Folder, "app.kscript"), EmptyFileSystem.Instance));

        private static string[] Errors(string text) =>
            Code(text).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message).ToArray();

        private static List<string> Labels(string textWithCaret)
        {
            int offset = textWithCaret.IndexOf('‸', StringComparison.Ordinal);
            string text = textWithCaret.Remove(offset, 1);
            return Service.GetCompletions(Service.Analyze(text, Path.Combine(Folder, "app.kscript")), offset).Select(i => i.Label).ToList();
        }

        private const string Post = """
            type Address {
              postcode: string(min: 5)
              city: string
            }

            enum Status { draft, live }

            type Post {
              title: string(min: 3)
              body: string
              status: Status
              address: Address
              tags: string[]
            }

            """;

        [Fact]
        public void EveryFormIsAType()
        {
            Assert.Empty(Errors(Post + """
                fn sort(by: Post.fields) => $by
                fn sort_many(by: Post.fields[]) => $by
                fn some(by: Post.fields(except: [body, tags])) => $by
                fn just(by: Post.fields(only: [title])) => $by
                fn name_it(title: Post.title) => $title
                fn longer(title: Post.title(max: 80)) => $title
                fn code(pc: Post.address.postcode) => $pc
                fn tag(t: Post.tags.item) => $t
                fn state(s: Post.status) => $s
                fn mode(m: draft|live) => $m
                fn modes(m: (draft|live)[]) => $m
                fn id(x: int|uuid) => $x
                fn mixed(x: draft|int) => $x
                fn contact(x: email|'phone') => $x
                echo "{ @sort(title) } { @sort_many([title, body]) } { @some(address) } { @just(title) } { @name_it('Hello') }"
                echo "{ @code('AB123') } { @tag('x') } { @state(live) } { @mode(draft) } { @modes([draft, live]) } { @id(5) } { @mixed(draft) } { @mixed(4) } { @contact(phone) }"
                """));
        }

        [Fact]
        public void MistakesAreExplained()
        {
            Assert.Equal(new[]
            {
                "Post has no field 'titel'. Did you mean title?",
                "Post has no field 'bdy'. Did you mean body?",
                "Post.title.item: .item is one item of a list field, and Post.title isn't a list.",
                "Self is only inside a model or type. Name the type instead: Post.fields.",
                "Nope has no fields: .fields and .name work on a model or a type with fields.",
                "Post.fields(sort: [title]): .fields takes only:, except: or relations:, not sort:.",
                "'titel' isn't one of Post's fields. Did you mean title? Use one of: title, body, status, address, tags.",
                "'drafty' isn't one of these words. Did you mean draft? Use one of: draft, live.",
            }, Errors(Post + """
                enum Nope { a }
                fn a(x: Post.titel) => $x
                fn b(x: Post.fields(except: [bdy])) => $x
                fn c(x: Post.title.item) => $x
                fn d(x: Self.fields) => $x
                fn e(x: Nope.fields) => $x
                fn f(x: Post.fields(sort: [title])) => $x
                fn sort(by: Post.fields) => $by
                fn mode(m: draft|live) => $m
                echo "{ @sort(titel) } { @mode(drafty) }"
                """));
        }

        [Fact]
        public void SelfIsTheTypeBeingDeclared()
        {
            Assert.Empty(Errors("""
                type Post {
                  title: string
                  body: string
                  sorted_by: Self.fields = 'title'
                  fn pick(by: Self.fields) => $by
                }
                $p = Post({ title: 'a', body: 'b' })
                echo $p->pick(body)
                """));
        }

        [Fact]
        public void FieldNamesAreCompletedAsArguments()
        {
            Assert.Equal(new[] { "address", "body", "status", "tags", "title" }, Labels(Post + "fn sort(by: Post.fields) => $by\necho @sort(‸)").Where(l => l is "title" or "body" or "status" or "address" or "tags").OrderBy(l => l));
            Assert.Contains("draft", Labels("fn mode(m: draft|live) => $m\necho @mode(‸)"));
        }

        [Fact]
        public void TheNamesInADerivedTypeAreLinked()
        {
            string text = Post + "fn code(pc: Post.address.postcode, by: Post.fields(except: [body])) => $pc\n";
            DocumentAnalysis a = Service.Analyze(text, Path.Combine(Folder, "app.kscript"));
            int head = text.IndexOf("Post.address", StringComparison.Ordinal);
            Assert.Equal(text.IndexOf("type Post", StringComparison.Ordinal) + 5, Assert.Single(Service.GetDefinition(a, head + 1)).Span.Start);
            int address = head + 5;
            Assert.Equal("**address**: `Address`\n\nA field of Post.", Service.GetHover(a, address + 1).Markdown);
            int postcode = text.IndexOf("postcode,", StringComparison.Ordinal);
            Assert.Equal("**postcode**: `string(min: 5)`\n\nA field of Address.", Service.GetHover(a, postcode + 1).Markdown);
            Assert.Equal(text.IndexOf("postcode: string", StringComparison.Ordinal), Assert.Single(Service.GetDefinition(a, postcode + 1)).Span.Start);
            int body = text.IndexOf("[body]", StringComparison.Ordinal) + 1;
            Assert.Equal(text.IndexOf("body: string", StringComparison.Ordinal), Assert.Single(Service.GetDefinition(a, body + 1)).Span.Start);
            Assert.Contains(Service.GetSemanticTokens(a), t => t.Span.Start == body && t.Type == SemanticTokenType.Property);
        }

        [Fact]
        public void ModelFieldsCountTheFieldsAModelAdds()
        {
            const string Models = """
                import KScript.Data

                model User {
                  name: string
                }

                model Post {
                  title: string
                  author: User
                }

                fn pick(by: Post.fields) => $by
                fn plain(by: Post.fields(relations: false)) => $by
                fn rel(by: Post.fields(relations: only)) => $by

                """;
            Assert.Empty(Errors(Models + "echo \"{ @pick(id) } { @pick(author_id) } { @plain(title) } { @rel(author) }\""));
            Assert.Equal(new[] { "'author' isn't one of Post's fields. Use one of: id, title, author_id." }, Errors(Models + "echo @plain(author)"));
            Assert.Equal(new[] { "Post.fields(relations: some): relations: is true, false or only, not some." }, Errors(Models + "fn x(by: Post.fields(relations: some)) => $by"));
        }
    }
}

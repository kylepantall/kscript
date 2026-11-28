using KScript.Runtime;

namespace KScript.Tests;

/// <summary>Types made from other types: Post.fields, Post.title, .item, Self, draft|live, int|uuid and .fields(except:).</summary>
public class DerivedTypeTests
{
    private static string RunCode(string text)
    {
        string dir = Path.Combine(Path.GetTempPath(), "kscript-derived-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "main.kscript");
        File.WriteAllText(file, text);
        var output = new StringWriter { NewLine = "\n" };
        new Interpreter(KScriptHost.ForText(output, string.Empty), options: new InterpreterOptions { Timeout = TimeSpan.FromSeconds(20) }).RunFile(file);
        return output.ToString();
    }

    private static string Fails(string text) => Assert.Throws<KScriptException>(() => RunCode(text)).Message;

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
    public void FieldNamesAreAnEnum()
    {
        Assert.Equal("title title,body address,status title\n", RunCode(Post + """
            fn sort(by: Post.fields) => $by
            fn sort_many(by: Post.fields[]) => $by->join(',')
            fn some(by: Post.fields(except: [body, tags])[]) => $by->join(',')
            fn just(by: Post.fields(only: [title])) => $by
            echo "{ @sort(title) } { @sort_many([title, body]) } { @some([address, status]) } { @just('TITLE') }"
            """));
    }

    [Fact]
    public void AFieldsTypeKeepsItsRules()
    {
        Assert.Equal("Hello AB123 x live\n", RunCode(Post + """
            fn name_it(title: Post.title) => $title
            fn code(pc: Post.address.postcode) => $pc
            fn tag(t: Post.tags.item) => $t
            fn state(s: Post.status) => $s
            echo "{ @name_it('Hello') } { @code('AB123') } { @tag('x') } { @state(live) }"
            """));
        Assert.Contains("doesn't fit Post.title: must be at least 3 characters.", Fails(Post + "fn name_it(title: Post.title) => $title\necho @name_it('Hi')"));
        Assert.Contains("doesn't fit Post.title(max: 4): must be at most 4 characters.", Fails(Post + "fn short(title: Post.title(max: 4)) => $title\necho @short('Hello')"));
        Assert.Contains("must be at least 3 characters", Fails(Post + "fn short(title: Post.title(max: 4)) => $title\necho @short('Hi')"));
        Assert.Contains("'nope' isn't a Status.", Fails(Post + "fn state(s: Post.status) => $s\necho @state(nope)"));
    }

    [Fact]
    public void UnionsTakeWordsAndTypes()
    {
        Assert.Equal("live draft,live 5 draft 4 phone a@b.co\n", RunCode("""
            fn mode(m: draft|live) => $m
            fn modes(m: (draft|live)[]) => $m->join(',')
            fn id(x: int|uuid) => $x
            fn mixed(x: draft|int) => $x
            fn contact(x: email|'phone') => $x
            echo "{ @mode(LIVE) } { @modes([draft, live]) } { @id(5) } { @mixed(draft) } { @mixed(4) } { @contact(phone) } { @contact('a@b.co') }"
            """));
        Assert.Contains("'drafty' isn't one of these words. Did you mean draft? Use draft or live.", Fails("fn mode(m: draft|live) => $m\necho @mode(drafty)"));
        Assert.Contains("doesn't fit int|uuid: needs int or uuid, but got the string 'nope'.", Fails("fn id(x: int|uuid) => $x\necho @id('nope')"));
        Assert.Contains("a union takes no arguments", Fails("fn id(x: (int|uuid)(min: 1)) => $x\necho @id(1)"));
    }

    [Fact]
    public void SelfIsTheTypeBeingDeclared()
    {
        Assert.Equal("body title\n", RunCode("""
            type Post {
              title: string
              body: string
              sorted_by: Self.fields = 'title'
              fn pick(by: Self.fields) => $by
            }
            p = Post({ title: 'a', body: 'b' })
            echo "{ $p->pick(body) } { $p.sorted_by }"
            """));
        Assert.Contains("Self is only inside a model or type. Name the type instead: Post.fields.", Fails("fn f(x: Self.fields) => $x\necho @f(a)"));
    }

    [Fact]
    public void RecordFieldsUseThemToo()
    {
        Assert.Equal("title\n", RunCode("type Post {\n  title: string\n  sort: Post.fields\n}\np = Post({ title: 'x', sort: 'title' })\necho $p.sort\n"));
        Assert.Contains("$.sort: must be one of Post's fields (title, sort), but got the string 'nope'.", Fails("type Post {\n  title: string\n  sort: Post.fields\n}\np = Post({ title: 'x', sort: 'nope' })\n"));
    }

    [Fact]
    public void MistakesAreExplained()
    {
        Assert.Contains("Post has no field 'titel'. Its fields are: title, body, status, address, tags.", Fails(Post + "fn a(x: Post.titel) => $x\necho @a('x')"));
        Assert.Contains("Post has no field 'bdy'. Did you mean body?", Fails(Post + "fn b(x: Post.fields(except: [bdy])) => $x\necho @b(title)"));
        Assert.Contains("Post.title.item: .item is one item of a list field, and Post.title isn't a list.", Fails(Post + "fn c(x: Post.title.item) => $x\necho @c('x')"));
        Assert.Contains("Post.fields(sort: [title]): .fields takes only:, except: or relations:, not sort:.", Fails(Post + "fn f(x: Post.fields(sort: [title])) => $x\necho @f(title)"));
        Assert.Contains("Status has no fields", Fails(Post + "fn e(x: Status.fields) => $x\necho @e(a)"));
        Assert.Contains("'titel' isn't one of Post's fields. Use title, body, status, address or tags.", Fails(Post + "fn sort(by: Post.fields) => $by\necho @sort(titel)"));
        Assert.Contains("Post.address.city.x: Post.address.city is string, which has no fields.", Fails(Post + "fn g(x: Post.address.city.x) => $x\necho @g('x')"));
    }

    [Fact]
    public void FieldLinesAndReturnTypesReadUnions()
    {
        Assert.Equal("draft 5 6\n", RunCode("""
            type P {
              status: draft | live = 'draft'
              r?: int|uuid
            }
            fn next(x: int): int|uuid => $x + 1
            fn double(x: int) => $x * 2
            echo "{ P({}).status } { @next(4) } { 3 |> double() }"
            """));
    }

    [Theory]
    [InlineData("Post.fields", "Post.fields")]
    [InlineData("draft | live", "draft|live")]
    [InlineData("(draft|live)[]", "(draft|live)[]")]
    [InlineData("int[]|'Email'", "int[]|'Email'")]
    [InlineData("Post.fields(except: [body])", "Post.fields(except: [body])")]
    [InlineData("Post..fields", null)]
    [InlineData("a|", null)]
    public void TypesAreWrittenOneWay(string text, string written)
    {
        Assert.Equal(written, TypeRef.Parse(text)?.ToString());
    }
}

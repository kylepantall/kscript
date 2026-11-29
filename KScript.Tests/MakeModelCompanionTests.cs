using KScript.Scaffolding;

namespace KScript.Tests;

/// <summary>kscript make controller --model, kscript make model --policy --migration --controller --seeder --all, and kscript make mail.</summary>
public sealed class MakeModelCompanionTests
{
    private static (int Code, string Out, string Err) Make(string root, params string[] args)
    {
        var o = new StringWriter { NewLine = "\n" };
        var e = new StringWriter { NewLine = "\n" };
        int code = MakeCommand.Run(args.Concat(new[] { "--dir", root }).ToArray(), o, e);
        return (code, o.ToString(), e.ToString());
    }

    private static string Read(TempSite site, string path) => File.ReadAllText(Path.Combine(site.Root, path)).Replace("\r\n", "\n");

    private static TempSite Project() => new TempSite(("kscript.json", "{ \"name\": \"shop\" }"));

    [Fact]
    public void A_controller_for_a_model_has_its_records_instead_of_stubs()
    {
        using TempSite site = Project();
        Assert.Equal(0, Make(site.Root, "model", "BlogPost", "--fields", "title: string").Code);
        var made = Make(site.Root, "controller", "blog-posts", "--model", "BlogPost");
        Assert.True(made.Code == 0, made.Err);
        string source = Read(site, "controllers/blog-posts.kscript");
        Assert.Contains("import \"../models/blog-post.kscript\"", source);
        Assert.Contains("fn index(query: map) => BlogPost->paginate(20, $query.page)", source);
        Assert.Contains("fn show(id: int) => BlogPost->find_or_fail($id)", source);
        Assert.Contains("@response(BlogPost->create($json), status: 201)", source);
        Assert.Contains("$blog_post->update($json)", source);
        Assert.Contains("BlogPost->find_or_fail($id)->delete()", source);
        Assert.DoesNotContain("TODO", source);
        Assert.Contains("Resource(path: /blog-posts, to: blog_posts, model: BlogPost)", made.Out);

        Assert.Equal(2, Make(site.Root, "controller", "things", "--model", "lower").Code);

        var check = new StringWriter();
        KScript.LanguageServer.CheckCommand.Run(new[] { Path.Combine(site.Root, "controllers/blog-posts.kscript") }, check);
        Assert.DoesNotContain(": error ", check.ToString());
    }

    [Fact]
    public void A_model_with_all_makes_its_policy_controller_seeder_component_and_migration()
    {
        using TempSite site = Project();
        var made = Make(site.Root, "model", "Post", "--fields", "title: string, body: string", "--all");
        Assert.True(made.Code == 0, made.Err);
        foreach (string file in new[] { "models/post.kscript", "policies/post.kscript", "controllers/posts.kscript", "database/seeders/posts.kscript", "_components/post.kscript" })
            Assert.True(File.Exists(Path.Combine(site.Root, file)), file + "\n" + made.Out);
        string migrations = Path.Combine(site.Root, "database", "migrations");
        string migration = Assert.Single(Directory.GetFiles(migrations));
        Assert.EndsWith("_create_posts.kscript", migration);
        Assert.Contains("Post->find_or_fail($id)", Read(site, "controllers/posts.kscript"));
        Assert.Contains("policy for Post", Read(site, "policies/post.kscript"));
    }

    [Fact]
    public void A_model_makes_only_the_companions_asked_for_and_none_when_one_is_taken()
    {
        using TempSite site = Project();
        site.Write("policies/note.kscript", "// mine");
        var refused = Make(site.Root, "model", "Note", "--policy", "--seeder");
        Assert.Equal(2, refused.Code);
        Assert.Contains("policies/note.kscript already exists", refused.Err);
        Assert.False(File.Exists(Path.Combine(site.Root, "models/note.kscript")));

        File.Delete(Path.Combine(site.Root, "policies/note.kscript"));
        Assert.Equal(0, Make(site.Root, "model", "Note", "--policy", "--seeder").Code);
        Assert.True(File.Exists(Path.Combine(site.Root, "policies/note.kscript")));
        Assert.Contains("import \"../../models/note.kscript\"", Read(site, "database/seeders/notes.kscript"));
        Assert.False(File.Exists(Path.Combine(site.Root, "controllers/notes.kscript")));
        Assert.False(Directory.Exists(Path.Combine(site.Root, "database", "migrations")));
    }

    [Fact]
    public void Make_mail_writes_a_view_for_send_mail()
    {
        using TempSite site = Project();
        var made = Make(site.Root, "mail", "orders/shipped", "--vars", "name,order_id");
        Assert.True(made.Code == 0, made.Err);
        string view = Read(site, "views/mail/orders/shipped.html");
        Assert.Contains("<p>Hello { $name },</p>", view);
        Assert.Contains("{ $order_id }", view);
        Assert.Contains("view: 'mail/orders/shipped', data: { name: $name, order_id: $order_id }", made.Out);
    }
}

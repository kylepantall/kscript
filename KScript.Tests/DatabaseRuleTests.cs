namespace KScript.Tests;

/// <summary>The unique: and exists: field rules, which ask the database, as a request type uses them.</summary>
public sealed class DatabaseRuleTests : DataFixture
{
    private const string Models = """
        model Author(auto_create) {
          name: string
        }
        model Article(auto_create) {
          slug: string
          author_id: int
        }

        type NewArticle {
          slug: string(unique: Article.slug)
          author_id: int(exists: Author)
        }

        $ada = Author->create(name: 'Ada')
        Article->create(slug: 'hello', author_id: $ada.id)

        """;

    [Fact]
    public void Unique_and_exists_check_the_database_and_name_the_field()
    {
        string output = Run(Models + """
            echo NewArticle({ slug: 'fresh', author_id: $ada.id }).slug
            try {
              $bad = NewArticle({ slug: 'hello', author_id: 999 })
            } catch Shape as err {
              for problem in $err.problems {
                echo "{ $problem.field }: { $problem.message }"
              }
            }
            """);
        Assert.Equal("fresh\nslug: is already taken.\nauthor_id: doesn't match any Author.\n", output);
    }

    [Fact]
    public void A_rule_must_name_a_model_and_field_the_file_can_see()
    {
        Assert.Contains("isn't a model this file can see", Fails("type T {\n  slug: string(unique: Nothing.slug)\n}\n$t = T({ slug: 'a' })").Message);
        Assert.Contains("unique: needs the field", Fails(Models + "type U {\n  slug: string(unique: Article)\n}\n$u = U({ slug: 'a' })").Message);
        Assert.Contains("has no field title", Fails(Models + "type V {\n  slug: string(exists: Article.title)\n}\n$v = V({ slug: 'a' })").Message);
    }
}

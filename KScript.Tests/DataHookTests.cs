using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// KScript.Data's model hooks (fn saving() and the rest), totals per group, and the query and record helpers that
/// sit with them: ->sole(), ->in_random_order(), ->first_or_new(), ->update_or_create(), a record's ->increment(),
/// ->touch() and ->replicate().
/// </summary>
public sealed class DataHookTests : DataFixture
{
    private const string Posts = """
        model Post extends Timestamps {
          title: string
          slug: string = ''
          views: int = 0
          status: string = 'draft'

          fn saving() {
            this.slug = $title->lower()->replace(' ', '-')
            echo "saving {$title}"
          }

          fn creating() {
            echo "creating {$title}"
          }

          fn created() {
            echo "created {$title} as {$this.id}"
          }

          fn saved() {
            echo "saved {$title}"
          }

          fn deleting() {
            echo "deleting {$title}"
            if $title == 'Keep' {
              throw Conflict "This post is kept"
            }
          }

          fn deleted() {
            echo "deleted {$title}"
          }
        }

        $db->create_table(Post)
        """;

    [Fact]
    public void HooksRunAroundInsertsUpdatesAndDeletes()
    {
        string output = Run(Posts + "\n" + """
            $post = Post->create(title: 'Hello World')
            echo $post.slug
            $post->update(title: 'Second Title')
            echo Post->find($post.id).slug
            $post->delete()
            echo Post->count()
            """);
        Assert.Equal("""
            saving Hello World
            creating Hello World
            created Hello World as 1
            saved Hello World
            hello-world
            saving Second Title
            saved Second Title
            second-title
            deleting Second Title
            deleted Second Title
            0

            """.Replace("\r\n", "\n"), output);
    }

    [Fact]
    public void AHookThatThrowsStopsTheWrite()
    {
        string output = Run(Posts + "\n" + """
            $keep = Post->create(title: 'Keep')
            try {
              $keep->delete()
            } catch Conflict as err {
              echo $err.message
            }
            echo Post->count()
            """);
        Assert.EndsWith("This post is kept\n1\n", output);
    }

    [Fact]
    public void AnErrorInAnAfterHookUndoesTheWrite()
    {
        string output = Run("""
            model Note {
              text: string

              fn created() {
                throw Validation "no notes today"
              }
            }
            $db->create_table(Note)
            try {
              Note->create(text: 'Hi')
            } catch err {
              echo $err.message
            }
            echo Note->count()
            """);
        Assert.Equal("no notes today\n0\n", output);
    }

    [Fact]
    public void AHookTakesNoParameters()
    {
        var error = Fails("model Note {\n  text: string\n\n  fn saving(note) {\n  }\n}\n");
        Assert.Contains("hooks take no parameters", error.Message);
    }

    [Fact]
    public void GroupByGivesATotalPerGroup()
    {
        string output = Run("""
            model Order {
              customer: string
              status: string
              total: number
            }
            $db->create_table(Order)
            Order->insert([
              { customer: 'Ada', status: 'open', total: 120 },
              { customer: 'Ben', status: 'paid', total: 35 },
              { customer: 'Ada', status: 'paid', total: 60 },
            ])
            echo Order->group_by(status)->count()->convert(to: json)
            echo Order->group_by(customer)->sum(total)->convert(to: json)
            echo Order->where(status: 'paid')->group_by(customer)->max(total)->convert(to: json)
            echo Order->group_by(status, customer)->count()->convert(to: json)
            echo Order->group_by(status)->average(total)->convert(to: json)
            """);
        Assert.Equal("""
            {"open":1,"paid":2}
            {"Ada":180,"Ben":35}
            {"Ada":60,"Ben":35}
            {"open":{"Ada":1},"paid":{"Ada":1,"Ben":1}}
            {"open":120,"paid":47.5}

            """.Replace("\r\n", "\n"), output);
        Assert.Contains("can't follow ->with()", Fails("model A {\n  n: int\n  bs: B[]\n}\nmodel B {\n  a: A\n}\nA->with(bs)->group_by(n)->count()").Message);
        Assert.Contains("have no method ->get()", Fails("model A {\n  n: int\n}\n$db->create_table(A)\nA->group_by(n)->get()").Message);
    }

    [Fact]
    public void SoleRandomOrderFirstOrNewAndUpdateOrCreate()
    {
        string output = Run("""
            model Tag {
              name: string
              colour: string = 'grey'
            }
            $db->create_table(Tag)
            Tag->create(name: 'news')
            Tag->create(name: 'tips')
            echo Tag->where(name: 'news')->sole().name
            try {
              Tag->sole()
            } catch MultipleRecordsFound as err {
              echo $err.type
            }
            try {
              Tag->where(name: 'none')->sole()
            } catch ModelNotFound as err {
              echo $err.type
            }
            echo Tag->in_random_order()->pluck(name)->sort()
            $fresh = Tag->first_or_new({ name: 'urgent' }, { colour: 'red' })
            echo "{$fresh.colour} {$fresh->is_saved()} {Tag->count()}"
            echo Tag->first_or_new({ name: 'news' })->is_saved()
            $news = Tag->update_or_create({ name: 'news' }, { colour: 'blue' })
            $made = Tag->update_or_create({ name: 'later' }, { colour: 'green' })
            echo "{$news.colour} {Tag->find($news.id).colour} {$made->is_saved()} {Tag->count()}"
            """);
        Assert.Equal("news\nMultipleRecordsFound\nModelNotFound\nnews, tips\nred false 2\ntrue\nblue blue true 3\n", output);
    }

    [Fact]
    public void RecordCountersTouchAndReplicate()
    {
        string output = Run("""
            model Post extends Timestamps {
              title: string
              slug: string
              views: int = 0
            }
            $db->create_table(Post)
            $post = Post->create(title: 'Hi', slug: 'hi')
            $same = Post->find($post.id)
            $post->increment(views, by: 3)
            $same->increment(views)
            echo "{$post.views} {$same.views} {Post->find($post.id).views} {$post->is_dirty()}"
            $post->decrement(views)
            echo $post.views
            $post->touch()
            echo $post.updated_at >= $post.created_at
            $copy = $post->replicate(except: [slug])
            echo "{$copy.id ?? 'no id'} {$copy.title} {$copy.slug ?? 'no slug'} {$copy.views} {$copy->is_saved()}"
            $copy.slug = 'hi-copy'
            $copy->save()
            echo "{Post->count()} {$copy.id != $post.id}"
            """);
        Assert.Equal("3 4 4 false\n3\ntrue\nno id Hi no slug 3 false\n2 true\n", output);
        Assert.Contains("number column", Fails("model P {\n  t: string\n}\n$db->create_table(P)\nP->create(t: 'x')->increment(t)").Message);
        Assert.Contains("doesn't extend Timestamps", Fails("model P {\n  t: string\n}\n$db->create_table(P)\nP->create(t: 'x')->touch()").Message);
    }
}

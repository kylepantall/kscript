using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// <c>.name</c> at run time: the enum's value in a slot typed by an enum, the record's own field or method inside its
/// methods, each item's field in a function slot, and an error where nothing gives it a type.
/// </summary>
public sealed class DotMemberTests
{
    private const string Board = """
        enum NoteColor { yellow, pink, blue, red }

        type Note {
          text: string
          color: NoteColor = .yellow
          tags: NoteColor[] = [.yellow, .pink]
          count: int = 0

          fn label() => .text->upper()
          fn urgent() => .color == .red
          fn paint() {
            .color = .red
          }
          fn shout() => "{ .text }!"
          fn kind(): string => match .color {
            .red => 'Urgent'
            .pink => 'Soft'
            _ => 'Normal'
          }
          fn add() {
            .count += 1
          }
          fn twice() {
            .add()
            .add()
            return .count
          }
        }

        extend date {
          fn is_new_year() => .month == 1 and .day == 1
        }

        fn paint(color: NoteColor): string => "painted { $color }"
        fn warn(): NoteColor => .red

        """;

    private static string Run(string code) => ScriptRunner.Run(Board + code, path: Path.Combine(Path.GetTempPath(), "dot-members.kscript"));

    private static string Fails(string code) => Assert.Throws<KScriptException>(() => Run(code)).Message;

    [Theory]
    [InlineData("echo Note(text: 'a').color", "yellow\n")]
    [InlineData("echo Note(text: 'a').tags", "yellow, pink\n")]
    [InlineData("echo Note(text: 'a', color: .pink).color", "pink\n")]
    [InlineData("echo @paint(color: .blue)", "painted blue\n")]
    [InlineData("echo @warn()", "red\n")]
    [InlineData("$c = NoteColor.pink\necho $c == .pink", "true\n")]
    public void A_typed_slot_reads_the_dot_as_its_enums_value(string code, string output) => Assert.Equal(output, Run(code));

    [Theory]
    [InlineData("echo Note(text: 'milk')->label()", "MILK\n")]
    [InlineData("echo Note(text: 'milk')->shout()", "milk!\n")]
    [InlineData("$n = Note(text: 'a')\necho $n->urgent()\n$n->paint()\necho $n->urgent()\necho $n.color", "false\ntrue\nred\n")]
    [InlineData("echo Note(text: 'a', color: .pink)->kind()", "Soft\n")]
    [InlineData("echo Note(text: 'a')->twice()", "2\n")]
    [InlineData("echo '2026-01-01'->to_date()->is_new_year()", "true\n")]
    public void Inside_a_method_the_dot_is_the_records_own_member(string code, string output) => Assert.Equal(output, Run(code));

    [Theory]
    [InlineData("$rows = [{ id: 1, name: 'a' }, { id: 2, name: 'b' }]\nfor account in $rows {\n  echo \"{.id} {.name->upper()}\"\n}", "1 A\n2 B\n")]
    [InlineData("$rows = [{ id: 1, tags: ['x', 'y'] }]\nfor row in $rows {\n  for tag in .tags {\n    echo \"{.id} {$tag}\"\n  }\n}", "1 x\n1 y\n")]
    [InlineData("$rows = [{ id: 1, tags: [{ label: 'x' }] }]\nfor row in $rows {\n  for tag in .tags {\n    echo \"{.id} {.label}\"\n  }\n}", "1 x\n")]
    [InlineData("$rows = [{ name: 'a' }]\nfor row in $rows {\n  .name = 'b'\n  .seen = true\n}\necho \"{$rows[0].name} {$rows[0].seen}\"", "b true\n")]
    [InlineData("$rows = [{ id: 1 }]\nfor row in $rows {\n  echo @paint(color: .red)\n}", "painted red\n")]
    [InlineData("$rows = [{ name: 'a' }, { name: 'b' }]\nfor row in $rows {\n  echo $rows->map(.name)\n}", "a, b\na, b\n")]
    [InlineData("for d in ['2026-01-05'->to_date()] {\n  echo .year\n}", "2026\n")]
    [InlineData("type Shelf {\n  title: string\n  books: list = [{ name: 'b1' }]\n  fn show() {\n    for book in .books {\n      echo \"{.name} on {.title}\"\n    }\n  }\n}\nShelf(title: 'S')->show()", "b1 on S\n")]
    public void In_a_for_loop_the_dot_reads_the_innermost_item_that_has_it(string code, string output) => Assert.Equal(output, Run(code));

    [Fact]
    public void A_function_slot_reads_each_items_field() =>
        Assert.Equal("b, a\n", Run("$people = [{ name: 'a', age: 3 }, { name: 'b', age: 1 }]\necho $people->sort(by: .age)->map(.name)"));

    [Fact]
    public void A_dot_with_no_type_around_it_is_an_error() =>
        Assert.Contains(".shout needs a type here", Fails("$x = .shout->upper()\necho $x"));
}

/// <summary>A field's default reads every spelling of an enum's word the way the checker does.</summary>
public sealed class EnumDefaultSpellingTests
{
    [Theory]
    [InlineData("'pink'")]
    [InlineData("pink")]
    [InlineData(".pink")]
    [InlineData("NoteColor.pink")]
    public void Every_spelling_gives_the_word(string spelling) =>
        Assert.Equal("pink\n", ScriptRunner.Run("enum NoteColor { yellow, pink }\n\ntype Note {\n  color: NoteColor = " + spelling + "\n}\n\necho Note().color",
            path: Path.Combine(Path.GetTempPath(), "enum-defaults.kscript")));
}

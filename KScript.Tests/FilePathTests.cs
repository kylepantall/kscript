using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// file_path: ./data/input.txt, ../shared/rates.json and ~/notes.md written without quotes, read from the script's
/// folder by every command that takes a path.
/// </summary>
public class FilePathTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "kscript-file-path-" + Guid.NewGuid().ToString("N"));

    public FilePathTests()
    {
        Directory.CreateDirectory(Path.Combine(folder, "app", "data", "days"));
        File.WriteAllText(Path.Combine(folder, "app", "data", "input.txt"), "3\n7\n");
        File.WriteAllText(Path.Combine(folder, "app", "data", "days", "day2.txt"), "two");
        File.WriteAllText(Path.Combine(folder, "rates.json"), "{ \"gbp\": 1.25 }");
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private string Run(string code) => ScriptRunner.Run("import KScript.IO\n" + code, path: Path.Combine(folder, "app", "main.kscript")).Trim().Replace("\r\n", "\n");

    [Fact]
    public void A_path_is_read_from_the_scripts_folder() =>
        Assert.Equal("10", Run("echo @read_lines(./data/input.txt)->map(.to_number())->sum()"));

    [Fact]
    public void Spaces_around_a_path_change_nothing() =>
        Assert.Equal("10", Run("echo @read_lines( ./data/input.txt )->map(.to_number())->sum()"));

    [Fact]
    public void Two_dots_go_up_a_folder() =>
        Assert.Equal("1.25", Run("echo @read_json(../rates.json).gbp"));

    [Fact]
    public void A_path_fills_in_values() =>
        Assert.Equal("two", Run("day = 2\necho @read_text(./data/days/day{ $day }.txt)"));

    [Fact]
    public void A_named_path_argument_takes_one() =>
        Assert.Equal("3\n7", Run("echo @read_text(path: ./data/input.txt)->trim()"));

    [Fact]
    public void Quoted_text_still_works() =>
        Assert.Equal("true\ntrue", Run("echo @exists('data/input.txt')\necho @exists('./data/input.txt')"));

    [Fact]
    public void Writing_and_checking_take_paths_too()
    {
        Assert.Equal("true\nhello", Run("@write_text(./out/note.txt, 'hello')\necho @is_file(./out/note.txt)\necho @read_text(./out/note.txt)"));
        Assert.True(File.Exists(Path.Combine(folder, "app", "out", "note.txt")));
    }

    [Fact]
    public void A_path_prints_as_written() =>
        Assert.Equal("./data/input.txt", Run("p = ./data/input.txt\necho $p"));

    [Fact]
    public void A_path_knows_its_parts() =>
        Assert.Equal("summary.final.pdf\nsummary.final\npdf\n./reports/may\n3", Run(
            "p = ./reports/may/summary.final.pdf\necho $p.name\necho $p.stem\necho $p.extension\necho $p.folder\necho $p.segments->count() - 1"));

    [Fact]
    public void Plus_adds_a_name() =>
        Assert.Equal("./data/input.txt", Run("echo ./data + 'input.txt'"));

    [Fact]
    public void A_typed_path_takes_quoted_text() =>
        Assert.Equal("C:\\Reports\\May 2026.pdf\nMay 2026.pdf", Run("p: file_path = 'C:\\Reports\\May 2026.pdf'\necho $p\necho $p.name"));

    [Fact]
    public void The_dot_folder_on_its_own() =>
        Assert.Equal("true", Run("echo @is_folder(./)"));

    [Fact]
    public void Paths_and_ranges_and_dots_keep_their_meaning() =>
        Assert.Equal("0\n1\n0.5", Run("for i in 0..2 {\n  echo $i\n}\necho 1 / 2"));
}

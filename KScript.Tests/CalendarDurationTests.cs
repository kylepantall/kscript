using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// Years and months in durations (1y, 6mo, 5y10mo): kept as whole calendar months, they move dates by the calendar
/// and are refused wherever a fixed length is needed. <c>m</c> stays minutes.
/// </summary>
public class CalendarDurationTests
{
    private static string Run(string code) => ScriptRunner.Run(code, path: Path.Combine(Path.GetTempPath(), "calendar.kscript"));

    private static KScriptException Fails(string code) => Assert.Throws<KScriptException>(() => Run(code));

    [Theory]
    [InlineData("5y10mo", "5y10mo")]
    [InlineData("18mo", "1y6mo")]
    [InlineData("1y2mo3d", "1y2mo3d")]
    [InlineData("10m", "10m")]
    [InlineData("1y + 6mo", "1y6mo")]
    [InlineData("2 * 1y3mo", "2y6mo")]
    [InlineData("1y * 0.5", "6mo")]
    [InlineData("-1y", "-1y")]
    public void Years_and_months_are_written_y_and_mo(string expression, string shown) =>
        Assert.Equal(shown + "\n", Run($"echo \"{{ {expression} }}\""));

    [Theory]
    [InlineData("'2026-01-31'->to_date() + 1mo", "2026-02-28")]
    [InlineData("'2026-01-31'->to_date() + 1y1mo", "2027-02-28")]
    [InlineData("'2028-02-29'->to_date() + 1y", "2029-02-28")]
    [InlineData("'2026-11-30'->to_date() - 5y10mo", "2021-01-30")]
    [InlineData("'2026-11-30'->to_date() + 1mo2d", "2027-01-01")]
    [InlineData("1mo->after('2026-03-31'->to_date())", "2026-04-30")]
    public void Years_and_months_move_a_date_by_the_calendar(string expression, string date) =>
        Assert.Equal(date + "\n", Run($"echo \"{{ ({expression})->format() }}\""));

    [Fact]
    public void A_month_step_gives_each_month()
    {
        string code = "for d in '2026-01-31'->to_date()..'2026-05-01'->to_date() step 1mo {\n  echo $d->format()\n}";
        Assert.Equal("2026-01-31\n2026-02-28\n2026-03-31\n2026-04-30\n", Run(code));
    }

    [Theory]
    [InlineData("$x = 1mo\necho $x.hours", "counts calendar months")]
    [InlineData("echo 1y / 2", "needs a fixed length")]
    [InlineData("echo 1mo < 30d", "can't be put in order")]
    [InlineData("echo 1mo * 0.5", "isn't a whole number of months")]
    [InlineData("echo 1y * 0.1", "isn't a whole number of months")]
    [InlineData("wait(1mo)", "needs a fixed length of time")]
    public void A_month_is_refused_where_a_fixed_length_is_needed(string code, string says) =>
        Assert.Contains(says, Fails(code).Message);

    [Fact]
    public void Months_still_order_among_themselves_and_iso_keeps_them()
    {
        Assert.Equal("true true P1Y2MT3H\n", Run("$x: duration = '1y2mo3h'\necho \"{ 1mo < 1y } { 30m < 1h } { $x->iso() }\""));
        Assert.Equal("1y2mo\n", Run("$x: duration = 'P1Y2M'\necho $x"));
    }
}

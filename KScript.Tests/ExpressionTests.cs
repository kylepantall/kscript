using static KScript.Tests.ScriptRunner;

namespace KScript.Tests;

/// <summary>Expressions: operators, literals, members, null handling, ranges, match and methods.</summary>
public class ExpressionTests
{
    [Theory]
    [InlineData("1 + 2 * 3", "7")]
    [InlineData("(1 + 2) * 3", "9")]
    [InlineData("7 % 3", "1")]
    [InlineData("2 ** 10", "1024")]
    // The power is worked out before the minus (KS6023 asks for brackets, but the order is fixed).
    [InlineData("-2 ** 2", "-4")]
    [InlineData("10 / 4", "2.5")]
    [InlineData("'a' + 1", "a1")]
    [InlineData("'ab' * 3", "ababab")]
    [InlineData("3 lt 4 and 'x' ne 'y'", "true")]
    [InlineData("not (1 == 1)", "false")]
    [InlineData("1 == '1'", "true")]
    [InlineData("1 === '1'", "false")]
    [InlineData("3 ge 3", "true")]
    [InlineData("'.cs' in ['.cs', '.xml']", "true")]
    [InlineData("null ?? 'fallback'", "fallback")]
    [InlineData("true ? 'y' : 'n'", "y")]
    [InlineData("match 2 { 1 => 'one', 2 => 'two', _ => '?' }", "two")]
    [InlineData("{ a: { b: [10, 20] } }.a.b[1]", "20")]
    [InlineData("[1, 2, 3][-1]", "3")]
    [InlineData("(1..4)->join(',')", "1,2,3")]
    public void Evaluates(string expression, string expected)
    {
        Assert.Equal(expected, Eval(expression));
    }

    [Fact]
    public void A_chain_of_comparisons_works_out_each_value_once_and_stops_at_the_first_false()
    {
        string Code(string chain) => "fn middle(n) {\n  echo 'worked out'\n  return $n\n}\necho " + chain + "\n";
        string path = Path.Combine(Path.GetTempPath(), "chain.kscript");
        Assert.Equal("worked out\ntrue\n", ScriptRunner.Run(Code("1 < @middle(5) <= 10"), path: path));
        // 9 < 5 is false, so the third value is never worked out.
        Assert.Equal("worked out\nfalse\n", ScriptRunner.Run(Code("9 < @middle(5) < @middle(10)"), path: path));
        Assert.Equal("true\n", ScriptRunner.Run("echo 10 > 7 >= 7 > 1\n", path: path));
    }

    [Fact]
    public void NullSafeMembers()
    {
        Assert.Equal("guest\n", RunBody("<let name=\"user\" value=\"null\" /><echo>{ $user?.name ?? 'guest' }</echo>"));
    }

    [Fact]
    public void BracesAreEscapedByDoubling()
    {
        Assert.Equal("Use { and }\n", RunBody("<echo>Use {{ and }}</echo>"));
    }

    [Fact]
    public void UndefinedVariablesSuggestTheClosestName()
    {
        var ex = Fails("<let name=\"total\" value=\"1\" /><echo>{ $totl }</echo>");
        Assert.Contains("$total", ex.Message);
    }

    [Theory]
    [InlineData("'Hello'->upper()", "HELLO")]
    [InlineData("'  x  '->trim()", "x")]
    [InlineData("'a,b'->split(',')->count()", "2")]
    [InlineData("'hello world'->title()", "Hello World")]
    [InlineData("'hello'->replace(old: 'l', new: 'L')", "heLLo")]
    [InlineData("'abc'->contains('b')", "true")]
    [InlineData("''->is_empty()", "true")]
    [InlineData("''->is_blank()", "true")]
    [InlineData("'  '->is_empty()", "false")]
    [InlineData("'\u2003'->is_blank()", "true")]
    [InlineData("' ok '->is_empty()", "false")]
    [InlineData("' ok '->is_blank()", "false")]
    [InlineData("'42'->to_number() + 1", "43")]
    [InlineData("[3, 1, 2]->sort()->join('')", "123")]
    [InlineData("[1, 2, 3]->reduce(fn(t, x) => $t + $x, initial: 0)", "6")]
    [InlineData("[1, 2, 2, 3]->unique()->count()", "3")]
    [InlineData("[1, '1', 2]->count_of(1)", "2")]
    [InlineData("[1, '1', 2]->count_of(fn(x, i) => $i > 0 and $x === '1')", "1")]
    [InlineData("[1, '1', 1]->unique()->convert(to: json)", "[1,\"1\"]")]
    [InlineData("{ a: 1, b: 2 }->keys()->join(',')", "a,b")]
    [InlineData("{ a: 1 }->merge({ b: 2 })->convert(to: json)", "{\"a\":1,\"b\":2}")]
    [InlineData("3.14159->round(digits: 2)", "3.14")]
    [InlineData("1234567->format(pattern: 'N0')", "1,234,567")]
    [InlineData("'{\"a\": [1, 2]}'->convert(from: json).a[1]", "2")]
    [InlineData("[]->type()", "any[]")]
    [InlineData("[1, 2]->type()", "number[]")]
    [InlineData("[1, 'two']->type()", "any[]")]
    [InlineData("[1h, 2h]->type()", "duration[]")]
    [InlineData("[[1], [2, 3]]->type()", "number[][]")]
    [InlineData("[1, 2]->filter(fn(n) => false)->type()", "number[]")]
    [InlineData("[1, 2]->is_a(list)", "true")]
    [InlineData("@max(3, 9, 2)", "9")]
    [InlineData("@range(3)->join(',')", "0,1,2")]
    public void Methods(string expression, string expected)
    {
        Assert.Equal(expected, Eval(expression));
    }

    [Fact]
    public void Empty_typed_lists_remember_their_element_type()
    {
        Assert.Equal("number[] number[][]\n", RunBody("""
            <let name="numbers" type="int[]" value="[]" />
            <let name="rows" type="number[][]" value="[]" />
            <echo>{$numbers->type()} {$rows->type()}</echo>
            """));
    }

    [Fact]
    public void UnknownMethodsSuggestTheClosestName()
    {
        var ex = Fails("<echo>{ 'x'->uper() }</echo>");
        Assert.Contains("upper", ex.Message);
    }

    [Fact]
    public void DatesHaveMethods()
    {
        Assert.Equal("2026-01-31", Eval("'2026-01-30'->to_date()->add(days: 1)->format(pattern: 'yyyy-MM-dd')"));
    }

    [Theory]
    [InlineData("->add(months: 1)", "2026-02-28")]
    [InlineData("->add(years: 2, months: 1)", "2028-02-29")]
    [InlineData("->add(weeks: 1, days: 2)", "2026-02-09")]
    [InlineData("->subtract(months: 2)", "2025-11-30")]
    [InlineData("->subtract(weeks: 1)", "2026-01-24")]
    [InlineData("->add(days: -1)", "2026-01-30")]
    public void DatesMoveByWholeCalendarUnits(string move, string expected)
    {
        Assert.Equal(expected, Eval($"'2026-01-31'->to_date(){move}->format()"));
    }

    [Theory]
    [InlineData("->add()", "->add() needs how much to add: years:, months:, weeks: or days:, such as ->add(days: 7).")]
    [InlineData("->subtract(days: 1.5)", "->subtract() counts whole days, not 1.5. For part of a day, add a duration: $date + 12h.")]
    [InlineData("->add_days(1)", "Use ->add(days: n), or ->subtract(days: n) to go back.")]
    [InlineData("->add_hours(3)", "Add a duration: $date + 3h")]
    public void DateArithmeticSaysWhatToWrite(string call, string message)
    {
        Assert.Contains(message, Fails($"<echo>{{ @today(){call} }}</echo>").Message);
    }

    [Theory]
    [InlineData("'2026-11-19'->to_date()->since('1990-12-01'->to_date(), in: years)", "35")]
    [InlineData("'2026-02-28'->to_date()->since('2026-01-31'->to_date(), in: months)", "0")]
    [InlineData("'2026-01-15 23:00'->to_date()->since('2026-01-01'->to_date(), in: days)", "14")]
    [InlineData("'2026-01-01'->to_date()->since('2026-01-16'->to_date(), in: weeks)", "-2")]
    [InlineData("'2026-11-30 10:30'->to_date() - '2026-11-30 09:00'->to_date()", "1h30m")]
    [InlineData("1h30m->add(45m)", "2h15m")]
    [InlineData("1h30m->subtract(45m)", "45m")]
    public void TimeBetweenAndLengthsAddUp(string expression, string expected)
    {
        Assert.Equal(expected, Eval(expression));
    }


    [Fact]
    public void MembersAndIndexesCanBeAssigned()
    {
        Assert.Equal("{\"a\":5,\"list\":[1,9]}\n", RunBody("<let name=\"m\" value=\"{ a: 1, list: [1, 2] }\" /><do>m.a = 5; m.list[1] = 9</do><echo>{ $m->convert(to: json) }</echo>"));
    }
}

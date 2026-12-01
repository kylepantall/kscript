using KScript.Syntax.Grammar;

namespace KScript.Tests;

/// <summary>
/// Every maths operator in <see cref="OperatorTable"/> works the same in a script and in a database query: a query
/// lambda gives the same rows as the same lambda run over the values, negative numbers included.
/// </summary>
public sealed class OperatorAgreementTests : DataFixture
{
    /// <summary>Operators a query can't write in SQL, with the reason the query gives.</summary>
    private static readonly Dictionary<string, string> NoSqlForm = new() { ["**"] = "has no SQL form" };

    public static TheoryData<string> Arithmetic => new(OperatorTable.Arithmetic.OrderBy(o => o, StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(Arithmetic))]
    public void A_query_and_a_script_agree_on_each_maths_operator(string op)
    {
        string models = """
            model Reading {
              level: int = 0
            }

            $db->create_table(Reading)
            for level in [50, 5, 20, -7, -12, 3] {
              Reading->create(level: $level)
            }

            """;
        string script = $"echo [50, 5, 20, -7, -12, 3]->filter(fn(level) => $level {op} 3 > 2)->count()";
        string query = $"echo Reading->where(fn(r) => $r.level {op} 3 > 2)->count()";
        if (NoSqlForm.TryGetValue(op, out string reason))
        {
            Assert.Contains(reason, Fails(models + query).Message);
            return;
        }
        Assert.Equal(Run(models + script), Run(models + query));
    }

    [Theory]
    [InlineData("-10 <= {0} < 20")]
    [InlineData("50 > {0} >= 3")]
    [InlineData("-12 < {0} <= 5 < 100")]
    public void A_query_and_a_script_agree_on_a_chain_of_comparisons(string chain)
    {
        string models = """
            model Reading {
              level: int = 0
            }

            $db->create_table(Reading)
            for level in [50, 5, 20, -7, -12, 3] {
              Reading->create(level: $level)
            }

            """;
        string script = "echo [50, 5, 20, -7, -12, 3]->filter(fn(level) => " + string.Format(chain, "$level") + ")->count()";
        string query = "echo Reading->where(fn(r) => " + string.Format(chain, "$r.level") + ")->count()";
        Assert.Equal(Run(models + script), Run(models + query));
    }
}

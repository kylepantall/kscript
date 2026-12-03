namespace KScript.Runtime
{
    /// <summary>
    /// One pick from <c>-&gt;combinations()</c> or <c>-&gt;permutations()</c>. It is a list like any other, and a
    /// function given to a list method that names one parameter per picked item gets them one by one:
    /// <c>$points-&gt;combinations(2)-&gt;count_of(fn(left, right) =&gt; $left.row == $right.row)</c>, and
    /// <c>-&gt;combinations(3)</c> fills <c>fn(first, second, third)</c>.
    /// </summary>
    public sealed class Arrangement : List<object>
    {
        public Arrangement(IEnumerable<object> items) : base(items)
        {
        }

        /// <summary>
        /// True when <paramref name="target"/> is a list of picks of <paramref name="parameters"/> items each, so a
        /// function with that many parameters fits a list method's fn(item) callback.
        /// </summary>
        public static bool Fills(object target, int parameters) =>
            parameters >= 2 && Values.Unwrap(target) is List<object> { Count: > 0 } items && Values.Unwrap(items[0]) is Arrangement first && first.Count == parameters;
    }
}

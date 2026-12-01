namespace KScript.Syntax.Text
{
    /// <summary>
    /// The one wording for a comma out of place in any comma-separated list (arguments, arrays, maps, parameters,
    /// name lists, enums): the expression parser, the .kscript parser and the checker all say the same.
    /// </summary>
    public static class Commas
    {
        /// <summary>A comma with nothing before it: <c>f(, a)</c>, <c>[a,, b]</c>, <c>[,,, id]</c>.</summary>
        public const string Empty = "Nothing comes before this comma. Remove it: each comma follows an item.";

        /// <summary>A comma before the closing bracket on the same line: <c>f(a, b,)</c>, <c>fn(a,)</c>, <c>[1, 2,]</c>, <c>{ a: 1, }</c>.</summary>
        public const string Trailing = "Nothing follows this comma. Remove it: a trailing comma only goes after the last item of a list written one per line.";

        /// <summary>The title of the quick fix that removes either.</summary>
        public const string RemoveFix = "Remove the comma";
    }
}

namespace KScript.Syntax.Grammar
{
    /// <summary>
    /// What the block of a declaration holds (<c>type Point { }</c>, <c>model Post { }</c>, <c>enum Size { }</c>...):
    /// members, not statements. The one table the parser (a statement written there is an error), the analyzer and
    /// the editor (suggest only the members) read, so the three agree on every block kind.
    /// </summary>
    public static class DeclarationBlocks
    {
        /// <summary>One kind of declaration block: its keyword and what goes inside, in words.</summary>
        public sealed record Block(string Keyword, string Holds, bool Methods = true)
        {
            /// <summary>Where code goes instead, said after what the block holds.</summary>
            internal string Instead => Methods ? " Put code inside a fn." : string.Empty;
        }

        /// <summary>A type with fields: <c>type Point { x: int }</c>.</summary>
        public static readonly Block Record = new Block("type", "its fields (x: int), its rules (pattern:, parse:, validate:), construct and fn methods");

        /// <summary>A type made from one other type: <c>type Percent with [int] { min: 0 }</c>.</summary>
        public static readonly Block Refinement = new Block("type", "its rules (min:, max:, pattern:, one_of:, not:, validate:, normalize:, value:) and fn methods");

        public static readonly Block Model = new Block("model", "its fields (title: string), validate: rules and fn methods");
        public static readonly Block Job = new Block("job", "its fields and its fn handle(), failed() and middleware() functions");
        public static readonly Block Error = new Block("error", "its fields (code: int)", Methods: false);
        public static readonly Block Extend = new Block("extend", "fn methods");
        public static readonly Block Enum = new Block("enum", "its values (small, medium, large)", Methods: false);

        /// <summary>The declarations whose block holds members rather than statements, by element name.</summary>
        public static IReadOnlyList<string> Keywords { get; } = new[] { "type", "model", "job", "error", "extend", "enum" };

        /// <summary>The block a declaration element has, or null for a block of statements (fn, if, a Migration's steps...).</summary>
        public static Block Of(string keyword, bool refined = false) => keyword switch
        {
            "type" => refined ? Refinement : Record,
            "model" => Model,
            "job" => Job,
            "error" => Error,
            "extend" => Extend,
            "enum" => Enum,
            _ => null,
        };

        /// <summary>A statement (<c>echo</c>, <c>if</c>, <c>return</c>...) written straight inside a declaration's block.</summary>
        public static string StatementInside(Block block, string word) =>
            $"{word} is a statement, and a {block.Keyword}'s block holds only {block.Holds}." + block.Instead;

        /// <summary>A line of a declaration's block that isn't a member at all (<c>@log('x')</c>, <c>$x = 1</c>).</summary>
        public static string NotAMember(Block block) =>
            $"A {block.Keyword}'s block holds only {block.Holds}, one per line." + block.Instead;
    }
}

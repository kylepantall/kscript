using KScript.Syntax;
using KScript.Syntax.Markup;

namespace KScript.Language.Tests
{
    /// <summary>
    /// fn(n) { statements } inside an expression: the .kscript parser reads the statements into a nameless &lt;fn&gt;
    /// held by the statement (not one of its children, so it never runs as a statement), and the expression parser
    /// keeps the block as one node that points to it by the offset of its {.
    /// </summary>
    public class BlockFunctionParserTests
    {
        private static MarkupDocument Code(string text)
        {
            MarkupDocument doc = CodeParser.Parse(text);
            Assert.True(doc.Diagnostics.Count == 0, string.Join("\n", doc.Diagnostics));
            return doc;
        }

        [Theory]
        [InlineData("fn(price) {")]
        [InlineData("fn(price){")]
        [InlineData("fn( price ) {")]
        [InlineData("fn (price) {")]
        [InlineData("fn(price)\t{")]
        public void TheBlockIsHeldByItsStatementWithItsStatements(string head)
        {
            string source = $"$with_tax = $prices->map({head}\n  taxed = $price * 1.2\n  return $taxed\n}})\necho $with_tax";
            MarkupDocument doc = Code(source);
            MarkupElement statement = doc.RootElements.Single().ChildElements.First();
            MarkupElement block = Assert.Single(statement.FunctionBlocks);
            Assert.True(block.IsFunctionBlock);
            Assert.Equal("fn", block.Name);
            Assert.Same(statement, block.Parent);
            Assert.DoesNotContain(block, statement.ChildElements);
            Assert.Equal("price", block.GetAttributeValue("params"));
            Assert.Equal(new[] { "do", "return" }, block.ChildElements.Select(e => e.Name));
            int open = source.IndexOf('{');
            Assert.Same(block, doc.FunctionBlockAt(open));
            // The innermost element under the caret in the block is the block's statement.
            Assert.Equal("return", doc.FindElementAt(source.IndexOf("return", StringComparison.Ordinal) + 1).Name);

            var parsed = ExpressionParser.ParseStatements(source.Substring(0, source.IndexOf("\necho", StringComparison.Ordinal)));
            Assert.True(parsed.Success, string.Join("\n", parsed.Errors.Select(e => e.Message)));
            LambdaNode lambda = parsed.Root.DescendantsAndSelf().OfType<LambdaNode>().Single();
            Assert.True(lambda.IsBlock);
            Assert.Equal(open, lambda.Body.Span.Start);
            Assert.Equal(source.IndexOf("})", StringComparison.Ordinal) + 1, lambda.Body.Span.End);
        }

        [Fact]
        public void NestedBlocksAreHeldByTheStatementInTheOuterBlock()
        {
            string source = "$sums = $rows->map(fn(row) {\n  return $row->map(fn(cell) {\n    return $cell * 2\n  })\n})";
            MarkupDocument doc = Code(source);
            MarkupElement outer = doc.FunctionBlockAt(source.IndexOf('{'));
            MarkupElement inner = doc.FunctionBlockAt(source.LastIndexOf("fn(cell) {", StringComparison.Ordinal) + "fn(cell) ".Length);
            MarkupElement returns = Assert.Single(outer.ChildElements);
            Assert.Same(returns, inner.Parent);
            Assert.Equal(new[] { outer }, inner.Ancestors().Where(a => a.IsFunctionBlock));
            Assert.Equal(2, doc.DescendantElements().Count(e => e.IsFunctionBlock));
        }

        [Theory]
        [InlineData("$double = fn(n) => $n * 2")]
        [InlineData("$x = $obj->fn(1)")]
        [InlineData("$x = @fn(1)")]
        [InlineData("$x = $fn(1)")]
        public void OnlyFnWithABlockIsABlockFunction(string source)
        {
            Assert.Empty(CodeParser.Parse(source).FunctionBlocks);
        }

        [Fact]
        public void AnUnclosedBlockIsReported()
        {
            MarkupDocument doc = CodeParser.Parse("$doubled = $prices->map(fn(price) {\n  return $price * 2\n");
            Assert.Contains(doc.Diagnostics, d => d.Message.Contains("missing its closing }", StringComparison.Ordinal));
        }
    }
}

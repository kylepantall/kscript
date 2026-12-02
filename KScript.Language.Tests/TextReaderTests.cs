using KScript.Metadata;
using KScript.Syntax.Text;

namespace KScript.Language.Tests
{
    /// <summary>The shared text readers: type text, top-level splitting, quotes, name lists, flags and numbers.</summary>
    public class TextReaderTests
    {
        [Theory]
        [InlineData("string", "string", 0, false)]
        [InlineData("string[]?", "string", 1, true)]
        [InlineData("string(min: 1)[]", "string", 1, false)]
        [InlineData("string[](max: 5)", "string", 1, false)]
        [InlineData("int[][]", "int", 2, false)]
        [InlineData("Post.title", "Post.title", 0, false)]
        [InlineData(" uuid (v: 4) ? ", "uuid", 0, true)]
        [InlineData("(int|uuid)[]", "(int|uuid)", 1, false)]
        public void TypeTextReadsAType(string text, string head, int depth, bool optional)
        {
            TypeText type = TypeText.Read(text);
            Assert.NotNull(type);
            Assert.Equal(head, type.Head);
            Assert.Equal(depth, type.ListDepth);
            Assert.Equal(optional, type.Optional);
        }

        [Theory]
        [InlineData("string?[]")]
        [InlineData("string(min: 1")]
        [InlineData("foo bar")]
        [InlineData("")]
        public void TypeTextRefusesWhatIsNotAType(string text) => Assert.Null(TypeText.Read(text));

        [Fact]
        public void TypeTextHelpers()
        {
            Assert.Equal("string", TypeText.Bare("string(min: 1)[]?"));
            Assert.Equal("string[]?", TypeText.WithoutArguments("string(min: 1)[]?"));
            Assert.Equal("int", TypeText.ItemOf("int[]?"));
            Assert.Null(TypeText.ItemOf("int"));
            Assert.True(TypeText.IsList("string[](max: 5)"));
            Assert.False(TypeText.IsList("string?"));
            Assert.Equal(new[] { "draft", "int[]", "'a|b'" }, TypeText.Members("draft | int[] | 'a|b'"));
            Assert.True(TypeText.IsUnion("int|uuid"));
            Assert.False(TypeText.IsUnion("string(one_of: ['a|b'])"));
        }

        [Fact]
        public void TypeTextFindsWhereATypeEndsInSource()
        {
            const string code = "$x: string(min: 1)[]? = 'a'";
            Assert.Equal(code.IndexOf(" =", StringComparison.Ordinal), TypeText.End(code, 3, code.Length));
            const string union = "s: draft | live |> f";
            Assert.Equal(union.IndexOf(" |>", StringComparison.Ordinal), TypeText.End(union, 3, union.Length));
            Assert.Equal(-1, TypeText.End("x: string(min: 1\n)", 3, 18));
        }

        [Fact]
        public void TopLevelSplitsOutsideBracketsAndQuotes()
        {
            Assert.Equal(new[] { "a", " f(b, c)", " 'd,e'", " \"x\\\",y\"" }, TopLevel.Split("a, f(b, c), 'd,e', \"x\\\",y\"", ','));
            Assert.Equal(new[] { ("a", 0), ("b", 2) }, TopLevel.Parts("a,b", ',').ToArray());
            Assert.Equal(5, TopLevel.IndexOf("[1,2],3", ','));
            Assert.Equal(5, TopLevel.MatchingClose("(a(b))", 0));
            Assert.Equal(-1, TopLevel.MatchingClose("(a\n)", 0, withinLine: true));
            Assert.Equal(0, TopLevel.MatchingOpen("(a, ')')", 7));
        }

        [Fact]
        public void QuotesUnquoteOneWholeString()
        {
            Assert.Equal("mail", Quotes.UnquoteWhole(" 'mail' "));
            Assert.Equal("say \"hi\"", Quotes.UnquoteWhole("\"say \\\"hi\\\"\""));
            Assert.Equal("'a' + 'b'", Quotes.UnquoteWhole("'a' + 'b'"));
            Assert.False(Quotes.TryUnquoteWhole("mail", out _));
        }

        [Fact]
        public void NameListsCanSplitOnBars()
        {
            Assert.Equal(new[] { "NotFound", "Conflict" }, NameList.Names("NotFound | Conflict", bars: true));
            Assert.Equal(new[] { "IO", "Network" }, NameList.Names("[IO, 'Network']", bars: true));
            Assert.Equal(new[] { "a|b" }, NameList.Names("'a|b'", bars: true));
            Assert.Equal(new[] { "a | b" }, NameList.Names("a | b"));
        }

        [Fact]
        public void FlagsAndNumbersReadAsTheRuntimeReadsThem()
        {
            Assert.True(FlagText.IsYes("on"));
            Assert.True(FlagText.IsYes(" Yes "));
            Assert.False(FlagText.IsYes("t"));
            Assert.Null(FlagText.Read("maybe"));
            Assert.True(FlagText.IsNo("off"));
            Assert.False(FlagText.IsNo(""));
            Assert.True(NumberText.TryRead(" -1.5e2 ", out double n) && n == -150);
            Assert.False(NumberText.IsNumber("NaN"));
            Assert.False(NumberText.IsNumber("Infinity"));
            Assert.False(NumberText.IsNumber(""));
            Assert.Equal(true, KScript.Runtime.Values.ParseBool("on"));
        }

        [Fact]
        public void DatesReadWrittenTextInLocalTimeAndStoredTimesInUtc()
        {
            Assert.True(KScript.Runtime.Dates.TryRead("2026-11-20 09:30", out DateTime local));
            Assert.Equal(DateTimeKind.Local, local.Kind);
            Assert.False(KScript.Runtime.Dates.TryRead("1.5", out _));
            Assert.Equal(new DateTime(2026, 11, 20, 9, 30, 0, DateTimeKind.Utc), KScript.Runtime.Dates.ReadStored("2026-11-20T09:30:00"));
            Assert.Null(KScript.Runtime.Dates.ReadStored("soon"));
            Assert.Throws<KScript.Runtime.KScriptException>(() => KScript.Runtime.Dates.Read(12, "@format_date()"));
        }
    }
}

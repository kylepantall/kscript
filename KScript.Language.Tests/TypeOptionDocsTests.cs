using KScript.Language.Catalog;
using KScript.Language.Features;
using KScript.Metadata;

namespace KScript.Language.Tests
{
    /// <summary>
    /// The options of <c>type</c> as the docs and hover show them in a .kscript file: each says what its value is and
    /// which types it goes on, from the same table (<see cref="TypeOptions"/>) the editor and runtime check with.
    /// </summary>
    public class TypeOptionDocsTests
    {
        private static ElementInfo Type => LanguageCatalog.Default.GetElement("type");

        [Fact]
        public void EveryOptionSaysWhichTypesItGoesOn()
        {
            foreach (AttributeInfo option in Type.Attributes)
                Assert.True(option.For == TypeOptions.For(option.Name), $"{option.Name} should be for {TypeOptions.For(option.Name)}");
            Assert.Equal(TypeKinds.Records, Type.GetAttribute("extra").For);
            Assert.Equal(TypeKinds.Refinements, Type.GetAttribute("one_of").For);
            Assert.Equal(TypeKinds.Any, Type.GetAttribute("pattern").For);
        }

        [Theory]
        [InlineData("min")]
        [InlineData("max")]
        [InlineData("pattern")]
        [InlineData("one_of")]
        [InlineData("not")]
        public void RulesSayWhatTheirValueIs(string rule) => Assert.NotNull(Type.GetAttribute(rule).ValueHint);

        [Fact]
        public void TheKScriptOptionsUseNoXmlWording()
        {
            foreach (AttributeInfo option in CodeStatementHelp.Options(Type))
                Assert.DoesNotContain("=\"", option.Description, StringComparison.Ordinal);
        }

        [Fact]
        public void HoverSaysWhichTypesAnOptionIsFor()
        {
            string markdown = LanguageService.ElementMarkdown(Type, code: true);
            Assert.Contains("For types with fields only.", markdown);
            Assert.Contains("For types made from one built-in type only.", markdown);
        }
    }
}

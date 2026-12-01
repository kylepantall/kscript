namespace KScript.Language.Tests.Editor
{
    /// <summary>Runs <see cref="DocLinkScenarios"/> as <see cref="EditorScenarioTests"/> runs the others.</summary>
    public class DocLinkScenarioTests
    {
        public static IEnumerable<object[]> Ids() => DocLinkScenarios.Cases().Select(s => new object[] { s.Id });

        [Fact]
        public void IdsAreUniqueAcrossAllScenarios() =>
            Assert.Empty(DocLinkScenarios.Cases().Select(s => s.Id).Intersect(EditorScenarios.All.Select(s => s.Id))
                .Concat(DocLinkScenarios.Cases().GroupBy(s => s.Id).Where(g => g.Count() > 1).Select(g => g.Key)));

        [Theory]
        [MemberData(nameof(Ids))]
        public void Scenario(string id)
        {
            EditorScenario scenario = DocLinkScenarios.Cases().Single(s => s.Id == id);
            string failure = scenario.Check(new EditorContext(scenario));
            Assert.True(failure == null, $"{id} ({scenario.File}): {failure}");
        }
    }
}

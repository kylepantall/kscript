namespace KScript.Language.Tests.Editor
{
    /// <summary>Runs <see cref="FactoryScenarios"/> as <see cref="EditorScenarioTests"/> runs the others.</summary>
    public class FactoryScenarioTests
    {
        public static IEnumerable<object[]> Ids() => FactoryScenarios.All().Select(s => new object[] { s.Id });

        [Fact]
        public void IdsAreUniqueAcrossAllScenarios() =>
            Assert.Empty(FactoryScenarios.All().Select(s => s.Id).Intersect(EditorScenarios.All.Select(s => s.Id))
                .Concat(FactoryScenarios.All().GroupBy(s => s.Id).Where(g => g.Count() > 1).Select(g => g.Key)));

        [Theory]
        [MemberData(nameof(Ids))]
        public void Scenario(string id)
        {
            EditorScenario scenario = FactoryScenarios.All().Single(s => s.Id == id);
            string failure = scenario.Check(new EditorContext(scenario));
            Assert.True(failure == null, $"{id} ({scenario.File}): {failure}");
        }
    }
}

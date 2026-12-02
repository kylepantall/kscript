namespace KScript.Language.Tests.Editor
{
    /// <summary>Runs <see cref="DollarDeclarationScenarios"/> as <see cref="EditorScenarioTests"/> runs the others.</summary>
    public class DollarDeclarationScenarioTests
    {
        public static IEnumerable<object[]> Ids() => DollarDeclarationScenarios.All().Select(s => new object[] { s.Id });

        [Fact]
        public void IdsAreUniqueAcrossAllScenarios() =>
            Assert.Empty(DollarDeclarationScenarios.All().Select(s => s.Id).Intersect(EditorScenarios.All.Select(s => s.Id))
                .Concat(DollarDeclarationScenarios.All().GroupBy(s => s.Id).Where(g => g.Count() > 1).Select(g => g.Key)));

        [Theory]
        [MemberData(nameof(Ids))]
        public void Scenario(string id)
        {
            EditorScenario scenario = DollarDeclarationScenarios.All().Single(s => s.Id == id);
            string failure = scenario.Check(new EditorContext(scenario));
            Assert.True(failure == null, $"{id} ({scenario.File}): {failure}");
        }
    }
}

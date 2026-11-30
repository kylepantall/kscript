namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// Runs each <see cref="EditorScenarios"/> scenario against the fixture project. A scenario passes when its check
    /// passes; a pending one must still fail, so a fix that makes it pass also removes its Until. Run with
    /// KSCRIPT_SHOW_PENDING=1 to see why each pending scenario still fails.
    /// </summary>
    public class EditorScenarioTests
    {
        public static IEnumerable<object[]> Ids() => EditorScenarios.All.Select(s => new object[] { s.Id });

        [Fact]
        public void ScenarioIdsAreUnique() =>
            Assert.Empty(EditorScenarios.All.GroupBy(s => s.Id).Where(g => g.Count() > 1).Select(g => g.Key));

        [Theory]
        [MemberData(nameof(Ids))]
        public void Scenario(string id)
        {
            EditorScenario scenario = EditorScenarios.All.Single(s => s.Id == id);
            string failure = scenario.Check(new EditorContext(scenario));
            if (scenario.Pending == null)
            {
                Assert.True(failure == null, $"{id} ({scenario.File}): {failure}");
            }
            else
            {
                Assert.False(failure == null, $"{id} now passes: remove its Until(\"{scenario.Pending}\").");
                if (Environment.GetEnvironmentVariable("KSCRIPT_SHOW_PENDING") == "1") Assert.Fail($"PENDING {id}: {failure}");
            }
        }
    }
}

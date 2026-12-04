using KScript.Language.Analysis;
using KScript.Language.Features;

namespace KScript.Language.Tests.Editor
{
    /// <summary>
    /// Asks every editor feature (suggestions, hover, signature help, go to definition, references and rename) at every
    /// offset of every file in samples/, and checks that none of them throws. One test per file, so a failure names the
    /// file, and the files are split into four classes, which xUnit runs side by side: as one test it took over six
    /// minutes on Linux and longer than the Windows job's time limit.
    /// </summary>
    public abstract class SampleFeatureTests
    {
        private const int Shards = 4;

        private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "samples");

        public static IEnumerable<object[]> Files() =>
            Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(Root, p).Replace('\\', '/'))
                .OrderBy(p => p, StringComparer.Ordinal)
                .Select(p => new object[] { p });

        protected static IEnumerable<object[]> Shard(int shard) =>
            Files().Where((_, i) => i % Shards == shard);

        protected static void NeverThrow(string file)
        {
            string path = Path.Combine(Root, file);
            string text = File.ReadAllText(path);
            var service = new LanguageService(files: DiskFileSystem.Instance);
            DocumentAnalysis a = service.Analyze(text, path);
            for (int offset = 0; offset <= text.Length; offset++)
            {
                service.GetCompletions(a, offset);
                service.GetHover(a, offset);
                service.GetSignatureHelp(a, offset);
                service.GetDefinition(a, offset);
                service.GetReferences(a, offset, true);
                service.PrepareRename(a, offset);
            }
            service.GetOutline(a);
            service.GetSemanticTokens(a);
        }

        [Fact]
        public void EveryFileIsInOneShard() =>
            Assert.Equal(Files().Count(), Enumerable.Range(0, Shards).Sum(s => Shard(s).Count()));
    }

    public class SampleFeatureTests0 : SampleFeatureTests
    {
        public static IEnumerable<object[]> Files0() => Shard(0);

        [Theory]
        [MemberData(nameof(Files0))]
        public void FeaturesNeverThrow(string file) => NeverThrow(file);
    }

    public class SampleFeatureTests1 : SampleFeatureTests
    {
        public static IEnumerable<object[]> Files1() => Shard(1);

        [Theory]
        [MemberData(nameof(Files1))]
        public void FeaturesNeverThrow(string file) => NeverThrow(file);
    }

    public class SampleFeatureTests2 : SampleFeatureTests
    {
        public static IEnumerable<object[]> Files2() => Shard(2);

        [Theory]
        [MemberData(nameof(Files2))]
        public void FeaturesNeverThrow(string file) => NeverThrow(file);
    }

    public class SampleFeatureTests3 : SampleFeatureTests
    {
        public static IEnumerable<object[]> Files3() => Shard(3);

        [Theory]
        [MemberData(nameof(Files3))]
        public void FeaturesNeverThrow(string file) => NeverThrow(file);
    }
}

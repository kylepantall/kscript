using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Syntax;
using KScript.Syntax.Markup;

namespace KScript.Language.Tests
{
    /// <summary>The language's one-spelling rules, where they first missed a case.</summary>
    public class LanguageRuleFollowUpTests
    {
        private static string Folder => AnalyzerCoverageTests.Folder;

        private static DocumentAnalysis Code(string text, IFileSystem files = null, string file = "app.kscript") =>
            TestHelpers.WithoutUnused(Analyzer.Analyze(text, Path.Combine(Folder, file), files ?? EmptyFileSystem.Instance));

        [Fact]
        public void BareReferencesInCodeStringsWarnAndHaveStringColorUntilWrapped()
        {
            const string text = """
                fn testing(arg1: number, arg2: number) {
                  throw Error(message: "$arg1 and {$arg2}")
                }
                echo "$config.name"
                echo '$arg1'
                """;
            var analysis = Code(text);
            var warnings = analysis.Diagnostics.Where(d => d.Code == DiagnosticCodes.BareStringInterpolation).OrderBy(d => d.Span.Start).ToArray();
            Assert.Equal(new[] { "$arg1", "$config.name" }, warnings.Select(d => analysis.Source[d.Span]));
            var tokens = new LanguageService().GetSemanticTokens(analysis);
            foreach (Diagnostic warning in warnings)
            {
                Assert.Equal(DiagnosticSeverity.Error, warning.Severity);
                Assert.Contains(tokens, token => token.Span.Equals(warning.Span) && token.Type == SemanticTokenType.String);
                Assert.DoesNotContain(tokens, token => warning.Span.Contains(token.Span.Start) && token.Type != SemanticTokenType.String);
            }
            int braced = text.IndexOf("$arg2", StringComparison.Ordinal);
            Assert.Contains(tokens, token => token.Span.Contains(braced) && token.Type == SemanticTokenType.Parameter);
            (string fixedText, int count) = Fixer.Apply(text, "app.kscript");
            Assert.Equal(2, count);
            Assert.Contains("message: \"{ $arg1 } and {$arg2}\"", fixedText);
            Assert.Contains("echo \"{ $config.name }\"", fixedText);
            Assert.DoesNotContain(Code(fixedText).Diagnostics, d => d.Code == DiagnosticCodes.BareStringInterpolation);
        }

        [Fact]
        public void InlineCatchOnlyHandlesTheProtectedExpressionAndMatchingErrors()
        {
            const string declaration = "fn fail() { throw Validation \"Invalid\" }\n";
            Assert.DoesNotContain(Code(declaration + "echo @fail() catch => $err.message").Diagnostics,
                diagnostic => diagnostic.Code == DiagnosticCodes.UnhandledError || diagnostic.Severity == DiagnosticSeverity.Error);
            Assert.Contains(Code(declaration + "echo @fail() catch NotFound => 'Missing'").Diagnostics,
                diagnostic => diagnostic.Code == DiagnosticCodes.UnhandledError);
            Assert.Contains(Code(declaration + "echo @fail() catch => null").Diagnostics,
                d => d.Code == DiagnosticCodes.UnhandledError);
            Assert.Contains(Code(declaration + "echo @fail() catch => @fail()").Diagnostics,
                diagnostic => diagnostic.Code == DiagnosticCodes.UnhandledError);
            Assert.Contains(Code("guard false else { echo 'Oops' }").Diagnostics,
                diagnostic => diagnostic.Code == DiagnosticCodes.StatementSyntax && diagnostic.Message.Contains("failure block"));
        }

        [Fact]
        public void AnImportedTypeIsNamedBareToo()
        {
            var files = new AnalyzerCoverageTests.Files(("models/product.kscript", "import KScript.Data\n\nmodel Product {\n  name: string\n}\n"));
            DocumentAnalysis a = Code("""
                import KScript.Data
                import "models/product.kscript"

                echo $Product->count()
                for p in $Product->get() {
                  echo $p.name
                }
                $kind = Product
                echo $kind
                """, files);
            List<Diagnostic> found = a.Diagnostics.Where(d => d.Code == DiagnosticCodes.TypeForm).ToList();
            Assert.Equal(2, found.Count);
            Assert.All(found, d => Assert.Equal("Write Product", d.Fixes[0].Title));
        }

        [Fact]
        public void AnUnknownBareNameStillFillsItsParameter()
        {
            // The job isn't declared here (as in a docs example): one error for the name, not a second for the argument.
            DocumentAnalysis a = Code("""
                import KScript.Queue

                $queue = @fake_queue()
                echo $queue->count_of(SendWelcome)
                """);
            Assert.DoesNotContain(a.Diagnostics, d => d.Code == DiagnosticCodes.ArgumentCount);
            Assert.Contains(a.Diagnostics, d => d.Code == DiagnosticCodes.UndefinedVariable && d.Message.Contains("SendWelcome", StringComparison.Ordinal));

            // With nothing given, the argument is still asked for.
            DocumentAnalysis none = Code("import KScript.Queue\n\n$queue = @fake_queue()\necho $queue->count_of()\n");
            Assert.Contains(none.Diagnostics, d => d.Code == DiagnosticCodes.ArgumentCount);

            var files = new AnalyzerCoverageTests.Files(("jobs/send-welcome.kscript", "import KScript.Queue\n\njob SendWelcome {\n  user_id: int\n\n  fn handle() {\n    echo $user_id\n  }\n}\n"));
            TestHelpers.AssertClean(Code("import KScript.Queue\nimport \"jobs/send-welcome.kscript\"\n\n$queue = @fake_queue()\necho $queue->count_of(SendWelcome)\n", files));
        }

        private static List<string> Completions(string textWithCaret, string file)
        {
            var service = new LanguageService(files: EmptyFileSystem.Instance);
            (string text, int offset) = TestHelpers.WithCaret(textWithCaret);
            return service.GetCompletions(service.Analyze(text, Path.Combine(Folder, file)), offset).Select(i => i.Label).ToList();
        }

        [Fact]
        public void ABooleanArgumentIsOfferedTrueAndFalse()
        {
            Assert.Equal(new[] { "true", "false" }, Completions("import KScript.Documents\n\nDocument(to: 'a.pdf') {\n  Section(title: 'One', numbered: ‸) {\n  }\n}\n", "app.kscript"));
            Assert.Equal(new[] { "true", "false" }, Completions("<kscript><let name=\"x\" value=\"1\" const=\"‸\" /></kscript>", "app.ks.xml"));
            // The flag on its own is the argument's name.
            Assert.Contains("numbered", Completions("import KScript.Documents\n\nDocument(to: 'a.pdf') {\n  Section(title: 'One', ‸) {\n  }\n}\n", "app.kscript"));
        }

        [Theory]
        [InlineData("<kscript><wait duration=\"2\" /></kscript>", "<kscript><wait duration=\"2s\" /></kscript>")]
        [InlineData("<kscript><wait duration=\"'500ms'\" /></kscript>", "<kscript><wait duration=\"500ms\" /></kscript>")]
        [InlineData("<kscript><import package=\"KScript.Cache\" /><do>$cache->set('a', 1, ttl: 90)</do></kscript>", "<kscript><import package=\"KScript.Cache\" /><do>$cache->set('a', 1, ttl: 90s)</do></kscript>")]
        [InlineData("<kscript><import package=\"KScript.Cache\" /><do>$cache->set('a', 1, ttl: '10m')</do></kscript>", "<kscript><import package=\"KScript.Cache\" /><do>$cache->set('a', 1, ttl: 10m)</do></kscript>")]
        public void ALengthOfTimeHasItsUnitInXmlToo(string xml, string fixedXml)
        {
            DocumentAnalysis a = Code(xml, file: "app.ks.xml");
            Diagnostic d = Assert.Single(a.Diagnostics, x => x.Code == DiagnosticCodes.DurationUnit);
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.Contains("with its unit and no quotes", d.Message);
            Assert.Equal(fixedXml, Apply(xml, d.Fixes[0]));
            Assert.Equal(fixedXml, Fixer.Apply(xml, Path.Combine(Folder, "app.ks.xml")).Text);
            Assert.DoesNotContain(Code(fixedXml, file: "app.ks.xml").Diagnostics, x => x.Code == DiagnosticCodes.DurationUnit || x.Severity == DiagnosticSeverity.Error);
        }

        [Fact]
        public void ADurationWithItsUnitIsLeftAloneInXml()
        {
            Assert.DoesNotContain(Code("<kscript><wait duration=\"1m30s\" /><let name=\"n\" value=\"2s\" /><wait duration=\"$n\" /></kscript>", file: "app.ks.xml").Diagnostics, x => x.Code == DiagnosticCodes.DurationUnit);
        }

        private static List<string> Names(DocumentAnalysis a) =>
            a.Diagnostics.Where(d => d.Code == DiagnosticCodes.NamingStyle).OrderBy(d => d.Span.Start).Select(d => d.Message.Substring(0, d.Message.IndexOf(':'))).ToList();

        private static string Apply(string text, QuickFix fix) =>
            fix.Changes.OrderByDescending(c => c.Span.Start).Aggregate(text, (t, c) => t.Substring(0, c.Span.Start) + c.NewText + t.Substring(c.Span.End));

        [Fact]
        public void DeclaredNamesFollowTheLanguagesOwn()
        {
            const string code = """
                type repo_info {
                  fullName: string
                  stars: int
                }

                enum colour { red, green }

                error Not_Found {
                  itemId: int
                }

                const $MaxItems = 5

                fn showRepo(repoInfo: repo_info, Count: int = 1) {
                  $totalStars = $repoInfo.stars * $Count
                  $totalStars += $MaxItems
                  for eachOne in [1, 2] {
                    echo $eachOne + $totalStars
                  }
                  echo [1]->map(fn(theItem) => $theItem * 2)
                }

                @showRepo(repo_info(fullName: 'a', stars: 1))
                echo colour.red
                throw Not_Found(itemId: 1)
                """;
            DocumentAnalysis a = Code(code);
            Assert.Equal(new[]
            {
                "Name the type RepoInfo", "Name the field full_name", "Name the enum Colour", "Name the error type NotFound", "Name the field item_id",
                "Name the constant max_items", "Name the function show_repo", "Name the parameter repo_info", "Name the parameter count",
                "Name the variable total_stars", "Name the variable each_one", "Name the parameter the_item",
            }, Names(a));
            Assert.All(a.Diagnostics.Where(d => d.Code == DiagnosticCodes.NamingStyle), d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));

            // A variable is this file's alone, so its fix renames every use. A name other files or callers may use has no fix.
            Diagnostic variable = a.Diagnostics.Single(d => d.Message.StartsWith("Name the variable total_stars", StringComparison.Ordinal));
            string renamed = Apply(code, variable.Fixes[0]);
            Assert.DoesNotContain("totalStars", renamed);
            Assert.Contains("$total_stars = $repoInfo.stars * $Count\n  $total_stars += $MaxItems", renamed.Replace("\r", string.Empty));
            Assert.Contains("echo $eachOne + $total_stars", renamed);
            Diagnostic loop = a.Diagnostics.Single(d => d.Message.StartsWith("Name the variable each_one", StringComparison.Ordinal));
            Assert.Contains("for each_one in [1, 2] {", Apply(code, loop.Fixes[0]));
            Assert.Contains("echo $each_one + $totalStars", Apply(code, loop.Fixes[0]));
            Assert.All(a.Diagnostics.Where(d => d.Code == DiagnosticCodes.NamingStyle && !d.Message.StartsWith("Name the variable", StringComparison.Ordinal)), d => Assert.True(d.Fixes == null || d.Fixes.Count == 0));
            // It isn't applied by check --fix: a rename is the writer's to make.
            Assert.DoesNotContain(DiagnosticCodes.NamingStyle, Fixer.Rules);
        }

        [Fact]
        public void NamesThatFollowTheRulesAreLeftAlone()
        {
            DocumentAnalysis a = Code("""
                type RepoInfo {
                  full_name: string
                  html5_url?: string
                }

                enum Size { small, large }

                const $max_items = 5

                fn _unused_helper(_ignored: int) => 1

                fn show_repo(repo: RepoInfo, count: int = 1) {
                  $x2 = $count + $max_items
                  $taken = $x2
                  for _ in [1, 2] {
                    echo $repo.full_name + $taken
                  }
                }

                @show_repo(RepoInfo(full_name: 'a'))
                echo Size.small
                """);
            Assert.Empty(Names(a));

            // A variable isn't renamed onto a name the file already has.
            DocumentAnalysis taken = Code("$total_stars = 1\n$totalStars = 2\necho $total_stars + $totalStars\n".Replace("\\n", "\n"));
            Diagnostic d = Assert.Single(taken.Diagnostics, x => x.Code == DiagnosticCodes.NamingStyle);
            Assert.True(d.Fixes == null || d.Fixes.Count == 0);
        }

        [Fact]
        public void XmlDeclarationsAreNamedTheSameWay()
        {
            const string xml = """
                <kscript>
                  <type name="repo_info" fields="fullName: string, stars: int" />
                  <let name="totalStars" value="1" />
                  <fn name="showRepo" params="repoInfo: int">
                    <do>totalStars += 1</do>
                    <echo>{ $repoInfo } { $totalStars }</echo>
                  </fn>
                  <for each="eachOne" in="[1, 2]">
                    <echo>$eachOne</echo>
                  </for>
                  <call fn="showRepo" args="1" />
                  <let name="good_name" value="1" />
                  <echo>$good_name</echo>
                </kscript>
                """;
            DocumentAnalysis a = Code(xml, file: "app.ks.xml");
            Assert.Equal(new[]
            {
                "Name the type RepoInfo", "Name the field full_name", "Name the variable total_stars", "Name the function show_repo",
                "Name the parameter repo_info", "Name the variable each_one",
            }, Names(a));
            Diagnostic variable = a.Diagnostics.Single(d => d.Message.StartsWith("Name the variable total_stars", StringComparison.Ordinal));
            string renamed = Apply(xml, variable.Fixes[0]);
            Assert.Contains("<let name=\"total_stars\" value=\"1\" />", renamed);
            Assert.Contains("<do>total_stars += 1</do>", renamed);
            Assert.Contains("{ $total_stars }", renamed);
        }

        [Theory]
        [InlineData("userName", "user_name")]
        [InlineData("UserName", "user_name")]
        [InlineData("HTMLParser", "html_parser")]
        [InlineData("MAX_ITEMS", "max_items")]
        [InlineData("_privateThing", "_private_thing")]
        public void NamesAreSuggestedInSnakeCase(string name, string expected)
        {
            DocumentAnalysis a = Code(name + " = 1\necho $" + name + "\n");
            Assert.Contains("Name the variable " + expected + ":", Assert.Single(a.Diagnostics, d => d.Code == DiagnosticCodes.NamingStyle).Message);
        }

        [Fact]
        public void TheLogarithmHasItsOwnNameAndLogIsOnlyTheStatement()
        {
            DocumentAnalysis old = Code("import KScript.Math\n\necho @log(8, 2)\n");
            Diagnostic renamed = Assert.Single(old.Diagnostics, d => d.Code == DiagnosticCodes.RetiredCommand);
            Assert.Contains("renamed to @logarithm(number, base?)", renamed.Message);

            DocumentAnalysis now = Code("import KScript.Math\n\necho @logarithm(8, 2)\nlog(level: warn) \"Retrying\"\n");
            Assert.DoesNotContain(now.Diagnostics, d => d.Severity == DiagnosticSeverity.Error || d.Message.Contains("logarithm"));
            Assert.False(KScript.Runtime.Conventions.StatementAndCommand.ContainsKey("log"));
        }
    }
}

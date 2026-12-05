using KScript.Language.Analysis;
using KScript.Language.Features;

namespace KScript.Language.Tests
{
    /// <summary>Lines of a .kscript type or model block: settings and rules are suggested as you type, with their docs on hover.</summary>
    public class TypeBodyCompletionTests
    {
        private static readonly LanguageService Service = new LanguageService(files: EmptyFileSystem.Instance);

        private static string Path => System.IO.Path.Combine(AnalyzerCoverageTests.Folder, "app.kscript");

        private static List<CompletionItem> Complete(string textWithCaret, string trigger = null)
        {
            (string text, int offset) = TestHelpers.WithCaret(textWithCaret);
            return Service.GetCompletions(Service.Analyze(text, Path), offset, trigger);
        }

        private static List<string> Labels(string textWithCaret) => Complete(textWithCaret).Select(i => i.Label).ToList();

        private static HoverResult Hover(string textWithCaret)
        {
            (string text, int offset) = TestHelpers.WithCaret(textWithCaret);
            return Service.GetHover(Service.Analyze(text, Path), offset);
        }

        private static string Model(string body) => "import KScript.Data\n\nmodel Note {\n" + body + "\n}\n";

        [Fact]
        public void AModelsBracketsSuggestItsOptions()
        {
            List<CompletionItem> items = Complete("import KScript.Data\n\nmodel Note(auto_create, hi‸) {\n  user_id: string\n}\n");
            CompletionItem hidden = Assert.Single(items, i => i.Label == "hidden");
            Assert.Equal("hidden: [$1]", hidden.InsertText);
            Assert.True(hidden.IsSnippet);
            Assert.Equal(2, hidden.ReplaceSpan.Length);
            Assert.Contains("left out of JSON", hidden.Documentation);
            Assert.Equal("model option", hidden.Detail);
            // An option the model already has isn't offered again.
            Assert.DoesNotContain(items, i => i.Label == "auto_create");
            // Timestamps and soft deletes are mixins now, so they aren't offered as options.
            Assert.DoesNotContain(items, i => i.Label is "timestamps" or "soft_deletes");
            // A flag is on by being named, and the others take a value.
            items = Complete("import KScript.Data\n\nmodel Note(‸) {\n}\n");
            Assert.Equal("auto_create", Assert.Single(items, i => i.Label == "auto_create").InsertText);
            Assert.Equal("key: '$1'", Assert.Single(items, i => i.Label == "key").InsertText);
            Assert.Equal("table: '$1'", Assert.Single(items, i => i.Label == "table").InsertText);
            // Not where a value goes.
            Assert.DoesNotContain("auto_create", Labels("import KScript.Data\n\nmodel Note(table: ‸) {\n}\n"));
        }

        [Fact]
        public void AModelsExtraOptionAndBasesAreSuggested()
        {
            const string import = "import KScript.Data\n\n";
            Assert.Contains("extra", Labels(import + "model Note(‸) {\n}\n"));
            Assert.Equal(new[] { "drop", "keep", "error" }, Labels(import + "model Note(extra: ‸) {\n}\n"));
            Assert.Equal(new[] { "drop", "keep", "error" }, Labels(import + "model Note(extra: '‸') {\n}\n"));
            List<string> bases = Labels(import + "model Note extends ‸ {\n  title: string\n}\n");
            Assert.Contains("Timestamps", bases);
            Assert.Contains("SoftDeletes", bases);
            Assert.DoesNotContain("auto_create", bases);
        }

        [Fact]
        public void AListInAModelsBracketsSuggestsItsFields()
        {
            const string import = "import KScript.Data\n\n";
            Assert.Equal(new[] { "title", "body", "id", "created_at", "updated_at", "deleted_at" },
                Labels(import + "model Note(hidden: [‸]) extends [Timestamps, SoftDeletes] {\n  title: string\n  body?: string\n}\n"));
            // Fields already listed aren't offered again, and a word typed is replaced.
            List<CompletionItem> items = Complete(import + "model Note(index: [title, bo‸]) {\n  title: string\n  body: string\n}\n");
            Assert.Equal(new[] { "body", "id" }, items.Select(i => i.Label));
            Assert.Equal(2, items[0].ReplaceSpan.Length);
            Assert.Equal("string", items[0].Detail);
            // A set of fields that is unique together is a list in the list.
            Assert.Equal(new[] { "slug", "id" }, Labels(import + "model Post(unique: [[team, ‸]]) {\n  slug: string\n  team: int\n}\n"));
            // After the list, the next option.
            Assert.Contains("auto_create", Labels(import + "model Note(hidden: [title], ‸) {\n  title: string\n}\n"));
            Assert.DoesNotContain("title", Labels(import + "model Note(hidden: [title], ‸) {\n  title: string\n}\n"));
        }

        private const string License = """
            import KScript.Data
            type ProductName with [string] { min: 1 }
            model Other { other_field: string }
            model PortalLicense(
              key: 'key_hash',
              index: [owner_id],
              hidden: [FIELDS]
            ) {
              key_hash: string
              product: ProductName
              owner_id?: string
              registered_at?: string
            }
            """;

        [Fact]
        public void OpeningTheHiddenListSuggestsOnlyTheFieldsOfThisModel()
        {
            var fields = Complete(License.Replace("FIELDS", "‸"), "[");
            Assert.Equal(new[] { "key_hash", "product", "owner_id", "registered_at" }, fields.Select(i => i.Label));
            Assert.All(fields, i => Assert.Equal(CompletionKind.Field, i.Kind));
            Assert.Equal("ProductName", fields.Single(i => i.Label == "product").Detail);
            Assert.True(Complete(License.Replace("hidden: [FIELDS]", "hi‸")).Single(i => i.Label == "hidden").SuggestAgain);
        }

        [Fact]
        public void EditingAFieldListUsesTheWholeTokenAndOmitsSiblingsOnEitherSide()
        {
            var fields = Complete(License.Replace("FIELDS", "key_hash,\n    ow‸ner, registered_at"));
            Assert.Equal(new[] { "product", "owner_id" }, fields.Select(i => i.Label));
            Assert.Equal(5, fields.Single(i => i.Label == "owner_id").ReplaceSpan.Length);

            fields = Complete(License.Replace("FIELDS", "key_hash,‸"), ",");
            Assert.Equal(new[] { "product", "owner_id", "registered_at" }, fields.Select(i => i.Label));
            Assert.Equal(" owner_id", fields.Single(i => i.Label == "owner_id").InsertText);
        }

        [Theory]
        [InlineData("hidden: ‸", "[owner_id]")]
        [InlineData("hidden: ‸[]", "[owner_id]")]
        [InlineData("hidden: [key_hash,  ‸]", "[key_hash,  owner_id]")]
        [InlineData("hidden: [key_hash, ‸owner_id]", "[key_hash, owner_id]")]
        public void PickingAFieldAfterASpaceKeepsTheListSyntax(string option, string value)
        {
            string source = License.Replace("hidden: [FIELDS]", option);
            var item = Assert.Single(Complete(source, " "), i => i.Label == "owner_id");
            string text = source.Replace("‸", "");
            string edited = text.Remove(item.ReplaceSpan.Start, item.ReplaceSpan.Length)
                .Insert(item.ReplaceSpan.Start, item.InsertText ?? item.Label);
            Assert.Equal(License.Replace("[FIELDS]", value), edited);
        }

        [Theory]
        [InlineData("hidden: [‸]", "[", "key_hash")]
        [InlineData("hidden: [key_hash,‸]", ",", " owner_id")]
        [InlineData("hidden: [key_hash, ‸]", " ", "owner_id")]
        public void LegacyModelSettingLinesSupportTheSameTypingTriggers(string line, string trigger, string inserted)
        {
            var items = Complete(Model("  " + line + "\n  key_hash: string\n  owner_id: string"), trigger);
            Assert.Contains(items, i => (i.InsertText ?? i.Label) == inserted);
        }

        [Theory]
        [InlineData("$x = [1, ‸2]")]
        [InlineData("echo ‸")]
        [InlineData("model Note {\n  ‸\n}")]
        [InlineData("model Note(hidden: [title] ‸) { title: string }")]
        [InlineData("model Note(hidden: ‸[title]) { title: string }")]
        [InlineData("model Note(hidden: ‸\n  [title]) { title: string }")]
        public void SpacesOutsideAnOptionCompletionStayQuiet(string source)
        {
            Assert.Empty(Complete(source, " "));
        }

        [Theory]
        [InlineData("key: 'ke‸y_hash'")]
        [InlineData("key: \"ke‸y_hash\"")]
        public void AKeyOffersDeclaredFieldsAndReplacesJustTheName(string key)
        {
            var fields = Complete(License.Replace("key: 'key_hash'", key).Replace("FIELDS", "key_hash"));
            Assert.Equal(new[] { "key_hash", "product", "owner_id", "registered_at" }, fields.Select(i => i.Label));
            Assert.Equal(8, fields[0].ReplaceSpan.Length);
        }

        [Fact]
        public void CompositeIndexesCanReuseFieldsFromOtherIndexes()
        {
            var fields = Complete(License.Replace("index: [owner_id]", "index: [owner_id, [product, ‸]]").Replace("FIELDS", ""));
            Assert.Equal(new[] { "key_hash", "owner_id", "registered_at" }, fields.Select(i => i.Label));
            Assert.Empty(Complete("$x = [‸]", "["));
        }

        [Fact]
        public void ALineInAModelSuggestsRulesAndFnNotOptions()
        {
            // Options go in the brackets, so a line of the block is a field, validate or fn.
            List<string> typed = Labels(Model("  hi‸\n  user_id: string"));
            Assert.Equal(new[] { "validate", "fn", "fn saving", "fn saved", "fn creating", "fn created", "fn deleting", "fn deleted" }, typed);
            List<string> blank = Labels(Model("  user_id: string\n  ‸"));
            Assert.DoesNotContain(blank, l => l is "timestamps" or "hidden" or "if" or "echo" or "model");
            Assert.Contains("validate", blank);
            Assert.Contains("fn", blank);
        }

        [Fact]
        public void ALineInAModelSuggestsTheHooksItDoesNotHaveYet()
        {
            List<CompletionItem> items = Complete(Model("  title: string\n  sav‸\n\n  fn saved() {\n  }"));
            CompletionItem saving = Assert.Single(items, i => i.Label == "fn saving");
            Assert.Equal("fn saving() {\n\t$0\n}", saving.InsertText);
            Assert.True(saving.IsSnippet);
            Assert.Equal("saving", saving.FilterText);
            Assert.Equal("model hook", saving.Detail);
            Assert.Contains("before a record is inserted or updated", saving.Documentation);
            Assert.Equal(3, saving.ReplaceSpan.Length);
            Assert.DoesNotContain(items, i => i.Label == "fn saved");
            // A type has no hooks.
            Assert.DoesNotContain(Labels("type Note {\n  ‸\n  title: string\n}\n"), l => l == "fn saving");
        }

        [Fact]
        public void SettingValuesSuggestYesNoAndTheModelsFields()
        {
            Assert.Equal(new[] { "true", "false" }, Labels(Model("  auto_create: ‸\n  title: string")));
            Assert.Empty(Labels(Model("  auto_create: yes ‸\n  title: string")));
            Assert.Equal(new[] { "title", "body", "id" },
                Labels(Model("  auto_create: yes\n  hidden: [‸]\n  title: string\n  body?: string")));
            // Fields already listed aren't offered again, and a word typed is replaced.
            List<CompletionItem> items = Complete(Model("  index: [title, bo‸]\n  title: string\n  body: string"));
            Assert.Equal(new[] { "body", "id" }, items.Select(i => i.Label));
            Assert.Equal(2, items[0].ReplaceSpan.Length);
            Assert.Equal("string", items[0].Detail);
            Assert.Equal(new[] { "title" }, Labels(Model("  key: ‸\n  title: string")));
            // After a value, or for settings that aren't fields, nothing.
            Assert.Empty(Labels(Model("  hidden: [title] ‸\n  title: string")));
            Assert.Empty(Labels(Model("  table: ‸\n  title: string")));
        }

        [Fact]
        public void TypeBlocksSuggestTheirRules()
        {
            Assert.Equal(new[] { "pattern", "parse", "validate", "fn", "construct" }, Labels("type Note {\n  p‸\n  title: string\n}\n"));
            List<CompletionItem> refined = Complete("type Age with [int] {\n  min: 0\n  ‸\n}\n");
            Assert.Equal(new[] { "max", "pattern", "one_of", "not", "validate", "normalize", "factory", "value", "fn" }, refined.Select(i => i.Label));
            Assert.Equal("one_of: [$1]", refined.Single(i => i.Label == "one_of").InsertText);
            Assert.Equal("factory(${1:value}) => try each \\$$1 |> $2", refined.Single(i => i.Label == "factory").InsertText);
            Assert.Equal("pattern: /${1:^[a-z]+\\$}/", refined.Single(i => i.Label == "pattern").InsertText);
            Assert.StartsWith("normalize: ", refined.Single(i => i.Label == "normalize").InsertText);
            Assert.StartsWith("validate: ", refined.Single(i => i.Label == "validate").InsertText);
            Assert.Contains("largest value", refined.Single(i => i.Label == "max").Documentation);
            Assert.Contains("Cleans up a value", refined.Single(i => i.Label == "normalize").Documentation);
        }

        [Fact]
        public void InheritedTypesOfferMembersOfTheirResolvedKind()
        {
            Assert.Equal(new[] { "pattern", "parse", "validate", "fn", "construct" },
                Labels("type Base { title: string }\ntype Note with [Base] {\n  ‸\n}"));
            var refined = Labels("type Key with [string] {}\ntype LoginKey with [Key] {\n  ‸\n}");
            Assert.Contains("normalize", refined);
            Assert.Contains("fn", refined);
        }

        [Fact]
        public void FieldTypesAndTheirRulesAreSuggested()
        {
            Assert.Contains("string", Labels(Model("  title: st‸")));
            List<CompletionItem> rules = Complete(Model("  title: string(m‸)"));
            Assert.Equal(new[] { "min", "max", "pattern", "one_of", "not" }, rules.Select(i => i.Label));
            Assert.Equal("min: ", rules[0].InsertText);
            Assert.Contains("smallest value", rules[0].Documentation);
            // Rules already given aren't offered again; a native type's own options follow.
            Assert.Equal(new[] { "max", "pattern", "one_of", "not", "v" }, Labels(Model("  ref: uuid(min: 1, ‸)")));
            Assert.Contains("min", Labels("fn f(name: string(‸)) {\n}\n"));
            Assert.Contains("rates", Labels(Model("  price: money(‸)")));
            // A call, text or a nested list isn't a type's rules.
            Assert.DoesNotContain("min", Labels("$x = @round(‸)\n"));
            Assert.DoesNotContain("min", Labels("$x = [@round(1, ‸)]\n"));
            Assert.DoesNotContain("min", Labels(Model("  title: string(pattern: '‸')")));
            Assert.DoesNotContain("min", Labels(Model("  title: string(one_of: [a, ‸])")));
            Assert.DoesNotContain("min", Labels("$x = (‸)\n"));
            Assert.DoesNotContain("min", Labels("$x = nope(‸)\n"));
            Assert.DoesNotContain("min", Labels("$x = ‸\n"));
            Assert.DoesNotContain("min", Labels("‸"));
            Assert.DoesNotContain("min", Labels("$x = (1,‸)\n"));
        }

        [Fact]
        public void HoverExplainsSettingsAndRules()
        {
            HoverResult setting = Hover(Model("  auto_cre‸ate: yes\n  title: string"));
            Assert.StartsWith("**auto_create** (model setting)", setting.Markdown);
            Assert.Contains("table and indexes", setting.Markdown);
            Assert.StartsWith("**min** (rule)", Hover("type Age with [int] {\n  m‸in: 0\n}\n").Markdown);
            Assert.StartsWith("**min** (rule)", Hover(Model("  title: string(m‸in: 1)")).Markdown);
            Assert.Equal("**v** (uuid option)", Hover(Model("  ref: uuid(‸v: 4)")).Markdown);
            Assert.Equal("**rates** (money option)", Hover(Model("  price: money(ra‸tes: { EUR: 0.8 })")).Markdown);
            Assert.Null(Hover(Model("  ref: uuid(no‸pe: 4)")));
            Assert.Null(Hover(Model("  title: string(min‸)")));
        }

        [Fact]
        public void XmlScriptsKeepTheirOwnCompletion()
        {
            (string text, int offset) = TestHelpers.WithCaret("<kscript>\n<import package=\"KScript.Data\" />\n<model name=\"Note\" ‸>\n</model>\n</kscript>");
            List<CompletionItem> items = Service.GetCompletions(Service.Analyze(text, System.IO.Path.Combine(AnalyzerCoverageTests.Folder, "app.ks.xml")), offset);
            Assert.Contains(items, i => i.Label == "hidden");
        }
    }
}

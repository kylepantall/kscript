using KScript.Language.Analysis;
using KScript.Language.Catalog;
using KScript.Language.Features;
using KScript.Metadata;
using KScript.Syntax;

namespace KScript.Language.Tests
{
    /// <summary>
    /// KScript.Data's query methods say what they take and give with Self (<c>->find(id): Self?</c>,
    /// <c>->order_by(columns...: Self.fields)</c>), and the editor reads those types: no list of method names.
    /// </summary>
    public class QueryBuilderTypeTests
    {
        private static readonly LanguageService Service = new LanguageService();

        private const string Posts = "import KScript.Data\n\nenum Status { draft, live }\n\nmodel Post {\n  title: string\n  views: int\n  status: Status = 'draft'\n}\n\n";

        private static List<string> Labels(string textWithCaret, string trigger)
        {
            (string text, int offset) = TestHelpers.WithCaret(textWithCaret);
            return Service.GetCompletions(Service.Analyze(text, "test.kscript"), offset, trigger).Select(i => i.Label).ToList();
        }

        private static List<Diagnostic> Problems(string text) =>
            Service.Analyze(text, "test.kscript").Diagnostics.Where(d => d.Code != "KS6003").ToList();

        private static CallableInfo Method(string receiver, string name) =>
            LanguageCatalog.Default.Methods.Single(m => m.ReceiverType == receiver && m.Name == name);

        [Fact]
        public void Query_methods_are_declared_with_self_types()
        {
            Assert.Equal("Self?", Method(KType.Query, "find").ReturnType);
            Assert.Equal("Self?", Method(KType.Query, "first").ReturnType);
            Assert.Equal("Self", Method(KType.Query, "find_or_fail").ReturnType);
            Assert.Equal("Self[]", Method(KType.Query, "get").ReturnType);
            Assert.Equal("Self[]", Method(KType.Model, "all").ReturnType);
            Assert.Equal("Self[column]", Method(KType.Query, "value").ReturnType);
            Assert.Equal("Self[column][]", Method(KType.Query, "pluck").ReturnType);
            Assert.Equal("Self.fields", Method(KType.Query, "order_by").Signatures[0].Parameters[0].Type);
            Assert.Equal("Self.fields(relations: only)", Method(KType.Query, "with").Signatures[0].Parameters[0].Type);
            Assert.Equal(ColumnUse.Value, DataColumns.Use(Method(KType.Query, "where").Signatures[0].Parameters[0]));
            Assert.Equal(ColumnUse.Relation, DataColumns.Use(Method(KType.Query, "with").Signatures[0].Parameters[0]));
        }

        [Fact]
        public void Self_return_types_are_read_once()
        {
            Assert.Equal(new SelfType(false, true, null), SelfType.Parse("Self?"));
            Assert.Equal(new SelfType(true, false, null), SelfType.Parse("Self[]"));
            Assert.Equal(new SelfType(true, false, "column"), SelfType.Parse("Self[column][]"));
            Assert.Null(SelfType.Parse("record"));
            Assert.Null(SelfType.Parse("Self[a b]"));

            var onText = new CallableInfo(CallableKind.Method, "first_word", "The first word.", new[] { Signature.Parse("") }) { ReceiverType = KType.String, ReturnType = "Self" };
            Assert.Contains("has none", SelfType.Problem(onText), StringComparison.Ordinal);
            var noColumn = new CallableInfo(CallableKind.Method, "top", "The top value.", new[] { Signature.Parse("") }) { ReceiverType = KType.Query, ReturnType = "Self[column]" };
            Assert.Contains("no column parameter", SelfType.Problem(noColumn), StringComparison.Ordinal);
            Assert.Null(SelfType.Problem(Method(KType.Query, "pluck")));
        }

        [Fact]
        public void A_parameter_type_with_brackets_keeps_its_commas()
        {
            Signature s = Signature.Parse("relations...: Self.fields(relations: only), by?: number");
            Assert.Equal(2, s.Parameters.Count);
            Assert.Equal("Self.fields(relations: only)", s.Parameters[0].Type);
            Assert.True(s.Parameters[0].Variadic);
        }

        [Fact]
        public void Find_first_and_get_give_the_models_records()
        {
            Assert.Contains("save", Labels(Posts + "Post->find(1)->‸", ">"));
            Assert.Contains("title", Labels(Posts + "Post->where(views: 3)->first_or_fail().‸", "."));
            Assert.Contains("title", Labels(Posts + "for p in Post->all() {\n  echo $p.‸\n}", "."));
            Assert.Contains("upper", Labels(Posts + "Post->value(title)->‸", ">"));
            Assert.Contains("upper", Labels(Posts + "Post->pluck(title)->first()->‸", ">"));
            Assert.DoesNotContain("upper", Labels(Posts + "Post->max(views)->‸", ">"));
        }

        [Fact]
        public void Where_values_must_fit_the_fields_type()
        {
            Diagnostic views = Assert.Single(Problems(Posts + "$x = Post->where(views: 'many')->get()\n"));
            Assert.Equal(DiagnosticCodes.InvalidTypedValue, views.Code);
            Assert.Contains("Post.views is int", views.Message, StringComparison.Ordinal);

            Diagnostic status = Assert.Single(Problems(Posts + "$x = Post->create(title: 'Hi', views: 1, status: deleted)\n"));
            Assert.Equal(DiagnosticCodes.InvalidTypedValue, status.Code);

            Assert.Empty(Problems(Posts + "$n = 3\n$x = Post->where(views: $n, status: live, title: ['a', 'b'])->get()\n$y = Post->where(views: '3')->update(status: draft)\n$z = Post->fake_many(2, title: 'x')\n"));
        }

        [Fact]
        public void Column_names_are_read_from_the_parameter_types()
        {
            Diagnostic order = Assert.Single(Problems(Posts + "$x = Post->order_by(titel)->get()\n"));
            Assert.Equal(DiagnosticCodes.UnknownColumn, order.Code);
            Diagnostic named = Assert.Single(Problems(Posts + "$x = Post->order_by(viewz: desc)->get()\n"));
            Assert.Equal(DiagnosticCodes.UnknownColumn, named.Code);
            Diagnostic increment = Assert.Single(Problems(Posts + "$x = Post->where(views: 1)->increment(vews, 2)\n"));
            Assert.Equal(DiagnosticCodes.UnknownColumn, increment.Code);
            // A method's own parameter isn't a field.
            Assert.Empty(Problems(Posts + "$x = Post->where(views: 1)->increment(views, by: 2)\n"));
        }

        [Fact]
        public void Completion_offers_fields_where_the_type_says_so()
        {
            Assert.Contains("title", Labels(Posts + "Post->order_by(‸)", "("));
            Assert.Contains("title:", Labels(Posts + "Post->where(‸)", "("));
            Assert.Contains("views", Labels(Posts + "Post->increment(‸)", "("));
        }
    }
}

using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Syntax;
using KScript.Syntax.Markup;

using static KScript.Language.Tests.TestHelpers;

namespace KScript.Language.Tests
{
    /// <summary>The editor side of error types: declarations, catch and throw checks, completion and hover.</summary>
    public class ErrorTypeAnalysisTests
    {
        private sealed class FakeFiles : IFileSystem
        {
            private readonly Dictionary<string, string> files;
            public FakeFiles(Dictionary<string, string> files) => this.files = files.ToDictionary(k => Path.GetFullPath(k.Key), k => k.Value);
            public bool FileExists(string path) => files.ContainsKey(Path.GetFullPath(path));
            public bool DirectoryExists(string path) => false;
            public string ReadText(string path) => files.TryGetValue(Path.GetFullPath(path), out string t) ? t : null;
            public IEnumerable<string> ListFiles(string directory, string pattern) => Enumerable.Empty<string>();
        }

        private static readonly LanguageService Service = new LanguageService(files: new FakeFiles(new Dictionary<string, string>
        {
            ["/tmp/errors/lib.kscript"] = "error Shared(status: 418) { code: int }\nfn f() { }\n",
        }));

        private const string DocPath = "/tmp/errors/test.kscript";

        private const string Declarations = """
            /// Nothing has that id.
            error PersonNotFound(message: "No person with id {$id}") extends NotFound {
              id: int
              kind?: string
            }
            error OutOfStock(status: 409, message: "{$item} is out of stock") {
              item: string
              left: int = 0
            }
            error Plain

            """;

        private static DocumentAnalysis Open(string code) => WithoutUnused(Service.Analyze(code, DocPath));

        private static string Codes(string code) => string.Join(" ", Open(code).Diagnostics.Select(d => d.Code));

        private static List<CompletionItem> Complete(string code, string path = DocPath)
        {
            (string text, int offset) = WithCaret(code);
            return Service.GetCompletions(Service.Analyze(text, path), offset).ToList();
        }

        private static List<string> Labels(string code, string path = DocPath) => Complete(code, path).Select(i => i.Label).ToList();

        [Theory]
        // The field passed to the built-in error can be read where it is caught, by its own type or one it extends.
        [InlineData("catch Validation as err", "$err.field", "")]
        [InlineData("catch Error as err", "$err.field", "")]
        [InlineData("catch err", "$err.field", "")]
        [InlineData("catch Validation as err", "$err.attempts + 1", "")]
        // A typo is still caught, with the passed field offered.
        [InlineData("catch Validation as err", "$err.feild", "KS5010")]
        // A catch of another type doesn't get the field: NotFound never carries it here (and the Validation escapes).
        [InlineData("catch NotFound as err", "$err.field", "KS5010 KS5016")]
        public void Fields_passed_to_a_built_in_error_can_be_read_where_it_is_caught(string catchClause, string read, string codes)
        {
            // The throw comes after the catch in the file, in a function declared below it.
            var analysis = Open($$"""
                try {
                  echo @rename('al')
                } {{catchClause}} {
                  echo {{read}}
                }

                fn rename(name: string) {
                  if $name->count() < 3 {
                    throw Validation(message: 'Names need at least 3 letters', field: 'name', attempts: 2)
                  }
                  return $name
                }
                """);
            Assert.Equal(codes, string.Join(" ", analysis.Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Hint).Select(d => d.Code)));
            if (codes == "KS5010" && read == "$err.feild")
            {
                Assert.Contains("Did you mean field?", analysis.Diagnostics.Single().Message);
            }
        }

        [Fact]
        public void A_field_passed_to_a_built_in_error_is_completed_where_it_is_caught()
        {
            List<string> labels = Labels("""
                try {
                  throw Timeout(message: 'The feed is slow', seconds: 30)
                } catch Network as err {
                  echo $err.‸
                }
                """);
            // Network catches Timeout, which extends it, so the field Timeout was given is there.
            Assert.Contains("seconds", labels);
            Assert.Contains("message", labels);
        }

        [Fact]
        public void RethrowingFromTheOutermostCatchWarnsAtTheBoundary()
        {
            var analysis = Open(Declarations + """
                fn find(id: int) {
                  throw PersonNotFound(id: $id)
                }
                try {
                  @find(1)
                  throw OutOfStock(item: 'tea', message: 'custom', cause: null)
                  throw Validation "Too short"
                  throw Validation(field: 'name')
                  throw Plain()
                } catch PersonNotFound | OutOfStock as e {
                  echo "{ $e.id } { $e.item } { $e.left } { $e.status } { $e.cause } { $e->is(NotFound) } { $e->is(PersonNotFound) }"
                  throw
                } catch IO {
                  echo "{ $err.message } { $err.cause.message } { $err.cause.cause.cause.cause.anything }"
                } catch err {
                  $saved = Plain()
                  throw $saved
                }
                """);
            var warning = Assert.Single(analysis.Diagnostics);
            Assert.Equal(DiagnosticCodes.UnhandledError, warning.Code);
            Assert.Contains("OutOfStock", warning.Message);
            Assert.Contains("PersonNotFound", warning.Message);
        }

        [Theory]
        [InlineData("try { } catch Notfound as e { }", "KS5011")]
        [InlineData("try { } catch Notfoundd as e { }", "KS5011")]
        [InlineData("throw Valdation \"x\"", "KS5011")]
        [InlineData("error Bad extends Nope", "KS5011")]
        [InlineData("error lower", "KS3006")]
        [InlineData("error NotFound", "KS3006")]
        [InlineData("error Twice\nerror Twice", "KS4004")]
        [InlineData("error Bad(status: 99)", "KS3006")]
        [InlineData("error Bad { message: string }", "KS3006")]
        [InlineData("error Bad { a: int; a: int }", "KS4004")]
        [InlineData("error A extends B\nerror B extends A", "KS3006 KS3006")]
        [InlineData("throw PersonNotFound()", "KS5004")]
        [InlineData("throw PersonNotFound(id: 1, idd: 2)", "KS5007")]
        [InlineData("throw Plain(x: 1)", "KS5007")]
        [InlineData("throw PersonNotFound(1, 2, id: 1)", "KS5004")]
        [InlineData("throw Validation(1, 2)", "KS5004")]
        [InlineData("try { } catch PersonNotFound as e { echo \"{ $e.nope }\" }", "KS5010")]
        public void MistakesAreFlagged(string code, string codes)
        {
            Assert.Equal(codes, Codes(Declarations + code));
        }

        [Fact]
        public void XmlDeclarationsAreCheckedToo()
        {
            DocumentAnalysis a = WithoutUnused(Service.Analyze(Script("""
                <error name="Gone" fields="what: string, when?: string" message="{$what} is gone {$nope}">
                  <field name="extra" type="int" optional="yes" />
                  <field name="extra" type="int" />
                  <echo>no</echo>
                </error>
                <error name="Gone2" fields="a: int, a: int" />
                <error />
                <throw value="Gone(what: 'x')" />
                <expect_error type="Gone2" />
                """), "/tmp/errors/test.ks.xml"));
            Assert.Equal("KS4004 KS3007 KS4001 KS4004 KS3005 KS5004 KS3009", string.Join(" ", a.Diagnostics.Select(d => d.Code)));
        }

        [Fact]
        public void ImportedErrorTypesAreKnown()
        {
            AssertClean(Open("""
                import "lib.kscript"
                try {
                  throw Shared(code: 1)
                } catch Shared as e {
                  echo "{ $e.code } { $e.status }"
                }
                """));
        }

        [Fact]
        public void ErrorTypeNamesComplete()
        {
            List<CompletionItem> items = Complete(Declarations + "try { } catch P‸ { }");
            // The project's own error types come first, before the built-in ones.
            Assert.Equal("error type", items[0].Detail);
            Assert.Equal("error type", items.First(i => i.Label == "PersonNotFound").Detail);
            Assert.True(items.FindIndex(i => i.Label == "PersonNotFound") < items.FindIndex(i => i.Detail?.StartsWith("built-in error", StringComparison.Ordinal) == true));
            CompletionItem notFound = items.First(i => i.Label == "NotFound");
            Assert.Equal("built-in error, status 404", notFound.Detail);
            Assert.Equal("built-in error, extends IO", items.First(i => i.Label == "FileNotFound").Detail);
            Assert.Equal("built-in error", items.First(i => i.Label == "Syntax").Detail);
            Assert.Contains("PersonNotFound", Labels(Declarations + "throw P‸"));
            Assert.Contains("Validation", Labels(Declarations + "error X extends V‸"));
            Assert.Contains("OutOfStock", Labels(Script("<error name=\"OutOfStock\" /><try><catch type=\"‸\" /></try>"), "/tmp/errors/test.ks.xml"));
        }

        [Fact]
        public void ErrorConstructorsOfferNamedArgumentsAndSignatureHelp()
        {
            Assert.Contains("message:", Labels("throw Error(‸)"));
            Assert.Contains("value:", Labels("throw Error(‸)"));
            Assert.Contains("cause:", Labels("throw Validation('Oops', ‸)"));
            Assert.DoesNotContain("type:", Labels("throw Error(‸)"));
            Assert.Contains("id:", Labels(Declarations + "throw PersonNotFound(‸)"));

            (string text, int offset) = WithCaret("throw Error(message: 'Oops', cause: ‸null)");
            var signature = Service.GetSignatureHelp(Service.Analyze(text, DocPath), offset);
            Assert.Equal("cause?", Assert.Single(signature.Signatures).Parameters[signature.ActiveParameter].Label);
        }

        [Fact]
        public void AMapPassedAsAnErrorMessageExplainsHowToPassTheFields()
        {
            var diagnostic = Assert.Single(Open("throw Error({ type: '', message: 'Oops', value: 'No', cause: null })").Diagnostics,
                d => d.Code == DiagnosticCodes.TypeMismatch);
            Assert.Contains("becomes its message text", diagnostic.Message);
            Assert.DoesNotContain(DiagnosticCodes.TypeMismatch, Codes("throw Error(message: 'Oops', value: 'No', cause: null)"));
            Assert.DoesNotContain(DiagnosticCodes.TypeMismatch, Codes("throw { type: 'Error', message: 'Oops', value: 'No', cause: null }"));
        }

        [Fact]
        public void CaughtErrorsCompleteTheirFields()
        {
            List<string> fields = Labels(Declarations + "try { } catch PersonNotFound as e {\n  echo \"{ $e.‸ }\"\n}");
            Assert.Contains("id", fields);
            Assert.Contains("kind", fields);
            Assert.Contains("status", fields);
            Assert.Contains("cause", fields);
            Assert.Contains("item", Labels(Declarations + "$x = OutOfStock(item: 'a')\necho \"{ $x.‸ }\""));
            Assert.Contains("is", Labels(Declarations + "try { } catch e {\n  echo \"{ $e->‸ }\"\n}"));
            Assert.Contains("fields", Labels(Declarations + "echo \"{ Plain.‸ }\""));
            Assert.Contains("fields", Labels(Declarations + "$t = Plain\necho \"{ $t.‸ }\""));
            Assert.DoesNotContain("new", Labels(Declarations + "echo \"{ Plain->‸ }\""));
        }

        [Fact]
        public void HoverDescribesTheErrorType()
        {
            (string text, int offset) = WithCaret(Declarations + "throw Person‸NotFound(id: 1)");
            string hover = Service.GetHover(Service.Analyze(text, DocPath), offset).Markdown;
            Assert.Contains("Nothing has that id.", hover);
            Assert.Contains("error PersonNotFound extends NotFound (status 404) {", hover);
            Assert.Contains("id: int", hover);
            (text, offset) = WithCaret(Declarations + "error Child extends OutOfStock\nthrow Ch‸ild(item: 'x')");
            Assert.Contains("error Child extends OutOfStock (status 409) {", Service.GetHover(Service.Analyze(text, DocPath), offset).Markdown);
            (text, offset) = WithCaret(Declarations + "throw Pl‸ain()");
            Assert.Contains("\nerror Plain\n", Service.GetHover(Service.Analyze(text, DocPath), offset).Markdown);
        }

        [Fact]
        public void DeclarationsAreNotReportedAsUnused()
        {
            Assert.DoesNotContain(Service.Analyze("error Unused { a: int }\n", DocPath).Diagnostics, d => d.Code == DiagnosticCodes.UnusedVariable);
        }

        [Theory]
        [InlineData("error A", "<error name=\"A\" />")]
        [InlineData("error A(status: 404, message: \"No {$id}\") extends NotFound {\n  id: int\n}", "<error name=\"A\" status=\"404\" message=\"No {$id}\" extends=\"NotFound\">\n    <field name=\"id\" type=\"int\" />\n  </error>")]
        [InlineData("error A extends NotFound", "<error name=\"A\" extends=\"NotFound\" />")]
        [InlineData("error A {\n  // why\n  id: int\n}", "<error name=\"A\">\n    <!-- why -->\n    <field name=\"id\" type=\"int\" />\n  </error>")]
        public void ConvertsBothWays(string code, string xml)
        {
            ConversionResult r = ScriptConverter.Convert(code + "\n", "a.kscript");
            Assert.Equal("<kscript>\n  " + xml + "\n</kscript>\n", r.Text);
            Assert.Equal(code + "\n", ScriptConverter.Convert(r.Text, "a.ks.xml").Text);
        }

        [Theory]
        [InlineData("try {\n} catch NotFound | Conflict as e { }\n")]
        [InlineData("try {\n} catch IO { }\n")]
        [InlineData("try {\n} catch err when $err.status == 404 { }\n")]
        [InlineData("try {\n} catch Error as Upper { }\n")]
        [InlineData("throw NotFound(id: 1)\n")]
        [InlineData("throw $err\n")]
        [InlineData("throw\n")]
        [InlineData("throw if $this.fallback->is_blank()\n")]
        [InlineData("throw if $failed { type: 'Network', message: 'Request failed', code: $reply.e.code }\n")]
        [InlineData("throw if $failed {\n  type: 'Network'\n  message: 'Request failed'\n  code: $reply.e.code\n}\n")]
        public void CatchAndThrowRoundTrip(string code)
        {
            string xml = ScriptConverter.Convert(code, "a.kscript").Text;
            Assert.Equal(code, ScriptConverter.Convert(xml, "a.ks.xml").Text);
        }

        [Fact]
        public void AConditionalThrowChecksAndCompletesItsOriginalSource()
        {
            var (code, at) = WithCaret("""
                $reply = { failed: true, e: { code: 503 } }
                throw if $reply.failed {
                  type: 'Network'
                  message: 'Request failed'
                  code: $reply.e.co‸de
                }
                """);
            var analysis = Open(code);
            Assert.Equal(DiagnosticCodes.UnhandledError, Assert.Single(analysis.Diagnostics).Code);
            Assert.Contains(Service.GetCompletions(analysis, at), i => i.Label == "code");
            Assert.Contains(Service.GetSemanticTokens(analysis), t => analysis.Source[t.Span] == "message" && t.Type == SemanticTokenType.Property);
            var bad = Open(code.Replace("$reply.e.code", "$typo.e.code"));
            Assert.Equal("typo", bad.Source[AssertSingle(bad, DiagnosticCodes.UndefinedVariable).Span].TrimStart('$'));
            Assert.Contains("throw if", Labels("thr‸"));
            Assert.Contains("if", Labels("throw i‸"));
        }

        [Fact]
        public void ConditionalBareThrowHasTheSameEffectsAsAnIfAndOffersARethrowInACatch()
        {
            foreach (string guarded in new[] { "throw if true", "if true { throw }" })
            {
                var boundary = Assert.Single(Open(guarded).Diagnostics);
                Assert.Equal(DiagnosticCodes.UnhandledError, boundary.Code);
                Assert.Contains("Error", boundary.Message);
            }
            const string source = "fn recover(stop: bool) { throw Network \"offline\" } catch Network { throw if $stop; return 'ok' }\n@recover(false)";
            var analysis = Open(source);
            var warning = Assert.Single(analysis.Diagnostics);
            Assert.Equal(DiagnosticCodes.UnhandledError, warning.Code);
            Assert.Contains("Network", warning.Message);

            var (text, at) = WithCaret("try { throw Network \"down\" } catch Network {\n  throw i‸\n}");
            var snippet = Assert.Single(Service.GetCompletions(Open(text), at), c => c.Label == "if");
            Assert.Equal("if ${1:condition}", snippet.InsertText);
        }

        [Fact]
        public void AnIfThrowFollowedByElseKeepsItsBranchStructure()
        {
            const string xml = "<kscript><if test=\"$failed\"><throw value=\"{ message: 'error' }\" /></if><else><echo>ok</echo></else></kscript>";
            var converted = ScriptConverter.Convert(xml, "a.ks.xml");
            Assert.StartsWith("if $failed {", converted.Text);
            Assert.Contains("} else {", converted.Text);
            Assert.Empty(converted.Warnings);
        }

        [Fact]
        public void MethodAndTypeCatchesResolveTheirOwnVariables()
        {
            var (code, at) = WithCaret("""
                type Service {
                  fallback: string
                  fn read(key: string) {
                    throw Network "down"
                  } catch Network as problem when $key->count() > 0 {
                    return $this.fallback + $key + $problem.mess‸age
                  }
                } catch Network as err {
                  return $fallback + $err.message
                }
                echo Service(fallback: 'offline')->read('remote')
                """);
            var analysis = Open(code);
            AssertClean(analysis);
            Assert.Contains(Service.GetCompletions(analysis, at), i => i.Label == "message");
            var outside = Open(code.Replace("$fallback + $err", "$key + $err"));
            Assert.Contains(outside.Diagnostics, d => d.Code == DiagnosticCodes.UndefinedVariable && d.Message.Contains("$key"));
        }

        [Theory]
        [InlineData("fn read() { } ca‸")]
        [InlineData("type Service { fallback: string } ca‸")]
        public void CatchCompletesAfterADeclaration(string code)
        {
            Assert.Contains("catch", Labels(code));
        }

        [Fact]
        public void RefinementCatchSeesTheUnderlyingValueAndReceiver()
        {
            AssertClean(Open("""
                type Key with [string] {
                  fn read() { throw Network "down" }
                } catch Network {
                  return $value->trim() + $this->upper() + $err.message
                }
                echo Key('remote')->read()
                """));
        }

        [Fact]
        public void ATypeCanGroupMethodsWithAHandlerWithoutDeclaringFields()
        {
            AssertClean(Open("""
                type Service {
                  fn read() { throw Network "down" }
                } catch Network as err {
                  return $err.message
                }
                $service = Service()
                echo $service->read()
                """));
            AssertSingle(Open("type Service {} catch Network {}"), DiagnosticCodes.MissingAttribute);
        }

        [Theory]
        [InlineData("fn read(key: string) => $key->trim()\ncatch Network as e {\n  return $e.message\n}\n")]
        [InlineData("type Service {\n  fallback: string\n  fn read() {\n    throw Network \"down\"\n  } catch Network {\n    throw\n  }\n} catch Network as e {\n  return $this.fallback\n}\n")]
        public void DeclarationCatchesRoundTripWithTheirOwners(string source)
        {
            var xml = ScriptConverter.Convert(source, "a.kscript");
            Assert.Empty(xml.Warnings);
            var restored = ScriptConverter.Convert(xml.Text, "a.ks.xml");
            Assert.Empty(restored.Warnings);
            Assert.Equal(source, restored.Text);
        }

        [Fact]
        public void XmlCatchesWithOddTypesStayReadable()
        {
            Assert.Contains("catch(type: lower) e { }", ScriptConverter.Convert("<kscript><try><catch type=\"lower\" as=\"e\" /></try></kscript>", "a.ks.xml").Text);
            Assert.Contains("catch Error as E { }", ScriptConverter.Convert("<kscript><try><catch as=\"E\" /></try></kscript>", "a.ks.xml").Text);
            Assert.Contains("catch(type: x y) as E { }", ScriptConverter.Convert("<kscript><try><catch type=\"x y\" as=\"E\" /></try></kscript>", "a.ks.xml").Text);
            Assert.Contains("catch(type: lower) { }", ScriptConverter.Convert("<kscript><try><catch type=\"lower\" /></try></kscript>", "a.ks.xml").Text);
            // An error whose fields can't be written one per line stays an element.
            Assert.Contains("error(name: A, extends: x y)", ScriptConverter.Convert("<kscript><error name=\"A\" extends=\"x y\" /></kscript>", "a.ks.xml").Text);
        }

        [Theory]
        [InlineData("error A extends", "Write the error type it extends after 'extends'")]
        [InlineData("try { } catch NotFound | { }", "Write another error type after |")]
        [InlineData("try { } catch NotFound as { }", "Write a name for the error after 'as'")]
        public void ParserMistakesAreExplained(string code, string message)
        {
            Assert.Contains(CodeParser.Parse(code).Diagnostics, d => d.Message.Contains(message));
        }
    }
}

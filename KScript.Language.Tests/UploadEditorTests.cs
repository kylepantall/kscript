using KScript.Language.Features;

namespace KScript.Language.Tests
{
    /// <summary>The editor offers the upload, file, storage, cookie and CSV members that work at run time, and only where they work.</summary>
    public class UploadEditorTests
    {
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "kscript-upload-editor");

        private static readonly LanguageService Service = new LanguageService(files: new MemoryFiles());

        private static List<string> Complete(string textWithCaret, string file = "main.kscript")
        {
            (string text, int offset) = TestHelpers.WithCaret(textWithCaret);
            return Service.GetCompletions(Service.Analyze(text, Path.Combine(Folder, file)), offset).Select(i => i.Label).ToList();
        }

        [Fact]
        public void File_values_offer_their_new_methods_and_mime()
        {
            List<string> methods = Complete("import KScript.IO\n$f = @file('a.txt')\n$x = $f->‸");
            Assert.Contains("sha256", methods);
            Assert.Contains("read_bytes", methods);
            Assert.Contains("move_to", methods);
            Assert.Contains("delete", methods);
            Assert.DoesNotContain("mime", methods);
            Assert.Contains("mime", Complete("import KScript.IO\n$f = @file('a.txt')\n$x = $f.‸"));
            Assert.DoesNotContain("sha256", Complete("$x = [1]\n$y = $x->‸"));
        }

        [Fact]
        public void Storage_offers_bytes_file_move_and_copy()
        {
            List<string> methods = Complete("import KScript.Storage\n$d = @storage(data)\n$x = $d->‸");
            Assert.Contains("write_bytes", methods);
            Assert.Contains("read_bytes", methods);
            Assert.Contains("file", methods);
            Assert.Contains("copy", methods);
            Assert.Contains("move", methods);
        }

        [Fact]
        public void Text_and_lists_offer_csv()
        {
            Assert.Contains("convert", Complete("$x = 'a,b'\n$y = $x->‸"));
            Assert.Contains("convert", Complete("$x = [1]\n$y = $x->‸"));
            Assert.DoesNotContain("to_csv", Complete("$x = [1]\n$y = $x->‸"));
        }

        [Fact]
        public void Requests_have_files_and_responses_take_cookies()
        {
            Assert.Contains("files", Complete("import KScript.Http\n\nRoutes {\n  Post(path: \"/x\") {\n    return $request.‸\n  }\n}"));
            List<string> response = Complete("import KScript.Http\n\nRoutes {\n  Get(path: \"/x\") {\n    return @response('ok')->‸\n  }\n}");
            Assert.Contains("with_cookie", response);
            Assert.Contains("without_cookie", response);
            Assert.Contains("redirect_back", Complete("import KScript.Http\n\nRoutes {\n  Get(path: \"/x\") {\n    return @‸\n  }\n}"));
        }

        [Fact]
        public void Api_encoding_offers_its_three_choices()
        {
            List<string> choices = Complete("import KScript.Net\n$r = @api('https://example.com', post: { a: 1 }, encoding: ‸)");
            Assert.Contains("form", choices);
            Assert.Contains("multipart", choices);
            Assert.Contains("json", choices);
        }
    }
}

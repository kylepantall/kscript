using System.Text.Json.Nodes;

using KScript.LanguageServer;

namespace KScript.Language.Tests
{
    /// <summary>
    /// A request the editor no longer wants isn't worked out: one it cancelled, or one about text that has since
    /// changed. Typing fast then costs one analysis, not one per keystroke.
    /// </summary>
    public class StaleRequestTests
    {
        private const string Uri = "file:///work/a.kscript";

        private static JsonObject Doc(string uri = Uri) => new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri } };

        private static JsonObject Change(string uri = Uri) => new JsonObject { ["method"] = "textDocument/didChange", ["params"] = Doc(uri) };

        [Fact]
        public void A_cancelled_request_is_answered_as_cancelled()
        {
            var cancel = new JsonObject { ["method"] = "$/cancelRequest", ["params"] = new JsonObject { ["id"] = 7 } };
            Assert.Equal(ErrorCodes.RequestCancelled, KScriptLanguageServer.StaleReason("textDocument/definition", JsonValue.Create(7), Doc(), new[] { cancel })?.Code);
            Assert.Null(KScriptLanguageServer.StaleReason("textDocument/definition", JsonValue.Create(8), Doc(), new[] { cancel }));
        }

        [Fact]
        public void A_request_about_text_that_has_changed_is_answered_as_modified()
        {
            Assert.Equal(ErrorCodes.ContentModified, KScriptLanguageServer.StaleReason("textDocument/completion", JsonValue.Create(1), Doc(), new[] { Change() })?.Code);
            Assert.Equal(ErrorCodes.ContentModified, KScriptLanguageServer.StaleReason("textDocument/semanticTokens/full", JsonValue.Create(1), Doc(), new[] { Change() })?.Code);
            // Another file's edit, nothing after it, or a request that changes things (rename) is answered.
            Assert.Null(KScriptLanguageServer.StaleReason("textDocument/completion", JsonValue.Create(1), Doc(), new[] { Change("file:///work/b.kscript") }));
            Assert.Null(KScriptLanguageServer.StaleReason("textDocument/completion", JsonValue.Create(1), Doc(), Array.Empty<JsonObject>()));
            Assert.Null(KScriptLanguageServer.StaleReason("textDocument/rename", JsonValue.Create(1), Doc(), new[] { Change() }));
        }
    }
}

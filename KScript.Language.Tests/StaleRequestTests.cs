using System.Text;
using System.Text.Json.Nodes;

using KScript.Language.Analysis;
using KScript.LanguageServer;

namespace KScript.Language.Tests
{
    /// <summary>
    /// A request the editor no longer wants isn't worked out: one it cancelled, or one about a caret that has since
    /// moved. Typing fast then costs one analysis, not one per keystroke. A request whose answer stays on screen (lenses,
    /// inlay hints, folds) is still answered, because VS Code shows a ContentModified answer as "nothing here".
    /// </summary>
    public class StaleRequestTests
    {
        private const string Uri = "file:///work/a.kscript";

        /// <summary>What VS Code's client (vscode-languageclient 9) says it asks again after ContentModified.</summary>
        private static readonly HashSet<string> VsCodeRetries = new HashSet<string>(StringComparer.Ordinal)
        {
            "textDocument/semanticTokens/full", "textDocument/semanticTokens/full/delta", "textDocument/semanticTokens/range",
        };

        private static readonly HashSet<string> NoRetries = new HashSet<string>(StringComparer.Ordinal);

        private static JsonObject Doc(string uri = Uri) => new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri } };

        private static JsonObject Change(string uri = Uri) => new JsonObject { ["method"] = "textDocument/didChange", ["params"] = Doc(uri) };

        /// <summary>
        /// What VS Code does with an error answer, as vscode-languageclient's handleFailedRequest does: ContentModified for
        /// a request it retries is a cancellation (it asks again and keeps what is shown meanwhile); for any other request
        /// it is an empty answer, which wipes the lenses, hints or folds on screen.
        /// </summary>
        private static bool VsCodeWipesWhatIsShown(string method, int? errorCode) =>
            errorCode == ErrorCodes.ContentModified && !VsCodeRetries.Contains(method);

        [Fact]
        public void A_cancelled_request_is_answered_as_cancelled()
        {
            var cancel = new JsonObject { ["method"] = "$/cancelRequest", ["params"] = new JsonObject { ["id"] = 7 } };
            Assert.Equal(ErrorCodes.RequestCancelled, KScriptLanguageServer.StaleReason("textDocument/definition", JsonValue.Create(7), Doc(), new[] { cancel }, VsCodeRetries)?.Code);
            Assert.Null(KScriptLanguageServer.StaleReason("textDocument/definition", JsonValue.Create(8), Doc(), new[] { cancel }, VsCodeRetries));
            // Cancelled stays cancelled for a request that stays on screen: the editor itself gave up on it.
            Assert.Equal(ErrorCodes.RequestCancelled, KScriptLanguageServer.StaleReason("textDocument/codeLens", JsonValue.Create(7), Doc(), new[] { cancel }, VsCodeRetries)?.Code);
        }

        [Fact]
        public void A_request_about_the_caret_after_an_edit_is_answered_as_modified()
        {
            foreach (string method in new[] { "textDocument/completion", "textDocument/hover", "textDocument/signatureHelp", "textDocument/documentHighlight", "textDocument/codeAction" })
            {
                Assert.Equal(ErrorCodes.ContentModified, KScriptLanguageServer.StaleReason(method, JsonValue.Create(1), Doc(), new[] { Change() }, VsCodeRetries)?.Code);
            }
            // Another file's edit, nothing after it, or a request that changes things (rename) is answered.
            Assert.Null(KScriptLanguageServer.StaleReason("textDocument/completion", JsonValue.Create(1), Doc(), new[] { Change("file:///work/b.kscript") }, VsCodeRetries));
            Assert.Null(KScriptLanguageServer.StaleReason("textDocument/completion", JsonValue.Create(1), Doc(), Array.Empty<JsonObject>(), VsCodeRetries));
            Assert.Null(KScriptLanguageServer.StaleReason("textDocument/rename", JsonValue.Create(1), Doc(), new[] { Change() }, VsCodeRetries));
        }

        [Fact]
        public void What_stays_on_screen_is_never_wiped_by_an_edit()
        {
            foreach (string method in KScriptLanguageServer.StaysOnScreen)
            {
                int? withVsCode = KScriptLanguageServer.StaleReason(method, JsonValue.Create(1), Doc(), new[] { Change() }, VsCodeRetries)?.Code;
                Assert.False(VsCodeWipesWhatIsShown(method, withVsCode), method + " would be wiped while typing");
                // A client that retries nothing gets every one of them answered.
                Assert.Null(KScriptLanguageServer.StaleReason(method, JsonValue.Create(1), Doc(), new[] { Change() }, NoRetries));
            }
            // Colours are dropped for VS Code, which asks again for them, so typing fast still costs one analysis.
            Assert.Equal(ErrorCodes.ContentModified, KScriptLanguageServer.StaleReason("textDocument/semanticTokens/full", JsonValue.Create(1), Doc(), new[] { Change() }, VsCodeRetries)?.Code);
            Assert.Null(KScriptLanguageServer.StaleReason("textDocument/codeLens", JsonValue.Create(1), Doc(), new[] { Change() }, VsCodeRetries));
        }

        #region Typing with lenses on screen

        private static JsonObject Frame(JsonObject message) => message.Also(m => m["jsonrpc"] = "2.0");

        private static byte[] Bytes(JsonObject message)
        {
            byte[] body = Encoding.UTF8.GetBytes(Frame(message).ToJsonString());
            return Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n").Concat(body).ToArray();
        }

        private static List<JsonObject> Parse(byte[] bytes)
        {
            List<JsonObject> messages = new List<JsonObject>();
            string text = Encoding.UTF8.GetString(bytes);
            int at = 0;
            while (at < text.Length)
            {
                int headerEnd = text.IndexOf("\r\n\r\n", at, StringComparison.Ordinal);
                int length = int.Parse(text.Substring(at, headerEnd - at).Split(':')[1].Trim());
                messages.Add(JsonNode.Parse(text.Substring(headerEnd + 4, length)).AsObject());
                at = headerEnd + 4 + length;
            }
            return messages;
        }

        /// <summary>The function from the screen recording, with the end of the loop's last line left to type.</summary>
        private static string Octal(string last) => string.Join("\n",
            "fn get_octal(number: int): int {",
            "  $remaining: int = $number",
            "  $result = 0",
            "  $place = -1",
            "",
            "  while $remaining > 0 {",
            "    $result += ($remaining % 8) * $place",
            "    $remaining = ($remaining / 8)->floor()",
            "    " + last,
            "  }",
            "  return $result",
            "}",
            "",
            "echo @get_octal(123)",
            "");

        /// <summary>
        /// Typing the last line one key at a time, in every spacing, as VS Code does: it asks for lenses, then sends the
        /// next key before the answer. Every answer must be the lenses (Run, Debug, 1 use), never an error that VS Code
        /// would show as no lenses, which is what made the lines below them jump up and back on each key.
        /// </summary>
        [Theory]
        [InlineData("$place *= 10")]
        [InlineData("$place*=10")]
        [InlineData("$place  *=  10")]
        [InlineData("$place\t*=\t10")]
        [InlineData("$place * = 10")]
        [InlineData("$place = $place * 10")]
        [InlineData("$place = $place*10")]
        [InlineData("$place **= 2")]
        public async Task Typing_keeps_the_lenses_on_screen(string line)
        {
            string uri = Workspace.PathToUri(Path.Combine(Path.GetTempPath(), "kscript-typing", "octal.kscript"));
            List<JsonObject> messages = new List<JsonObject>
            {
                new JsonObject
                {
                    ["id"] = 1, ["method"] = "initialize",
                    ["params"] = new JsonObject
                    {
                        ["capabilities"] = new JsonObject
                        {
                            ["general"] = new JsonObject
                            {
                                ["staleRequestSupport"] = new JsonObject { ["cancel"] = true, ["retryOnContentModified"] = new JsonArray(VsCodeRetries.Select(m => (JsonNode)m).ToArray()) },
                            },
                        },
                        ["initializationOptions"] = new JsonObject { ["codeLens"] = true },
                    },
                },
                new JsonObject { ["method"] = "initialized", ["params"] = new JsonObject() },
                new JsonObject
                {
                    ["method"] = "textDocument/didOpen",
                    ["params"] = new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri, ["languageId"] = "kscript-code", ["version"] = 1, ["text"] = Octal("") } },
                },
            };
            int id = 2;
            List<int> lensRequests = new List<int>();
            for (int typed = 1; typed <= line.Length; typed++)
            {
                lensRequests.Add(id);
                messages.Add(new JsonObject { ["id"] = id++, ["method"] = "textDocument/codeLens", ["params"] = Doc(uri) });
                messages.Add(new JsonObject { ["id"] = id++, ["method"] = "textDocument/semanticTokens/full", ["params"] = Doc(uri) });
                messages.Add(new JsonObject
                {
                    ["method"] = "textDocument/didChange",
                    ["params"] = new JsonObject
                    {
                        ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = typed + 1 },
                        ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = Octal(line.Substring(0, typed)) }),
                    },
                });
            }
            lensRequests.Add(id);
            messages.Add(new JsonObject { ["id"] = id++, ["method"] = "textDocument/codeLens", ["params"] = Doc(uri) });
            messages.Add(new JsonObject { ["id"] = id, ["method"] = "shutdown" });
            messages.Add(new JsonObject { ["method"] = "exit" });

            using MemoryStream input = new MemoryStream(messages.SelectMany(Bytes).ToArray());
            using MemoryStream output = new MemoryStream();
            await new KScriptLanguageServer(input, output, EmptyFileSystem.Instance).RunAsync();
            List<JsonObject> replies = Parse(output.ToArray());

            foreach (int request in lensRequests)
            {
                JsonObject reply = replies.Single(m => m["id"] is JsonValue v && v.GetValue<int>() == request);
                Assert.False(VsCodeWipesWhatIsShown("textDocument/codeLens", reply["error"]?["code"]?.GetValue<int>()), $"lenses wiped after typing part of '{line}': {reply.ToJsonString()}");
                Assert.Equal(new[] { "▶ Run", "Debug", "1 use" }, reply["result"].AsArray().Select(l => l["command"]["title"].GetValue<string>()));
            }
        }

        #endregion
    }
}

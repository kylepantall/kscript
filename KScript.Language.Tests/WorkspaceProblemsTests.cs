using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

using KScript.LanguageServer;

namespace KScript.Language.Tests
{
    /// <summary>
    /// The editor's Problems panel covers the whole project, not just the open files, and lists exactly what
    /// kscript check reports: both go through <see cref="ProjectChecker"/>.
    /// </summary>
    [Collection(WorkingDirectoryCollection.Name)]
    public sealed class WorkspaceProblemsTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "kscript-workspace-problems-" + Guid.NewGuid().ToString("N"));
        private readonly AnonymousPipeServerStream toServer = new AnonymousPipeServerStream(PipeDirection.Out);
        private readonly AnonymousPipeServerStream fromServer = new AnonymousPipeServerStream(PipeDirection.In);
        private readonly List<JsonObject> received = new List<JsonObject>();
        private int nextId = 1;

        public WorkspaceProblemsTests()
        {
            Directory.CreateDirectory(dir);
            Write("kscript.json", "{ \"name\": \"demo\" }");
            Write("lib/strings.kscript", "/// Shouts.\nfn shout(text: string) => $text->upper()\n");
            Write("main.kscript", "import \"lib/strings.kscript\"\n\necho @shout('hi')\n");
            Write("broken.kscript", "echo $nowhere->add_days(2)\n");
            Write("database/migrations/2026_01_01_000000_create_notes.kscript", "Migration {\n  CreateTable notes {\n    id()\n    nonsense()\n  }\n}\n");
            Write("notes.txt", "not a script");
        }

        public void Dispose()
        {
            toServer.Dispose();
            fromServer.Dispose();
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        private string Write(string name, string text)
        {
            string path = Path.Combine(dir, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
            return path;
        }

        private string Uri(string name) => Workspace.PathToUri(Path.Combine(dir, name));

        #region Client

        private void Start(bool workspaceDiagnostics = true)
        {
            Stream serverIn = new AnonymousPipeClientStream(PipeDirection.In, toServer.ClientSafePipeHandle);
            Stream serverOut = new AnonymousPipeClientStream(PipeDirection.Out, fromServer.ClientSafePipeHandle);
            // Once the server stops (the test closed its input), its output closes, so a read waiting on it ends.
            _ = Task.Run(async () =>
            {
                try
                {
                    return await new KScriptLanguageServer(serverIn, serverOut).RunAsync();
                }
                finally
                {
                    serverOut.Dispose();
                    serverIn.Dispose();
                }
            });
            var init = new JsonObject
            {
                ["capabilities"] = new JsonObject(),
                ["workspaceFolders"] = new JsonArray(new JsonObject { ["uri"] = Workspace.PathToUri(dir), ["name"] = "demo" }),
            };
            if (!workspaceDiagnostics) init["initializationOptions"] = new JsonObject { ["workspaceDiagnostics"] = false };
            Request("initialize", init);
            Notify("initialized", new JsonObject());
        }

        private void Send(JsonObject message)
        {
            message["jsonrpc"] = "2.0";
            byte[] body = Encoding.UTF8.GetBytes(message.ToJsonString());
            toServer.Write(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
            toServer.Write(body);
            toServer.Flush();
        }

        private JsonObject Read()
        {
            var header = new StringBuilder();
            while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                int b = fromServer.ReadByte();
                if (b < 0) return null;
                header.Append((char)b);
            }
            int length = int.Parse(header.ToString().Split("Content-Length:")[1].Split("\r\n")[0].Trim());
            byte[] body = new byte[length];
            for (int read = 0; read < length;) read += fromServer.Read(body, read, length - read);
            return (JsonObject)JsonNode.Parse(body);
        }

        private void Notify(string method, JsonNode parameters) => Send(new JsonObject { ["method"] = method, ["params"] = parameters });

        private JsonObject Request(string method, JsonNode parameters)
        {
            int id = nextId++;
            Send(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters });
            JsonObject reply = null;
            WaitFor(() => (reply = received.FirstOrDefault(m => m["id"]?.GetValue<int>() == id && m["method"] == null)) != null, method);
            return reply;
        }

        /// <summary>Reads messages until the condition holds.</summary>
        private void WaitFor(Func<bool> condition, string what)
        {
            Task wait = Task.Run(() =>
            {
                while (!condition())
                {
                    JsonObject message = Read();
                    Assert.NotNull(message);
                    lock (received) received.Add(message);
                }
            });
            Assert.True(wait.Wait(TimeSpan.FromSeconds(60)), what + " timed out.");
        }

        private IEnumerable<JsonObject> Published(string uri) =>
            received.Where(m => m["method"]?.GetValue<string>() == "textDocument/publishDiagnostics" && m["params"]["uri"].GetValue<string>() == uri);

        /// <summary>The problems last published for a file, or null when none have been.</summary>
        private JsonArray Latest(string uri) => Published(uri).LastOrDefault()?["params"]["diagnostics"].AsArray();

        private static string Key(JsonNode d) =>
            $"{d["range"]["start"]["line"]}:{d["range"]["start"]["character"]} {d["code"]} {d["message"]}";

        /// <summary>What kscript check reports for the project, by file uri, keyed like <see cref="Key"/>.</summary>
        private Dictionary<string, List<string>> CheckReport()
        {
            var output = new StringWriter();
            CheckCommand.Run(new[] { dir }, output, json: true);
            string text = output.ToString();
            var report = JsonNode.Parse(text.Substring(0, text.LastIndexOf('}') + 1))["problems"].AsArray();
            return report.GroupBy(p => Workspace.PathToUri(p["file"].GetValue<string>()))
                .ToDictionary(g => g.Key, g => g.Select(p => $"{p["line"].GetValue<int>() - 1}:{p["column"].GetValue<int>() - 1} {p["code"]} {p["message"]}").OrderBy(k => k, StringComparer.Ordinal).ToList());
        }

        private static readonly string[] Files =
        {
            "lib/strings.kscript", "main.kscript", "broken.kscript", "database/migrations/2026_01_01_000000_create_notes.kscript",
        };

        private void WaitForEveryFile() => WaitFor(() => Files.All(f => Latest(Uri(f)) != null), "the workspace check");

        #endregion

        [Fact]
        public void Every_file_kscript_check_covers_is_listed_without_being_opened_and_matches_it()
        {
            Dictionary<string, List<string>> check = CheckReport();
            Assert.Contains(Uri("broken.kscript"), check.Keys);
            Assert.Contains(Uri("database/migrations/2026_01_01_000000_create_notes.kscript"), check.Keys);

            Start();
            WaitForEveryFile();
            foreach (string file in Files)
            {
                List<string> editor = Latest(Uri(file)).Select(Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
                Assert.Equal(check.TryGetValue(Uri(file), out List<string> expected) ? expected : new List<string>(), editor);
            }
            // Only KScript files: nothing is published for notes.txt or kscript.json (whose settings are fine).
            Assert.Null(Latest(Uri("notes.txt")));
            Assert.Null(Latest(Uri("kscript.json")));
        }

        [Fact]
        public void An_unsaved_edit_reaches_the_closed_files_that_use_it()
        {
            Start();
            WaitForEveryFile();
            Assert.Empty(Latest(Uri("main.kscript")));

            // strings.kscript now wants two arguments: main.kscript, still closed, gets an error before anything is saved.
            string lib = Uri("lib/strings.kscript");
            Notify("textDocument/didOpen", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = lib, ["languageId"] = "kscript-code", ["version"] = 1, ["text"] = File.ReadAllText(Path.Combine(dir, "lib/strings.kscript")) },
            });
            Notify("textDocument/didChange", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = lib, ["version"] = 2 },
                ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = "/// Shouts.\nfn shout(text: string, times: int) => $text->upper()\n" }),
            });
            WaitFor(() => Latest(Uri("main.kscript"))?.Count > 0, "main.kscript's new problem");

            // Closing the file without saving puts the disk's text back, and the problem goes.
            Notify("textDocument/didClose", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = lib } });
            WaitFor(() => Latest(Uri("main.kscript"))?.Count == 0, "main.kscript's problem going");
        }

        [Fact]
        public void A_deleted_file_loses_its_problems_and_a_new_one_is_checked()
        {
            Start();
            WaitForEveryFile();
            Assert.NotEmpty(Latest(Uri("broken.kscript")));

            File.Delete(Path.Combine(dir, "broken.kscript"));
            Write("added.kscript", "echo $missing->add_days(1)\n");
            Notify("workspace/didChangeWatchedFiles", new JsonObject
            {
                ["changes"] = new JsonArray(
                    new JsonObject { ["uri"] = Uri("broken.kscript"), ["type"] = 3 },
                    new JsonObject { ["uri"] = Uri("added.kscript"), ["type"] = 1 }),
            });
            WaitFor(() => Latest(Uri("broken.kscript"))?.Count == 0 && Latest(Uri("added.kscript"))?.Count > 0, "the changed files");
            Assert.Equal(CheckReport()[Uri("added.kscript")], Latest(Uri("added.kscript")).Select(Key).OrderBy(k => k, StringComparer.Ordinal).ToList());
        }

        [Fact]
        public void Settings_that_stop_the_project_are_shown_on_kscript_json()
        {
            Write("kscript.json", "{ \"name\": \"demo\", \"packages\": [\"KScript.Nowhere\"] }");
            Start();
            WaitForEveryFile();
            JsonArray config = Latest(Uri("kscript.json"));
            Assert.NotNull(config);
            Assert.Contains("KScript.Nowhere", Assert.Single(config)["message"].GetValue<string>());
        }

        [Fact]
        public void The_editor_can_ask_for_open_files_only()
        {
            Start(workspaceDiagnostics: false);
            // A request answered after initialized: had a workspace check started, its first file would be out by now.
            Request("workspace/symbol", new JsonObject { ["query"] = "shout" });
            Request("workspace/symbol", new JsonObject { ["query"] = "shout" });
            Assert.DoesNotContain(received, m => m["method"]?.GetValue<string>() == "textDocument/publishDiagnostics");
        }

        [Fact]
        public void Projects_are_found_in_the_folder_or_below_it()
        {
            Assert.Equal(new[] { dir }, ProjectChecker.ProjectsIn(Path.Combine(dir, "lib")));
            string outer = Path.Combine(Path.GetTempPath(), "kscript-outer-" + Guid.NewGuid().ToString("N"));
            try
            {
                foreach (string sub in new[] { "a", "nested/b", "node_modules/c", ".hidden/d" })
                {
                    Directory.CreateDirectory(Path.Combine(outer, sub));
                    File.WriteAllText(Path.Combine(outer, sub, "kscript.json"), "{}");
                }
                Assert.Equal(new[] { "a", Path.Combine("nested", "b") }, ProjectChecker.ProjectsIn(outer).Select(p => Path.GetRelativePath(outer, p)));
            }
            finally
            {
                Directory.Delete(outer, recursive: true);
            }
        }
    }
}

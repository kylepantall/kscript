using System.Text.Json.Nodes;

using KScript.Language.Analysis;
using KScript.Language.Catalog;
using KScript.Language.Features;
using KScript.Language.Rules;
using KScript.Syntax.Text;
using KScript.Projects;

using KScript.Syntax;

using LspDiagnosticSeverity = KScript.Syntax.DiagnosticSeverity;

namespace KScript.LanguageServer
{
    /// <summary>
    /// The KScript language server. Speaks LSP 3.17 over a pair of streams (stdio for <c>kscript lsp</c>) with full
    /// document sync. All the language work is done by <see cref="LanguageService"/>; this class only translates.
    /// </summary>
    public sealed partial class KScriptLanguageServer
    {
        public static readonly string[] TokenTypes = { "variable", "parameter", "function", "method", "property", "keyword", "operator", "string", "number", "namespace", "type", "regexp", "comment" };
        public static readonly string[] TokenModifiers = { "declaration", "readonly", "defaultLibrary", "oneOf", "signature", "key", "native" };

        private readonly JsonRpcConnection connection;
        private readonly Workspace workspace;
        private readonly LanguageService service;
        private bool initialized;
        private bool shutdownRequested;
        private Task diagnosticsDelay;
        private Task<bool> pendingMessage;

        // kscript.json files by path, re-parsed when their text or the text of a standard they use changes.
        private readonly Dictionary<string, (string Text, ProjectConfig Config, Dictionary<string, string> Standards)> projectConfigs =
            new Dictionary<string, (string, ProjectConfig, Dictionary<string, string>)>(StringComparer.Ordinal);

        // The last problem reported for each kscript.json that can't be used, so it is logged once.
        private readonly Dictionary<string, string> configErrors = new Dictionary<string, string>(StringComparer.Ordinal);

        public KScriptLanguageServer(Stream input, Stream output, IFileSystem disk = null, EditorDocsSource docs = null)
        {
            this.docs = docs;
            connection = new JsonRpcConnection(input, output);
            workspace = new Workspace(disk);
            service = new LanguageService(LanguageCatalog.Default, workspace);
            checker = new ProjectChecker(workspace, service.Catalog);
        }

        /// <summary>Runs on stdin/stdout until the client sends exit. Returns the process exit code.</summary>
        public static Task<int> RunStdioAsync(Stream input = null, Stream output = null, EditorDocsSource docs = null) =>
            new KScriptLanguageServer(input ?? Console.OpenStandardInput(), output ?? Console.OpenStandardOutput(), docs: docs).RunAsync();

        /// <summary>A message as read: invalid when it wasn't JSON. A null message is the end of the input.</summary>
        private sealed record Incoming(JsonObject Message, bool Invalid);

        /// <summary>
        /// Messages read but not yet handled. A reader runs ahead of the message loop, so a request can see what the
        /// editor sent after it: a $/cancelRequest for it, or an edit that makes its answer stale.
        /// </summary>
        private readonly List<Incoming> received = new List<Incoming>();

        public async Task<int> RunAsync(CancellationToken cancellation = default)
        {
            var inbox = System.Threading.Channels.Channel.CreateUnbounded<Incoming>(new System.Threading.Channels.UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
            _ = Task.Run(async () =>
            {
                while (!cancellation.IsCancellationRequested)
                {
                    Incoming next;
                    try
                    {
                        next = new Incoming(await connection.ReadAsync(cancellation).ConfigureAwait(false), false);
                    }
                    catch (System.Text.Json.JsonException)
                    {
                        next = new Incoming(null, true);
                    }
                    catch (Exception) when (cancellation.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Log($"Error reading a message: {ex.Message}");
                        next = new Incoming(null, false);
                    }
                    inbox.Writer.TryWrite(next);
                    if (next.Message == null && !next.Invalid) break;
                }
                inbox.Writer.TryComplete();
            }, CancellationToken.None);

            while (!cancellation.IsCancellationRequested)
            {
                JsonObject message;
                try
                {
                    while (inbox.Reader.TryRead(out Incoming waiting)) received.Add(waiting);
                    if (received.Count == 0)
                    {
                        // One wait for the next message, kept across turns of the loop that do other work meanwhile.
                        pendingMessage ??= inbox.Reader.WaitToReadAsync(cancellation).AsTask();
                        if (diagnosticsDelay != null)
                        {
                            if (await Task.WhenAny(pendingMessage, diagnosticsDelay).ConfigureAwait(false) == diagnosticsDelay)
                            {
                                // Only the message loop touches the workspace. Messages keep arriving while this publishes.
                                try
                                {
                                    PublishDiagnostics();
                                }
                                catch (Exception ex)
                                {
                                    Log($"Error publishing diagnostics: {ex}");
                                }
                                continue;
                            }
                        }
                        else if (toCheck.Count > 0 && !pendingMessage.IsCompleted)
                        {
                            // Nothing to answer: check one more of the project's closed files, then look for messages again.
                            try
                            {
                                CheckNextFile();
                            }
                            catch (Exception ex)
                            {
                                Log($"Error checking a file: {ex}");
                            }
                            continue;
                        }
                        bool more = await pendingMessage.ConfigureAwait(false);
                        pendingMessage = null;
                        if (!more)
                        {
                            return shutdownRequested ? 0 : 1;
                        }
                        continue;
                    }
                    Incoming incoming = received[0];
                    received.RemoveAt(0);
                    if (incoming.Invalid)
                    {
                        connection.SendError(null, ErrorCodes.ParseError, "Invalid JSON.");
                        continue;
                    }
                    message = incoming.Message;
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (message == null)
                {
                    return shutdownRequested ? 0 : 1;
                }

                if (message["id"] is JsonNode pendingId && message["method"]?.GetValue<string>() is string requested && StaleReason(requested, pendingId, message["params"]) is (int code, string why))
                {
                    // Answered without the work: the editor has cancelled it, or has since changed the document and will ask again.
                    connection.SendError(pendingId, code, why);
                    continue;
                }

                string method = message["method"]?.GetValue<string>();
                JsonNode id = message["id"];
                JsonNode parameters = message["params"];

                if (method == "exit")
                {
                    return shutdownRequested ? 0 : 1;
                }

                if (method == null)
                {
                    continue; // A response to something we sent; we send no requests.
                }

                try
                {
                    JsonNode result = Handle(method, parameters, id != null, out bool handled);
                    if (id != null)
                    {
                        if (handled)
                        {
                            connection.SendResponse(id, result);
                        }
                        else
                        {
                            connection.SendError(id, ErrorCodes.MethodNotFound, $"Unhandled method {method}.");
                        }
                    }
                }
                catch (LspException ex)
                {
                    if (id != null)
                    {
                        connection.SendError(id, ex.Code, ex.Message);
                    }
                }
                catch (Exception ex)
                {
                    if (id != null)
                    {
                        connection.SendError(id, ErrorCodes.InternalError, ex.Message);
                    }
                    Log($"Error handling {method}: {ex}");
                }
            }
            return 0;
        }

        /// <summary>
        /// Requests about the caret: once the document changes the caret has moved, and the editor asks again from where
        /// it is now, so an answer for the old text is dropped (ContentModified) without the work.
        /// </summary>
        private static readonly HashSet<string> AboutTheCaret = new HashSet<string>(StringComparer.Ordinal)
        {
            "textDocument/completion", "textDocument/hover", "textDocument/signatureHelp", "textDocument/documentHighlight",
            "textDocument/codeAction",
        };

        /// <summary>
        /// Requests whose answer stays on screen until the next one replaces it: lenses, inlay hints, folds, the outline,
        /// links and colours. The editor moves the old answer along with each edit, but takes ContentModified as an empty
        /// answer and wipes what is shown (VS Code's client does, for all but the requests it says it asks again), so the
        /// lines under a lens jump up and back while typing. These are only dropped for a client that says it retries them.
        /// </summary>
        internal static readonly HashSet<string> StaysOnScreen = new HashSet<string>(StringComparer.Ordinal)
        {
            "textDocument/semanticTokens/full", "textDocument/inlayHint", "textDocument/codeLens", "textDocument/foldingRange",
            "textDocument/documentSymbol", "textDocument/documentLink",
        };

        /// <summary>The requests the editor asks again after a ContentModified answer (general.staleRequestSupport.retryOnContentModified).</summary>
        private HashSet<string> retriedWhenModified = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Why a request needn't be worked out, from the messages already received after it: a $/cancelRequest for it,
        /// or an edit to its document (a request that only reads the document, whose stale answer the editor drops).
        /// Null when it should be answered.
        /// </summary>
        private (int Code, string Message)? StaleReason(string method, JsonNode id, JsonNode p) =>
            StaleReason(method, id, p, received.Select(r => r.Message), retriedWhenModified);

        internal static (int Code, string Message)? StaleReason(string method, JsonNode id, JsonNode p, IEnumerable<JsonObject> later, ISet<string> retried)
        {
            string key = id.ToJsonString();
            string uri = p?["textDocument"]?["uri"]?.GetValue<string>();
            bool droppable = AboutTheCaret.Contains(method) || (StaysOnScreen.Contains(method) && retried.Contains(method));
            foreach (JsonObject message in later)
            {
                string laterMethod = message?["method"]?.GetValue<string>();
                if (laterMethod == "$/cancelRequest" && message["params"]?["id"]?.ToJsonString() == key)
                    return (ErrorCodes.RequestCancelled, "Cancelled.");
                if (laterMethod == "textDocument/didChange" && uri != null && droppable
                    && message["params"]?["textDocument"]?["uri"]?.GetValue<string>() == uri)
                    return (ErrorCodes.ContentModified, "The document has changed since this was asked.");
            }
            return null;
        }

        private sealed class LspException : Exception
        {
            public LspException(int code, string message) : base(message) => Code = code;
            public int Code { get; }
        }

        private JsonNode Handle(string method, JsonNode p, bool isRequest, out bool handled)
        {
            handled = true;
            if (!initialized && method != "initialize")
            {
                if (isRequest)
                {
                    throw new LspException(ErrorCodes.ServerNotInitialized, "The server has not been initialized.");
                }
                return null;
            }

            switch (method)
            {
                case "initialize":
                    initialized = true;
                    service.DocsCommand = p?["initializationOptions"]?["docsCommand"]?.GetValue<string>();
                    docsPopupCommand = p?["initializationOptions"]?["docsPopupCommand"]?.GetValue<string>();
                    RememberFolders(p);
                    RememberClientCapabilities(p);
                    workspaceProblems = p?["initializationOptions"]?["workspaceDiagnostics"]?.GetValue<bool>() != false;
                    return Initialize(p?["initializationOptions"]?["codeLens"]?.GetValue<bool>() == true);
                case "initialized":
                    CheckWorkspace();
                    return null;
                case "$/cancelRequest":
                case "$/setTrace":
                case "workspace/didChangeConfiguration":
                    return null;
                case "shutdown":
                    shutdownRequested = true;
                    diagnosticsDelay = null;
                    toCheck.Clear();
                    return null;

                case "textDocument/didOpen":
                {
                    JsonNode doc = p["textDocument"];
                    workspace.Open(doc["uri"].GetValue<string>(), doc["languageId"]?.GetValue<string>(), doc["text"].GetValue<string>(), doc["version"]?.GetValue<int>() ?? 0);
                    RefreshAll();
                    return null;
                }
                case "textDocument/didChange":
                {
                    OpenDocument doc = Document(p);
                    if (doc != null)
                    {
                        JsonArray changes = p["contentChanges"].AsArray();
                        foreach (JsonNode change in changes)
                        {
                            doc.Text = ApplyChange(doc.Text, change);
                        }
                        doc.Version = p["textDocument"]["version"]?.GetValue<int>() ?? doc.Version;
                        // Imports can affect other open files. Requests need fresh analysis immediately,
                        // but diagnostics for several edits can share one pass after typing pauses.
                        InvalidateAnalyses();
                        diagnosticsDelay = Task.Delay(150);
                    }
                    return null;
                }
                case "textDocument/didClose":
                {
                    // A project's file keeps its problems once closed, as kscript check reports them; others lose theirs.
                    workspace.Close(p["textDocument"]["uri"].GetValue<string>());
                    RefreshAll();
                    return null;
                }
                case "textDocument/didSave":
                    RefreshAll();
                    RefreshOutputs(p?["textDocument"]?["uri"]?.GetValue<string>());
                    return null;
                case "workspace/didChangeWatchedFiles":
                    RefreshAll();
                    return null;
                case "workspace/didChangeWorkspaceFolders":
                    JsonNode folderEvent = p?["event"];
                    folders.ExceptWith(FolderPaths(folderEvent?["removed"]));
                    folders.UnionWith(FolderPaths(folderEvent?["added"]));
                    symbolCache.Clear();
                    CheckWorkspace();
                    return null;

                case "textDocument/completion": return Completion(p);
                case "textDocument/hover": return Hover(p);
                case "textDocument/signatureHelp": return SignatureHelp(p);
                case "textDocument/definition": return Definition(p);
                case "textDocument/references": return References(p);
                case "textDocument/documentHighlight": return Highlights(p);
                case "textDocument/prepareRename": return PrepareRename(p);
                case "textDocument/rename": return Rename(p);
                case "textDocument/documentSymbol": return DocumentSymbols(p);
                case "textDocument/semanticTokens/full": return SemanticTokens(p);
                case "textDocument/inlayHint": return InlayHints(p);
                case "textDocument/foldingRange": return FoldingRanges(p);
                case "kscript/manifestOptions": return ManifestOptions(p);
                case "kscript/formatWithFences": return Formatting(p, includeFences: true);
                case "kscript/blocks": return Blocks(p);
                case "kscript/tests": return Tests(p);
                case "textDocument/codeLens": return CodeLenses(p);
                case "workspace/symbol": return WorkspaceSymbols(p);
                case "textDocument/codeAction": return CodeActions(p);
                case "workspace/willRenameFiles": return WillRenameFiles(p);
                case "textDocument/documentLink": return DocumentLinks(p);
                case "kscript/docsAt": return DocsAt(p);
                case "kscript/docs": return DocsEntry(p);
                case "kscript/searchDocs": return SearchDocs(p);
                case "kscript/runExample": return RunExample(p);
                case "kscript/convertExample": return ConvertExample(p);
                case "kscript/docsAssets": return DocsAssets(p);
                case "textDocument/formatting": return Formatting(p);
            }

            handled = !isRequest;
            return null;
        }

        /// <param name="codeLens">
        /// True when the editor runs the lens commands (kscript.run, kscript.runTest, kscript.runTestsInFile), as the
        /// VS Code extension does. Other editors get no lenses, since clicking one would do nothing.
        /// </param>
        private static JsonObject Initialize(bool codeLens = false)
        {
            JsonObject result = InitializeResult();
            if (codeLens)
            {
                result["capabilities"]["codeLensProvider"] = new JsonObject { ["resolveProvider"] = false };
            }
            return result;
        }

        private static JsonObject InitializeResult() => new JsonObject
        {
            ["capabilities"] = new JsonObject
            {
                ["positionEncoding"] = "utf-16",
                ["textDocumentSync"] = new JsonObject { ["openClose"] = true, ["change"] = 2, ["save"] = true },
                ["completionProvider"] = new JsonObject
                {
                    ["triggerCharacters"] = new JsonArray("<", "$", "@", ">", "!", ".", "\"", "'", "/", "{", "(", ",", "[", " "),
                    ["resolveProvider"] = false,
                },
                ["hoverProvider"] = true,
                ["signatureHelpProvider"] = new JsonObject { ["triggerCharacters"] = new JsonArray("(", ",", ":"), ["retriggerCharacters"] = new JsonArray(",", ":", " ") },
                ["definitionProvider"] = true,
                ["referencesProvider"] = true,
                ["documentHighlightProvider"] = true,
                ["renameProvider"] = new JsonObject { ["prepareProvider"] = true },
                ["documentSymbolProvider"] = true,
                ["workspaceSymbolProvider"] = true,
                ["workspace"] = new JsonObject
                {
                    ["workspaceFolders"] = new JsonObject { ["supported"] = true, ["changeNotifications"] = true },
                    ["fileOperations"] = FileOperationFilters(),
                },
                ["codeActionProvider"] = new JsonObject { ["codeActionKinds"] = new JsonArray("quickfix", "refactor.rewrite", "refactor.move") },
                ["documentLinkProvider"] = new JsonObject { ["resolveProvider"] = false },
                ["inlayHintProvider"] = new JsonObject { ["resolveProvider"] = false },
                ["foldingRangeProvider"] = true,
                ["documentFormattingProvider"] = true,
                ["experimental"] = new JsonObject { ["kscriptFormatWithFences"] = true },
                ["semanticTokensProvider"] = new JsonObject
                {
                    ["legend"] = new JsonObject
                    {
                        ["tokenTypes"] = new JsonArray(TokenTypes.Select(t => (JsonNode)t).ToArray()),
                        ["tokenModifiers"] = new JsonArray(TokenModifiers.Select(t => (JsonNode)t).ToArray()),
                    },
                    ["full"] = true,
                },
            },
            ["serverInfo"] = new JsonObject { ["name"] = "kscript-lsp", ["version"] = ServerVersion() },
        };

        #region Documents

        private OpenDocument Document(JsonNode p) => workspace.Get(p?["textDocument"]?["uri"]?.GetValue<string>());

        private DocumentAnalysis Analysis(JsonNode p, out OpenDocument doc)
        {
            doc = Document(p);
            if (doc == null)
            {
                return null;
            }
            doc.Analysis ??= Analyze(doc);
            return doc.Analysis;
        }

        /// <summary>Analyzes a document and applies its project's kscript.json lint settings (rule severities, excluded paths).</summary>
        private DocumentAnalysis Analyze(OpenDocument doc)
        {
            // The same checker as kscript check, so an open file shows what the check reports for it.
            return checker.Analyze(doc.Text, doc.AnalysisPath, ProjectFor(doc.Path), doc.Kind, doc.Path);
        }

        /// <summary>The nearest kscript.json above a file, or null. A file that doesn't parse is reported once and ignored.</summary>
        internal ProjectConfig ProjectFor(string path)
        {
            if (path == null)
            {
                return null;
            }
            string dir;
            try
            {
                dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return null;
            }

            for (; !string.IsNullOrEmpty(dir); dir = System.IO.Path.GetDirectoryName(dir))
            {
                string file = System.IO.Path.Combine(dir, ProjectConfig.FileName);
                if (!workspace.FileExists(file))
                {
                    continue;
                }

                string text;
                try
                {
                    text = workspace.ReadText(file);
                }
                catch (IOException)
                {
                    return null;
                }
                if (projectConfigs.TryGetValue(file, out var cached) && cached.Text == text && StandardsUnchanged(cached.Standards))
                {
                    return cached.Config;
                }

                ProjectConfig config = null;
                var standards = new Dictionary<string, string>(StringComparer.Ordinal);
                try
                {
                    // Standards are read through the workspace, so an edited (unsaved) standard file applies straight away.
                    config = ProjectConfig.Parse(text, file, workspace.FileExists, path =>
                    {
                        string standardText = workspace.ReadText(path);
                        standards[path] = standardText;
                        return standardText;
                    });
                    foreach (string warning in config.Warnings)
                    {
                        Log($"{file}: {warning}", LogLevel.Warning);
                    }
                }
                catch (ProjectConfigException ex)
                {
                    // Not cached, so that creating a missing standard file fixes it; logged once per problem.
                    if (!configErrors.TryGetValue(file, out string last) || last != ex.Message)
                    {
                        Log(ex.Message + " Using the default lint settings until it is fixed.", LogLevel.Warning);
                    }
                    configErrors[file] = ex.Message;
                    projectConfigs.Remove(file);
                    return null;
                }
                configErrors.Remove(file);
                projectConfigs[file] = (text, config, standards);
                return config;
            }
            return null;
        }

        private bool StandardsUnchanged(Dictionary<string, string> standards)
        {
            foreach (var (path, text) in standards)
            {
                try
                {
                    if (!workspace.FileExists(path) || workspace.ReadText(path) != text)
                    {
                        return false;
                    }
                }
                catch (IOException)
                {
                    return false;
                }
            }
            return true;
        }

        private static string ApplyChange(string text, JsonNode change)
        {
            JsonNode range = change["range"];
            string newText = change["text"].GetValue<string>();
            if (range == null)
            {
                return newText;
            }
            SourceText source = new SourceText(text);
            int start = Offset(source, range["start"]);
            int end = Offset(source, range["end"]);
            return text.Substring(0, start) + newText + text.Substring(Math.Max(start, end));
        }

        /// <summary>Re-analyzes every open document (imports and components may depend on the one that changed) and publishes diagnostics.</summary>
        private void RefreshAll()
        {
            InvalidateAnalyses();
            PublishDiagnostics();
        }

        private void InvalidateAnalyses()
        {
            foreach (OpenDocument doc in workspace.Documents)
            {
                doc.Analysis = null;
            }
        }

        /// <summary>
        /// Publishes the problems of every open document, then starts checking the project's other files in the
        /// background (an edit here can change what a file that imports it reports).
        /// </summary>
        private void PublishDiagnostics()
        {
            diagnosticsDelay = null;
            foreach (OpenDocument doc in workspace.Documents)
            {
                doc.Analysis ??= Analyze(doc);
                Publish(doc.Uri, doc.Analysis.Source, doc.Analysis.Diagnostics, doc.Version);
            }
            CheckWorkspace();
        }

        #endregion

        #region Features

        private JsonNode Completion(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out _);
            if (a == null)
            {
                return null;
            }
            int offset = Offset(a.Source, p["position"]);
            JsonArray items = new JsonArray();
            foreach (CompletionItem item in service.GetCompletions(a, offset, p["context"]?["triggerCharacter"]?.GetValue<string>()))
            {
                JsonObject json = new JsonObject
                {
                    ["label"] = item.Label,
                    ["kind"] = CompletionKindToLsp(item.Kind),
                    ["textEdit"] = new JsonObject { ["range"] = Range(a.Source, item.ReplaceSpan), ["newText"] = item.InsertText ?? item.Label },
                    ["insertTextFormat"] = item.IsSnippet ? 2 : 1,
                };
                if (item.Detail != null) json["detail"] = item.Detail;
                if (item.Documentation != null) json["documentation"] = new JsonObject { ["kind"] = "markdown", ["value"] = item.Documentation };
                if (item.SortText != null) json["sortText"] = item.SortText;
                if (item.FilterText != null) json["filterText"] = item.FilterText;
                if (item.Deprecated) json["tags"] = new JsonArray(1);
                if (item.SuggestAgain) json["command"] = new JsonObject { ["title"] = "Suggest", ["command"] = "editor.action.triggerSuggest" };
                else if (item.ShowsSignature) json["command"] = new JsonObject { ["title"] = "Show signature", ["command"] = "editor.action.triggerParameterHints" };
                if (item.Preselect) json["preselect"] = true;
                if (item.AdditionalEdits != null)
                {
                    json["additionalTextEdits"] = new JsonArray(item.AdditionalEdits.Select(e => (JsonNode)new JsonObject { ["range"] = Range(a.Source, e.Span), ["newText"] = e.NewText }).ToArray());
                }
                items.Add((JsonNode)json);
            }
            return new JsonObject { ["isIncomplete"] = false, ["items"] = items };
        }

        private JsonNode Hover(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out _);
            HoverResult hover = a == null ? null : service.GetHover(a, Offset(a.Source, p["position"]));
            return hover == null ? null : new JsonObject
            {
                ["contents"] = new JsonObject { ["kind"] = "markdown", ["value"] = hover.Markdown },
                ["range"] = Range(a.Source, hover.Span),
            };
        }

        private JsonNode SignatureHelp(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out _);
            SignatureHelpResult help = a == null ? null : service.GetSignatureHelp(a, Offset(a.Source, p["position"]));
            if (help == null)
            {
                return null;
            }
            JsonArray signatures = new JsonArray();
            foreach (SignatureInfo s in help.Signatures)
            {
                JsonArray ps = new JsonArray();
                // Each parameter is sent as its [start, end) in the signature's label, found left to right after the '(',
                // so the editor highlights the right one even when its text also appears earlier (a type, the name).
                // The members of a one-of group all highlight the whole group, so they share its range.
                int from = Math.Max(0, s.Label.IndexOf('(') + 1);
                string lastHighlight = null;
                int lastAt = -1;
                for (int i = 0; i < s.Parameters.Count; i++)
                {
                    (string own, string doc) = s.Parameters[i];
                    string label = s.Highlights?[i] ?? own;
                    int at = label == lastHighlight ? lastAt : s.Label.IndexOf(label, from, StringComparison.Ordinal);
                    JsonObject pj = new JsonObject { ["label"] = at < 0 ? label : new JsonArray(at, at + label.Length) };
                    if (at >= 0)
                    {
                        from = at + label.Length;
                    }
                    (lastHighlight, lastAt) = (label, at);
                    if (doc != null) pj["documentation"] = doc;
                    ps.Add((JsonNode)pj);
                }
                JsonObject sj = new JsonObject { ["label"] = s.Label, ["parameters"] = ps, ["activeParameter"] = help.ActiveParameter };
                if (s.Documentation != null) sj["documentation"] = new JsonObject { ["kind"] = "markdown", ["value"] = s.Documentation };
                signatures.Add((JsonNode)sj);
            }
            return new JsonObject { ["signatures"] = signatures, ["activeSignature"] = help.ActiveSignature, ["activeParameter"] = help.ActiveParameter };
        }

        private JsonNode Definition(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out OpenDocument doc);
            if (a == null)
            {
                return null;
            }
            JsonArray locations = new JsonArray();
            foreach (SourceLocation location in service.GetDefinition(a, Offset(a.Source, p["position"])))
            {
                locations.Add((JsonNode)Location(doc, a, location));
            }
            return locations;
        }

        private JsonNode References(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out OpenDocument doc);
            if (a == null)
            {
                return null;
            }
            bool includeDeclaration = p["context"]?["includeDeclaration"]?.GetValue<bool>() ?? true;
            JsonArray locations = new JsonArray();
            foreach (SourceLocation location in service.GetProjectReferences(a, Offset(a.Source, p["position"]), includeDeclaration))
            {
                locations.Add((JsonNode)Location(doc, a, location));
            }
            return locations;
        }

        private JsonNode Highlights(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out _);
            if (a == null)
            {
                return null;
            }
            JsonArray highlights = new JsonArray();
            foreach (SymbolReference r in service.GetReferences(a, Offset(a.Source, p["position"]), includeDeclaration: true))
            {
                highlights.Add((JsonNode)new JsonObject { ["range"] = Range(a.Source, r.Span), ["kind"] = r.IsWrite ? 3 : 2 });
            }
            return highlights;
        }

        /// <summary>The version of the kscript that runs the server, as kscript --version prints it (0.1.0), not this library's own.</summary>
        internal static string ServerVersion()
        {
            System.Reflection.Assembly assembly = System.Reflection.Assembly.GetEntryAssembly() ?? typeof(KScriptLanguageServer).Assembly;
            string version = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(assembly)?.InformationalVersion
                ?? assembly.GetName().Version?.ToString(3);
            int build = version?.IndexOf('+') ?? -1;
            return build >= 0 ? version.Substring(0, build) : version;
        }

        private JsonNode PrepareRename(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out _);
            TextSpan? span = a == null ? null : service.PrepareRename(a, Offset(a.Source, p["position"]));
            return span.HasValue ? Range(a.Source, span.Value) : null;
        }

        private JsonNode Rename(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out OpenDocument doc);
            if (a == null)
            {
                return null;
            }
            RenameResult result = service.Rename(a, Offset(a.Source, p["position"]), p["newName"]?.GetValue<string>());
            if (result.Error != null)
            {
                throw new LspException(ErrorCodes.RequestFailed, result.Error);
            }
            return RenameEdit(doc, a, result);
        }

        private JsonNode FoldingRanges(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out _);
            if (a == null)
            {
                return null;
            }
            JsonArray ranges = new JsonArray();
            foreach (FoldingRegion r in service.GetFoldingRegions(a))
            {
                JsonObject json = new JsonObject { ["startLine"] = r.StartLine, ["endLine"] = r.EndLine };
                if (r.IsComment) json["kind"] = "comment";
                ranges.Add((JsonNode)json);
            }
            return ranges;
        }

        /// <summary>KScript's own request: the top-level blocks of a script, for the editor's notebook-style divider lines.</summary>
        private JsonNode Blocks(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out _);
            JsonArray blocks = new JsonArray();
            if (a != null)
            {
                foreach (CodeBlock b in service.GetBlocks(a))
                {
                    blocks.Add((JsonNode)new JsonObject { ["range"] = Range(a.Source, b.Span), ["label"] = b.Label });
                }
            }
            return new JsonObject { ["blocks"] = blocks };
        }

        private JsonNode CodeLenses(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out OpenDocument doc);
            JsonArray lenses = new JsonArray();
            if (a != null)
            {
                foreach (CodeLens lens in service.GetCodeLenses(a))
                {
                    // The debugger runs a file and puts breakpoints on its lines: a new, unsaved script has none yet.
                    if (lens.Command == LanguageService.DebugCommand && doc.Path == null) continue;
                    JsonArray arguments = new JsonArray(JsonValue.Create(doc.Uri));
                    if (lens.Target is TextSpan target)
                    {
                        arguments.Add(Range(a.Source, target)["start"].DeepClone());
                    }
                    foreach (string argument in lens.Arguments)
                    {
                        arguments.Add((JsonNode)JsonValue.Create(argument));
                    }
                    lenses.Add((JsonNode)new JsonObject
                    {
                        ["range"] = Range(a.Source, lens.Span),
                        ["command"] = new JsonObject { ["title"] = lens.Title, ["command"] = lens.Command, ["arguments"] = arguments },
                    });
                }
            }
            return lenses;
        }

        /// <summary>kscript/tests: the tests and groups of a test file, for the editor's test list.</summary>
        private JsonNode Tests(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out _) ?? AnalyzeClosed(p?["textDocument"]?["uri"]?.GetValue<string>());
            return new JsonObject { ["tests"] = a == null ? new JsonArray() : TestsJson(a, service.GetTests(a)) };
        }

        /// <summary>A test file that isn't open in the editor, read from disk: the test list covers the whole project.</summary>
        private DocumentAnalysis AnalyzeClosed(string uri)
        {
            string path = Workspace.UriToPath(uri);
            return path != null && workspace.FileExists(path) ? Analyzer.AnalyzeFile(workspace.ReadText(path), path, workspace, service.Catalog) : null;
        }

        private static JsonArray TestsJson(DocumentAnalysis a, List<TestItem> tests)
        {
            JsonArray array = new JsonArray();
            foreach (TestItem t in tests)
            {
                array.Add((JsonNode)new JsonObject
                {
                    ["name"] = t.Name,
                    ["fullName"] = t.FullName,
                    ["group"] = t.IsGroup,
                    ["template"] = t.IsTemplate,
                    ["range"] = Range(a.Source, t.Span),
                    ["selectionRange"] = Range(a.Source, t.NameSpan),
                    ["children"] = TestsJson(a, t.Children),
                });
            }
            return array;
        }

        private JsonNode InlayHints(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out _);
            if (a == null)
            {
                return null;
            }
            TextSpan? range = null;
            if (p["range"] is JsonNode r)
            {
                range = TextSpan.FromBounds(Offset(a.Source, r["start"]), Offset(a.Source, r["end"]));
            }
            JsonArray hints = new JsonArray();
            foreach (InlayHint hint in service.GetInlayHints(a, range))
            {
                JsonObject json = new JsonObject
                {
                    ["position"] = Position(a.Source.GetPosition(hint.Offset)),
                    ["label"] = hint.Label,
                    ["kind"] = 1,
                    ["paddingLeft"] = false,
                };
                if (hint.Tooltip != null) json["tooltip"] = new JsonObject { ["kind"] = "markdown", ["value"] = hint.Tooltip };
                hints.Add((JsonNode)json);
            }
            return hints;
        }

        private JsonNode DocumentSymbols(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out _);
            if (a == null)
            {
                return null;
            }

            JsonArray Convert(IEnumerable<OutlineItem> items)
            {
                JsonArray array = new JsonArray();
                foreach (OutlineItem item in items)
                {
                    JsonObject json = new JsonObject
                    {
                        ["name"] = item.Name,
                        ["kind"] = OutlineKindToLsp(item.Kind),
                        ["range"] = Range(a.Source, item.Span),
                        ["selectionRange"] = Range(a.Source, item.SelectionSpan),
                        ["children"] = Convert(item.Children),
                    };
                    if (item.Detail != null) json["detail"] = item.Detail;
                    array.Add((JsonNode)json);
                }
                return array;
            }

            return Convert(service.GetOutline(a));
        }

        // The folders open in the editor, searched by workspace/symbol.
        private readonly HashSet<string> folders = new HashSet<string>(StringComparer.Ordinal);

        // By path: the text a closed file's symbols were read from, and the symbols.
        private readonly Dictionary<string, (string Text, List<(OutlineItem Item, JsonObject Range)> Symbols)> symbolCache =
            new Dictionary<string, (string, List<(OutlineItem, JsonObject)>)>(StringComparer.Ordinal);

        private void RememberFolders(JsonNode p)
        {
            folders.Clear();
            if (p?["workspaceFolders"] is JsonArray list) folders.UnionWith(FolderPaths(list));
            else if (Workspace.UriToPath(p?["rootUri"]?.GetValue<string>()) is string root) folders.Add(root);
        }

        private static IEnumerable<string> FolderPaths(JsonNode list) => list is JsonArray entries
            ? entries.Select(f => Workspace.UriToPath(f?["uri"]?.GetValue<string>())).Where(path => path != null)
            : Enumerable.Empty<string>();

        /// <summary>
        /// workspace/symbol: the functions and constants of every script in the open folders whose name contains the
        /// words typed, so "Go to Symbol in Workspace" finds a function without knowing its file.
        /// </summary>
        private JsonNode WorkspaceSymbols(JsonNode p)
        {
            string query = p?["query"]?.GetValue<string>()?.Trim().TrimStart('@', '$') ?? string.Empty;
            JsonArray found = new JsonArray();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            IEnumerable<string> paths = folders.SelectMany(f => ProjectUsage.FilesUnder(f, workspace))
                .Concat(workspace.Documents.Where(d => d.Path != null).Select(d => d.Path));
            foreach (string path in paths)
            {
                string full = Path.GetFullPath(path);
                if (!seen.Add(full) || KScript.Syntax.Markup.MarkupParser.KindFromPath(full) != KScript.Syntax.Markup.DocumentKind.Script)
                {
                    continue;
                }
                string text = workspace.ReadText(full);
                if (text == null || text.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                foreach ((OutlineItem item, JsonObject range) in SymbolsOf(full, text))
                {
                    if (item.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }
                    found.Add((JsonNode)new JsonObject
                    {
                        ["name"] = item.Name,
                        ["kind"] = OutlineKindToLsp(item.Kind),
                        ["containerName"] = Path.GetFileName(full),
                        ["location"] = new JsonObject { ["uri"] = Workspace.PathToUri(full), ["range"] = range.DeepClone() },
                    });
                    if (found.Count >= MaxWorkspaceSymbols)
                    {
                        return found;
                    }
                }
            }
            return found;
        }

        internal const int MaxWorkspaceSymbols = 200;

        private List<(OutlineItem Item, JsonObject Range)> SymbolsOf(string path, string text)
        {
            if (symbolCache.TryGetValue(path, out var cached) && cached.Text == text)
            {
                return cached.Symbols;
            }
            DocumentAnalysis a = Analyzer.AnalyzeFile(text, path, workspace, service.Catalog);
            List<(OutlineItem, JsonObject)> symbols = service.GetOutline(a)
                .Where(i => i.Kind == OutlineKind.Function || i.Kind == OutlineKind.Constant)
                .Select(i => (i, Range(a.Source, i.SelectionSpan)))
                .ToList();
            symbolCache[path] = (text, symbols);
            return symbols;
        }

        private JsonNode SemanticTokens(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out _);
            if (a == null)
            {
                return null;
            }

            JsonArray data = new JsonArray();
            int lastLine = 0;
            int lastChar = 0;
            foreach (SemanticToken token in service.GetSemanticTokens(a))
            {
                // LSP tokens can't span lines: split multi-line tokens (strings, mostly).
                int start = token.Span.Start;
                while (start < token.Span.End)
                {
                    LinePosition pos = a.Source.GetPosition(start);
                    int lineEnd = Math.Min(token.Span.End, a.Source.GetOffset(pos.Line + 1, 0));
                    int length = lineEnd - start;
                    string piece = a.Source.Text.Substring(start, length).TrimEnd('\r', '\n');
                    if (piece.Length > 0)
                    {
                        data.Add((JsonNode)(pos.Line - lastLine));
                        data.Add((JsonNode)(pos.Line == lastLine ? pos.Character - lastChar : pos.Character));
                        data.Add((JsonNode)piece.Length);
                        data.Add((JsonNode)(int)token.Type);
                        data.Add((JsonNode)(int)token.Modifiers);
                        lastLine = pos.Line;
                        lastChar = pos.Character;
                    }
                    start = lineEnd; // Always past start: a token ends inside the text, and the next line starts after it.
                }
            }
            return new JsonObject { ["data"] = data };
        }

        /// <summary>A diagnostic as LSP sends it. Unused code (KS6002-KS6005) is tagged Unnecessary (1), which editors show faded.</summary>
        private static JsonObject DiagnosticJson(SourceText source, Diagnostic d)
        {
            JsonObject json = new JsonObject
            {
                ["range"] = Range(source, d.Span),
                ["severity"] = (int)d.Severity,
                ["code"] = d.Code,
                ["source"] = "kscript",
                ["message"] = d.Message,
            };
            if (DiagnosticCodes.IsBuiltIn(d.Code))
            {
                json["codeDescription"] = new JsonObject { ["href"] = DiagnosticCodes.HelpUrl(d.Code) };
            }
            if (DiagnosticCodes.IsUnnecessary(d.Code))
            {
                json["tags"] = new JsonArray(1);
            }
            return json;
        }

        private JsonNode CodeActions(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out OpenDocument doc);
            if (a == null)
            {
                return null;
            }
            TextSpan span = TextSpan.FromBounds(Offset(a.Source, p["range"]["start"]), Offset(a.Source, p["range"]["end"]));
            JsonArray actions = new JsonArray();
            foreach ((Diagnostic d, QuickFix fix) in service.GetQuickFixes(a, span))
            {
                if (WorkspaceEdit(doc, a.Source, fix) is not JsonObject edit) continue;
                actions.Add((JsonNode)new JsonObject
                {
                    ["title"] = fix.Title,
                    ["kind"] = "quickfix",
                    ["isPreferred"] = d.Fixes.Count == 1,
                    ["diagnostics"] = new JsonArray(DiagnosticJson(a.Source, d)),
                    ["edit"] = edit,
                });
            }
            foreach (QuickFix fix in service.GetCodeActions(a, span))
            {
                if (WorkspaceEdit(doc, a.Source, fix) is not JsonObject edit) continue;
                actions.Add((JsonNode)new JsonObject
                {
                    ["title"] = fix.Title,
                    ["kind"] = fix.Moves != null ? "refactor.move" : "refactor.rewrite",
                    ["edit"] = edit,
                });
            }
            return actions;
        }

        private JsonNode DocumentLinks(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out _);
            if (a == null)
            {
                return null;
            }
            JsonArray links = new JsonArray();
            foreach (DocumentLink link in a.Links)
            {
                links.Add((JsonNode)new JsonObject { ["range"] = Range(a.Source, link.Span), ["target"] = Workspace.PathToUri(link.TargetPath), ["tooltip"] = "Open " + link.Kind });
            }
            // Built-ins have no source to go to, so a Cmd-click on one shows its docs in a popup instead.
            foreach (JsonNode link in DocsLinks(a, p["textDocument"]["uri"].GetValue<string>()))
            {
                links.Add(link);
            }
            return links;
        }

        #endregion

        #region Conversion

        private static int Offset(SourceText source, JsonNode position) =>
            source.GetOffset(position["line"].GetValue<int>(), position["character"].GetValue<int>());

        private static JsonObject Position(LinePosition p) => new JsonObject { ["line"] = p.Line, ["character"] = p.Character };

        private static JsonObject Range(SourceText source, TextSpan span) => new JsonObject
        {
            ["start"] = Position(source.GetPosition(span.Start)),
            ["end"] = Position(source.GetPosition(span.End)),
        };

        private static JsonArray Edits(SourceText source, IEnumerable<TextChange> changes)
        {
            JsonArray edits = new JsonArray();
            foreach (TextChange c in changes)
            {
                edits.Add((JsonNode)new JsonObject { ["range"] = Range(source, c.Span), ["newText"] = c.NewText });
            }
            return edits;
        }

        private static JsonObject Location(OpenDocument doc, DocumentAnalysis a, SourceLocation location)
        {
            if (location.Path == null)
            {
                return new JsonObject { ["uri"] = doc.Uri, ["range"] = Range(a.Source, location.Span) };
            }
            return new JsonObject
            {
                ["uri"] = Workspace.PathToUri(location.Path),
                ["range"] = new JsonObject { ["start"] = Position(location.Start), ["end"] = Position(location.End) },
            };
        }

        internal static int OutlineKindToLsp(OutlineKind kind) => kind switch
        {
            OutlineKind.Function => 12,
            OutlineKind.Constant => 14,
            OutlineKind.Module => 2,
            OutlineKind.Element => 8,
            _ => 13,                          // Variable
        };

        internal static int CompletionKindToLsp(CompletionKind kind) => kind switch
        {
            CompletionKind.Element => 10,     // Property
            CompletionKind.Attribute => 5,    // Field
            CompletionKind.Value => 12,       // Value
            CompletionKind.Variable => 6,     // Variable
            CompletionKind.Parameter => 6,
            CompletionKind.Constant => 21,    // Constant
            CompletionKind.Function => 3,     // Function
            CompletionKind.Command => 3,
            CompletionKind.Method => 2,       // Method
            CompletionKind.Field => 5,
            CompletionKind.Keyword => 14,     // Keyword
            CompletionKind.File => 17,        // File
            CompletionKind.Folder => 19,      // Folder
            CompletionKind.Module => 9,       // Module
            _ => 15,                          // Snippet
        };

        /// <summary>On save: rebuilds what the project makes from its code (the agent docs and other <see cref="KScript.Language.Outputs.ProjectOutputs"/>).</summary>
        private void RefreshOutputs(string uri)
        {
            string path = uri == null ? null : Workspace.UriToPath(uri);
            if (path == null || path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            string root = KScript.Language.Agents.AgentDocs.FindRoot(path);
            foreach (KScript.Language.Outputs.OutputResult result in KScript.Language.Outputs.ProjectOutputs.Build(root))
            {
                // A rebuilt file is news, not a problem: editors show Error-level lines as "[Error - ...]".
                foreach (string line in KScript.Language.Outputs.ProjectOutputs.Describe(new[] { result }))
                {
                    Log(line, result.Error != null ? LogLevel.Error : LogLevel.Info);
                }
            }
        }

        /// <summary>The LSP MessageType of a window/logMessage line.</summary>
        private enum LogLevel
        {
            Error = 1,
            Warning = 2,
            Info = 3,
        }

        private void Log(string message, LogLevel level = LogLevel.Error) =>
            connection.SendNotification("window/logMessage", new JsonObject { ["type"] = (int)level, ["message"] = message });

        #endregion
    }
}

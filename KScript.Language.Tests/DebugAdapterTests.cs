using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using System.Text.Json.Nodes;
using KScript.Debugging;
using KScript.LanguageServer;

namespace KScript.Language.Tests
{
    /// <summary>
    /// kscript debug, driven the way VS Code drives it: the same Debug Adapter Protocol requests in the same order, and
    /// checks on what the editor would show (where it stops, the call stack, the Variables view, the Debug Console).
    /// </summary>
    public sealed class DebugAdapterTests : IDisposable
    {
        private readonly string folder = Path.Combine(Path.GetTempPath(), "kscript-debug-" + Guid.NewGuid().ToString("N"));

        public DebugAdapterTests() => Directory.CreateDirectory(folder);

        public void Dispose()
        {
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }

        private const string Totals = """
            fn add(a, b) {
              $total = $a + $b
              return $total
            }

            $numbers = [1, 2, 3]
            $sum = 0
            for n in $numbers {
              $sum += $n
            }
            $result = @add($sum, 10)
            echo "result { $result }"
            """;

        private string Script(string name, string text)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, text.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
            return path;
        }

        [Fact]
        public async Task Stops_at_a_breakpoint_and_shows_the_call_stack_and_locals()
        {
            string path = Script("totals.kscript", Totals);
            await using var editor = await DapClient.Launch(path, breakpoints: new[] { 2 });

            JsonObject stopped = await editor.Stopped();
            Assert.Equal("breakpoint", (string)stopped["reason"]);
            Assert.Equal(new[] { "add() totals.kscript:2", "totals.kscript totals.kscript:11" }, await editor.Stack());
            Assert.Equal(new[] { "$a = 6 (number)", "$b = 10 (number)" }, await editor.Variables("Locals"));
            Assert.Contains("$numbers = [1, 2, 3] (list)", await editor.Variables("Globals"));

            await editor.Request("continue");
            Assert.Equal("result 16\n", await editor.OutputUntilExit());
        }

        [Fact]
        public async Task Step_over_moves_a_line_at_a_time_and_runs_calls_whole()
        {
            string path = Script("totals.kscript", Totals);
            await using var editor = await DapClient.Launch(path, breakpoints: new[] { 6 });

            Assert.Equal(6, await editor.StoppedLine());
            var lines = new List<int>();
            for (int i = 0; i < 7; i++)
            {
                await editor.Request("next", new JsonObject { ["threadId"] = 1 });
                lines.Add(await editor.StoppedLine());
            }
            // 'for' (8), then each of the three passes through the loop body (9), then the call on 11 runs whole.
            Assert.Equal(new[] { 7, 8, 9, 9, 9, 11, 12 }, lines);
        }

        [Fact]
        public async Task Step_in_enters_the_function_and_step_out_returns_to_the_caller()
        {
            string path = Script("totals.kscript", Totals);
            await using var editor = await DapClient.Launch(path, breakpoints: new[] { 11 });
            Assert.Equal(11, await editor.StoppedLine());

            await editor.Request("stepIn", new JsonObject { ["threadId"] = 1 });
            Assert.Equal(2, await editor.StoppedLine());
            Assert.Equal("add() totals.kscript:2", (await editor.Stack())[0]);

            await editor.Request("next", new JsonObject { ["threadId"] = 1 });
            Assert.Equal(3, await editor.StoppedLine());
            Assert.Contains("$total = 16 (number)", await editor.Variables("Locals"));

            await editor.Request("stepOut", new JsonObject { ["threadId"] = 1 });
            Assert.Equal(12, await editor.StoppedLine());
            Assert.Contains("$result = 16 (number)", await editor.Variables("Globals"));
        }

        [Fact]
        public async Task Stop_on_entry_pauses_before_the_first_statement()
        {
            string path = Script("totals.kscript", Totals);
            await using var editor = await DapClient.Launch(path, stopOnEntry: true);
            JsonObject stopped = await editor.Stopped();
            Assert.Equal("entry", (string)stopped["reason"]);
            Assert.Equal(6, await editor.TopLine());
        }

        [Fact]
        public async Task A_breakpoint_on_a_blank_line_or_comment_moves_to_the_next_statement()
        {
            string path = Script("totals.kscript", Totals);
            await using var editor = await DapClient.Launch(path, breakpoints: new[] { 5 }, start: false);
            JsonObject placed = editor.LastBreakpoints;
            Assert.Equal(6, (int)placed["breakpoints"]![0]!["line"]!);
            await editor.Start();
            Assert.Equal(6, await editor.StoppedLine());
        }

        [Fact]
        public async Task A_conditional_breakpoint_stops_only_when_its_condition_holds()
        {
            string path = Script("totals.kscript", Totals);
            await using var editor = await DapClient.Launch(path, breakpoints: new[] { 9 }, condition: "$n == 2");
            Assert.Equal(9, await editor.StoppedLine());
            Assert.Contains("$n = 2 (number)", await editor.Variables("Locals"));
        }

        [Fact]
        public async Task A_log_point_writes_to_the_debug_console_without_stopping()
        {
            string path = Script("totals.kscript", Totals);
            await using var editor = await DapClient.Launch(path, breakpoints: new[] { 9 }, logMessage: "adding {$n}");
            Assert.Equal("adding 1\nadding 2\nadding 3\nresult 16\n", await editor.OutputUntilExit());
        }

        [Fact]
        public async Task Lists_maps_and_records_open_in_the_variables_view()
        {
            string path = Script("shapes.kscript", """
                type Point {
                  x: int
                  y: int
                }

                $corner = Point(x: 3, y: 4)
                $tags = ['red', 'blue']
                $sizes = { small: 1, large: 9 }
                echo 'done'
                """);
            await using var editor = await DapClient.Launch(path, breakpoints: new[] { 9 });
            Assert.Equal(9, await editor.StoppedLine());
            List<string> globals = await editor.Variables("Globals");
            Assert.Contains("$corner = Point { x: 3, y: 4 } (Point)", globals);
            Assert.Contains("$tags = ['red', 'blue'] (list)", globals);
            Assert.Contains("$sizes = { small: 1, large: 9 } (map)", globals);
            Assert.Equal(new[] { "[0] = 'red' (string)", "[1] = 'blue' (string)" }, await editor.Children("Globals", "$tags"));
            Assert.Equal(new[] { "x = 3 (number)", "y = 4 (number)" }, await editor.Children("Globals", "$corner"));
        }

        [Fact]
        public async Task The_debug_console_and_hovers_work_out_expressions_in_the_selected_frame()
        {
            string path = Script("totals.kscript", Totals);
            await using var editor = await DapClient.Launch(path, breakpoints: new[] { 3 });
            Assert.Equal(3, await editor.StoppedLine());

            Assert.Equal("16", await editor.Evaluate("$total * 1", frame: 1));
            Assert.Equal("16", await editor.Evaluate("total", frame: 1, context: "hover"));
            // The caller's frame sees its own variables.
            Assert.Equal("[1, 2, 3]", await editor.Evaluate("$numbers", frame: 2));
            JsonObject missing = await editor.Request("evaluate", new JsonObject { ["expression"] = "$nothing", ["frameId"] = 1, ["context"] = "repl" }, expectSuccess: false);
            Assert.Contains("nothing", (string)missing["message"]);
        }

        [Fact]
        public async Task Pauses_where_an_error_is_thrown_with_the_frames_still_there()
        {
            string path = Script("broken.kscript", """
                fn divide(total, parts) {
                  if $parts == 0 {
                    throw Validation "No parts to share between"
                  }
                  return $total / $parts
                }

                @divide(10, 0)
                """);
            await using var editor = await DapClient.Launch(path);
            JsonObject stopped = await editor.Stopped();
            Assert.Equal("exception", (string)stopped["reason"]);
            Assert.Contains("No parts to share between", (string)stopped["text"]);
            Assert.Equal("divide() broken.kscript:3", (await editor.Stack())[0]);
            Assert.Equal("broken.kscript broken.kscript:8", (await editor.Stack())[1]);
            Assert.Contains("$parts = 0 (number)", await editor.Variables("Locals"));
            JsonObject info = await editor.Request("exceptionInfo", new JsonObject { ["threadId"] = 1 });
            Assert.Equal("Validation", (string)info["exceptionId"]);
            Assert.Contains("No parts to share between", (string)info["description"]);

            await editor.Request("continue");
            string output = await editor.OutputUntilExit();
            Assert.Contains("No parts to share between", output);
            Assert.Equal(3, editor.ExitCode);
        }

        [Fact]
        public async Task Errors_can_be_turned_off_in_the_breakpoints_view()
        {
            string path = Script("broken.kscript", "throw Validation \"Stop here\"");
            await using var editor = await DapClient.Launch(path, errors: false);
            Assert.Contains("Stop here", await editor.OutputUntilExit());
            Assert.Equal(3, editor.ExitCode);
        }

        [Fact]
        public async Task Disconnecting_while_paused_ends_the_script()
        {
            string path = Script("totals.kscript", Totals);
            // await using too, so a failed check still ends the adapter; disposing twice does nothing.
            await using var editor = await DapClient.Launch(path, breakpoints: new[] { 9 });
            Assert.Equal(9, await editor.StoppedLine());
            await editor.DisposeAsync();
            Assert.Equal(0, await editor.AdapterExit);
            Assert.DoesNotContain("result", editor.Output, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Pause_stops_a_script_that_never_ends()
        {
            string path = Script("forever.kscript", """
                $beats = 0
                while true {
                  $beats += 1
                }
                """);
            await using var editor = await DapClient.Launch(path);
            await editor.Request("pause", new JsonObject { ["threadId"] = 1 });
            JsonObject stopped = await editor.Stopped();
            Assert.Equal("pause", (string)stopped["reason"]);
            // Wherever it had got to: almost always the loop's body, but the pause can land before the loop starts.
            Assert.InRange(await editor.TopLine(), 1, 3);
            Assert.Equal(new[] { "main" }, (await editor.Request("threads"))["threads"]!.AsArray().Select(t => (string)t!["name"]));
            await editor.Request("terminate");
            Assert.Equal(130, await editor.ExitCodeAfterEnd());
        }

        [Fact]
        public async Task A_request_it_doesnt_know_is_answered_with_an_error()
        {
            string path = Script("totals.kscript", Totals);
            await using var editor = await DapClient.Launch(path, start: false);
            JsonObject answer = await editor.Request("setVariable", new JsonObject(), expectSuccess: false);
            Assert.False((bool)answer["success"]!);
            Assert.Contains("setVariable", (string)answer["message"]);
            JsonObject notPaused = await editor.Request("evaluate", new JsonObject { ["expression"] = "1" }, expectSuccess: false);
            Assert.Contains("isn't paused", (string)notPaused["message"]);
        }

        [Fact]
        public async Task A_statement_with_its_body_on_the_same_line_is_one_step()
        {
            string path = Script("inline.kscript", """
                $ready = true
                if $ready { echo 'go' }
                echo 'done'
                """);
            await using var editor = await DapClient.Launch(path, stopOnEntry: true);
            Assert.Equal(1, await editor.StoppedLine());
            await editor.Request("next", new JsonObject { ["threadId"] = 1 });
            Assert.Equal(2, await editor.StoppedLine());
            await editor.Request("next", new JsonObject { ["threadId"] = 1 });
            Assert.Equal(3, await editor.StoppedLine());
        }

        [Fact]
        public async Task Block_functions_are_stepped_into_as_their_own_frame()
        {
            string path = Script("blocks.kscript", """
                $doubled = [1, 2]->map(fn(n) {
                  $twice = $n * 2
                  return $twice
                })
                echo $doubled
                """);
            await using var editor = await DapClient.Launch(path, breakpoints: new[] { 2 });
            Assert.Equal(2, await editor.StoppedLine());
            Assert.Equal(new[] { "fn() blocks.kscript:2", "blocks.kscript blocks.kscript:1" }, await editor.Stack());
            Assert.Contains("$n = 1 (number)", await editor.Variables("Locals"));
        }

        [Fact]
        public async Task Xml_scripts_debug_too()
        {
            string path = Script("hello.ks.xml", """
                <kscript>
                  <let name="who" value="'Ada'" />
                  <echo>Hello { $who }</echo>
                </kscript>
                """);
            await using var editor = await DapClient.Launch(path, breakpoints: new[] { 3 });
            Assert.Equal(3, await editor.StoppedLine());
            Assert.Contains("$who = 'Ada' (string)", await editor.Variables("Globals"));
        }

        [Fact]
        public async Task A_test_file_is_refused_with_a_reason()
        {
            string path = Script("greet.test.kscript", "echo 'hi'");
            await using var editor = await DapClient.Launch(path);
            Assert.Contains("is a test file", await editor.OutputUntilExit());
        }

        [Theory]
        [InlineData("3", 2, false)]
        [InlineData("3", 3, true)]
        [InlineData(">= 3", 4, true)]
        [InlineData("> 3", 3, false)]
        [InlineData("== 2", 2, true)]
        [InlineData("== 2", 3, false)]
        [InlineData("% 2", 4, true)]
        [InlineData("% 2", 3, false)]
        public void Hit_counts_read_like_the_editor_writes_them(string condition, int hits, bool stops) =>
            Assert.Equal(stops, DebugSession.HitCountReached(condition, hits));

        /// <summary>A stand-in for VS Code: sends DAP requests to an in-process kscript debug and reads what comes back.</summary>
        private sealed class DapClient : IAsyncDisposable
        {
            // In-memory pipes, not OS ones: on Windows an anonymous pipe has no async reads, so every read held a
            // thread-pool thread, and with the tests running side by side the adapter could wait 30 seconds for one.
            private readonly MemoryPipe toAdapter = new MemoryPipe();
            private readonly MemoryPipe fromAdapter = new MemoryPipe();
            private readonly JsonRpcConnection connection;
            private readonly Channel<JsonObject> events = Channel.CreateUnbounded<JsonObject>();
            private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonObject>> pending = new ConcurrentDictionary<int, TaskCompletionSource<JsonObject>>();
            private readonly StringBuilder output = new StringBuilder();
            private int seq;
            private bool disposed;

            private DapClient()
            {
                AdapterExit = Task.Run(() => new DebugAdapter(toAdapter.Reader, fromAdapter.Writer).RunAsync());
                connection = new JsonRpcConnection(fromAdapter.Reader, toAdapter.Writer);
                _ = Task.Run(ReadLoop);
            }

            public Task<int> AdapterExit { get; }
            public JsonObject LastBreakpoints { get; private set; }
            public int? ExitCode { get; private set; }

            public string Output
            {
                get
                {
                    lock (output) return output.ToString();
                }
            }

            public static async Task<DapClient> Launch(string program, int[] breakpoints = null, bool stopOnEntry = false, string condition = null, string logMessage = null, bool errors = true, bool start = true)
            {
                var client = new DapClient();
                try
                {
                    await client.Setup(program, breakpoints, stopOnEntry, condition, logMessage, errors, start);
                }
                catch
                {
                    // A launch that fails still ends the adapter, so the test run isn't left waiting on it.
                    await client.DisposeAsync();
                    throw;
                }
                return client;
            }

            private async Task Setup(string program, int[] breakpoints, bool stopOnEntry, string condition, string logMessage, bool errors, bool start)
            {
                var client = this;
                await client.Request("initialize", new JsonObject { ["adapterID"] = "kscript", ["linesStartAt1"] = true, ["columnsStartAt1"] = true });
                await client.Event("initialized");
                await client.Request("launch", new JsonObject { ["program"] = program, ["stopOnEntry"] = stopOnEntry });
                client.LastBreakpoints = await client.Request("setBreakpoints", new JsonObject
                {
                    ["source"] = new JsonObject { ["path"] = program },
                    ["breakpoints"] = new JsonArray((breakpoints ?? Array.Empty<int>()).Select(line => (JsonNode)new JsonObject
                    {
                        ["line"] = line,
                        ["condition"] = condition,
                        ["logMessage"] = logMessage,
                    }).ToArray()),
                });
                await client.Request("setExceptionBreakpoints", new JsonObject { ["filters"] = errors ? new JsonArray("errors") : new JsonArray() });
                if (start) await client.Start();
            }

            public Task Start() => Request("configurationDone");

            public async Task<JsonObject> Request(string command, JsonObject arguments = null, bool expectSuccess = true)
            {
                int id = Interlocked.Increment(ref seq);
                var answer = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
                pending[id] = answer;
                connection.Write(new JsonObject { ["seq"] = id, ["type"] = "request", ["command"] = command, ["arguments"] = arguments ?? new JsonObject() });
                JsonObject response = await answer.Task.WaitAsync(TimeSpan.FromSeconds(30));
                if (expectSuccess) Assert.True((bool)response["success"]!, $"{command} failed: {response["message"]}");
                return expectSuccess ? response["body"] as JsonObject ?? new JsonObject() : response;
            }

            public async Task<JsonObject> Event(string name)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    while (await events.Reader.WaitToReadAsync(timeout.Token))
                    {
                        while (events.Reader.TryRead(out JsonObject e))
                        {
                            if ((string)e["event"] == name) return e["body"] as JsonObject ?? new JsonObject();
                            if ((string)e["event"] == "terminated" && name != "terminated") throw new Xunit.Sdk.XunitException($"The script ended before '{name}'. Output:\n{Output}");
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
                throw new TimeoutException($"No '{name}' event. Output:\n{Output}");
            }

            public Task<JsonObject> Stopped() => Event("stopped");

            public async Task<int> StoppedLine()
            {
                await Stopped();
                return await TopLine();
            }

            public async Task<int> TopLine()
            {
                JsonObject trace = await Request("stackTrace", new JsonObject { ["threadId"] = 1 });
                return (int)trace["stackFrames"]![0]!["line"]!;
            }

            public async Task<List<string>> Stack()
            {
                JsonObject trace = await Request("stackTrace", new JsonObject { ["threadId"] = 1 });
                return trace["stackFrames"]!.AsArray().Select(f => $"{f!["name"]} {f["source"]!["name"]}:{f["line"]}").ToList();
            }

            public async Task<List<string>> Variables(string scope, int frame = 1) =>
                Format(await Request("variables", new JsonObject { ["variablesReference"] = await ScopeReference(scope, frame) }));

            public async Task<List<string>> Children(string scope, string name, int frame = 1)
            {
                JsonObject rows = await Request("variables", new JsonObject { ["variablesReference"] = await ScopeReference(scope, frame) });
                int reference = (int)rows["variables"]!.AsArray().First(v => (string)v!["name"] == name)!["variablesReference"]!;
                Assert.True(reference > 0, $"{name} can't be opened");
                return Format(await Request("variables", new JsonObject { ["variablesReference"] = reference }));
            }

            public async Task<string> Evaluate(string expression, int frame, string context = "repl")
            {
                JsonObject result = await Request("evaluate", new JsonObject { ["expression"] = expression, ["frameId"] = frame, ["context"] = context });
                return (string)result["result"];
            }

            private async Task<int> ScopeReference(string scope, int frame)
            {
                JsonObject scopes = await Request("scopes", new JsonObject { ["frameId"] = frame });
                JsonNode found = scopes["scopes"]!.AsArray().FirstOrDefault(s => (string)s!["name"] == scope);
                Assert.True(found != null, $"No {scope} scope: {scopes.ToJsonString()}");
                return (int)found["variablesReference"]!;
            }

            private static List<string> Format(JsonObject rows) =>
                rows["variables"]!.AsArray().Select(v => $"{v!["name"]} = {v["value"]} ({v["type"]})").ToList();

            public async Task<int> ExitCodeAfterEnd()
            {
                await OutputUntilExit();
                return ExitCode!.Value;
            }

            /// <summary>Everything the script wrote to the Debug Console, once it has ended.</summary>
            public async Task<string> OutputUntilExit()
            {
                JsonObject exited = await Event("exited");
                ExitCode = (int)exited["exitCode"]!;
                await Event("terminated");
                return Output;
            }

            private async Task ReadLoop()
            {
                while (true)
                {
                    JsonObject message;
                    try
                    {
                        message = await connection.ReadAsync();
                    }
                    catch (IOException)
                    {
                        message = null;
                    }
                    if (message == null)
                    {
                        events.Writer.TryComplete();
                        return;
                    }
                    if ((string)message["type"] == "response" && pending.TryRemove((int)message["request_seq"]!, out var answer))
                    {
                        answer.TrySetResult(message);
                    }
                    else if ((string)message["type"] == "event")
                    {
                        if ((string)message["event"] == "output")
                        {
                            lock (output) output.Append((string)message["body"]!["output"]);
                        }
                        else
                        {
                            events.Writer.TryWrite(message);
                        }
                    }
                }
            }

            public async ValueTask DisposeAsync()
            {
                if (disposed) return;
                disposed = true;
                try
                {
                    await Request("disconnect", new JsonObject { ["terminateDebuggee"] = true });
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException)
                {
                }
                toAdapter.Close();
                await AdapterExit.WaitAsync(TimeSpan.FromSeconds(30));
                fromAdapter.Close();
            }
        }

        /// <summary>
        /// A one-way in-memory pipe: what goes into <see cref="Writer"/> comes out of <see cref="Reader"/>, and
        /// <see cref="Close"/> ends the reader's stream. Reads wait without holding a thread.
        /// </summary>
        private sealed class MemoryPipe
        {
            private readonly Channel<byte[]> chunks = Channel.CreateUnbounded<byte[]>();

            public MemoryPipe()
            {
                Reader = new ReadEnd(chunks.Reader);
                Writer = new WriteEnd(chunks.Writer);
            }

            public Stream Reader { get; }
            public Stream Writer { get; }

            public void Close() => chunks.Writer.TryComplete();

            private sealed class ReadEnd(ChannelReader<byte[]> source) : Stream
            {
                private byte[] current = Array.Empty<byte>();
                private int offset;

                public override bool CanRead => true;
                public override bool CanSeek => false;
                public override bool CanWrite => false;
                public override long Length => throw new NotSupportedException();
                public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

                public override int Read(byte[] buffer, int start, int count) => ReadAsync(buffer.AsMemory(start, count)).AsTask().GetAwaiter().GetResult();

                public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
                {
                    while (offset == current.Length)
                    {
                        if (!await source.WaitToReadAsync(cancellationToken)) return 0;
                        if (source.TryRead(out byte[] next)) (current, offset) = (next, 0);
                    }
                    int n = Math.Min(buffer.Length, current.Length - offset);
                    current.AsMemory(offset, n).CopyTo(buffer);
                    offset += n;
                    return n;
                }

                public override Task<int> ReadAsync(byte[] buffer, int start, int count, CancellationToken cancellationToken) =>
                    ReadAsync(buffer.AsMemory(start, count), cancellationToken).AsTask();

                public override void Flush() { }
                public override long Seek(long position, SeekOrigin origin) => throw new NotSupportedException();
                public override void SetLength(long length) => throw new NotSupportedException();
                public override void Write(byte[] buffer, int start, int count) => throw new NotSupportedException();
            }

            private sealed class WriteEnd(ChannelWriter<byte[]> target) : Stream
            {
                public override bool CanRead => false;
                public override bool CanSeek => false;
                public override bool CanWrite => true;
                public override long Length => throw new NotSupportedException();
                public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

                public override void Write(byte[] buffer, int start, int count)
                {
                    if (count > 0 && !target.TryWrite(buffer.AsSpan(start, count).ToArray())) throw new IOException("The pipe is closed.");
                }

                public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
                {
                    if (buffer.Length > 0 && !target.TryWrite(buffer.ToArray())) throw new IOException("The pipe is closed.");
                    return ValueTask.CompletedTask;
                }

                public override Task WriteAsync(byte[] buffer, int start, int count, CancellationToken cancellationToken)
                {
                    Write(buffer, start, count);
                    return Task.CompletedTask;
                }

                public override void Flush() { }
                public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
                public override int Read(byte[] buffer, int start, int count) => throw new NotSupportedException();
                public override long Seek(long position, SeekOrigin origin) => throw new NotSupportedException();
                public override void SetLength(long length) => throw new NotSupportedException();
            }
        }
    }
}

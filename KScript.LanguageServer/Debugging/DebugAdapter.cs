using System.Text;
using System.Text.Json.Nodes;
using KScript.LanguageServer;
using KScript.Projects;
using KScript.Runtime;
using KScript.Runtime.Debugging;

namespace KScript.Debugging
{
    /// <summary>
    /// kscript debug: a Debug Adapter Protocol server on stdio, which VS Code (and any editor that speaks DAP) starts
    /// to debug a script. It runs the script in this process with a <see cref="DebugSession"/>, so the editor can set
    /// breakpoints, step in, over and out, and look at the variables of every call on the stack.
    /// </summary>
    public sealed class DebugAdapter
    {
        /// <summary>The one thread a script is debugged on (spawned functions run without stopping).</summary>
        public const int ThreadId = 1;

        private readonly JsonRpcConnection connection;
        private readonly DebugSession session = new DebugSession();
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private int seq;
        private JsonObject launch;
        private bool configured;
        private Thread runner;
        private OutputEvents stdout;
        private OutputEvents stderr;

        public DebugAdapter(Stream input, Stream output)
        {
            connection = new JsonRpcConnection(input, output);
            session.Stopped += (reason, text) =>
            {
                stdout?.Flush();
                stderr?.Flush();
                Event("stopped", new JsonObject
                {
                    ["reason"] = reason switch
                    {
                        StopReason.Entry => "entry",
                        StopReason.Breakpoint => "breakpoint",
                        StopReason.Exception => "exception",
                        StopReason.Pause => "pause",
                        _ => "step",
                    },
                    ["description"] = reason == StopReason.Exception ? "Paused on an error" : null,
                    ["text"] = text,
                    ["threadId"] = ThreadId,
                    ["allThreadsStopped"] = true,
                });
            };
            session.Logged += message => Output("console", message + "\n");
        }

        /// <summary>Serves the editor on stdin and stdout until it disconnects. stdout carries the protocol, so nothing else may write to it.</summary>
        public static Task<int> RunStdioAsync(Stream input = null, Stream output = null) =>
            new DebugAdapter(input ?? Console.OpenStandardInput(), output ?? Console.OpenStandardOutput()).RunAsync();

        public async Task<int> RunAsync()
        {
            while (true)
            {
                JsonObject message;
                try
                {
                    message = await connection.ReadAsync().ConfigureAwait(false);
                }
                catch (System.Text.Json.JsonException)
                {
                    continue;
                }
                if (message == null)
                {
                    End();
                    return 0;
                }
                if ((string)message["type"] != "request") continue;
                if (Handle(message)) return 0;
            }
        }

        /// <summary>Answers one request. True when the editor has disconnected.</summary>
        private bool Handle(JsonObject request)
        {
            string command = (string)request["command"];
            JsonObject args = request["arguments"] as JsonObject ?? new JsonObject();
            try
            {
                switch (command)
                {
                    case "initialize":
                        Respond(request, Capabilities());
                        Event("initialized", null);
                        return false;
                    case "launch":
                        launch = args;
                        if ((bool?)args["stopOnEntry"] == true) session.StopOnEntry();
                        Respond(request, null);
                        StartWhenReady();
                        return false;
                    case "setBreakpoints":
                        Respond(request, SetBreakpoints(args));
                        return false;
                    case "setExceptionBreakpoints":
                        session.StopOnErrors = (args["filters"] as JsonArray)?.Any(f => (string)f == "errors") == true;
                        Respond(request, null);
                        return false;
                    case "configurationDone":
                        configured = true;
                        Respond(request, null);
                        StartWhenReady();
                        return false;
                    case "threads":
                        Respond(request, new JsonObject { ["threads"] = new JsonArray(new JsonObject { ["id"] = ThreadId, ["name"] = "main" }) });
                        return false;
                    case "stackTrace":
                        Respond(request, StackTrace());
                        return false;
                    case "scopes":
                        Respond(request, Scopes(args));
                        return false;
                    case "variables":
                        Respond(request, new JsonObject { ["variables"] = Rows(session.Variables.Get((int?)args["variablesReference"] ?? 0)) });
                        return false;
                    case "exceptionInfo":
                        Respond(request, ExceptionInfo());
                        return false;
                    case "evaluate":
                        Respond(request, Evaluate(args));
                        return false;
                    case "continue":
                        Respond(request, new JsonObject { ["allThreadsContinued"] = true });
                        session.Resume(ResumeMode.Continue);
                        return false;
                    case "next":
                        Respond(request, null);
                        session.Resume(ResumeMode.StepOver);
                        return false;
                    case "stepIn":
                        Respond(request, null);
                        session.Resume(ResumeMode.StepIn);
                        return false;
                    case "stepOut":
                        Respond(request, null);
                        session.Resume(ResumeMode.StepOut);
                        return false;
                    case "pause":
                        Respond(request, null);
                        session.Pause();
                        return false;
                    case "terminate":
                        Respond(request, null);
                        End();
                        return false;
                    case "disconnect":
                        End();
                        runner?.Join(TimeSpan.FromSeconds(5));
                        Respond(request, null);
                        return true;
                    default:
                        Fail(request, $"kscript debug can't do '{command}'.");
                        return false;
                }
            }
            catch (KScriptException ex)
            {
                Fail(request, ex.Message);
                return false;
            }
        }

        private static JsonObject Capabilities() => new JsonObject
        {
            ["supportsConfigurationDoneRequest"] = true,
            ["supportsConditionalBreakpoints"] = true,
            ["supportsHitConditionalBreakpoints"] = true,
            ["supportsLogPoints"] = true,
            ["supportsEvaluateForHovers"] = true,
            ["supportsTerminateRequest"] = true,
            ["supportsExceptionInfoRequest"] = true,
            ["exceptionBreakpointFilters"] = new JsonArray(new JsonObject
            {
                ["filter"] = "errors",
                ["label"] = "Errors",
                ["description"] = "Pause where an error is thrown, before anything catches it.",
                ["default"] = true,
            }),
        };

        private JsonObject SetBreakpoints(JsonObject args)
        {
            string path = (string)args["source"]?["path"];
            var wanted = (args["breakpoints"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Select(b => new LineBreakpoint((int?)b["line"] ?? 0, (string)b["condition"], (string)b["logMessage"], (string)b["hitCondition"]))
                .ToList();
            IReadOnlyList<LineBreakpoint> placed = path == null ? wanted : session.SetBreakpoints(path, wanted);
            return new JsonObject
            {
                ["breakpoints"] = new JsonArray(placed.Select(b => (JsonNode)new JsonObject
                {
                    ["verified"] = b.Line > 0,
                    ["line"] = b.Line > 0 ? b.Line : null,
                    ["message"] = b.Line > 0 ? null : "No statement starts on or after this line.",
                }).ToArray()),
            };
        }

        private JsonObject StackTrace()
        {
            IReadOnlyList<DebugFrame> frames = session.Frames;
            return new JsonObject
            {
                ["stackFrames"] = new JsonArray(frames.Select((f, i) => (JsonNode)new JsonObject
                {
                    ["id"] = i + 1,
                    ["name"] = f.Depth == 0 ? f.Name : f.Name + "()",
                    ["source"] = f.Module.Path == null ? null : new JsonObject { ["name"] = Path.GetFileName(f.Module.Path), ["path"] = f.Module.Path },
                    ["line"] = f.Line,
                    ["column"] = f.Column,
                }).ToArray()),
                ["totalFrames"] = frames.Count,
            };
        }

        private DebugFrame Frame(JsonObject args)
        {
            IReadOnlyList<DebugFrame> frames = session.Frames;
            int id = (int?)args["frameId"] ?? 1;
            return id >= 1 && id <= frames.Count ? frames[id - 1] : null;
        }

        private JsonObject Scopes(JsonObject args)
        {
            DebugFrame frame = Frame(args);
            var scopes = frame == null ? Array.Empty<(string, int)>() : session.Variables.ScopesOf(frame);
            return new JsonObject
            {
                ["scopes"] = new JsonArray(scopes.Select(s => (JsonNode)new JsonObject
                {
                    ["name"] = s.Item1,
                    ["presentationHint"] = s.Item1 == "Locals" ? "locals" : null,
                    ["variablesReference"] = s.Item2,
                    ["expensive"] = false,
                }).ToArray()),
            };
        }

        /// <summary>The error the script paused on, for the box VS Code shows under its line.</summary>
        private JsonObject ExceptionInfo()
        {
            KScriptException error = session.PausedOn ?? throw new KScriptException("The script isn't paused on an error.", ErrorTypes.Name);
            return new JsonObject
            {
                ["exceptionId"] = error.Type,
                ["description"] = error.Message,
                ["breakMode"] = "always",
            };
        }

        private JsonObject Evaluate(JsonObject args)
        {
            DebugFrame frame = Frame(args);
            string expression = (string)args["expression"] ?? string.Empty;
            if (frame == null || session.Interpreter == null)
                throw new KScriptException("The script isn't paused, so there's nothing to look at yet.", ErrorTypes.Name);
            object value;
            try
            {
                value = DebugVariables.Evaluate(session.Interpreter, frame, expression);
            }
            catch (ControlSignal)
            {
                throw new KScriptException("That can't run here: return, break and continue only work in the script.", ErrorTypes.Syntax);
            }
            DebugVariable row = session.Variables.Row(expression, value);
            return new JsonObject { ["result"] = row.Value, ["type"] = row.Type, ["variablesReference"] = row.Reference };
        }

        private static JsonArray Rows(IReadOnlyList<DebugVariable> rows) => new JsonArray(rows.Select(r => (JsonNode)new JsonObject
        {
            ["name"] = r.Name,
            ["value"] = r.Value,
            ["type"] = r.Type,
            ["variablesReference"] = r.Reference,
        }).ToArray());

        /// <summary>Starts the script once the editor has sent both launch and configurationDone (its breakpoints come in between).</summary>
        private void StartWhenReady()
        {
            if (launch == null || !configured || runner != null) return;
            stdout = new OutputEvents(this, "stdout");
            stderr = new OutputEvents(this, "stderr");
            runner = new Thread(Run) { IsBackground = true, Name = "kscript debug" };
            runner.Start();
        }

        private void Run()
        {
            int exitCode;
            try
            {
                exitCode = RunScript();
            }
            catch (Exception ex) when (stop.IsCancellationRequested && (ex is OperationCanceledException || ex is KScriptException { Type: "Cancelled" }))
            {
                exitCode = 130;
            }
            catch (Exception ex) when (ex is not ControlSignal)
            {
                stdout.Flush();
                stderr.Write(ErrorReport.Format(ex) + "\n");
                exitCode = ErrorReport.ToKScript(ex).Type == ErrorReport.InternalType ? 70 : 3;
            }
            stdout.Flush();
            stderr.Flush();
            Event("exited", new JsonObject { ["exitCode"] = exitCode });
            Event("terminated", null);
        }

        /// <summary>Runs launch.json's program as kscript run would: with its project's packages and config, args and folder.</summary>
        private int RunScript()
        {
            string program = (string)launch["program"];
            if (string.IsNullOrWhiteSpace(program))
                throw new KScriptException("launch.json needs a \"program\": the script to debug, such as \"${file}\".", ErrorTypes.Argument);
            if ((string)launch["cwd"] is { Length: > 0 } cwd) Directory.SetCurrentDirectory(cwd);
            if (launch["env"] is JsonObject env)
            {
                foreach (var entry in env) Environment.SetEnvironmentVariable(entry.Key, entry.Value?.ToString());
            }
            string path = Path.GetFullPath(program);
            if (!File.Exists(path)) throw new KScriptException($"There is no script at {program}.", ErrorTypes.FileNotFound);
            if (KScript.Projects.TestSettings.IsTestFileName(path))
                throw new KScriptException($"{Path.GetFileName(path)} is a test file. kscript debug runs scripts; tests can't be debugged yet.", ErrorTypes.Argument);

            var options = new InterpreterOptions { Debugger = session, Cancellation = stop.Token };
            ProjectConfig project = ProjectConfig.FindAndLoad(Path.GetDirectoryName(path));
            if (project != null)
            {
                foreach (string warning in project.Warnings) stderr.Write($"{project.FilePath}: {warning}\n");
                options.DefaultPackages.AddRange(project.Packages);
            }
            var host = new KScriptHost(stdout, stderr, TextReader.Null)
            {
                Arguments = (launch["args"] as JsonArray)?.Select(a => a?.ToString() ?? string.Empty).ToArray() ?? Array.Empty<string>(),
                Config = project?.ConfigOptions((string)launch["environment"]),
            };
            return new Interpreter(host, options: options).RunFile(path);
        }

        /// <summary>Stops the script: a paused one is let go, and a running one ends at its next statement.</summary>
        private void End()
        {
            stop.Cancel();
            session.End();
        }

        /// <summary>Sends a message without its empty (null) properties, which the protocol leaves out rather than sending as null.</summary>
        private void Send(JsonObject message) => connection.Write(WithoutNulls(message));

        private static JsonNode WithoutNulls(JsonNode node)
        {
            if (node is JsonObject o)
            {
                foreach (string key in o.Where(p => p.Value == null).Select(p => p.Key).ToList()) o.Remove(key);
                foreach (var p in o) WithoutNulls(p.Value);
            }
            else if (node is JsonArray a)
            {
                foreach (JsonNode item in a) WithoutNulls(item);
            }
            return node;
        }

        private void Respond(JsonObject request, JsonObject body) => Send(new JsonObject
        {
            ["seq"] = Interlocked.Increment(ref seq),
            ["type"] = "response",
            ["request_seq"] = request["seq"]?.DeepClone(),
            ["success"] = true,
            ["command"] = (string)request["command"],
            ["body"] = body,
        });

        private void Fail(JsonObject request, string message) => Send(new JsonObject
        {
            ["seq"] = Interlocked.Increment(ref seq),
            ["type"] = "response",
            ["request_seq"] = request["seq"]?.DeepClone(),
            ["success"] = false,
            ["command"] = (string)request["command"],
            ["message"] = message,
            ["body"] = new JsonObject { ["error"] = new JsonObject { ["id"] = 1, ["format"] = message, ["showUser"] = true } },
        });

        private void Event(string name, JsonObject body) => Send(new JsonObject
        {
            ["seq"] = Interlocked.Increment(ref seq),
            ["type"] = "event",
            ["event"] = name,
            ["body"] = body,
        });

        private void Output(string category, string text) =>
            Event("output", new JsonObject { ["category"] = category, ["output"] = text });

        /// <summary>The script's output, sent to the Debug Console a line at a time.</summary>
        private sealed class OutputEvents : TextWriter
        {
            private readonly DebugAdapter adapter;
            private readonly string category;
            private readonly StringBuilder pending = new StringBuilder();

            public OutputEvents(DebugAdapter adapter, string category)
            {
                this.adapter = adapter;
                this.category = category;
                // The Debug Console takes \n on every system, as VS Code's own debuggers send it.
                NewLine = "\n";
            }

            public override Encoding Encoding => Encoding.UTF8;

            public override void Write(char value)
            {
                lock (pending)
                {
                    pending.Append(value);
                    if (value == '\n') Flush();
                }
            }

            public override void Write(string value)
            {
                if (value == null) return;
                lock (pending)
                {
                    pending.Append(value);
                    if (value.Contains('\n')) Flush();
                }
            }

            public override void Flush()
            {
                string text;
                lock (pending)
                {
                    if (pending.Length == 0) return;
                    text = pending.Replace("\r\n", "\n").ToString();
                    pending.Clear();
                }
                adapter.Output(category, text);
            }
        }
    }
}

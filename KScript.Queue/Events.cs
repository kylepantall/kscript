using System.Runtime.CompilerServices;
using KScript.Syntax.Markup;
using KScript.Projects;
using KScript.Runtime;

namespace KScript.Queueing
{
    /// <summary>
    /// The app's events: <c>event OrderPlaced { order_id: int }</c> declares one, <c>listener for OrderPlaced { fn
    /// send_receipt(event: OrderPlaced) { } }</c> listens for it, a job with <c>listens_to: OrderPlaced</c> listens on
    /// a queue, and <c>@dispatch_event(OrderPlaced(order_id: 7))</c> tells every listener.
    /// </summary>
    internal static class Events
    {
        /// <summary>The folder whose scripts declare a project's listeners, run the first time an event is dispatched.</summary>
        public const string Folder = "listeners";

        /// <summary>Who listens for one event: functions that run at once, and jobs that are queued.</summary>
        private sealed class Listeners
        {
            public readonly List<(MarkupElement Element, string Name, UserFunction Fn)> Functions = new List<(MarkupElement, string, UserFunction)>();
            public readonly List<JobType> Jobs = new List<JobType>();
        }

        private sealed class Registry
        {
            public readonly Dictionary<string, Listeners> ByEvent = new Dictionary<string, Listeners>(StringComparer.Ordinal);
            public readonly HashSet<string> Loaded = new HashSet<string>(StringComparer.Ordinal);
        }

        private static readonly ConditionalWeakTable<Interpreter, Registry> Registries = new ConditionalWeakTable<Interpreter, Registry>();

        /// <summary>The record types <c>event</c> declared, so @dispatch_event() can tell an event from any other record.</summary>
        private static readonly ConditionalWeakTable<RecordType, object> EventTypes = new ConditionalWeakTable<RecordType, object>();

        public static bool IsEvent(RecordType type) => type != null && EventTypes.TryGetValue(type, out _);

        /// <summary><c>event OrderPlaced { order_id: int }</c>: a record type whose records are dispatched to its listeners.</summary>
        public static RecordType Declare(ElementRun run)
        {
            string name = run.VariableName("name");
            if (!char.IsUpper(name[0])) throw run.Error($"Event names start with a capital letter, like types: {char.ToUpperInvariant(name[0]) + name.Substring(1)}.", "name", ErrorTypes.Syntax);
            var type = new RecordType(name, run.Raw("description"), ExtraKeys.Error, run.Scope, run.Module);
            Shapes.AddFields(run, type, rulesAndMethods: true);
            EventTypes.AddOrUpdate(type, true);
            return type;
        }

        /// <summary><c>listener for OrderPlaced { fn ... }</c>: each function inside takes the event and runs when it is dispatched.</summary>
        public static void DeclareListener(ElementRun run)
        {
            bool code = run.Module.IsCode;
            string name = run.Raw("for")?.Trim();
            RecordType type = EventNamed(run, name);
            Listeners listeners = For(run.Interpreter, type.Name);
            // Running the same file again (a project's listeners, then a script importing one) replaces what it declared.
            listeners.Functions.RemoveAll(f => f.Element.Parent == run.Element);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (MarkupNode node in run.Element.Children)
            {
                if (node is not MarkupElement e) continue;
                if (e.Name != "fn")
                    throw Located(e, code ? $"listener for {name} {{ }} holds fn listeners only, not {e.Name}." : $"<listener> holds <fn> elements only, not <{e.Name}>.");
                string fnName = e.GetAttributeValue("name")?.Trim().TrimStart('@');
                if (string.IsNullOrEmpty(fnName)) throw Located(e, code ? $"Name what the listener does: fn send_receipt(event: {name}) {{ }}." : "<fn> needs a name, such as <fn name=\"send_receipt\">.");
                if (!names.Add(fnName)) throw Located(e, $"The {name} listener has '{fnName}' twice. Keep one.");
                UserFunction fn = run.Interpreter.DeclareFunction(e, run.Scope.Child(), run.Module);
                if (fn.Parameters.Count != 1) throw Located(e, TakesTheEvent(name, fnName));
                listeners.Functions.Add((e, fnName, fn));
            }
        }

        /// <summary>The message for a listener function that doesn't take just the event.</summary>
        public static string TakesTheEvent(string eventName, string fn) =>
            $"A listener takes the event and nothing else: fn {fn}(event: {eventName}).";

        /// <summary>A job declared with <c>listens_to: OrderPlaced</c>: its fields are filled from the event's, and it is queued.</summary>
        public static void AddJob(ElementRun run, JobType job, string eventName)
        {
            RecordType type = EventNamed(run, eventName, "listens_to");
            foreach (FieldDefinition field in job.Fields.Fields)
            {
                if (type.Field(field.Name) == null && !field.Optional && !field.Computed)
                    throw run.Error(JobFieldMissing(job.Name, type.Name, field.Name), "listens_to", ErrorTypes.Syntax);
            }
            Listeners listeners = For(run.Interpreter, type.Name);
            listeners.Jobs.RemoveAll(j => j.Name == job.Name && j.File == job.File);
            listeners.Jobs.Add(job);
        }

        public static string JobFieldMissing(string job, string eventName, string field) =>
            $"{job} listens to {eventName}, so its fields come from the event's, and {eventName} has no '{field}'. Give it a default or add the field to {eventName}.";

        private static RecordType EventNamed(ElementRun run, string name, string attribute = "for")
        {
            if (string.IsNullOrEmpty(name) || !run.Scope.TryGet(name, out object value) || value is not RecordType type)
                throw run.Error($"There's no event called {name}. Declare it with event {name} {{ }} (in events/), and import it here.", attribute, ErrorTypes.Name);
            if (!IsEvent(type))
                throw run.Error($"{name} isn't an event. Declare it with event {name} {{ }} instead of type.", attribute, ErrorTypes.Type);
            return type;
        }

        private static Listeners For(Interpreter interpreter, string eventName)
        {
            Registry registry = Registries.GetOrCreateValue(interpreter);
            if (!registry.ByEvent.TryGetValue(eventName, out Listeners listeners)) registry.ByEvent[eventName] = listeners = new Listeners();
            return listeners;
        }

        private static KScriptException Located(MarkupElement e, string message) =>
            new KScriptException(message, ErrorTypes.Syntax) { Offset = e.NameSpan.Start };

        /// <summary>
        /// <c>@dispatch_event(OrderPlaced(order_id: 7))</c>: runs each listener function with the event, in the order
        /// they were declared, then queues each job that listens to it. Returns how many listeners it reached.
        /// </summary>
        public static object Dispatch(CallContext call)
        {
            object value = Values.Unwrap(call.Arg(0, "event"));
            if (value is not Record record || !IsEvent(record.Type))
                throw call.Error($"@dispatch_event() takes an event, such as @dispatch_event(OrderPlaced(order_id: 7)), not {Values.Describe(value)}. Declare one with event OrderPlaced {{ order_id: int }}.", ErrorTypes.Type);
            LoadProject(call);
            Registry registry = Registries.GetOrCreateValue(call.Interpreter);
            if (!registry.ByEvent.TryGetValue(record.Type.Name, out Listeners listeners)) return 0d;
            int reached = 0;
            foreach (var listener in listeners.Functions.ToList())
            {
                call.Interpreter.Call(listener.Fn, new List<object> { record }, null, call.Scope, call.Module);
                reached++;
            }
            foreach (JobType job in listeners.Jobs.ToList())
            {
                var data = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (FieldDefinition field in job.Fields.Fields)
                {
                    if (record.TryGetValue(field.Name, out object v)) data[field.Name] = v;
                }
                Dispatcher.Dispatch(call, new[] { job.Make(call.Interpreter, data) }, new DispatchOptions());
                reached++;
            }
            return (double)reached;
        }

        /// <summary>Runs the scripts in the project's listeners folder, once for each interpreter.</summary>
        private static void LoadProject(CallContext call)
        {
            string dir = call.Module?.Directory;
            if (string.IsNullOrEmpty(dir)) return;
            string folder;
            try
            {
                string file = ProjectConfig.Find(dir);
                if (file == null) return;
                ProjectConfig project = ProjectConfig.Load(file);
                folder = Path.GetFullPath(Path.Combine(project.Directory, project.PathFor(Folder)));
            }
            catch (ProjectConfigException)
            {
                return; // the project's own commands report a broken kscript.json
            }
            Registry registry = Registries.GetOrCreateValue(call.Interpreter);
            if (!registry.Loaded.Add(folder) || !Directory.Exists(folder)) return;
            foreach (string path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(ScriptFiles.IsScript).OrderBy(p => p, StringComparer.Ordinal))
            {
                call.Interpreter.RunModule(call.Interpreter.Load(path));
            }
        }
    }
}

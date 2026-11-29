using KScript.Runtime;
using KScript.Syntax.Markup;

namespace KScript.Data
{
    /// <summary>
    /// A model's lifecycle hooks: <c>fn saving()</c>, <c>fn created()</c> and the rest, inside <c>model { }</c>. Saving,
    /// updating and deleting a record run them, with the record's fields and <c>$this</c> as variables. A hook that
    /// throws stops the write. The runtime and the editor both read the names and words here.
    /// </summary>
    public static class ModelHooks
    {
        public const string Creating = "creating", Created = "created", Saving = "saving", Saved = "saved", Deleting = "deleting", Deleted = "deleted";

        /// <summary>Every hook, in the order a model's block usually lists them, with what each is for.</summary>
        public static readonly IReadOnlyList<(string Name, string Description)> All = new[]
        {
            (Saving, "Runs before a record is inserted or updated. Change its fields here (a slug, an audit field); an error stops the save."),
            (Saved, "Runs after a record is inserted or updated, in the same transaction: an error undoes the save."),
            (Creating, "Runs before a new record is inserted, after saving. An error stops the insert."),
            (Created, "Runs after a new record is inserted, before saved. An error undoes the insert."),
            (Deleting, "Runs before a record is deleted (or marked deleted). An error keeps the record."),
            (Deleted, "Runs after a record is deleted, in the same transaction: an error undoes the delete."),
        };

        /// <summary>True when <paramref name="name"/> is a hook's name.</summary>
        public static bool IsHook(string name) => All.Any(h => h.Name == name);

        /// <summary>The words for a hook declared with parameters, which it is never given.</summary>
        public static string TakesNothing(string name) => $"fn {name}() is a model hook, and hooks take no parameters: the record's fields and $this are its variables.";

        /// <summary>True when the model has a hook that runs after its write, so the write needs a transaction to be undone.</summary>
        internal static bool HasAfterHooks(RecordType type) =>
            type.OwnMethods.ContainsKey(Created) || type.OwnMethods.ContainsKey(Saved) || type.OwnMethods.ContainsKey(Deleted);

        /// <summary>Runs one hook on a record, if its model has it.</summary>
        internal static void Run(CallContext call, Record record, string hook)
        {
            if (!record.Type.OwnMethods.TryGetValue(hook, out MarkupElement method)) return;
            RecordType owner = record.Type.MethodOwner(hook, method);
            Scope scope = CatchClauses.BindReceiver(owner.Closure, record, recordFields: true);
            UserFunction fn = call.Interpreter.DeclareFunction(method, scope, owner.Module, record.Type.Catches, record);
            if (fn.Parameters.Count > 0) throw new KScriptException(TakesNothing(hook), ErrorTypes.Syntax);
            call.Interpreter.Call(fn, Array.Empty<object>(), null, call.Scope, call.Module);
        }
    }
}

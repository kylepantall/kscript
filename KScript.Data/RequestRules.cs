using KScript.Runtime;

namespace KScript.Data
{
    /// <summary>
    /// The field rules that ask the database: <c>unique: Post.slug</c> fails when a record already has the value, and
    /// <c>exists: User.id</c> when none has it (<c>exists: User</c> looks at the key). A request type with them answers
    /// a duplicate or a missing record with 422 naming the field, before the controller runs.
    /// </summary>
    internal static class RequestRules
    {
        public static string Check(Interpreter interpreter, Scope scope, Module module, string rule, string target, object value)
        {
            string[] parts = (target ?? string.Empty).Trim().Split('.');
            string modelName = parts[0];
            string field = parts.Length > 1 ? parts[1] : null;
            if (parts.Length > 2 || modelName.Length == 0)
                throw new KScriptException($"{rule}: names a model and its field, such as {rule}: Post.slug, not {target}.", ErrorTypes.Type);
            object declared = null;
            bool found = scope != null && scope.TryGet(modelName, out declared);
            ModelInfo model = found ? ModelInfo.Of(declared) : null;
            if (model == null)
                throw new KScriptException($"{rule}: names {modelName}, which isn't a model this file can see. Import the file that declares it.", ErrorTypes.Type);
            if (field == null)
            {
                if (rule == "unique") throw new KScriptException($"unique: needs the field to look in, such as unique: {model.Name}.email.", ErrorTypes.Type);
                field = model.Key;
            }
            if (model.Column(field) == null)
                throw new KScriptException($"{rule}: names {model.Name}.{field}, but {model.Name} has no field {field}.", ErrorTypes.Type);

            object plain = value switch
            {
                ISemanticText text => text.Text,
                _ => value,
            };
            var call = new CallContext(interpreter, rule, Array.Empty<object>(), scope: scope, module: module);
            var query = new Query(Database.For(call, model), model.Table, model);
            bool taken = query.And(query.Equalities(new[] { new KeyValuePair<string, object>(field, plain) }, rule)).Count(call) > 0;
            if (rule == "unique") return taken ? "is already taken" : null;
            return taken ? null : $"doesn't match any {model.Name}";
        }
    }
}

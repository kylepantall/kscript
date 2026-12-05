using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Runtime
{
    /// <summary>
    /// Variables. Each element body, loop iteration and function call gets a child scope, so a &lt;let&gt; lives until
    /// the end of its parent element and nothing leaks out of loops or functions.
    /// </summary>
    public sealed class Scope
    {
        private readonly ScopeVariables vars = new ScopeVariables();
        private HashSet<string> constants;
        // $count: int = 1 keeps its type: what a later $count = ... is converted to.
        private Dictionary<string, string> types;
        private PatternLiteralScope inheritedPatterns;
        private PatternLiteralScope visiblePatterns;

        // A component method and its live template can share a typed record field as a lexical variable.
        private sealed record FieldBinding(Record Record, string Name, Interpreter Interpreter)
        {
            internal object Value => Record.Get(Name);
            internal void Set(object value) => Record.Set(Interpreter, Name, value);
        }

        internal void BindField(Record record, string field, Interpreter interpreter) =>
            Declare(field, new FieldBinding(record, field, interpreter));

        public Scope(Scope parent = null) { Parent = parent; }

        public Scope Parent { get; }

        // A normalize rule can call methods of the value being normalized with @name.
        internal (RefinedType Type, object Input)? Normalizing { get; init; }

        public Scope Child() => new Scope(this);

        public Scope Root
        {
            get
            {
                Scope s = this;
                while (s.Parent != null) s = s.Parent;
                return s;
            }
        }

        public bool TryGet(string name, out object value) => TryGet(name, out value, includeMethods: false);

        internal bool TryGet(string name, out object value, bool includeMethods)
        {
            for (Scope s = this; s != null; s = s.Parent)
            {
                if (includeMethods && s.Normalizing is { } normalizer
                    && normalizer.Type.TryFindMethod(name, out RefinedType owner, out var method))
                {
                    value = owner.Module.Interpreter.BindRefinedMethod(normalizer.Input, owner, method, normalizer.Type);
                    return true;
                }
                // Reading takes no lock (see ScopeVariables).
                if (s.vars.TryGetValue(name, out value))
                {
                    if (value is FieldBinding field) value = field.Value;
                    return true;
                }
            }
            value = null;
            return false;
        }

        public bool Has(string name) => TryGet(name, out _);

        /// <summary>Where <see cref="SeeFunction"/> found a script function: how many scopes up, in which set, as it was then.</summary>
        internal sealed record FunctionSeen(int Depth, ScopeVariables Vars, long Version, UserFunction Function);

        /// <summary>
        /// The script function <c>TryGet(name, out value, includeMethods: true)</c> finds from here, when that is still
        /// the one <paramref name="seen"/> found: no scope on the way has the name or a normalizer, and the one it was
        /// found in hasn't set the name since. Null when that can't be told this way.
        /// </summary>
        internal UserFunction SeenFunction(string name, FunctionSeen seen)
        {
            Scope s = this;
            for (int i = 0; i < seen.Depth; i++)
            {
                if (s.Normalizing.HasValue || s.vars.ContainsKey(name)) return null;
                s = s.Parent;
                if (s == null) return null;
            }
            // A set belongs to one scope, whose normalizer never changes; it had none when it was seen.
            return ReferenceEquals(s.vars, seen.Vars) && s.vars.Version == seen.Version ? seen.Function : null;
        }

        /// <summary>
        /// Where <c>TryGet(name, out value, includeMethods: true)</c> finds the name, when it finds a script function
        /// with no normalizer on the way; else null.
        /// </summary>
        internal FunctionSeen SeeFunction(string name)
        {
            int depth = 0;
            for (Scope s = this; s != null; s = s.Parent, depth++)
            {
                if (s.Normalizing.HasValue) return null;
                // Read before the value, so a change made in between is one SeenFunction notices.
                long version = s.vars.Version;
                if (s.vars.TryGetValue(name, out object value)) return value is UserFunction fn ? new FunctionSeen(depth, s.vars, version, fn) : null;
            }
            return null;
        }

        /// <summary>True if the variable is declared in this scope itself (not a parent).</summary>
        public bool HasOwn(string name)
        {
            return vars.ContainsKey(name);
        }

        /// <summary>
        /// The variable, when this scope itself holds it as a plain value (not a record's field): what
        /// <see cref="TryGet(string, out object)"/> would give. <paramref name="hint"/> is where to look first (see
        /// <see cref="ScopeVariables.TryGetValueAt"/>).
        /// </summary>
        internal bool TryGetOwnPlain(string name, ref int hint, out object value) =>
            vars.TryGetValueAt(name, ref hint, out value) && value is not FieldBinding;

        /// <summary>True if this scope itself holds the variable as a plain value, not as a record's field.</summary>
        internal bool HasOwnPlain(string name) => vars.TryGetValue(name, out object value) && value is not FieldBinding;

        /// <summary>Declares (or redeclares) a variable in this scope.</summary>
        public void Declare(string name, object value, bool isConst = false) => Declare(name, value, isConst, type: null);

        /// <summary>Declares a variable with the type it keeps (<c>$count: int = 1</c>): later assignments are converted to it.</summary>
        public void Declare(string name, object value, bool isConst, string type)
        {
            lock (vars)
            {
                if (constants != null && constants.Contains(name))
                    throw new KScriptException($"${name} is const and can't be declared again.", ErrorTypes.Const);
                // The const first: IsConst reads the names without the lock.
                if (isConst) (constants ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
                SetValue(name, value);
                if (type != null) (types ??= new Dictionary<string, string>(StringComparer.Ordinal))[name] = type;
                else types?.Remove(name);
            }
        }

        /// <summary>
        /// Declares distinct names at once, as <see cref="Declare(string, object, bool)"/> would one by one, in a scope
        /// just made that no other code has seen yet (so no lock is taken). <paramref name="names"/> is kept and must
        /// not change; <paramref name="values"/> becomes the scope's.
        /// </summary>
        internal void DeclareFresh(string[] names, object[] values)
        {
            if (constants == null && types == null && visiblePatterns == null && vars.TryFill(names, values)) return;
            for (int i = 0; i < names.Length; i++) Declare(names[i], values[i]);
        }

        /// <summary>
        /// Swaps this scope's own variables for <paramref name="source"/>'s, consts included. A live component
        /// runs render() again after an action and its page keeps reading the first run's scope, so the new
        /// locals go there.
        /// </summary>
        internal void TakeVariables(Scope source)
        {
            if (ReferenceEquals(source, this)) return;
            lock (vars)
            lock (source.vars)
            {
                vars.Clear();
                // The consts before the names, which IsConst reads without the lock.
                constants = source.constants == null ? null : new HashSet<string>(source.constants, StringComparer.Ordinal);
                foreach (var entry in source.vars) vars[entry.Key] = entry.Value;
                types = source.types == null ? null : new Dictionary<string, string>(source.types, StringComparer.Ordinal);
                visiblePatterns = null;
            }
        }

        /// <summary>The type a variable was declared with (<c>$count: int = 1</c> gives int), or null when it has none.</summary>
        public string DeclaredType(string name)
        {
            for (Scope s = this; s != null; s = s.Parent)
            {
                lock (s.vars)
                {
                    if (s.vars.ContainsKey(name)) return s.types != null && s.types.TryGetValue(name, out string type) ? type : null;
                }
            }
            return null;
        }

        /// <summary>Updates an existing variable wherever it was declared.</summary>
        public void Assign(string name, object value)
        {
            for (Scope s = this; s != null; s = s.Parent)
            {
                lock (s.vars)
                {
                    if (!s.vars.TryGetValue(name, out object old)) continue;
                    if (s.constants != null && s.constants.Contains(name))
                        throw new KScriptException($"${name} is const, so it can't be changed.", ErrorTypes.Const);
                    if (old is FieldBinding field) field.Set(value);
                    else s.SetValue(name, value);
                    return;
                }
            }
            string close = Spelling.Closest(name, Names());
            throw new KScriptException(Wording.Of($"${name} is not defined, so it can't be set. Declare it first with <let name=\"{name}\" value=\"...\" />.")
                + (close != null ? $" Did you mean ${close}?" : string.Empty), ErrorTypes.Name);
        }

        /// <summary>
        /// Changes a variable that has no declared type, isn't const and isn't a record field, in one walk. False (and
        /// nothing changed) for any other: the caller takes the full path, which says what is wrong.
        /// </summary>
        internal bool TryAssignPlain(string name, object value)
        {
            for (Scope s = this; s != null; s = s.Parent)
            {
                if (!s.vars.ContainsKey(name)) continue;
                lock (s.vars)
                {
                    if (!s.vars.TryGetValue(name, out object old) || old is FieldBinding) return false;
                    if (s.constants != null && s.constants.Contains(name)) return false;
                    if (s.types != null && s.types.ContainsKey(name)) return false;
                    s.SetValue(name, value);
                    return true;
                }
            }
            return false;
        }

        public bool IsConst(string name)
        {
            for (Scope s = this; s != null; s = s.Parent)
            {
                // Reading the names takes no lock (see ScopeVariables); a scope with no consts needs none either, as
                // Declare records a const before its name can be seen.
                if (!s.vars.ContainsKey(name)) continue;
                if (Volatile.Read(ref s.constants) == null) return false;
                lock (s.vars)
                {
                    if (s.vars.ContainsKey(name)) return s.constants != null && s.constants.Contains(name);
                }
            }
            return false;
        }

        // Caller holds vars' lock. Changing an ordinary value leaves the set of visible types alone.
        private void SetValue(string name, object value)
        {
            if (visiblePatterns != null && (visiblePatterns.Contains(name) || value is RefinedType type && type.Name == name
                || vars.TryGetValue(name, out object old) && old is RefinedType previous && previous.Name == name))
                visiblePatterns = null;
            vars[name] = value;
        }

        internal PatternLiteralScope PatternTypes()
        {
            PatternLiteralScope parent = Parent?.PatternTypes() ?? PatternLiteralScope.Empty;
            lock (vars)
            {
                if (visiblePatterns == null || inheritedPatterns != parent)
                {
                    inheritedPatterns = parent;
                    visiblePatterns = parent.With(vars);
                }
                return visiblePatterns;
            }
        }

        /// <summary>The variables declared in this scope itself.</summary>
        public IReadOnlyList<KeyValuePair<string, object>> OwnVariables
        {
            get
            {
                // A name with a space (the loop item .name reads) can't be written, so it isn't listed.
                lock (vars) return vars.Where(entry => !entry.Key.Contains(' ')).Select(entry => entry.Value is FieldBinding binding
                    ? new KeyValuePair<string, object>(entry.Key, binding.Value) : entry).ToList();
            }
        }

        /// <summary>Every visible variable name, innermost first.</summary>
        public IEnumerable<string> Names()
        {
            var seen = new HashSet<string>();
            for (Scope s = this; s != null; s = s.Parent)
            {
                List<string> keys;
                lock (s.vars) keys = s.vars.Keys.ToList();
                foreach (string k in keys)
                {
                    if (!k.Contains(' ') && seen.Add(k)) yield return k;
                }
            }
        }
    }
}

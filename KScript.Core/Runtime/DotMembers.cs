using KScript.Syntax;

namespace KScript.Runtime
{
    /// <summary>
    /// <c>.name</c>: a member of whatever the place it is written expects. The one rule, which the checker follows too:
    /// <list type="number">
    /// <item>A slot that takes a function (<c>->map(.title)</c>, <c>->sort(by: .priority)</c>): a function that reads each item's member.</item>
    /// <item>A slot whose type has that member (<c>color: .red</c> for a <c>NoteColor</c>): the member, which for an enum is its word.</item>
    /// <item>Otherwise, inside a type's method: the record's own field or method (<c>.title</c> is <c>$this.title</c>, <c>.save()</c> is <c>$this->save()</c>).</item>
    /// <item>Neither: an error, as nothing says what <c>.red</c> belongs to.</item>
    /// </list>
    /// An enum's words are its values at run time, so outside a function slot <c>.red</c> on its own is the word
    /// <c>'red'</c> and the typed slot it lands in checks it. As a call's argument it stays a <see cref="DotMember"/>
    /// until the parameter it binds to says which it is.
    /// </summary>
    internal static class DotMembers
    {
        /// <summary><c>.name</c> outside a function slot: the record's member inside a type's method, else the word itself.</summary>
        internal static object Resolve(Interpreter interpreter, LambdaNode node, Scope scope, EvalContext ctx)
        {
            if (scope.TryGet("this", out object self) && self != null && (self is not Record record || HasMember(interpreter, record, node.DotName)))
                return OnRecord(interpreter, node, self, scope, ctx);
            if (node.IsBareDot) return node.DotName;
            throw new KScriptException($".{node.DotName} needs a type here: nothing around it says what {node.DotName} belongs to. Write it in full, such as NoteColor.{node.DotName}.", ErrorTypes.Name);
        }

        /// <summary>True when the record has a field or a method by this name.</summary>
        internal static bool HasMember(Interpreter interpreter, Record record, string name) =>
            record.ContainsKey(name) || record.Type.Field(name) != null || HasMethod(record.Type, name)
            || (record.Type.Tag as IRecordKind)?.HasMethod(record, name) == true
            || (record.Type.Tag as IRecordKind)?.TryGetMember(interpreter, record, name, out _) == true;

        private static bool HasMethod(RecordType type, string name) =>
            type.Signatures.ContainsKey(name) || type.OwnMethods.ContainsKey(name) || type.Bases.Any(b => HasMethod(b, name));

        /// <summary>The short function's chain run on the record (or the value an extension method was called on): <c>.title->upper()</c> is <c>$this.title->upper()</c>.</summary>
        private static object OnRecord(Interpreter interpreter, LambdaNode node, object self, Scope scope, EvalContext ctx)
        {
            Scope inner = scope.Child();
            inner.Declare(ExpressionParser.ItemParameter, self);
            return interpreter.Evaluate(ExpressionParser.DotMethodCalls(node.Body), inner, ctx);
        }

        /// <summary>A <see cref="DotMember"/> given to a typed slot: the function for <c>fn</c>, the enum's word when the type has it, else resolved.</summary>
        internal static object ForType(object value, TypeRef type, Scope scope, Module module)
        {
            if (value is not DotMember dot) return value;
            if (type == null || type.ListDepth == 0 && type.Name == "any") return dot.OnThis ? dot.Resolve() : dot;
            if (type.ListDepth == 0 && type.Name == "fn") return dot;
            if (dot.Node.IsBareDot && type.ListDepth == 0 && !type.IsBuiltIn && type.Inline == null
                && Shapes.TryResolve(type, scope, module) is EnumType e && e.ContainsKey(dot.Node.DotName))
                return dot.Node.DotName;
            return dot.Resolve();
        }

        /// <summary>
        /// A <see cref="DotMember"/> argument once its parameter is known: kept as the function for a function
        /// parameter, the word for an enum one that has it, otherwise resolved as <see cref="Resolve"/> does.
        /// </summary>
        internal static object ForParameter(object value, bool takesFunction, IReadOnlyCollection<string> words, bool mayTakeFunction = false)
        {
            if (value is not DotMember dot) return value;
            if (takesFunction) return dot;
            // An untyped parameter takes the record's own member inside its method, and a function elsewhere.
            if (mayTakeFunction) return dot.OnThis ? dot.Resolve() : dot;
            if (words is { Count: > 0 } && dot.Node.IsBareDot) return dot.Node.DotName;
            return dot.Resolve();
        }
    }

    /// <summary>
    /// <c>.name</c> passed to a call, until the parameter it lands on says what it is (see <see cref="DotMembers"/>).
    /// It works as the function <c>fn(item) => $item.name</c> wherever a function is wanted.
    /// </summary>
    internal sealed class DotMember : ICallable
    {
        private readonly Interpreter interpreter;
        private readonly Scope scope;
        private readonly EvalContext context;

        internal DotMember(Lambda function, Interpreter interpreter, Scope scope, EvalContext context)
        {
            Function = function;
            this.interpreter = interpreter;
            this.scope = scope;
            this.context = context;
        }

        internal Lambda Function { get; }
        internal LambdaNode Node => Function.Node;
        public string Name => Function.Name;

        public object Call(CallContext call) => Function.Call(call);

        /// <summary>True inside a method whose record has this member (or a value that isn't a record, in an extend).</summary>
        internal bool OnThis => scope.TryGet("this", out object self) && self != null
            && (self is not Record record || DotMembers.HasMember(interpreter, record, Node.DotName));

        /// <summary>The value where no function is wanted: the record's member, or the word.</summary>
        internal object Resolve() => DotMembers.Resolve(interpreter, Node, scope, context);

        public override string ToString() => Function.ToString();
    }
}

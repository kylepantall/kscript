namespace KScript.Runtime
{
    public sealed partial class Interpreter
    {
        /// <summary>The values a factory is making something of right now, innermost last, each with its type.</summary>
        private readonly List<(RefinedType Type, object Value)> factoryInputs = new List<(RefinedType, object)>();

        /// <summary>
        /// Runs <paramref name="type"/>'s factory on <paramref name="value"/>, which has passed the type's own rules:
        /// <c>factory: ...</c> sees it as <c>$value</c>, and <c>factory(label) =&gt; ...</c> as its parameter. While it
        /// runs, a type made from <paramref name="type"/> given the same value doesn't check the parent's rules again.
        /// </summary>
        internal object RunFactory(RefinedType type, object value)
        {
            // A factory that makes its own type of the same value would run itself again, forever.
            if (factoryInputs.Any(f => f.Type == type && Values.StrictEquals(f.Value, value)))
                throw new KScriptException(KScript.Metadata.TypeFactory.CallsItself(type.Name), ErrorTypes.Type);
            var scope = new Scope(type.Closure);
            scope.Declare("value", value);
            factoryInputs.Add((type, value));
            try
            {
                object made = EvaluateText(type.Factory, scope, type.Module);
                // factory(label) => ... is kept as a function of the value, as normalize: fn(x) => ... is.
                if (Values.Unwrap(made) is Lambda callback)
                {
                    if (callback.Parameters.Count != 1) throw new KScriptException(KScript.Metadata.TypeFactory.Arity, ErrorTypes.Syntax);
                    made = Call(callback, new[] { value }, scope: scope, module: type.Module);
                }
                return made;
            }
            finally
            {
                factoryInputs.RemoveAt(factoryInputs.Count - 1);
            }
        }

        /// <summary>True when <paramref name="parent"/>'s factory is running on <paramref name="value"/>, whose rules it has checked.</summary>
        internal bool FactoryChecked(RefinedType parent, object value)
        {
            if (parent == null || factoryInputs.Count == 0) return false;
            (RefinedType type, object input) = factoryInputs[^1];
            return type == parent && Values.StrictEquals(input, Values.Unwrap(value));
        }
    }
}

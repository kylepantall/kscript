using System.Runtime.CompilerServices;
using KScript.Metadata;
using KScript.Syntax.Text;

namespace KScript.Runtime
{
    /// <summary>
    /// The declared parameter types the binder converts arguments to, so a command's or method's handler receives the
    /// value it declared and never checks it again: a number (int, float, number), a bool, a date, a duration, and
    /// nonempty text (<c>string(min: 1)</c>). Each type has one message, whichever handler declared it, worded as the
    /// editor words it. A callable whose handler reads looser forms on purpose sets
    /// <see cref="CallableInfo.KeepsArgumentsAsGiven"/>.
    /// </summary>
    internal static class ArgumentTypes
    {
        private static readonly HashSet<string> Converted = new HashSet<string>(StringComparer.Ordinal)
        {
            "int", "float", "number", KType.Bool, KType.Date, "duration",
        };

        /// <summary>True when the binder converts an argument for <paramref name="parameter"/>.</summary>
        public static bool Converts(ParameterInfo parameter) =>
            !parameter.Variadic && parameter.Values.Count == 0 && (parameter.IsNonEmptyText || TypeOf(parameter) != null);

        private static string TypeOf(ParameterInfo parameter) => ConvertedTypes.GetValue(parameter, static p =>
        {
            string type = p.Type == null ? null : TypeText.WithoutOptional(p.Type);
            return new StrongBox<string>(type != null && Converted.Contains(type) ? type : null);
        }).Value;

        // A parameter's type is fixed, so what it converts to is worked out once.
        private static readonly ConditionalWeakTable<ParameterInfo, StrongBox<string>> ConvertedTypes = new();

        /// <summary>The argument as its parameter's declared type, or a <see cref="KScriptException"/> that says what it needs.</summary>
        public static object Convert(CallContext call, ParameterInfo parameter, object value)
        {
            if (parameter.IsNonEmptyText)
            {
                if (Values.Unwrap(value) is string text && !string.IsNullOrWhiteSpace(text)) return value;
                throw new KScriptException($"{call.Display} needs '{parameter.Name}' as nonempty text{(parameter.Example != null ? ", such as " + parameter.Example : string.Empty)}, but got {Values.Describe(value)}.", ErrorTypes.Argument);
            }
            if (value == null) return null;
            string type = TypeOf(parameter);
            // The value is already what the parameter declares (a number for a number): nothing to convert or describe.
            switch (type)
            {
                case "number" or "float" when value is double or System.Numerics.BigInteger:
                case "bool" when value is bool:
                case "string" when value is string:
                    return value;
            }
            return Values.ConvertTo(value, type, $"'{parameter.Name}' of {call.Display}");
        }
    }
}

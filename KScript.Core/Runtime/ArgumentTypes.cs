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

        private static string TypeOf(ParameterInfo parameter)
        {
            string type = parameter.Type == null ? null : TypeText.WithoutOptional(parameter.Type);
            return type != null && Converted.Contains(type) ? type : null;
        }

        /// <summary>The argument as its parameter's declared type, or a <see cref="KScriptException"/> that says what it needs.</summary>
        public static object Convert(CallContext call, ParameterInfo parameter, object value)
        {
            if (parameter.IsNonEmptyText)
            {
                if (Values.Unwrap(value) is string text && !string.IsNullOrWhiteSpace(text)) return value;
                throw new KScriptException($"{call.Display} needs '{parameter.Name}' as nonempty text{(parameter.Example != null ? ", such as " + parameter.Example : string.Empty)}, but got {Values.Describe(value)}.", ErrorTypes.Argument);
            }
            if (value == null) return null;
            return Values.ConvertTo(value, TypeOf(parameter), $"'{parameter.Name}' of {call.Display}");
        }
    }
}

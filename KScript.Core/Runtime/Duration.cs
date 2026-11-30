namespace KScript.Runtime
{
    /// <summary>
    /// Lengths of time in arguments. Every argument that takes one (timeout, ttl, every, delay, wait...) reads it
    /// here, so they all accept the same things: a duration (<c>30s</c>, <c>1h30m</c>, <c>500ms</c>), text that
    /// reads as one (<c>'10m'</c>), or a plain number, which is always seconds.
    /// </summary>
    public static class Duration
    {
        /// <summary>The name of the native type.</summary>
        public const string TypeName = "duration";

        /// <summary>The seconds in a duration, in text such as '30s', or in a plain number. Throws for anything else.</summary>
        public static double Seconds(object value, string what)
        {
            if (TrySeconds(value, out double seconds)) return seconds;
            if (Values.Unwrap(value) is NativeText { TypeName: TypeName } calendar && DurationType.Months(calendar) != 0)
                throw new KScriptException($"{what} needs a fixed length of time, but {calendar.Text} counts calendar months, which vary in length. Use days or weeks.", ErrorTypes.Argument);
            throw new KScriptException(
                $"{what} should be a length of time such as 30s, 5m or 1h30m (a plain number is seconds), not {(value is string s ? "'" + s + "'" : Values.Describe(value))}.", ErrorTypes.Argument);
        }

        /// <summary>True, with the seconds, when the value is a length of time.</summary>
        public static bool TrySeconds(object value, out double seconds)
        {
            seconds = 0;
            switch (Values.Unwrap(value))
            {
                case double d when !double.IsNaN(d) && !double.IsInfinity(d):
                    seconds = d;
                    return true;
                case NativeText { TypeName: TypeName } native:
                    seconds = (double)native.Part("seconds");
                    return DurationType.Months(native) == 0;
                case string or ISemanticText:
                    if (!SemanticTypes.TryConvert(TypeName, Values.ToStr(value), out object converted, out _) || converted is not NativeText parsed) return false;
                    seconds = (double)parsed.Part("seconds");
                    return DurationType.Months(parsed) == 0 && !double.IsNaN(seconds) && !double.IsInfinity(seconds);
                default:
                    return false;
            }
        }

        /// <summary>A duration value of this many seconds.</summary>
        public static object Of(double seconds) => DurationType.Of(seconds);
    }
}

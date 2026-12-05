namespace KScript.Runtime
{
    /// <summary>A base value with the instance methods of its declared refinement.</summary>
    public sealed class RefinedValue
    {
        internal RefinedValue(RefinedType type, object value, string raw = null)
        {
            Type = type;
            Value = Values.Unwrap(value);
            Raw = raw ?? TypeRules.TextOf(Value);
        }

        public RefinedType Type { get; }
        public object Value { get; }

        /// <summary>The text as it was given, before the type's normalize changed it: what <c>.group(1, raw)</c> reads.</summary>
        public string Raw { get; }

        public override string ToString() => Values.ToStr(Value);
    }
}

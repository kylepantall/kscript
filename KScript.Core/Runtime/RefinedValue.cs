namespace KScript.Runtime
{
    /// <summary>A base value with the instance methods of its declared refinement.</summary>
    public sealed class RefinedValue
    {
        internal RefinedValue(RefinedType type, object value, string raw = null, object computed = null, bool isComputed = false)
        {
            Type = type;
            Checked = Values.Unwrap(value);
            Value = isComputed ? Values.Unwrap(computed) : Checked;
            Raw = raw ?? TypeRules.TextOf(Checked);
        }

        public RefinedType Type { get; }

        /// <summary>What the value reads as wherever it is used: the result of its type's <c>value:</c> rule, else <see cref="Checked"/>.</summary>
        public object Value { get; }

        /// <summary>
        /// The value the type's rules checked: the text as given, after normalize:. A value's type is checked again on
        /// this when it is passed on, and <c>.group(1)</c> reads it.
        /// </summary>
        public object Checked { get; }

        /// <summary>The text as it was given, before the type's normalize changed it: what <c>.group(1, raw)</c> reads.</summary>
        public string Raw { get; }

        public override string ToString() => Values.ToStr(Value);
    }
}

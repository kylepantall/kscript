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

        private RefinedValue(RefinedValue value, object[] row, int index)
        {
            Type = value.Type;
            Value = value.Value;
            Checked = value.Checked;
            Raw = value.Raw;
            Row = row;
            Index = index;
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

        /// <summary>
        /// The typed list this value was read into, as it was then, when its type's methods read <c>.ahead</c> or
        /// <c>.behind</c> (see <see cref="Neighbours"/>); null otherwise, so other values carry nothing extra.
        /// </summary>
        internal object[] Row { get; }

        /// <summary>Where this value sits in <see cref="Row"/>.</summary>
        internal int Index { get; }

        /// <summary>The same value, knowing it sits at <paramref name="index"/> of <paramref name="row"/>.</summary>
        internal RefinedValue InRow(object[] row, int index) => new RefinedValue(this, row, index);

        public override string ToString() => Values.ToStr(Value);
    }
}

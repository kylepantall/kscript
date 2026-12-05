using System.Collections;

namespace KScript.Runtime
{
    /// <summary>
    /// The numbers a loop walks for <c>for i in 0..$n</c>: each worked out when the loop reaches it, so a loop
    /// over a long range doesn't first make a list of every number in it.
    /// </summary>
    internal sealed class NumberRange : IReadOnlyList<object>
    {
        /// <summary>The most numbers a loop can walk.</summary>
        public const double Limit = int.MaxValue;

        private readonly double start;
        private readonly double step;

        public double Start => start;
        public double Step => step;

        public NumberRange(double start, double step, int count)
        {
            this.start = start;
            this.step = step;
            Count = count;
        }

        public int Count { get; }

        // Each number is worked out from the start, so a step such as 0.1 doesn't drift past the end.
        public object this[int index] => Boxes.Of(start + index * step);

        /// <summary>
        /// How many numbers <c>start..end</c> (or <c>..=</c>) holds going by <paramref name="step"/>, as the range
        /// value does: 1..=10 also takes the end when a step lands on it, within rounding.
        /// </summary>
        public static double CountOf(double start, double end, double step, bool inclusive)
        {
            double span = (end - start) / step;
            return inclusive
                ? (span < -Math.Abs(span) * 1e-12 ? 0 : Math.Floor(span + Math.Max(Math.Abs(span), 1) * 1e-12) + 1)
                : Math.Ceiling(span - Math.Abs(span) * 1e-12);
        }

        /// <summary>
        /// How many numbers a loop over <c>start..end</c> walks, or -1 when the range is one the interpreter has
        /// something to say about (a step of 0, more numbers than a loop can walk).
        /// </summary>
        public static int LoopCount(double start, double end, double step, bool inclusive)
        {
            if (step == 0) return -1;
            double count = CountOf(start, end, step, inclusive);
            if (double.IsNaN(count) || count > Limit) return -1;
            return (int)Math.Max(0, count);
        }

        public IEnumerator<object> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

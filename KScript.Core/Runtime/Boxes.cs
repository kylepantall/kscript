namespace KScript.Runtime
{
    /// <summary>
    /// Boxed values that come up all the time (true, false, small whole numbers), made once, so arithmetic and
    /// comparisons don't allocate a new box for each answer.
    /// </summary>
    internal static class Boxes
    {
        public static readonly object True = true;
        public static readonly object False = false;

        internal const int Low = -256, High = 4096;
        internal static readonly object[] Numbers = MakeNumbers();

        private static object[] MakeNumbers()
        {
            var numbers = new object[High - Low];
            for (int i = 0; i < numbers.Length; i++) numbers[i] = (double)(i + Low);
            return numbers;
        }

        public static object Of(bool value) => value ? True : False;

        public static object Of(double value)
        {
            if (value >= Low && value < High)
            {
                int i = (int)value;
                // -0 keeps its own box, as it always did.
                if (i == value && !(value == 0 && double.IsNegative(value))) return Numbers[i - Low];
            }
            return value;
        }
    }
}

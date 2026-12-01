using System.Globalization;
using System.Numerics;

namespace KScript.Runtime
{
    /// <summary>
    /// Whole numbers past 2 to the power 53, where a double starts dropping digits. A number stays a double for as long
    /// as it is held exactly; when whole-number arithmetic (+, -, *, %, **, ->product(), ->sum()) or a literal goes
    /// past that, the result is a <see cref="BigInteger"/>, and it turns back into a double once it fits again. Every
    /// other part of KScript reads one as a number (a double, rounded), so only the exact paths need to know about it.
    /// </summary>
    public static class WholeNumbers
    {
        /// <summary>2 to the power 53: every whole number below it is a double exactly.</summary>
        public const double SafeLimit = 9007199254740992d;

        private static readonly BigInteger SafeBig = new BigInteger(SafeLimit);

        /// <summary>The most bits a whole number may have (about 30,000 digits), so 2 ** 10000000 stops with an error instead of hanging.</summary>
        public const int MaxBits = 100_000;

        /// <summary>The value as an exact whole number, when it is one: a whole double or a big integer.</summary>
        public static bool TryWhole(object value, out BigInteger whole)
        {
            switch (Values.Unwrap(value))
            {
                case BigInteger big: whole = big; return true;
                case double d when d == Math.Floor(d) && !double.IsInfinity(d):
                    whole = new BigInteger(d); return true;
                default: whole = default; return false;
            }
        }

        /// <summary>A whole number as a KScript value: a double when it is held exactly, else the big integer.</summary>
        public static object Settle(BigInteger value)
        {
            if (BigInteger.Abs(value) <= SafeBig) return (double)value;
            if (value.GetBitLength() > MaxBits)
                throw new KScriptException($"The whole number has grown past {MaxBits:N0} bits (about 30,000 digits), more than KScript keeps.", ErrorTypes.Limit);
            return value;
        }

        /// <summary>True when a double result may have lost digits, so the sum should be worked out exactly.</summary>
        private static bool Inexact(double result) => Math.Abs(result) >= SafeLimit;

        /// <summary>
        /// a op b worked out exactly, when both are whole numbers and either is already big or the double result
        /// is too big to be exact. False when the plain double arithmetic is right.
        /// </summary>
        public static bool TryExact(string op, object a, object b, out object result)
        {
            result = null;
            a = Values.Unwrap(a);
            b = Values.Unwrap(b);
            if (a is not (double or BigInteger) || b is not (double or BigInteger)) return false;
            bool big = a is BigInteger || b is BigInteger;
            if (!big)
            {
                double x = (double)a, y = (double)b;
                double plain = op switch { "+" => x + y, "-" => x - y, "*" => x * y, "**" => Math.Pow(x, y), _ => 0 };
                if (op is "%" or "%%" or "~/" or "/" || !Inexact(plain)) return false;
            }
            if (!TryWhole(a, out BigInteger p) || !TryWhole(b, out BigInteger q)) return false;
            switch (op)
            {
                case "+": result = Settle(p + q); return true;
                case "-": result = Settle(p - q); return true;
                case "*":
                    if (p.GetBitLength() + q.GetBitLength() > MaxBits + 1) Settle(BigInteger.One << (MaxBits + 1));
                    result = Settle(p * q); return true;
                case "%":
                    if (q.IsZero) return false;
                    result = Settle(BigInteger.Remainder(p, q)); return true;
                case "%%":
                {
                    // Mod takes the sign of the right side: -3 %% 12 is 9.
                    if (q.IsZero) return false;
                    BigInteger r = BigInteger.Remainder(p, q);
                    result = Settle(!r.IsZero && r.Sign != q.Sign ? r + q : r); return true;
                }
                case "~/":
                {
                    // Rounded down, not toward zero: -7 ~/ 2 is -4.
                    if (q.IsZero) return false;
                    BigInteger d = BigInteger.DivRem(p, q, out BigInteger r);
                    result = Settle(!r.IsZero && r.Sign != q.Sign ? d - 1 : d); return true;
                }
                case "/":
                    if (q.IsZero || !BigInteger.Remainder(p, q).IsZero) return false;
                    result = Settle(BigInteger.Divide(p, q)); return true;
                case "**":
                    if (q.Sign < 0 || q > int.MaxValue) return false;
                    if ((double)p.GetBitLength() * (double)q > MaxBits + 1) Settle(BigInteger.One << (MaxBits + 1));
                    result = Settle(BigInteger.Pow(p, (int)q)); return true;
            }
            return false;
        }

        /// <summary>a op b for whole numbers and doubles alike: exact when the numbers are whole, otherwise double arithmetic.</summary>
        public static object Apply(string op, object a, object b, string context)
        {
            if (TryExact(op, a, b, out object exact)) return exact;
            double x = Values.ToNumber(a, context), y = Values.ToNumber(b, context);
            return op switch
            {
                "+" => x + y,
                "-" => x - y,
                "*" => x * y,
                "**" => Math.Pow(x, y),
                "%" => x % y,
                "%%" => x % y is double r && r != 0 && (r < 0) != (y < 0) ? r + y : x % y,
                "~/" => Math.Floor(x / y),
                _ => x / y,
            };
        }

        /// <summary>Text of a whole number literal or a whole number in text, read exactly when it is past 2 to the power 53.</summary>
        public static bool TryParseBig(string text, out object value)
        {
            value = null;
            string digits = text.Replace("_", string.Empty);
            if (digits.Length < 16 || !BigInteger.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out BigInteger big)) return false;
            if (BigInteger.Abs(big) <= SafeBig) return false;
            value = Settle(big);
            return true;
        }

        public static string Format(BigInteger value) => value.ToString(CultureInfo.InvariantCulture);
    }
}

using KScript.Metadata;
using KScript.Runtime;

namespace KScript.Mathematics
{
    /// <summary>
    /// A random number generator that always gives the same numbers for the same seed, on every machine and in every
    /// version: sfc32 (Chris Doty-Humphrey's small fast counting generator), seeded with the first 16 bytes of the seed
    /// as four big-endian 32-bit words and run 15 times before its first number. Made by <c>@random_generator(seed)</c>,
    /// for things that must be rebuilt later from a seed, such as a puzzle input made for one person.
    /// </summary>
    public sealed class SeededRandom : IKObject
    {
        private uint a, b, c, d;

        public SeededRandom(byte[] seed)
        {
            a = Word(seed, 0);
            b = Word(seed, 4);
            c = Word(seed, 8);
            d = Word(seed, 12);
            for (int i = 0; i < 15; i++) Next();
        }

        private static uint Word(byte[] bytes, int at) => (uint)(bytes[at] << 24 | bytes[at + 1] << 16 | bytes[at + 2] << 8 | bytes[at + 3]);

        public string TypeName => KType.RandomGenerator;

        public string ToText() => "a seeded random generator";

        public override string ToString() => ToText();

        public bool TryGetMember(string name, out object value)
        {
            value = null;
            return false;
        }

        public bool TryCallMethod(CallContext call, string name, out object result)
        {
            result = null;
            return false;
        }

        /// <summary>The next number: a whole number from 0 to 4294967295.</summary>
        public uint Next()
        {
            uint t = a + b;
            a = b ^ (b >> 9);
            b = c + (c << 3);
            c = (c << 21) | (c >> 11);
            d++;
            uint r = t + d;
            c += r;
            return r;
        }

        /// <summary>A fraction from 0 up to (not including) 1, with 32 bits of randomness.</summary>
        public double Float() => Next() / 4294967296d;

        /// <summary>A whole number from low to high, both included.</summary>
        public double Int(double low, double high) => low + Math.Floor(Float() * (high - low + 1));

        internal object Invoke(CallContext call, string name)
        {
            switch (name)
            {
                case "next": return (double)Next();
                case "float": return Float();
                case "int":
                {
                    double low = Whole(call, 0, "low"), high = Whole(call, 1, "high");
                    if (high < low) throw call.Error($"->int() needs low ({Values.FormatNumber(low)}) to be at most high ({Values.FormatNumber(high)}).", ErrorTypes.Argument);
                    return Int(low, high);
                }
                case "pick":
                {
                    List<object> list = call.List(0);
                    if (list.Count == 0) throw call.Error("->pick() needs a list with at least one item.", ErrorTypes.Argument);
                    return list[(int)Int(0, list.Count - 1)];
                }
                case "shuffle":
                {
                    var copy = new List<object>(call.List(0));
                    for (int i = copy.Count - 1; i > 0; i--)
                    {
                        int j = (int)Int(0, i);
                        (copy[i], copy[j]) = (copy[j], copy[i]);
                    }
                    return copy;
                }
                default: throw call.Error($"A random generator has no method ->{name}().", ErrorTypes.Name);
            }
        }

        private static double Whole(CallContext call, int index, string name)
        {
            double value = call.Num(index);
            if (double.IsNaN(value) || value != Math.Floor(value) || Math.Abs(value) > WholeNumbers.SafeLimit)
                throw call.Error($"->int() needs {name} to be a whole number, but got {Values.FormatNumber(value)}.", ErrorTypes.Argument);
            return value;
        }

        /// <summary>The seed's bytes: hex text (such as a ->sha256() or ->hmac() result) of at least 16 bytes.</summary>
        public static byte[] SeedBytes(CallContext call, string seed)
        {
            seed = seed?.Trim();
            if (seed == null || seed.Length < 32 || seed.Length % 2 != 0 || !seed.All(Uri.IsHexDigit))
                throw call.Error("@random_generator() needs a seed of hex text at least 32 characters (16 bytes) long, such as $text->sha256() or $text->hmac($secret).", ErrorTypes.Argument);
            return Convert.FromHexString(seed);
        }

        internal static readonly (string Name, string Params, string Description, string Returns)[] Methods =
        {
            ("next", "", "The next number: a whole number from 0 to 4294967295.", KType.Number),
            ("float", "", "A fraction from 0 up to (not including) 1. $rng->float() < 0.3 is true three times in ten.", KType.Number),
            ("int", "low: number, high: number", "A whole number from low to high, both included.", KType.Number),
            ("pick", "list: list", "One item of the list.", KType.Any),
            ("shuffle", "list: list", "A copy of the list in a random order (Fisher-Yates, from the end).", KType.List),
        };
    }
}

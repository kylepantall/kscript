using System.Security.Cryptography;

using KScript.Metadata;
using KScript.Runtime;

using M = System.Math;

namespace KScript.Mathematics
{
    /// <summary>KScript.Math: roots, powers, trigonometry, logarithms, random numbers and statistics.</summary>
    public sealed class MathPackage : KScriptPackage
    {
        /// <summary>Where a host keeps the generator @random_seed made, so one run's seed never reaches another's.</summary>
        private const string SeededKey = "KScript.Math.Seeded";

        /// <summary>The largest whole number a number holds exactly (2 to the power 53).</summary>
        private const double LargestWhole = 9007199254740992d;

        public override string Name => "KScript.Math";

        public override string Description => "Roots, powers, trigonometry, logarithms, random numbers and statistics.";

        /// <summary>The run's seeded generator, or the shared one, which is safe to use from many requests at once.</summary>
        private static Random Rng(CallContext c) => c.Host.Items.GetValueOrDefault(SeededKey) as Random ?? Random.Shared;

        /// <summary>A whole number argument (a fraction is dropped), refused when it is too large to be held exactly.</summary>
        private static System.Numerics.BigInteger BigWhole(CallContext c, int index) =>
            WholeNumbers.TryWhole(c.Arg(index), out System.Numerics.BigInteger whole) ? whole
                : double.IsFinite(c.Num(index)) ? new System.Numerics.BigInteger(M.Truncate(c.Num(index)))
                : throw c.Error($"{c.Display} works with whole numbers, but got {Values.Describe(c.Arg(index))}.", ErrorTypes.Argument);

        private static long Whole(CallContext c, int index)
        {
            double value = c.Num(index);
            if (double.IsNaN(value) || M.Abs(value) > LargestWhole)
                throw c.Error($"{c.Display} works with whole numbers up to {Values.FormatNumber(LargestWhole)}, but got {Values.FormatNumber(value)}.", ErrorTypes.Argument);
            return (long)value;
        }

        protected override void Register(PackageBuilder p)
        {
            p.Variable("pi", KType.Number, "π, about 3.14159.", (i, m) => M.PI);
            p.Variable("e", KType.Number, "e, about 2.71828.", (i, m) => M.E);
            p.Variable("tau", KType.Number, "τ (2π), about 6.28318.", (i, m) => M.Tau);

            One(p, "sqrt", "The square root.", M.Sqrt, "<echo>{ @sqrt(2) }</echo>");
            One(p, "cbrt", "The cube root.", M.Cbrt);
            One(p, "abs", "The number without its sign.", M.Abs);
            One(p, "sign", "-1, 0 or 1.", x => double.IsNaN(x) ? double.NaN : M.Sign(x));
            One(p, "exp", "e to the power of the number.", M.Exp);
            One(p, "sin", "The sine of an angle in radians.", M.Sin);
            One(p, "cos", "The cosine of an angle in radians.", M.Cos);
            One(p, "tan", "The tangent of an angle in radians.", M.Tan);
            One(p, "asin", "The angle in radians whose sine is the number.", M.Asin);
            One(p, "acos", "The angle in radians whose cosine is the number.", M.Acos);
            One(p, "atan", "The angle in radians whose tangent is the number.", M.Atan);
            One(p, "radians", "Degrees to radians.", x => x * M.PI / 180);
            One(p, "degrees", "Radians to degrees.", x => x * 180 / M.PI);
            One(p, "floor", "Rounded down.", M.Floor);
            One(p, "ceil", "Rounded up.", M.Ceiling);
            One(p, "trunc", "With the fraction removed.", M.Truncate);

            p.Command("convert_length", "value, from, to", "A length in other units: @convert_length(12, in, cm) is 30.48. Units: mm, cm, m, km, in, ft, yd, mi, pt and px (at 96 per inch).", KType.Number, c =>
            {
                double from = LengthUnit(c.Str(1), c);
                double to = LengthUnit(c.Str(2), c);
                return M.Round(c.Num(0) * from / to, 10);
            }, "@convert_length(12, 'in', 'cm')");
            p.Command("atan2", "y, x", "The angle in radians of the point (x, y).", KType.Number, c => M.Atan2(c.Num(0), c.Num(1)));
            p.Command("hypot", "x, y", "The length of the hypotenuse: sqrt(x² + y²).", KType.Number, c => M.Sqrt(c.Num(0) * c.Num(0) + c.Num(1) * c.Num(1)));
            p.Command("logarithm", "number, base?", "The logarithm: natural (base e) unless a base is given.", KType.Number, c => c.Has(1) ? M.Log(c.Num(0), c.Num(1)) : M.Log(c.Num(0)));
            p.Command("log10", "number", "The base 10 logarithm.", KType.Number, c => M.Log10(c.Num(0)));
            p.Command("log2", "number", "The base 2 logarithm.", KType.Number, c => M.Log2(c.Num(0)));
            p.Command("round", "number, digits?", "Rounded to a number of decimal places (0 by default). Halves round away from zero.", KType.Number,
                c => M.Round(c.Num(0), M.Clamp(c.Int(1, 0), 0, 15), MidpointRounding.AwayFromZero));
            p.Command("clamp", "number, min, max", "The number kept between min and max.", KType.Number, c =>
            {
                double min = c.Num(1), max = c.Num(2);
                if (min > max) throw c.Error($"@clamp() needs min ({min}) to be at most max ({max}).", ErrorTypes.Argument);
                return M.Clamp(c.Num(0), min, max);
            });
            p.Command("gcd", "a, b", "The greatest common divisor of two whole numbers, exact at any size.", KType.Number, c =>
                WholeNumbers.Settle(System.Numerics.BigInteger.GreatestCommonDivisor(BigWhole(c, 0), BigWhole(c, 1))));
            p.Command("lcm", "a, b", "The least common multiple of two whole numbers, exact at any size: @lcm(4, 6) is 12.", KType.Number, c =>
            {
                System.Numerics.BigInteger a = BigWhole(c, 0), b = BigWhole(c, 1);
                if (a.IsZero || b.IsZero) return 0d;
                return WholeNumbers.Settle(System.Numerics.BigInteger.Abs(a / System.Numerics.BigInteger.GreatestCommonDivisor(a, b) * b));
            });
            p.Command("factorial", "n", "n! for a whole number from 0 to 5000, exact.", KType.Number, c =>
            {
                int n = c.Int(0);
                if (n < 0 || n > 5000) throw c.Error($"@factorial() needs a whole number from 0 to 5000, but got {n}.", ErrorTypes.Argument);
                System.Numerics.BigInteger result = System.Numerics.BigInteger.One;
                for (int i = 2; i <= n; i++) result *= i;
                return WholeNumbers.Settle(result);
            });

            p.Command("random", "low?, high?", "A random number: from 0 up to 1 with no arguments, or a whole number from low to high (both included).", KType.Number, c =>
            {
                if (!c.Has(0)) return Rng(c).NextDouble();
                long low = c.Has(1) ? Whole(c, 0) : 0, high = c.Has(1) ? Whole(c, 1) : Whole(c, 0);
                if (low > high) throw c.Error($"@random() needs low ({low}) to be at most high ({high}).", ErrorTypes.Argument);
                return (double)Rng(c).NextInt64(low, high + 1);
            }, "<let name=\"roll\" value=\"@random(1, 6)\" />");
            p.Command("random_bytes", "count: number, format?: 'hex'|base64url", "Generates 1 to 65536 bytes with the operating system's cryptographic random generator. Returns lowercase hex by default, or unpadded base64url.",
                KType.String, RandomBytes, "@random_bytes(16, format: hex)->count()");
            p.Command("random_seed", "seed", "Makes @random(), @pick() and @shuffle() repeat the same sequence, for tests.", KType.Null, c =>
            {
                c.Host.Items[SeededKey] = new Random(c.Int(0));
                return null;
            });
            foreach (var m in SeededRandom.Methods)
                p.Method(KType.RandomGenerator, m.Name, m.Params, m.Description, m.Returns, (t, c) => ((SeededRandom)t).Invoke(c, m.Name));
            p.Command("random_generator", "seed: string",
                "A random generator that gives the same numbers for the same seed, on every machine and in every version, to rebuild something later from its seed (a puzzle made for one person, a test's data). The seed is hex text of at least 16 bytes, such as $id->hmac($secret). ->next() gives a whole number from 0 to 4294967295, ->float() a fraction below 1, ->int(low, high), ->pick(list) and ->shuffle(list). It is sfc32, run 15 times first; it isn't for secrets.",
                KType.RandomGenerator, c => new SeededRandom(SeededRandom.SeedBytes(c, Values.ToStr(c.Arg(0, "seed")))),
                "<let name=\"rng\" value=\"@random_generator('player-7'->hmac('season-1'))\" />\n<echo>{ $rng->int(1, 6) }</echo>");
            p.Command("pick", "list", "A random item from a list.", KType.Any, c =>
            {
                List<object> list = c.List(0);
                if (list.Count == 0) throw c.Error("@pick() needs a list with at least one item.", ErrorTypes.Argument);
                return list[Rng(c).Next(list.Count)];
            });
            p.Command("shuffle", "list", "A copy of a list in random order.", KType.List, c =>
            {
                var copy = new List<object>(c.List(0));
                for (int i = copy.Count - 1; i > 0; i--)
                {
                    int j = Rng(c).Next(i + 1);
                    (copy[i], copy[j]) = (copy[j], copy[i]);
                }
                return copy;
            });

            p.Command("sum", "values...", "The total of the numbers (or of one list).", KType.Number, c => Numbers(c).Sum());
            p.Command("average", "values...", "The mean of the numbers (or of one list).", KType.Number, c => NonEmpty(c).Average());
            p.Command("median", "values...", "The middle number (or the mean of the two middle numbers).", KType.Number, c => Median(NonEmpty(c)));
            p.Command("stdev", "values...", "The population standard deviation.", KType.Number, c => StdDev(NonEmpty(c)));
            p.Command("variance", "values...", "The population variance: the mean of the squared distances from the mean.", KType.Number, c => Variance(NonEmpty(c)));
            p.Command("mode", "values...", "The number that occurs most often. When several tie, the smallest of them.", KType.Number, c =>
                NonEmpty(c).GroupBy(x => x).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key);
            p.Command("percentile", "values: list, p: number", "The value below which p percent of the numbers fall, from 0 to 100, between neighbours when it falls between two: @percentile($times, 95).", KType.Number, c =>
            {
                double percent = c.Num(1);
                if (percent < 0 || percent > 100) throw c.Error($"@percentile() needs p from 0 to 100, not {Values.FormatNumber(percent)}.", ErrorTypes.Argument);
                List<double> numbers = NonEmpty(c, c.List(0));
                numbers.Sort();
                double rank = percent / 100 * (numbers.Count - 1);
                int below = (int)M.Floor(rank);
                int above = M.Min(below + 1, numbers.Count - 1);
                return numbers[below] + (numbers[above] - numbers[below]) * (rank - below);
            });

            p.Method(KType.List, "median", "", "The middle number in the list.", KType.Number, (t, c) => Median(NonEmpty(c, (List<object>)t)));
            p.Method(KType.List, "stdev", "", "The population standard deviation of the list.", KType.Number, (t, c) => StdDev(NonEmpty(c, (List<object>)t)));
            p.Method(KType.Number, "sqrt", "", "The square root.", KType.Number, (t, c) => M.Sqrt(Values.ToNumber(t, "->sqrt()")));
            RegisterExamples(p);
        }

        /// <summary>Usage examples, shown in hover and run by kscript docs.</summary>
        private static void RegisterExamples(PackageBuilder p)
        {
            const string Seeded = "<let name=\"rng\" value=\"@random_generator('000102030405060708090a0b0c0d0e0f')\" />\n";
            p.Examples(
                ("random_generator->next", Seeded + "<echo>{ $rng->next() }</echo>"),
                ("random_generator->float", Seeded + "<echo>{ $rng->float() }</echo>"),
                ("random_generator->int", Seeded + "<echo>{ $rng->int(1, 6) }</echo>"),
                ("random_generator->pick", Seeded + "<echo>{ $rng->pick(['red', 'green', 'blue']) }</echo>"),
                ("random_generator->shuffle", Seeded + "<echo>{ $rng->shuffle([1, 2, 3, 4]) }</echo>"));
            p.Examples(
                ("@cbrt", "@cbrt(27)"),
                ("@abs", "@abs(-4.5)"),
                ("@sign", "[@sign(-3), @sign(0), @sign(8)]"),
                ("@exp", "@exp(1)->round(digits: 5)"),
                ("@sin", "@sin(@radians(30))->round(digits: 3)"),
                ("@cos", "@cos(0)"),
                ("@tan", "@tan(@radians(45))->round(digits: 3)"),
                ("@asin", "@degrees(@asin(1))"),
                ("@acos", "@degrees(@acos(0))"),
                ("@atan", "@degrees(@atan(1))"),
                ("@radians", "@radians(180)->round(digits: 4)"),
                ("@degrees", "@degrees($pi)"),
                ("@floor", "@floor(7.9)"),
                ("@ceil", "@ceil(7.1)"),
                ("@trunc", "@trunc(-7.9)"),
                ("@atan2", "@degrees(@atan2(1, 1))"),
                ("@hypot", "@hypot(3, 4)"),
                ("@logarithm", "@logarithm(8, base: 2)"),
                ("@log10", "@log10(1000)"),
                ("@log2", "@log2(1024)"),
                ("@round", "@round(2.675, digits: 2)"),
                ("@clamp", "@clamp(120, min: 0, max: 100)"),
                ("@gcd", "@gcd(12, 18)"),
                ("@lcm", "@lcm(4, 6)"),
                ("@factorial", "@factorial(5)"),
                ("@random_seed", "<do>@random_seed(42)</do>\n<echo>{ @random(low: 1, high: 100) } (the same every run, with seed 42)</echo>"),
                ("@pick", "@pick(['rock', 'paper', 'scissors'])"),
                ("@shuffle", "@shuffle([1, 2, 3, 4, 5])"),
                ("@sum", "@sum(1, 2, 3, 4)"),
                ("@average", "@average(2, 4, 9)"),
                ("@median", "@median(3, 1, 4, 1, 5)"),
                ("@stdev", "@stdev(2, 4, 4, 4, 5, 5, 7, 9)->round(digits: 3)"),
                ("@variance", "@variance(2, 4, 4, 4, 5, 5, 7, 9)"),
                ("@mode", "@mode(3, 1, 4, 1, 5)"),
                ("@percentile", "@percentile([12, 15, 20, 22, 30, 41, 95], 90)"),
                ("list->median", "[3, 1, 4, 1, 5]->median()"),
                ("list->stdev", "[2, 4, 4, 4, 5, 5, 7, 9]->stdev()->round(digits: 3)"),
                ("number->sqrt", "16->sqrt()"));
        }

        private static void One(PackageBuilder p, string name, string description, Func<double, double> f, string example = null) =>
            p.Command(name, "number", description, KType.Number, c => f(c.Num(0)), example);

        private static string RandomBytes(CallContext c)
        {
            double count = c.Num(0);
            if (count < 1 || count > 65536 || count != M.Truncate(count))
                throw c.Error("@random_bytes() needs a whole byte count from 1 to 65536.", ErrorTypes.Argument);
            string format = c.Str(1, "hex");
            if (format is not ("hex" or "base64url"))
                throw c.Error("@random_bytes() format must be 'hex' or 'base64url'.", ErrorTypes.Argument);

            byte[] bytes = RandomNumberGenerator.GetBytes((int)count);
            return format == "hex" ? Convert.ToHexString(bytes).ToLowerInvariant()
                : Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static List<double> Numbers(CallContext c, List<object> list = null)
        {
            IEnumerable<object> items = list ?? (c.Count == 1 && Values.Unwrap(c.Arg(0)) is List<object> one ? one : c.Args);
            return items.Select((x, i) => Values.ToNumber(x, $"Item {i + 1} of {c.Display}")).ToList();
        }

        private static List<double> NonEmpty(CallContext c, List<object> list = null)
        {
            List<double> numbers = Numbers(c, list);
            if (numbers.Count == 0) throw c.Error($"{c.Display} needs at least one number.", ErrorTypes.Argument);
            return numbers;
        }

        private static double Median(List<double> numbers)
        {
            numbers.Sort();
            int mid = numbers.Count / 2;
            return numbers.Count % 2 == 1 ? numbers[mid] : (numbers[mid - 1] + numbers[mid]) / 2;
        }

        private static double StdDev(List<double> numbers) => M.Sqrt(Variance(numbers));

        private static double Variance(List<double> numbers)
        {
            double mean = numbers.Average();
            return numbers.Sum(x => (x - mean) * (x - mean)) / numbers.Count;
        }

        /// <summary>How many metres one of the unit is.</summary>
        private static double LengthUnit(string unit, CallContext c) => unit.Trim().ToLowerInvariant() switch
        {
            "mm" => 0.001,
            "cm" => 0.01,
            "m" => 1,
            "km" => 1000,
            "in" => 0.0254,
            "ft" => 0.3048,
            "yd" => 0.9144,
            "mi" => 1609.344,
            "pt" => 0.0254 / 72,
            "px" => 0.0254 / 96,
            _ => throw c.Error($"'{unit}' isn't a length unit. Use mm, cm, m, km, in, ft, yd, mi, pt or px.", ErrorTypes.Value),
        };
    }
}

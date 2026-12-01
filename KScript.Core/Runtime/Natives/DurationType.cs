using System.Globalization;
using System.Text;

using KScript.Metadata;

namespace KScript.Runtime
{
    /// <summary>
    /// <c>duration</c>: a length of time such as 1h30m, 90s or PT1H30M, kept in its short form with its seconds.
    /// Lengths add, subtract, scale and compare (90s &lt; 2m), move dates (<c>$start + 1h</c>) and step date ranges
    /// (<c>$monday..$friday step 1d</c>). Years and months (<c>5y10mo</c>) are kept apart, in whole months: they move
    /// dates by the calendar (31 January + 1mo is the end of February) and are refused wherever a fixed length is
    /// needed. This is the type to copy when writing a new one.
    /// </summary>
    public sealed class DurationType : NativeType
    {
        private static readonly (char Unit, double Seconds)[] Units = { ('w', 604800), ('d', 86400), ('h', 3600), ('m', 60), ('s', 1) };

        private static readonly Dictionary<string, double> UnitNames =
            KScript.Syntax.Grammar.Lexicon.DurationUnits.ToDictionary(u => u.Unit, u => u.Seconds, StringComparer.Ordinal);

        private static readonly Dictionary<string, int> CalendarUnitNames =
            KScript.Syntax.Grammar.Lexicon.CalendarUnits.ToDictionary(u => u.Unit, u => u.Months, StringComparer.Ordinal);

        public override string Name => "duration";

        public override bool HasLiteralForm => true;

        public override string Description => "A length of time: 1h30m, 90s, 2d, 5y10mo or ISO 8601 such as PT1H30M. Kept in its short form.";

        public override string Example => "1h30m";

        public override RawText RawText => RawText.Word;

        public override bool TakesNumbers => true;

        public override IReadOnlyList<string> StringMethods => NativeTypes.Searchable;

        public override IReadOnlyList<string> Completions => new[] { "30s", "5m", "1h", "1h30m", "1d", "1w", "1mo", "1y" };

        public override Equality Equality => Equality.ByText;

        public override Ordering Ordering => Ordering.By(Compare);

        public override Iteration Iteration => Iteration.None;

        protected override void DeclareOperators(NativeOperators o)
        {
            const string D = "duration", N = "number", T = "date";
            o.Binary("+", D, D, D, "The two lengths added: 1h + 30m is 1h30m.", (a, b) => Of(Months(a) + Months(b), Seconds(a) + Seconds(b)))
             .Binary("-", D, D, D, "The second length taken from the first: 1h - 15m is 45m.", (a, b) => Of(Months(a) - Months(b), Seconds(a) - Seconds(b)))
             .Binary("*", D, N, D, "The length times a number: 30m * 3 is 1h30m.", (a, b) => Times(a, (double)b))
             .Binary("*", N, D, D, "The length times a number: 3 * 30m is 1h30m.", (a, b) => Times(b, (double)a))
             .Binary("/", D, N, D, "The length split into equal parts: 1h / 4 is 15m.", (a, b) => Of(Fixed(a, "/") / Divisor((double)b)))
             .Binary("/", D, D, N, "How many times the second length fits in the first: 1h / 15m is 4.", (a, b) => Fixed(a, "/") / Divisor(Fixed(b, "/")))
             .Binary("%", D, D, D, "What is left over after the second length fits in the first as many times as it can: 1h10m % 30m is 10m.", (a, b) => Of(Fixed(a, "%") % Divisor(Fixed(b, "%"))))
             .Binary("~/", D, D, N, "How many whole times the second length fits in the first: 2h10m ~/ 25m is 5.", (a, b) => Math.Floor(Fixed(a, "~/") / Divisor(Fixed(b, "~/"))))
             .Binary("%%", D, D, D, "Where the first length lands on a clock of the second, wrapping round: -15m %% 1h is 45m.", (a, b) => Of(Interpreter.Mod(Fixed(a, "%%"), Divisor(Fixed(b, "%%")))))
             .Binary("+", T, D, T, "The date this long after: @now() + 1h, @today() + 1mo.", (a, b) => Move((DateTime)a, b, 1))
             .Binary("+", D, T, T, "The date this long after: 1h + @now().", (a, b) => Move((DateTime)b, a, 1))
             .Binary("-", T, D, T, "The date this long before: @now() - 1d, @today() - 1y.", (a, b) => Move((DateTime)a, b, -1))
             .Negate(D, "The same length the other way: -1h.", v => Of(-Months(v), -Seconds(v)))
             .Range(T, D, "Dates from the start up to (not including) the end, a step apart: $monday..$saturday step 1d, or step 1mo for each month. Without a step, a day apart. $monday..=$sunday takes in the end.", DateRange)
             .Falsy("0s is false; every other length is true.", v => Seconds(v) == 0 && Months(v) == 0);
        }

        protected override void DeclareMembers(NativeMembers m)
        {
            const string S = KType.String, N = KType.Number;
            const string Let = "<let name=\"x\" type=\"duration\" value=\"'1h30m'\" />\n";
            m.Field("seconds", N, "The length in seconds: 5400 for 1h30m.", (t, _) => Fixed(t, null), Let + "<echo>{ $x.seconds }</echo>");
            m.Field("minutes", N, "The length in minutes: 90 for 1h30m.", (t, _) => Fixed(t, null) / 60, Let + "<echo>{ $x.minutes }</echo>");
            m.Field("hours", N, "The length in hours: 1.5 for 1h30m.", (t, _) => Fixed(t, null) / 3600, Let + "<echo>{ $x.hours }</echo>");
            m.Field("days", N, "The length in days: 1.5 for 1d12h.", (t, _) => Fixed(t, null) / 86400, Let + "<echo>{ $x.days }</echo>");
            m.Field("ms", N, "The length in milliseconds.", (t, _) => Fixed(t, null) * 1000, Let + "<echo>{ $x.ms }</echo>");
            m.Method("iso", "", "The length in ISO 8601: PT1H30M.", S, (t, c) => Iso(t),
                Let + "<echo>{ $x->iso() }</echo>");
            m.Method("after", "time?: date", "The time this long after a date, or after now.", KType.Date, (t, c) => Move(c.Arg(0) is DateTime d ? d : DateTime.Now, t, 1),
                Let + "<echo>{ $x->after('2026-11-21T09:00:00'->to_date()) }</echo>");
            m.Method("before", "time?: date", "The time this long before a date, or before now.", KType.Date, (t, c) => Move(c.Arg(0) is DateTime d ? d : DateTime.Now, t, -1),
                Let + "<echo>{ $x->before('2026-11-21T09:00:00'->to_date()) }</echo>");
            m.Method("add", "other: duration", "The two lengths added: 1h30m->add(45m) is 2h15m.", "duration", (t, c) => Of(Months(t) + Months(Other(c)), Seconds(t) + Seconds(Other(c))),
                Let + "<echo>{ $x->add(45m) }</echo>");
            m.Method("subtract", "other: duration", "The second length taken from this one: 1h30m->subtract(45m) is 45m.", "duration", (t, c) => Of(Months(t) - Months(Other(c)), Seconds(t) - Seconds(Other(c))),
                Let + "<echo>{ $x->subtract(45m) }</echo>");
        }

        private object Other(CallContext c) =>
            (Coerce(c.Arg(0)) ?? throw new KScriptException($"{c.Display} needs a duration, such as 30m, not {Values.Describe(c.Arg(0))}.", ErrorTypes.Type));

        protected override void DeclareListMembers(NativeListMembers l)
        {
        }

        public override (object Value, string Reason) Parse(string s)
        {
            string t = s.Trim();
            if (t.Length == 0) return (null, "it is empty");
            if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double plain)) return (Of(plain), null);
            bool negative = t.StartsWith('-');
            if (negative) t = t.Substring(1);
            int sign = negative ? -1 : 1;
            if (t.StartsWith('P') || t.StartsWith('p')) return ParseIso(t.ToUpperInvariant(), sign);
            double total = 0;
            int months = 0;
            int i = 0;
            string compact = t.Replace(" ", string.Empty).ToLowerInvariant();
            if (compact.Length == 0) return (null, "it is empty");
            while (i < compact.Length)
            {
                int start = i;
                while (i < compact.Length && (char.IsAsciiDigit(compact[i]) || compact[i] == '.')) i++;
                if (i == start || !double.TryParse(compact.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double n))
                    return (null, "write it as numbers with units, such as 1h30m, 90s, 2d or 1y6mo (units y, mo, w, d, h, m, s, ms)");
                int unitStart = i;
                while (i < compact.Length && char.IsAsciiLetter(compact[i])) i++;
                string unit = compact.Substring(unitStart, i - unitStart);
                if (CalendarUnitNames.TryGetValue(unit, out int perUnit))
                {
                    if (n != Math.Floor(n)) return (null, $"{compact.Substring(start, i - start)} isn't a whole number of {(unit == "y" ? "years" : "months")}; a month has no fixed length to split");
                    months += (int)Math.Min(n * perUnit, MaxMonths + 1);
                    continue;
                }
                if (!UnitNames.TryGetValue(unit, out double size)) return (null, unit.Length == 0 ? $"{n} needs a unit (y, mo, w, d, h, m, s or ms)" : $"'{unit}' isn't a unit (use y, mo, w, d, h, m, s or ms)");
                total += n * size;
            }
            if (months > MaxMonths) return (null, "it is longer than 9999 years");
            return (Of(sign * months, sign * total), null);
        }

        /// <summary>ISO 8601 (P1Y2M3DT4H5M): years and months stay calendar units, the rest is seconds.</summary>
        private static (object Value, string Reason) ParseIso(string t, int sign)
        {
            var match = System.Text.RegularExpressions.Regex.Match(t, @"^P(?:(\d{1,5})Y)?(?:(\d{1,6})M)?(.*)$");
            int years = match.Groups[1].Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
            int months = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            string rest = match.Groups[3].Value;
            double seconds = 0;
            if (!match.Success || years * 12 + months > MaxMonths || (rest.Length > 0 && !TryIsoSeconds("P" + rest, out seconds)) || (rest.Length == 0 && years == 0 && months == 0 && !match.Groups[1].Success && !match.Groups[2].Success))
                return (null, "it isn't an ISO 8601 duration such as PT1H30M or P1Y2M");
            return (Of(sign * (years * 12 + months), sign * seconds), null);
        }

        private static bool TryIsoSeconds(string t, out double seconds)
        {
            try
            {
                seconds = System.Xml.XmlConvert.ToTimeSpan(t).TotalSeconds;
                return true;
            }
            catch (FormatException)
            {
                seconds = 0;
                return false;
            }
        }

        /// <summary>The most months a duration holds: 9999 years.</summary>
        private const int MaxMonths = 9999 * 12;

        /// <summary>A duration of this many seconds.</summary>
        public static NativeText Of(double seconds) => Of(0, seconds);

        /// <summary>A duration of whole calendar months (years are 12) and seconds: 1y2mo3d.</summary>
        public static NativeText Of(int months, double seconds) =>
            new NativeText("duration", Text(months, seconds), new Dictionary<string, object> { ["seconds"] = seconds, ["months"] = (double)months });

        /// <summary>The fixed-length part of a duration, in seconds (without its years and months).</summary>
        public static double Seconds(object duration) => (double)((NativeText)duration).Part("seconds");

        /// <summary>The calendar part of a duration, in whole months (1y is 12).</summary>
        public static int Months(object duration) => ((NativeText)duration).Part("months") is double m ? (int)m : 0;

        /// <summary>
        /// The duration in seconds, where it has to be a fixed length: a month or a year has none, so 1mo is refused
        /// with a message that says why. <paramref name="op"/> names the operator, or null for a field.
        /// </summary>
        public static double Fixed(object duration, string op)
        {
            if (Months(duration) == 0) return Seconds(duration);
            string shown = ((NativeText)duration).Text;
            throw new KScriptException(op == null
                ? $"{shown} counts calendar months, which have no fixed length. Years and months move dates ($date + {shown}); use days or weeks for a fixed length."
                : $"'{op}' needs a fixed length, but {shown} counts calendar months, which vary. Use days or weeks.", ErrorTypes.Type);
        }

        /// <summary>A date moved by a duration: years and months by the calendar first, then the rest.</summary>
        public static DateTime Move(DateTime date, object duration, int sign) =>
            Values.ShiftDate(() => date.AddMonths(sign * Months(duration)).AddSeconds(sign * Seconds(duration)));

        private static NativeText Times(object duration, double by)
        {
            double months = Months(duration) * by;
            if (months != Math.Floor(months)) throw new KScriptException($"{((NativeText)duration).Text} * {Values.FormatNumber(by)} isn't a whole number of months.", ErrorTypes.Type);
            if (Math.Abs(months) > MaxMonths) throw new KScriptException("A duration can't be longer than 9999 years.", ErrorTypes.Argument);
            return Of((int)months, Seconds(duration) * by);
        }

        /// <summary>Lengths in order. A month has no fixed length, so 1mo and 30d can't be put in order.</summary>
        private static int Compare(object a, object b)
        {
            if (Months(a) == Months(b)) return Seconds(a).CompareTo(Seconds(b));
            if (Seconds(a) == 0 && Seconds(b) == 0) return Months(a).CompareTo(Months(b));
            throw new KScriptException($"{((NativeText)a).Text} and {((NativeText)b).Text} can't be put in order: a month has no fixed length.", ErrorTypes.Type);
        }

        /// <summary>ISO 8601: PT1H30M, or P1Y2MT3H with years and months.</summary>
        private static string Iso(object duration)
        {
            string time = System.Xml.XmlConvert.ToString(TimeSpan.FromSeconds(Seconds(duration)));
            int months = Months(duration);
            if (months == 0) return time;
            bool negative = months < 0;
            int whole = Math.Abs(months);
            string calendar = (whole / 12 > 0 ? $"{whole / 12}Y" : string.Empty) + (whole % 12 > 0 ? $"{whole % 12}M" : string.Empty);
            string rest = time.TrimStart('-').Substring(1);
            return (negative ? "-" : string.Empty) + "P" + calendar + (rest is "T0S" or "0D" ? string.Empty : rest);
        }

        /// <summary>Seconds as a duration's short form: 5400 is 1h30m.</summary>
        public static string Text(double seconds) => Text(0, seconds);

        /// <summary>Months and seconds as a duration's short form: 22 months and 3600 seconds is 1y10mo1h.</summary>
        public static string Text(int months, double seconds)
        {
            if (months == 0) return FixedText(seconds);
            string sign = months < 0 ? "-" : string.Empty;
            int whole = Math.Abs(months);
            string calendar = sign + (whole / 12 > 0 ? $"{whole / 12}y" : string.Empty) + (whole % 12 > 0 ? $"{whole % 12}mo" : string.Empty);
            if (seconds == 0) return calendar;
            // Mixed signs (1mo - 1d) are written as two parts so the text reads back the same.
            return Math.Sign(seconds) == Math.Sign(months) ? calendar + FixedText(Math.Abs(seconds)) : calendar + " " + FixedText(seconds);
        }

        private static string FixedText(double seconds)
        {
            if (seconds == 0) return "0s";
            var sb = new StringBuilder(seconds < 0 ? "-" : string.Empty);
            double left = Math.Abs(seconds);
            foreach ((char unit, double size) in Units)
            {
                if (unit == 's')
                {
                    if (left > 0) sb.Append(Math.Round(left, 3).ToString(CultureInfo.InvariantCulture)).Append('s');
                    break;
                }
                double n = Math.Floor(left / size);
                if (n > 0) { sb.Append(n.ToString(CultureInfo.InvariantCulture)).Append(unit); left -= n * size; }
            }
            return sb.ToString();
        }

        private static double Divisor(double d) => d == 0 ? throw new KScriptException("Division by zero.", ErrorTypes.Math) : d;

        private static IEnumerable<object> DateRange(object start, object end, object step, bool inclusive)
        {
            DateTime from = (DateTime)start, to = (DateTime)end;
            if (step != null && Months(step) != 0)
            {
                // step 1mo: each month from the start, counted from the start so 31 January gives the last day of each month.
                int months = Months(step);
                if (Seconds(step) != 0) Fixed(step, "step");
                for (int n = 0; ; n++)
                {
                    DateTime at = Move(from, Of(months * n, 0), 1);
                    if (months > 0 ? (inclusive ? at > to : at >= to) : (inclusive ? at < to : at <= to)) yield break;
                    yield return at;
                }
            }
            double seconds = step == null ? (to >= from ? 86400 : -86400) : Seconds(step);
            if (seconds == 0) throw new KScriptException("A range can't have a step of 0s.", ErrorTypes.Argument);
            for (DateTime at = from; seconds > 0 ? (at < to || inclusive && at == to) : (at > to || inclusive && at == to); at = at.AddSeconds(seconds)) yield return at;
        }
    }
}

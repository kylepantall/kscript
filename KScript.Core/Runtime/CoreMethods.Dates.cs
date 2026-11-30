using System.Globalization;

using KScript.Metadata;

namespace KScript.Runtime
{
    public sealed partial class CorePackage
    {
        private const string CalendarUnits = "day|week|month|quarter|year";
        private const string CalendarCounts = "years?: number, months?: number, weeks?: number, days?: number";
        private static readonly string[] CalendarCountNames = { "years", "months", "weeks", "days" };

        /// <summary>
        /// ->add() and ->subtract(): whole years and months first, so 31 January plus a month is the last day of
        /// February, then weeks and days. <paramref name="sign"/> is -1 to go back.
        /// </summary>
        private static object AddCalendar(DateTime date, CallContext c, int sign)
        {
            var counts = new int[CalendarCountNames.Length];
            bool any = false;
            for (int i = 0; i < counts.Length; i++)
            {
                if (!c.Has(i) || c.Arg(i) == null) continue;
                double n = c.Num(i);
                if (n != Math.Floor(n))
                    throw c.Error($"{c.Display} counts whole {CalendarCountNames[i]}, not {Values.FormatNumber(n)}. For part of a day, add a duration: $date + 12h.", ErrorTypes.Argument);
                // Ten million of any unit is past year 9999 from every date, so ShiftDate says so.
                counts[i] = sign * (int)Math.Clamp(n, -10_000_000, 10_000_000);
                any = true;
            }
            if (!any) throw c.Error($"{c.Display} needs how much to {(sign > 0 ? "add" : "take away")}: years:, months:, weeks: or days:, such as {c.Display.TrimEnd(')')}days: 7).", ErrorTypes.Argument);
            return Values.ShiftDate(() => date.AddYears(counts[0]).AddMonths(counts[1]).AddDays(7.0 * counts[2] + counts[3]));
        }
        private const string Weekdays = "monday|tuesday|wednesday|thursday|friday|saturday|sunday";

        /// <summary>The day a week starts on: week_start: when given, otherwise the current locale's (Monday in en-GB and fr, Sunday in en-US).</summary>
        private static DayOfWeek WeekStart(CallContext c, int i)
        {
            if (c.Has(i) && c.Arg(i) != null)
                return Enum.TryParse(c.Str(i), ignoreCase: true, out DayOfWeek day) ? day : throw c.Error($"week_start must be a day of the week, such as monday, not '{c.Str(i)}'.", ErrorTypes.Argument);
            return Formats.Culture(TranslatorFor(c.Interpreter, c.Module).Locale).DateTimeFormat.FirstDayOfWeek;
        }

        /// <summary>The first moment of the day, week, month, quarter or year a date is in.</summary>
        private static DateTime StartOf(DateTime date, string unit, DayOfWeek weekStart, CallContext c) => unit switch
        {
            "day" => date.Date,
            "week" => date.Date.AddDays(-(((int)date.DayOfWeek - (int)weekStart + 7) % 7)),
            "month" => new DateTime(date.Year, date.Month, 1, 0, 0, 0, date.Kind),
            "quarter" => new DateTime(date.Year, (date.Month - 1) / 3 * 3 + 1, 1, 0, 0, 0, date.Kind),
            "year" => new DateTime(date.Year, 1, 1, 0, 0, 0, date.Kind),
            _ => throw c.Error($"{c.Display} takes day, week, month, quarter or year, not '{unit}'.", ErrorTypes.Argument),
        };

        private static DateTime Next(DateTime start, string unit) => unit switch
        {
            "day" => start.AddDays(1),
            "week" => start.AddDays(7),
            "month" => start.AddMonths(1),
            "quarter" => start.AddMonths(3),
            _ => start.AddYears(1),
        };

        /// <summary>The other date on the same clock as this one: a UTC date compared with local time is turned into local time first.</summary>
        private static DateTime SameClock(DateTime date, DateTime other) =>
            date.Kind == DateTimeKind.Utc && other.Kind != DateTimeKind.Utc ? date.ToLocalTime()
            : date.Kind != DateTimeKind.Utc && other.Kind == DateTimeKind.Utc ? date.ToUniversalTime() : date;

        /// <summary>Whole calendar months from one date to another, counted the way a birthday is: 31 Jan to 28 Feb is 0.</summary>
        private static int MonthsBetween(DateTime from, DateTime to)
        {
            to = SameClock(to, from);
            int months = (to.Year - from.Year) * 12 + to.Month - from.Month;
            int order = (to.Day, to.TimeOfDay).CompareTo((from.Day, from.TimeOfDay));
            if (months > 0 && order < 0) months--;
            else if (months < 0 && order > 0) months++;
            return months;
        }

        /// <summary>Whole units from one date to another, cut toward zero: 23 hours is 0 days, 13 months is 1 year.</summary>
        private static long WholeUnitsSince(DateTime from, DateTime to, string unit, CallContext c) => unit switch
        {
            "days" => (long)Math.Truncate(Elapsed(from, to).TotalDays),
            "weeks" => (long)Math.Truncate(Elapsed(from, to).TotalDays / 7),
            "months" => MonthsBetween(from, to),
            "years" => MonthsBetween(from, to) / 12,
            _ => throw c.Error($"{c.Display} counts days, weeks, months or years, not '{unit}'.", ErrorTypes.Argument),
        };

        /// <summary>The time from one date to another. Dates without an offset use local time.</summary>
        internal static TimeSpan Elapsed(DateTime from, DateTime to) => new DateTimeOffset(to) - new DateTimeOffset(from);

        private static DateTime OtherDate(CallContext c, int i) =>
            Values.Unwrap(c.Need(i)) is DateTime other ? other : throw c.Error($"{c.Display} needs another date, such as @today(), but got {Values.Describe(c.Arg(i))}.", ErrorTypes.Type);

        private static void RegisterMoreDateMethods(PackageBuilder p)
        {
            string d = KType.Date;
            p.Field(d, "quarter", KType.Number, "The quarter of the year, 1 to 4.", (t, _) => (double)((D(t).Month - 1) / 3 + 1));
            p.Field(d, "day_of_year", KType.Number, "The day of the year, 1 to 366.", (t, _) => (double)D(t).DayOfYear);
            p.Field(d, "week", KType.Number, "The ISO 8601 week number, 1 to 53. Weeks start on Monday, and week 1 holds the year's first Thursday.", (t, _) => (double)ISOWeek.GetWeekOfYear(D(t)));
            p.Field(d, "days_in_month", KType.Number, "How many days the date's month has, 28 to 31.", (t, _) => (double)DateTime.DaysInMonth(D(t).Year, D(t).Month));
            p.Field(d, "is_past", KType.Bool, "True when the date is before now. Tests can fix now with @with_clock().", (t, i) => SameClock(D(t), i.Host.Now) < i.Host.Now);
            p.Field(d, "is_future", KType.Bool, "True when the date is after now. Tests can fix now with @with_clock().", (t, i) => SameClock(D(t), i.Host.Now) > i.Host.Now);
            p.Field(d, "is_today", KType.Bool, "True when the date falls on today's date.", (t, i) => SameClock(D(t), i.Host.Now).Date == i.Host.Now.Date);
            p.Field(d, "is_weekend", KType.Bool, "True when the date is a Saturday or a Sunday.", (t, _) => D(t).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);

            p.Method(d, "start_of", $"unit: {CalendarUnits}, week_start?: {Weekdays}", "The first moment of the day, week, month, quarter or year the date is in. A week starts on the locale's first day unless week_start: says otherwise.", d, (t, c) =>
                StartOf(D(t), c.Str(0), WeekStart(c, 1), c));
            p.Method(d, "end_of", $"unit: {CalendarUnits}, week_start?: {Weekdays}", "The last moment of the day, week, month, quarter or year the date is in: ->end_of(month) is 23:59:59 on its last day.", d, (t, c) =>
                Next(StartOf(D(t), c.Str(0), WeekStart(c, 1), c), c.Str(0)).AddTicks(-1));
            p.Method(d, "since", "other: date, in: days|weeks|months|years", "The whole days, weeks, months or years from other to this date, negative when other is later. Months and years count the way a birthday does: @today()->since($born, in: years) is an age. For the exact time between two dates, subtract them: $finish - $start is a duration.", KType.Number, (t, c) =>
                (double)WholeUnitsSince(OtherDate(c, 0), D(t), c.Str(1), c));
            p.Method(d, "is_same", $"other: date, unit?: {CalendarUnits}", "True when both dates are in the same day (the default), week, month, quarter or year.", KType.Bool, (t, c) =>
            {
                string unit = c.Str(1, "day");
                DayOfWeek start = WeekStart(c, 2);
                return StartOf(D(t), unit, start, c) == StartOf(SameClock(OtherDate(c, 0), D(t)), unit, start, c);
            });
        }
    }
}

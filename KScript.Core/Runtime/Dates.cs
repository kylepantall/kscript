using System.Globalization;

namespace KScript.Runtime
{
    /// <summary>
    /// Reading dates, as <see cref="Duration"/> reads lengths of time. What a script or its user writes
    /// (<c>'2026-11-20'</c>, <c>'2026-11-20 09:30'</c>) is read in local time, and a plain number such as <c>'1.5'</c>
    /// isn't a date. A time the runtime stored itself (a queued job's, a lock's) is UTC.
    /// </summary>
    public static class Dates
    {
        /// <summary>Text a script or its user wrote, as a date in local time. False for a plain number or anything else.</summary>
        public static bool TryRead(string text, out DateTime date)
        {
            date = default;
            return !string.IsNullOrWhiteSpace(text) && !Values.TryNumber(text, out _)
                && DateTime.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out date);
        }

        /// <summary>A date value, or text that reads as one; fails with "<paramref name="what"/> needs a date" otherwise.</summary>
        public static DateTime Read(object value, string what, string example = "@now() or '2026-11-20'")
        {
            object v = Values.Unwrap(value);
            if (v is DateTime d) return d;
            if (v is string s && TryRead(s, out DateTime parsed)) return parsed;
            throw new KScriptException($"{what} needs a date, such as {example}, but got {Values.Describe(v)}.", ErrorTypes.Argument);
        }

        /// <summary>A date value, or written text, as UTC: when to run something the caller wrote in local time.</summary>
        public static bool TryReadUtc(object value, out DateTime utc)
        {
            utc = default;
            switch (Values.Unwrap(value))
            {
                case DateTime d:
                    utc = d.ToUniversalTime();
                    return true;
                case string s when TryRead(s, out DateTime local):
                    utc = local.ToUniversalTime();
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>A time the runtime wrote itself, which is UTC whether or not it says so. Null when the text isn't one.</summary>
        public static DateTime? ReadStored(string text) =>
            text != null && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime parsed)
                ? parsed : null;
    }
}

using System;
using KScript.Metadata;

namespace KScript.Runtime
{
    public sealed partial class CorePackage
    {
        /// <summary>@format_relative, @format_duration, @format_bytes, @format_list and @format_ordinal: values in words for the locale.</summary>
        /// <summary>A date argument the binder has already made a date (date: date).</summary>
        private static DateTime DateArg(object value) => (DateTime)Values.Unwrap(value);

        private static void RegisterHumanFormats(PackageBuilder p)
        {
            p.Command("format_relative", "date: date, from?: date, locale?", "How long ago or ahead a date is, in words for the locale: 3 hours ago, in 2 days, il y a 3 jours. Measured from now (which @with_clock() fixes in tests) or from another date.", KType.String, c =>
            {
                DateTime date = DateArg(c.Need(0));
                DateTime from = c.Arg(1, "from") is object f ? DateArg(f) : c.Host.Now;
                double seconds = (new DateTimeOffset(SameClock(date, from)) - new DateTimeOffset(from)).TotalSeconds;
                string locale = LocaleArg(c, 2);
                return HumanFormats.Relative(TranslatorFor(c.Interpreter, c.Module), locale, seconds);
            }, "@format_relative('2026-11-19 09:00'->to_date(), from: '2026-11-19 12:00'->to_date())");
            p.Command("format_duration", "duration: duration, locale?", "A length of time in words for the locale: 1h30m is 1 hour 30 minutes, 1 heure 30 minutes in fr.", KType.String, c =>
            {
                double seconds = Duration.Seconds(c.Need(0), "@format_duration() duration");
                return HumanFormats.Duration(TranslatorFor(c.Interpreter, c.Module), LocaleArg(c, 1), seconds);
            }, "@format_duration(1h30m)");
            p.Command("format_bytes", "bytes: number, binary?: bool, locale?", "A number of bytes for people: 1.4 MB, in powers of 1000. With binary: true, powers of 1024 (1.3 MiB).", KType.String,
                c => HumanFormats.Bytes(c.Num(0), c.Bool(1), LocaleArg(c, 2)), "@format_bytes(1400000)");
            p.Command("format_list", "items: list, style?: and|or, locale?", "Items joined for the locale: a, b and c (or a, b or c with style: or).", KType.String,
                c => HumanFormats.List(TranslatorFor(c.Interpreter, c.Module), LocaleArg(c, 2), c.List(0).Select(Values.ToStr).ToList(), c.Str(1, "and") == "or"),
                "@format_list(['tea', 'coffee', 'milk'])");
            p.Command("format_ordinal", "number: number, locale?", "A whole number as an ordinal for the locale: 1st, 2nd, 23rd in en, 1er and 2e in fr.", KType.String,
                c => HumanFormats.Ordinal(TranslatorFor(c.Interpreter, c.Module), LocaleArg(c, 1), (long)Math.Truncate(c.Num(0))), "@format_ordinal(23)");
        }
    }
}

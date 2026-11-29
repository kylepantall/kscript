using System.Globalization;

namespace KScript.Runtime
{
    /// <summary>
    /// Lengths of time, relative times, lists, ordinals and byte sizes written in words for a locale: "1 hour 30
    /// minutes", "3 days ago", "a, b and c", "2nd", "1.4 MB". English, French, German, Spanish, Italian, Portuguese and
    /// Dutch are built in. A project's translation files can supply any language, or change these: the keys are
    /// time.second ... time.year (plural forms with {count}), time.ago and time.in (with {time}), time.now, list.and,
    /// list.or and ordinal (with {count}). Other languages fall back to English.
    /// </summary>
    public static class HumanFormats
    {
        public static readonly string[] Units = { "year", "month", "week", "day", "hour", "minute", "second" };

        private sealed record Words(
            Dictionary<string, (string One, string Other)> Units, string Ago, string In, string Now, string And, string Or,
            Func<long, string> Ordinal, Dictionary<string, (string One, string Other)> RelativeUnits = null);

        private static Dictionary<string, (string, string)> U(params (string Unit, string One, string Other)[] forms) =>
            forms.ToDictionary(f => f.Unit, f => (f.One, f.Other));

        private static readonly Dictionary<string, Words> BuiltIn = new Dictionary<string, Words>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = new Words(U(("second", "second", "seconds"), ("minute", "minute", "minutes"), ("hour", "hour", "hours"), ("day", "day", "days"),
                ("week", "week", "weeks"), ("month", "month", "months"), ("year", "year", "years")), "{time} ago", "in {time}", "just now", "and", "or", EnglishOrdinal),
            ["fr"] = new Words(U(("second", "seconde", "secondes"), ("minute", "minute", "minutes"), ("hour", "heure", "heures"), ("day", "jour", "jours"),
                ("week", "semaine", "semaines"), ("month", "mois", "mois"), ("year", "an", "ans")), "il y a {time}", "dans {time}", "à l'instant", "et", "ou",
                n => n == 1 ? "1er" : n + "e"),
            ["de"] = new Words(U(("second", "Sekunde", "Sekunden"), ("minute", "Minute", "Minuten"), ("hour", "Stunde", "Stunden"), ("day", "Tag", "Tage"),
                ("week", "Woche", "Wochen"), ("month", "Monat", "Monate"), ("year", "Jahr", "Jahre")), "vor {time}", "in {time}", "gerade eben", "und", "oder",
                n => n + ".",
                U(("second", "Sekunde", "Sekunden"), ("minute", "Minute", "Minuten"), ("hour", "Stunde", "Stunden"), ("day", "Tag", "Tagen"),
                ("week", "Woche", "Wochen"), ("month", "Monat", "Monaten"), ("year", "Jahr", "Jahren"))),
            ["es"] = new Words(U(("second", "segundo", "segundos"), ("minute", "minuto", "minutos"), ("hour", "hora", "horas"), ("day", "día", "días"),
                ("week", "semana", "semanas"), ("month", "mes", "meses"), ("year", "año", "años")), "hace {time}", "dentro de {time}", "ahora mismo", "y", "o",
                n => n + ".º"),
            ["it"] = new Words(U(("second", "secondo", "secondi"), ("minute", "minuto", "minuti"), ("hour", "ora", "ore"), ("day", "giorno", "giorni"),
                ("week", "settimana", "settimane"), ("month", "mese", "mesi"), ("year", "anno", "anni")), "{time} fa", "tra {time}", "proprio ora", "e", "o",
                n => n + "º"),
            ["pt"] = new Words(U(("second", "segundo", "segundos"), ("minute", "minuto", "minutos"), ("hour", "hora", "horas"), ("day", "dia", "dias"),
                ("week", "semana", "semanas"), ("month", "mês", "meses"), ("year", "ano", "anos")), "há {time}", "em {time}", "agora mesmo", "e", "ou",
                n => n + ".º"),
            ["nl"] = new Words(U(("second", "seconde", "seconden"), ("minute", "minuut", "minuten"), ("hour", "uur", "uur"), ("day", "dag", "dagen"),
                ("week", "week", "weken"), ("month", "maand", "maanden"), ("year", "jaar", "jaar")), "{time} geleden", "over {time}", "zojuist", "en", "of",
                n => n + "e"),
        };

        private static string EnglishOrdinal(long n)
        {
            long last2 = Math.Abs(n) % 100, last = Math.Abs(n) % 10;
            string suffix = last2 is >= 11 and <= 13 ? "th" : last == 1 ? "st" : last == 2 ? "nd" : last == 3 ? "rd" : "th";
            return n + suffix;
        }

        private static Words For(string locale) =>
            BuiltIn.TryGetValue((locale ?? "en").Split('-')[0], out Words words) ? words : BuiltIn["en"];

        /// <summary>The project's own wording for a key in this locale or its language (not the default locale's), filled in from values.</summary>
        private static string Own(Translator translator, string locale, string key, Dictionary<string, object> values)
        {
            if (translator == null || locale == null) return null;
            foreach (string name in new[] { locale, locale.Split('-')[0] }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (ConfigLoader.TryGet(translator.Strings(name), key, out object found) && found != null)
                    return translator.Translate(key, values, name);
            }
            return null;
        }

        /// <summary>A number of a unit in words: 1 hour, 3 jours, 2 Stunden.</summary>
        public static string Unit(Translator translator, string locale, string unit, double count, bool relative = false)
        {
            string own = Own(translator, locale, "time." + unit, new Dictionary<string, object> { ["count"] = count });
            if (own != null) return own;
            Words words = For(locale);
            (string one, string other) = (relative && words.RelativeUnits != null ? words.RelativeUnits : words.Units)[unit];
            return Formats.Number(count, null, locale) + " " + (Translator.Plural(locale, count) == "one" ? one : other);
        }

        /// <summary>A length of time in words: 1 hour 30 minutes. The parts are days, hours, minutes and seconds; 0s is 0 seconds.</summary>
        public static string Duration(Translator translator, string locale, double seconds)
        {
            double left = Math.Round(Math.Abs(seconds));
            var parts = new List<string>();
            foreach ((string unit, double size) in new[] { ("day", 86400d), ("hour", 3600d), ("minute", 60d), ("second", 1d) })
            {
                double n = Math.Floor(left / size);
                if (n <= 0) continue;
                parts.Add(Unit(translator, locale, unit, n));
                left -= n * size;
            }
            if (parts.Count == 0) parts.Add(Unit(translator, locale, "second", 0));
            return (seconds < 0 ? "-" : string.Empty) + string.Join(" ", parts);
        }

        /// <summary>How long ago or ahead a date is, from another: 3 hours ago, in 2 days, just now.</summary>
        public static string Relative(Translator translator, string locale, double seconds)
        {
            double size = Math.Abs(seconds);
            Words words = For(locale);
            if (size < 45) return Own(translator, locale, "time.now", new Dictionary<string, object>()) ?? words.Now;
            (string unit, double count) = size switch
            {
                < 45 * 60 => ("minute", Math.Max(1, Math.Round(size / 60))),
                < 22 * 3600 => ("hour", Math.Max(1, Math.Round(size / 3600))),
                < 7 * 86400 => ("day", Math.Max(1, Math.Round(size / 86400))),
                < 28 * 86400 => ("week", Math.Max(1, Math.Round(size / (7 * 86400)))),
                < 320 * 86400 => ("month", Math.Max(1, Math.Round(size / (30.44 * 86400)))),
                _ => ("year", Math.Max(1, Math.Round(size / (365.25 * 86400)))),
            };
            string time = Unit(translator, locale, unit, count, relative: true);
            string key = seconds < 0 ? "time.ago" : "time.in";
            return Own(translator, locale, key, new Dictionary<string, object> { ["time"] = time })
                ?? (seconds < 0 ? words.Ago : words.In).Replace("{time}", time, StringComparison.Ordinal);
        }

        /// <summary>Items joined as a reader expects: a, b and c (or a, b or c).</summary>
        public static string List(Translator translator, string locale, IReadOnlyList<string> items, bool or)
        {
            if (items.Count == 0) return string.Empty;
            if (items.Count == 1) return items[0];
            Words words = For(locale);
            string last = Own(translator, locale, or ? "list.or" : "list.and", new Dictionary<string, object>()) ?? (or ? words.Or : words.And);
            return string.Join(", ", items.Take(items.Count - 1)) + " " + last + " " + items[^1];
        }

        /// <summary>A whole number as an ordinal: 1st, 2nd, 23rd in English, 1er and 2e in French.</summary>
        public static string Ordinal(Translator translator, string locale, long n) =>
            Own(translator, locale, "ordinal", new Dictionary<string, object> { ["count"] = (double)n }) ?? For(locale).Ordinal(n);

        /// <summary>A number of bytes for people: 1.4 MB (powers of 1000), or 1.3 MiB with binary (powers of 1024).</summary>
        public static string Bytes(double bytes, bool binary, string locale)
        {
            string[] units = binary ? new[] { "B", "KiB", "MiB", "GiB", "TiB", "PiB" } : new[] { "B", "kB", "MB", "GB", "TB", "PB" };
            double step = binary ? 1024 : 1000;
            double size = Math.Abs(bytes);
            int i = 0;
            while (size >= step && i < units.Length - 1)
            {
                size /= step;
                i++;
            }
            double shown = i == 0 ? size : Math.Round(size, size < 10 ? 1 : 0, MidpointRounding.AwayFromZero);
            if (shown >= step && i < units.Length - 1)
            {
                shown /= step;
                i++;
            }
            return (bytes < 0 ? "-" : string.Empty) + shown.ToString("#,0.#", Formats.Culture(locale)) + " " + units[i];
        }
    }
}

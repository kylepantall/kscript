using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace KScript.Syntax.Text
{
    /// <summary>
    /// The one set of case conversions: <c>HeroBanner</c>, <c>hero-banner</c>, <c>hero_banner</c>, <c>heroBanner</c>.
    /// <c>kscript make</c>, the naming checks and their quick fixes, file renames, the conventions engine and the
    /// ORM's table and column names all use it, so a name is spelled the same way wherever it is made.
    /// </summary>
    public static class NameCase
    {
        /// <summary>
        /// Splits a name into its words: "HeroBanner", "hero-banner", "hero_banner", "hero banner", "maxTokens".
        /// An acronym ends before the capital that starts the next word ("FAQPage" is FAQ, Page); a digit stays with
        /// the word before it unless a capital follows ("Step2Form" is Step2, Form).
        /// </summary>
        public static List<string> Words(string name)
        {
            var words = new List<string>();
            var current = new StringBuilder();
            string s = name ?? string.Empty;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (!char.IsLetterOrDigit(c))
                {
                    Flush();
                    continue;
                }
                if (current.Length > 0)
                {
                    char prev = current[current.Length - 1];
                    bool lowerToUpper = char.IsUpper(c) && !char.IsUpper(prev) && !char.IsDigit(prev);
                    bool acronymEnd = char.IsUpper(c) && char.IsUpper(prev) && i + 1 < s.Length && char.IsLower(s[i + 1]);
                    bool afterDigit = char.IsDigit(prev) && char.IsUpper(c);
                    if (lowerToUpper || acronymEnd || afterDigit) Flush();
                }
                current.Append(c);
            }
            Flush();
            return words;

            void Flush()
            {
                if (current.Length > 0) words.Add(current.ToString());
                current.Clear();
            }
        }

        /// <summary>hero_banner. Leading underscores are kept: _heroBanner is _hero_banner.</summary>
        public static string Snake(string name) =>
            new string('_', (name ?? string.Empty).TakeWhile(c => c == '_').Count()) + string.Join("_", Words(name).Select(Lower));

        /// <summary>hero-banner: the name <c>kscript make</c> gives a file.</summary>
        public static string Kebab(string name) => string.Join("-", Words(name).Select(Lower));

        /// <summary>HeroBanner. An acronym is a word like any other: FAQPage is FaqPage.</summary>
        public static string Pascal(string name) => string.Concat(Words(name).Select(Capitalise));

        /// <summary>heroBanner.</summary>
        public static string Camel(string name) => string.Concat(Words(name).Select((w, i) => i == 0 ? Lower(w) : Capitalise(w)));

        /// <summary>"Hero Banner"; an acronym such as FAQ stays upper case.</summary>
        public static string Title(string name) =>
            string.Join(" ", Words(name).Select(w => w.Length > 1 && w.All(c => !char.IsLetter(c) || char.IsUpper(c)) ? w : Capitalise(w)));

        private static string Lower(string w) => w.ToLowerInvariant();

        private static string Capitalise(string w) =>
            w.Length == 0 ? w : char.ToUpper(w[0], CultureInfo.InvariantCulture) + w.Substring(1).ToLowerInvariant();
    }
}

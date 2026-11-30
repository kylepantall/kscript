using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

using KScript.Metadata;

namespace KScript.Runtime
{
    public sealed partial class CorePackage
    {
        /// <summary>The words of an identifier or a phrase: userId, user_id, User ID and user-id all give user and id. Acronyms stay together (HTMLParser is HTML, Parser).</summary>
        private static readonly Regex IdentifierWords = new Regex(@"(?:\p{Lu}+(?=\p{Lu}\p{Ll})|\p{Lu}?[\p{Ll}\p{Lo}\p{Lm}\p{Mn}]+|\p{Lu}+|\p{Nd}+)\p{Nd}*", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        /// <summary>Words as a reader sees them: letters, marks and digits, with an apostrophe or hyphen inside (don't, well-known).</summary>
        private static readonly Regex ReadableWords = new Regex(@"[\p{L}\p{M}\p{Nd}]+(?:['’\-][\p{L}\p{M}\p{Nd}]+)*", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        private static readonly Regex Spaces = new Regex(@"\s+", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

        /// <summary>How an ignore_case argument compares text.</summary>
        private static StringComparison CaseOf(CallContext c, int i) => c.Bool(i) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private static List<string> IdentifierParts(string text) => IdentifierWords.Matches(text).Select(m => m.Value).ToList();

        private static string Capitalized(string word) =>
            word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word.Substring(1).ToLowerInvariant();

        private static string Hash(string text, string algorithm) => Convert.ToHexString(algorithm switch
        {
            "sha1" => SHA1.HashData(Encoding.UTF8.GetBytes(text)),
            "sha512" => SHA512.HashData(Encoding.UTF8.GetBytes(text)),
            _ => SHA256.HashData(Encoding.UTF8.GetBytes(text)),
        }).ToLowerInvariant();

        private static string Hmac(CallContext c, string text, string algorithm)
        {
            if (c.Arg(0) == null) throw c.Error("->hmac() needs a key, such as $config.webhooks.secret.", ErrorTypes.Argument);
            byte[] key = Encoding.UTF8.GetBytes(Values.ToStr(c.Arg(0)));
            byte[] data = Encoding.UTF8.GetBytes(text);
            return Convert.ToHexString(algorithm switch
            {
                "sha1" => HMACSHA1.HashData(key, data),
                "sha512" => HMACSHA512.HashData(key, data),
                "sha256" => HMACSHA256.HashData(key, data),
                _ => throw c.Error($"->hmac() algorithm must be sha256, sha1 or sha512, not '{algorithm}'.", ErrorTypes.Argument),
            }).ToLowerInvariant();
        }

        /// <summary>Text cut into lines of at most width characters, breaking between words. A word longer than a line keeps its own line. Existing line breaks stay.</summary>
        private static string Wrap(string text, int width)
        {
            var lines = new List<string>();
            foreach (string paragraph in text.Replace("\r\n", "\n").Split('\n'))
            {
                var line = new StringBuilder();
                foreach (string word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.Length > 0 && line.Length + 1 + word.Length > width)
                    {
                        lines.Add(line.ToString());
                        line.Clear();
                    }
                    if (line.Length > 0) line.Append(' ');
                    line.Append(word);
                }
                lines.Add(line.ToString());
            }
            return string.Join("\n", lines);
        }

        private static string Mask(CallContext c, string text)
        {
            string with = Characters(c.Str(0, "*")).FirstOrDefault() ?? "*";
            int keep = Math.Max(0, c.Int(1, 0));
            List<string> characters = Characters(text);
            int hidden = Math.Max(0, characters.Count - keep);
            return string.Concat(Enumerable.Repeat(with, hidden)) + string.Concat(characters.Skip(hidden));
        }

        /// <summary>Where a separator first (or last) occurs, or -1; an empty separator never matches.</summary>
        private static int Find(string text, string separator, bool last) =>
            separator.Length == 0 ? -1 : last ? text.LastIndexOf(separator, StringComparison.Ordinal) : text.IndexOf(separator, StringComparison.Ordinal);

        private static void RegisterTextMethods(PackageBuilder p)
        {
            string s = KType.String;
            p.Method(s, "sha1", "", "The SHA-1 hash of the text, in hex. Use it only where another system asks for SHA-1.", s, (t, c) => Hash(S(t), "sha1"));
            p.Method(s, "sha512", "", "The SHA-512 hash of the text, in hex.", s, (t, c) => Hash(S(t), "sha512"));
            p.Method(s, "hmac", "key, algorithm?: sha256|sha1|sha512", "The HMAC of the text with a secret key, in hex (SHA-256 by default), as webhook signatures are made. Compare signatures with @secure_equals().", s,
                (t, c) => Hmac(c, S(t), c.Str(1, "sha256")));

            p.Method(s, "case", "style: snake|kebab|camel|pascal", "The text as an identifier in one style: 'User ID'->case(snake) is user_id, kebab gives user-id, camel userId and pascal UserId.", s, (t, c) => c.Str(0) switch
            {
                "snake" => string.Join("_", IdentifierParts(S(t)).Select(w => w.ToLowerInvariant())),
                "kebab" => string.Join("-", IdentifierParts(S(t)).Select(w => w.ToLowerInvariant())),
                "camel" => string.Concat(IdentifierParts(S(t)).Select((w, i) => i == 0 ? w.ToLowerInvariant() : Capitalized(w))),
                "pascal" => string.Concat(IdentifierParts(S(t)).Select(Capitalized)),
                _ => throw c.Error($"{c.Display} takes snake, kebab, camel or pascal, not '{c.Str(0)}'.", ErrorTypes.Argument),
            });

            p.Method(s, "before", "text: string, last?: bool", "The text before the first time text occurs (or the last time, with last), or the whole text when it doesn't: 'a.tar.gz'->before('.', last) is a.tar.", s, (t, c) =>
            {
                int at = Find(S(t), c.Str(0), c.Bool(1));
                return at < 0 ? S(t) : S(t).Substring(0, at);
            });
            p.Method(s, "after", "text: string, last?: bool", "The text after the first time text occurs (or the last time, with last), or the whole text when it doesn't: 'a.tar.gz'->after('.', last) is gz.", s, (t, c) =>
            {
                int at = Find(S(t), c.Str(0), c.Bool(1));
                return at < 0 ? S(t) : S(t).Substring(at + c.Str(0).Length);
            });

            p.Method(s, "squish", "", "The text trimmed, with each run of spaces, tabs and line breaks inside made one space.", s, (t, c) => Spaces.Replace(S(t).Trim(), " "));
            p.Method(s, "words", "", "The words in the text, as a list, without spaces or punctuation. Letters in any script count, and don't or well-known is one word.", KType.List, (t, c) =>
                ReadableWords.Matches(S(t)).Select(m => (object)m.Value).ToList());
            p.Method(s, "wrap", "width: number", "The text with line breaks between words so no line is longer than width (unless one word is). Works well with @terminal_width().", s, (t, c) =>
            {
                int width = c.Int(0);
                if (width < 1) throw c.Error($"->wrap() needs a width of at least 1, not {width}.", ErrorTypes.Argument);
                return Wrap(S(t), width);
            });
            p.Method(s, "mask", "char?: string, keep_end?: number", "The text with each character replaced by char (* by default), apart from the last keep_end characters: ->mask('*', keep_end: 4) shows only the last four.", s, (t, c) => Mask(c, S(t)));
            p.Method(s, "is_numeric", "", "True when the whole text is a number, such as '42', '-3.5' or '1e3'. Spaces around it are allowed.", KType.Bool, (t, c) =>
                double.TryParse(S(t).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n));

            p.Command("secure_equals", "a: string, b: string", "True when two secrets, such as a webhook signature and the one you worked out, are the same. Takes the same time however much of them matches, so it gives nothing away.", KType.Bool, c =>
            {
                if (c.Arg(0) == null || c.Arg(1) == null) return false;
                byte[] a = SHA256.HashData(Encoding.UTF8.GetBytes(Values.ToStr(c.Arg(0))));
                byte[] b = SHA256.HashData(Encoding.UTF8.GetBytes(Values.ToStr(c.Arg(1))));
                return CryptographicOperations.FixedTimeEquals(a, b);
            }, "@secure_equals('payload'->hmac('secret'), 'payload'->hmac('secret'))");
            p.Command("escape_regex", "text: string", "Text with every character that means something in a regular expression escaped, so it matches only itself: build a pattern from what a user typed.", KType.String,
                c => Regex.Escape(c.Str(0)), "'Price: $5 (each)'->matches(@escape_regex('$5 ('))");
        }
    }
}

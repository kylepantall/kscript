using System;
using System.Collections.Generic;
using System.Linq;

using KScript.Syntax;

namespace KScript.Metadata
{
    /// <summary>
    /// The one reader of an &lt;enum&gt;'s <c>values</c>: <c>values="small, medium, large"</c> or
    /// <c>values="[small, medium, large]"</c>. The runtime declares the enum from it, and the editor's checks,
    /// hovers and completions read the same words from it, so the two can't disagree about what an enum holds.
    /// </summary>
    public static class EnumValues
    {
        /// <summary>One value as it is written: its name, its offset in the attribute's text, and what is wrong with it (null when nothing is).</summary>
        public readonly record struct Written(string Name, int Start, Wording Problem);

        /// <summary>Every value written in <paramref name="text"/>, in order, each with its problem, if it has one.</summary>
        public static IEnumerable<Written> Check(string text)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string name, int start) in NameList.Split(OnePerLine(text)))
            {
                Wording problem = !IsWord(name) ? BadWord(name)
                    : !seen.Add(name) ? Twice(name)
                    : null;
                yield return new Written(name, start, problem);
            }
        }

        /// <summary>
        /// The values with each line break that ends a value read as a comma, so an enum can hold one value per line,
        /// as a type holds one field per line: <c>enum Size {⏎ small⏎ large⏎ }</c>. The text keeps its length, so
        /// every value keeps its offset.
        /// </summary>
        private static string OnePerLine(string text)
        {
            if (text == null || text.IndexOf('\n') < 0) return text;
            char[] chars = text.ToCharArray();
            char last = ',';
            for (int i = 0; i < chars.Length; i++)
            {
                if (chars[i] == '\r') chars[i] = ' ';
                else if (chars[i] == '\n')
                {
                    if (last != ',' && last != '[') chars[i] = ',';
                    last = ',';
                }
                else if (!char.IsWhiteSpace(chars[i])) last = chars[i];
            }
            return new string(chars);
        }

        /// <summary>The enum's values: each word written once, in order, leaving out ones that can't be values.</summary>
        public static List<string> Read(string text) => Check(text).Where(v => v.Problem == null).Select(v => v.Name).ToList();

        /// <summary>The first thing wrong with the values, or null: none written, a word that can't be a value, or one written twice.</summary>
        public static Wording Problem(string enumName, string text)
        {
            List<Written> values = Check(text).ToList();
            if (values.Count == 0) return Missing(enumName);
            return values.Select(v => v.Problem).FirstOrDefault(p => p != null);
        }

        /// <summary>True for a word an enum value can be: letters, digits and _, starting with a letter or _.</summary>
        public static bool IsWord(string name) => name.Length > 0 && Lexer.IsIdentStart(name[0]) && name.All(Lexer.IsIdentChar);

        public static Wording Missing(string enumName) => new Wording(
            $"<enum name=\"{enumName}\"> needs its values: values=\"a, b, c\".",
            $"enum {enumName} needs at least one value: enum {enumName} {{ small, large }}.");

        public static Wording BadWord(string name) => $"'{name}' can't be an enum value: use letters, digits and _, starting with a letter.";

        public static Wording Twice(string name) => $"'{name}' is listed twice.";
    }
}

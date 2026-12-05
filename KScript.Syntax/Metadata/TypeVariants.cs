using System;
using System.Collections.Generic;
using System.Linq;

using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Metadata
{
    /// <summary>
    /// The one reader and the one wording of a type's ordered variants: <c>variants: [NumberEntry, MultiplierEntry]</c>
    /// on a type made from one other type. Calling the parent (<c>MicrowaveButton('[*11]')</c>) checks the parent's own
    /// rules once, then tries each variant in the order written and gives back a value of the first that fits. The
    /// runtime reads the list with this when the type is declared, and the editor's checks, hovers and completions read
    /// the same names, so the two can't disagree about what a type's variants are.
    /// </summary>
    public static class TypeVariants
    {
        /// <summary>The word of the rule line, <c>variants: [...]</c>, and of the attribute in XML, <c>variants="..."</c>.</summary>
        public const string Rule = "variants";

        /// <summary>One variant as it is written: its name, its offset in the rule's text, and what is wrong with it (null when nothing is).</summary>
        public readonly record struct Written(string Name, int Start, string Problem);

        /// <summary>Every name written in <paramref name="text"/>, in order, each with its problem, if it has one.</summary>
        public static IEnumerable<Written> Check(string text)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach ((string name, int start) in NameList.Split(text))
            {
                string problem = !IsTypeName(name) ? NotAName(name)
                    : !seen.Add(name) ? Twice(name)
                    : null;
                yield return new Written(name, start, problem);
            }
        }

        /// <summary>The variants' names, each once, in the order written, leaving out ones that can't be type names.</summary>
        public static List<string> Read(string text) => Check(text).Where(v => v.Problem == null).Select(v => v.Name).ToList();

        /// <summary>
        /// The first thing wrong with the list as written, or null: no names, a comma with no name before it, a name that
        /// isn't a type's name, or a name written twice. Whether each name is a child of the type is checked once every
        /// declaration has loaded (see <see cref="NotDeclared"/> and <see cref="NotAChild"/>).
        /// </summary>
        public static string Problem(string owner, string text)
        {
            if (NameList.EmptySlots(text).Any()) return $"variants of {owner} has a comma with no type before it. List each variant once: variants: [{Example}].";
            List<Written> written = Check(text).ToList();
            if (written.Count == 0) return Missing(owner);
            return written.Select(v => v.Problem).FirstOrDefault(p => p != null);
        }

        /// <summary>True for a word that can name a declared type: letters, digits and _, starting with a letter or _.</summary>
        public static bool IsTypeName(string name) => name.Length > 0 && Lexer.IsIdentStart(name[0]) && name.All(Lexer.IsIdentChar);

        private const string Example = "NumberEntry, MultiplierEntry";

        public static string Missing(string owner) => $"variants of {owner} needs the types to try, in order: variants: [{Example}].";

        public static string NotAName(string name) => $"'{name}' can't be a variant: list the names of types made from this one, such as variants: [{Example}].";

        public static string Twice(string name) => $"{name} is listed twice in variants. Each variant is tried once, in the order written.";

        /// <summary>A name in the list that no declaration gives, with the closest declared type when there is one.</summary>
        public static string NotDeclared(string owner, string name, IEnumerable<string> known)
        {
            string close = Spelling.Closest(name, known);
            return $"{owner} lists {name} as a variant, but no type {name} is declared." + (close != null ? $" Did you mean {close}?" : string.Empty)
                + $" Declare it as type {name} with [{owner}] {{ ... }}.";
        }

        /// <summary>A name in the list whose type isn't made directly from the owner.</summary>
        public static string NotAChild(string owner, string name, string made) =>
            $"{name} is made from {made ?? "something else"}, not {owner}, so it can't be a variant of {owner}. Declare it as type {name} with [{owner}] {{ ... }}.";

        /// <summary>The variants list on a type with fields, which has no single base for its variants to build on.</summary>
        public static string OnRecord(string owner) =>
            $"variants goes on a type made from one other type, such as type MicrowaveButton with [string] {{ variants: [{Example}] }}. {owner} has fields, so it has no single value for its variants to check.";

        /// <summary>
        /// The one problem when a value fits the parent but none of its variants: names the value and every variant tried,
        /// in order. The Shape error reads "The value doesn't fit MicrowaveButton: '[x]' matches none of its variants ...".
        /// </summary>
        public static string NoneMatched(string shown, IEnumerable<string> tried) =>
            $"{shown} matches none of its variants (tried {string.Join(", ", tried)}).";

        /// <summary>What a variant's hover and the parent's description say about the list.</summary>
        public static string Describe(IReadOnlyList<string> names) => "variants: [" + string.Join(", ", names) + "]";
    }
}

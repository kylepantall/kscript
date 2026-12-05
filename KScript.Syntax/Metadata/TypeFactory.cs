using System.Collections.Generic;

namespace KScript.Metadata
{
    /// <summary>
    /// The one wording of a type's factory: <c>factory(label) =&gt; try each $label |&gt; NumberEntry, MultiplierEntry</c>
    /// (or <c>factory: ...</c> with the value as <c>$value</c>) on a type made from one other type. Calling the type
    /// (<c>MicrowaveButton('[*11]')</c>) checks its own rules once, then gives back what the factory makes of the value:
    /// a value of the type or of a type made from it. The runtime and the editor's checks say the same words.
    /// </summary>
    public static class TypeFactory
    {
        /// <summary>The word of the rule line, <c>factory: ...</c> or <c>factory(value) =&gt; ...</c>, and of the attribute in XML.</summary>
        public const string Rule = "factory";

        /// <summary>The list of variants a type once had, which the factory replaced.</summary>
        public const string RetiredRule = "variants";

        private const string Example = "factory(label) => try each $label |> NumberEntry, MultiplierEntry";

        /// <summary>A variants list, written as the factory that replaced it.</summary>
        public static string VariantsRetired(string names) =>
            $"variants was replaced by factory: write factory(value) => try each $value |> {(string.IsNullOrWhiteSpace(names) ? "NumberEntry, MultiplierEntry" : names.Trim().TrimStart('[').TrimEnd(']').Trim())}.";

        /// <summary>A factory on a type with fields, which has no one value for it to read.</summary>
        public static string OnRecord(string owner) =>
            $"factory goes on a type made from one other type, such as type MicrowaveButton with [string] {{ {Example} }}. {owner} has fields, so it has no single value for a factory to read.";

        /// <summary>The one problem when no item of a try each fits the value and there is no _ =&gt; line.</summary>
        public static string NoneFits(string shown, IEnumerable<string> tried) =>
            $"{shown} fits none of {string.Join(", ", tried)}.";

        /// <summary>A factory that gave back something other than its type or a type made from it.</summary>
        public static string NotItsType(string owner, string gave) =>
            $"{owner}'s factory gave back {gave}, but it must give a value of {owner} or of a type made from it (type NumberEntry with [{owner}]).";

        /// <summary>A type a factory may give back, written in it, that isn't made from the factory's type.</summary>
        public static string NotAChild(string owner, string name, string made) =>
            $"{name} is made from {made ?? "something else"}, not {owner}, so {owner}'s factory can't give it back. Declare it as type {name} with [{owner}] {{ ... }}.";

        /// <summary>A factory written as a function that doesn't take the one value.</summary>
        public const string Arity = "A factory takes one parameter, the value being made: factory(label) => try each $label |> NumberEntry, MultiplierEntry.";

        /// <summary>A factory that calls its own type, which would run the factory again, forever.</summary>
        public static string CallsItself(string owner) =>
            $"{owner}'s factory calls {owner}, which runs the factory again, forever. Call the types made from {owner} instead.";
    }
}

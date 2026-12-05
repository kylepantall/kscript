namespace KScript.Metadata
{
    /// <summary>
    /// The one wording of a type's computed value: <c>value: .group(1)->to_int()</c> in a type made from one other type.
    /// A value of the type goes through its steps in order: the text as given, then <c>normalize:</c> (still the base
    /// type), then the rules (<c>pattern:</c>, <c>min:</c>, <c>validate:</c> ...), and last <c>value:</c>, which gives
    /// what the value reads as wherever it is used, and may be of another type. The runtime and the editor both say what
    /// is wrong with one in these words.
    /// </summary>
    public static class ComputedValues
    {
        /// <summary>The word of the rule line, <c>value: ...</c>, and of the element in XML, <c>&lt;value value="..." /&gt;</c>.</summary>
        public const string Rule = "value";

        public const string OnlyOnRefinement =
            "value: only goes in a type made from one other type, such as type MultiplierEntry with [string] { value: .group(1)->to_int() }. A type with fields reads as its record.";

        public const string OnlyOne = "A type can only have one value: rule.";

        public const string NeedsResult = "value: needs what the value reads as, such as value: $value->to_int().";

        public const string Arity = "A value: callback takes exactly one parameter, the checked value.";

        /// <summary>What a method's or rule's <c>$value</c> is, for hovers.</summary>
        public static string CheckedValue(string baseType) => $"The {baseType} value being checked, after normalize:. value: works out what it reads as.";

        /// <summary>What a method's <c>$value</c> is in a type with value:, for hovers.</summary>
        public static string ReadValue(string shown) => $"The value as it reads: the {shown} that value: gave.";
    }
}

namespace KScript.Metadata
{
    /// <summary>Which kinds of type an option of <c>type</c> goes on.</summary>
    public enum TypeKinds
    {
        /// <summary>Not an option of a type, or one that goes on any type.</summary>
        Any,

        /// <summary>Types with fields: <c>type Repo(extra: error) { name: string }</c>.</summary>
        Records,

        /// <summary>
        /// Types made from one built-in type, which have rules instead of fields: <c>type Age with [int] { min: 0 }</c>.
        /// </summary>
        Refinements,
    }

    /// <summary>
    /// The options of <c>type</c> that only suit records or only suit refinements. The catalog, the docs, the editor
    /// and the runtime all read this one table, so they agree on what goes where and say it the same way.
    /// </summary>
    public static class TypeOptions
    {
        private static readonly Dictionary<string, TypeKinds> Kinds = new Dictionary<string, TypeKinds>(StringComparer.Ordinal)
        {
            ["fields"] = TypeKinds.Records,
            ["path"] = TypeKinds.Records,
            ["extra"] = TypeKinds.Records,
            ["parse"] = TypeKinds.Records,
            ["extends"] = TypeKinds.Records,
            ["min"] = TypeKinds.Refinements,
            ["max"] = TypeKinds.Refinements,
            ["one_of"] = TypeKinds.Refinements,
            ["not"] = TypeKinds.Refinements,
            [TypeVariants.Rule] = TypeKinds.Refinements,
        };

        /// <summary>Which types the option goes on.</summary>
        public static TypeKinds For(string option) => option != null && Kinds.TryGetValue(option, out TypeKinds kinds) ? kinds : TypeKinds.Any;

        /// <summary>The options only records take, such as extra.</summary>
        public static IEnumerable<string> RecordOnly => Kinds.Where(k => k.Value == TypeKinds.Records).Select(k => k.Key);

        /// <summary>The options only refinements take, such as one_of.</summary>
        public static IEnumerable<string> RefinementOnly => Kinds.Where(k => k.Value == TypeKinds.Refinements).Select(k => k.Key);

        /// <summary>Who an option is for, in words, for the docs: "records", "refinements" or "any type".</summary>
        public static string Describe(TypeKinds kinds) => kinds switch
        {
            TypeKinds.Records => "types with fields",
            TypeKinds.Refinements => "types made from one built-in type",
            _ => "any type",
        };

        /// <summary>
        /// A record-only option on a type made from <paramref name="root"/>: <c>extra is for types with fields...</c>.
        /// </summary>
        public static string NotOnRefinement(string option, string type, string root) =>
            $"{option} is for types with fields, and {type} is made from {root}, so it has {option switch
            {
                "extra" => "no keys for extra to drop, keep or reject",
                "path" => "no fields to read from a sample file",
                "parse" => "no fields for parse to fill",
                "extends" => "no method signatures to implement",
                _ => "no fields",
            }}. Give {type} rules instead (min, max, pattern, one_of, not, validate), or use extra on a record: type Repo(extra: error) {{ name: string }}.";

        /// <summary>A refinement-only rule on a record: <c>min only goes on a type made from one other type...</c>.</summary>
        public static string NotOnRecord(string rule, string type) => rule == TypeVariants.Rule ? TypeVariants.OnRecord(type) :
            $"{rule} is a rule for a type made from one built-in type, such as type Slug with [string] {{ {rule}: {Example(rule)} }}. "
            + $"{type} has fields, so put {rule} on a field instead: name: string({rule}: {Example(rule)}).";

        /// <summary>A short value of a rule, for messages.</summary>
        public static string Example(string rule) => rule switch
        {
            "min" => "3",
            "max" => "40",
            "one_of" or "not" => "[a, b]",
            _ => "...",
        };

        /// <summary>
        /// A type option written as a line of the type's block, where it reads as a field: <c>extra: error</c>.
        /// </summary>
        public static string WrittenAsField(string option, string type, string value) =>
            $"{option} is an option of the type, not a field. Write it in brackets after the name: type {type}({option}: {value}) {{ ... }}.";
    }
}

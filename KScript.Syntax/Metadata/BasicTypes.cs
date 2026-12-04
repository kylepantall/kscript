using System;
using System.Collections.Generic;
using System.Linq;

namespace KScript.Metadata
{
    /// <summary>
    /// A built-in type that isn't a native type: string, int, list, date, markdown, any and the rest. What the parser,
    /// the analyzer, completion, the runtime and the docs know about it, in one row of <see cref="BasicTypes"/>.
    /// </summary>
    public sealed class BasicTypeInfo
    {
        internal BasicTypeInfo(string name, string description)
        {
            Name = name;
            Description = description;
        }

        /// <summary>The type's name, as written in <c>x: int</c>.</summary>
        public string Name { get; }

        /// <summary>What a value of the type holds, for hovers and the types reference.</summary>
        public string Description { get; }

        /// <summary>One sentence that opens the reference page of the type's methods, or null when it has none of its own.</summary>
        public string MethodsSummary { get; init; }

        /// <summary>
        /// True when the name ignores case (String is string). The newer types don't, so a script's own Document or
        /// Markdown type is never taken for the built-in one.
        /// </summary>
        public bool IgnoresCase { get; init; } = true;

        /// <summary>A field, parameter or variable can be declared as it: <c>age: int</c>. Null and error can't.</summary>
        public bool Declarable { get; init; } = true;

        /// <summary>A plain value type, listed where a message suggests type names ("Use one of: string, int, ...").</summary>
        public bool Plain { get; init; }

        /// <summary>The receiver an <c>extend</c> block on it adds methods to (int and float are numbers), or null when it can't be extended.</summary>
        public string ExtendsAs { get; init; }

        /// <summary>Offered where a type is tested: <c>->is_a(int)</c>, <c>->where(is: date)</c>.</summary>
        public bool Testable { get; init; }

        /// <summary>A form control can read its value as it: <c>@bind($age, as: int)</c>.</summary>
        public bool Bindable { get; init; }

        /// <summary>The JSON Schema <c>type</c> (string, integer, array, ...), or null when any JSON value fits.</summary>
        public string JsonType { get; init; }

        /// <summary>The JSON Schema <c>format</c>, such as date-time, or null.</summary>
        public string JsonFormat { get; init; }

        /// <summary>True when <paramref name="name"/> is this type's name, by its case rule.</summary>
        public bool Is(string name) => name != null && string.Equals(name, Name, IgnoresCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>
    /// Every built-in type that isn't a native type (see <see cref="NativeTypes"/> for email, url, duration and the
    /// rest). <see cref="KType"/>, the analyzer, completion, semantic tokens, <c>extend</c>, <c>@bind</c>, JSON Schema
    /// and the docs all read this table, so a basic type is added in one place.
    /// </summary>
    public static class BasicTypes
    {
        /// <summary>Every basic type, in the order the docs and messages list them.</summary>
        public static IReadOnlyList<BasicTypeInfo> All { get; } = new[]
        {
            new BasicTypeInfo("string", "Text. Quoted with ' (as written) or \" (with `$name` and `{ }` filled in).")
            {
                MethodsSummary = "Text. A string that holds a number can use number methods too.",
                Plain = true, ExtendsAs = KType.String, Testable = true, Bindable = true, JsonType = "string",
            },
            new BasicTypeInfo("int", "A whole number: `42`, `-7`. A number with a fraction isn't an int.")
            {
                Plain = true, ExtendsAs = KType.Number, Testable = true, Bindable = true, JsonType = "integer",
            },
            new BasicTypeInfo("float", "A number that may have a fraction: `0.5`, `3.14`.")
            {
                Plain = true, ExtendsAs = KType.Number, Testable = true, JsonType = "number",
            },
            new BasicTypeInfo("number", "Any number, whole or not.")
            {
                MethodsSummary = "Whole and decimal numbers.",
                Plain = true, ExtendsAs = KType.Number, Testable = true, Bindable = true, JsonType = "number",
            },
            new BasicTypeInfo("bool", "`true` or `false`.")
            {
                MethodsSummary = "true and false.",
                Plain = true, ExtendsAs = KType.Bool, Testable = true, Bindable = true, JsonType = "boolean",
            },
            new BasicTypeInfo("list", "A list of values: `[1, 2, 3]`. `T[]` is a list of T, such as `string[]`.")
            {
                MethodsSummary = "Lists such as `[1, 2, 3]`. Methods that change a list return a new one.",
                Plain = true, ExtendsAs = KType.List, Testable = true, JsonType = "array",
            },
            new BasicTypeInfo("set", "Items that each appear once, kept in the order they were first added: `['tea', 'milk'] as set`. `set(of: T)` is a set of T, such as `set(of: string)`.")
            {
                MethodsSummary = "Sets such as `['tea', 'milk'] as set`: each item once, with `in`, `+` and `-` that stay fast however big the set gets. Methods that change a set return a new one.",
                IgnoresCase = false, ExtendsAs = KType.Set, Testable = true, JsonType = "array",
            },
            new BasicTypeInfo("map", "Names and values: `{ name: 'Joan', age: 82 }`.")
            {
                MethodsSummary = "Maps such as `{ name: 'Joan', age: 82 }`.",
                Plain = true, ExtendsAs = KType.Map, Testable = true, JsonType = "object",
            },
            new BasicTypeInfo("fn", "A function: a lambda `fn(x) => $x * 2`, or a declared function passed as `@name`.")
            {
                MethodsSummary = "Functions: lambdas `fn(x) => $x * 2` and `<fn>` functions.",
                Plain = true, ExtendsAs = KType.Fn,
            },
            new BasicTypeInfo("date", "A date and time: `@now()`, `@today()`, `'2026-11-19'->to_date()`.")
            {
                MethodsSummary = "Dates and times, from `@now()`, `'2026-11-19'->to_date()` or `->to_date()`.",
                Plain = true, ExtendsAs = KType.Date, Testable = true, JsonType = "string", JsonFormat = "date-time",
            },
            new BasicTypeInfo("markdown", "A Markdown document, from a text block tagged `markdown`. See [Documents](/guide/documents).") { IgnoresCase = false },
            new BasicTypeInfo("latex", "A LaTeX document, from a text block tagged `latex`. See [Documents](/guide/documents).") { IgnoresCase = false },
            new BasicTypeInfo("formatted_file", "Source code from a text block tagged with a file type such as `ps1`, with `.extension` and `.text`.") { IgnoresCase = false },
            new BasicTypeInfo("document", "A document built with KScript.Document, ready to save as PDF, Word, HTML or Markdown.") { IgnoresCase = false },
            new BasicTypeInfo("any", "Any value. The type a field or parameter has when none is given.")
            {
                MethodsSummary = "Methods every value has.",
                Plain = true,
            },
            new BasicTypeInfo("null", "No value.") { Declarable = false, Testable = true },
            new BasicTypeInfo("error", "A caught error, with `.message` and `.type`.") { Declarable = false, Testable = true },
        };

        /// <summary>The basic type called <paramref name="name"/> (by its case rule), or null.</summary>
        public static BasicTypeInfo Get(string name)
        {
            if (name == null) return null;
            if (Found.TryGetValue(name, out BasicTypeInfo known)) return known;
            BasicTypeInfo info = All.FirstOrDefault(t => t.Is(name));
            if (Found.Count > 4096) Found.Clear();
            return Found[name] = info;
        }

        // Every typed call asks what its parameters' types are, so each name is looked up in the table once (null included).
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, BasicTypeInfo> Found =
            new System.Collections.Concurrent.ConcurrentDictionary<string, BasicTypeInfo>(StringComparer.Ordinal);

        /// <summary>True for a basic type a field, parameter or variable can be declared as.</summary>
        public static bool IsDeclarable(string name) => Get(name)?.Declarable == true;

        /// <summary>The names of the basic types that match <paramref name="where"/>, in table order.</summary>
        public static IEnumerable<string> Names(Func<BasicTypeInfo, bool> where) => All.Where(where).Select(t => t.Name);
    }
}

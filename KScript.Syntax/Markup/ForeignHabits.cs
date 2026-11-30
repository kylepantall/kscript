namespace KScript.Syntax.Markup
{
    /// <summary>
    /// Habits from other languages. Someone new to KScript writes <c>print "hi"</c>, <c>function greet()</c> or
    /// <c>@len($list)</c> because that is what they know, so instead of "unknown" the parser, the analyzer and the
    /// runtime say what KScript calls it. This is the one table they all read.
    /// </summary>
    public static class ForeignHabits
    {
        /// <summary>Words other languages print with.</summary>
        public static readonly IReadOnlySet<string> PrintWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "print", "println", "printf", "puts", "say", "console.log", "console.writeline", "system.out.println", "print_r", "var_dump", "writeln",
        };

        /// <summary>Keywords of other languages, with KScript's word for the same thing and what it looks like.</summary>
        public static readonly IReadOnlyDictionary<string, (string Use, string Example)> Keywords = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["foreach"] = ("for", "for item in $list { }"),
            ["switch"] = ("match", "match $value { 1 => { } _ => { } }"),
            ["elseif"] = ("elif", "} elif $n > 1 { }"),
            ["elsif"] = ("elif", "} elif $n > 1 { }"),
            ["require"] = ("import", "import \"lib/tools.kscript\""),
            ["include"] = ("import", "import \"lib/tools.kscript\""),
            ["using"] = ("import", "import KScript.IO"),
            ["raise"] = ("throw", "throw Validation \"Age must be positive\""),
            ["except"] = ("catch", "} catch err { }"),
            ["rescue"] = ("catch", "} catch err { }"),
            ["class"] = ("type", "type Person { name: string, age: int }"),
            ["struct"] = ("type", "type Person { name: string, age: int }"),
            ["function"] = ("fn", "fn greet(who) { }"),
            ["def"] = ("fn", "fn greet(who) { }"),
            ["func"] = ("fn", "fn greet(who) { }"),
        };

        /// <summary>True for another language's word for <c>fn</c> (function, def, func), which the parser reads as fn.</summary>
        public static bool IsFunctionWord(string word) => word != null && Keywords.TryGetValue(word, out var k) && k.Use == "fn";

        /// <summary>Commands other languages have, and what to write in KScript.</summary>
        public static readonly IReadOnlyDictionary<string, string> Commands = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["len"] = "Use the count method: $list->count().",
            ["length"] = "Use the count method: $list->count().",
            ["size"] = "Use the count method: $list->count().",
            ["count"] = "Use the count method: $list->count().",
            ["strlen"] = "Use the count method: $text->count().",
            ["print"] = "Print with echo: echo \"Hello\".",
            ["println"] = "Print with echo: echo \"Hello\".",
            ["typeof"] = "Use the type method: $value->type().",
            ["str"] = "Use the to_string method: $value->to_string().",
            ["tostring"] = "Use the to_string method: $value->to_string().",
            ["int"] = "Use the to_int method: $text->to_int().",
            ["float"] = "Use the to_number method: $text->to_number().",
            ["parseint"] = "Use the to_int method: $text->to_int().",
            ["parsefloat"] = "Use the to_number method: $text->to_number().",
            ["upper"] = "Use the upper method: $text->upper().",
            ["lower"] = "Use the lower method: $text->lower().",
            ["strtoupper"] = "Use the upper method: $text->upper().",
            ["strtolower"] = "Use the lower method: $text->lower().",
        };

        /// <summary>
        /// The message for a call to a command KScript doesn't have but other languages do (<c>@len($list)</c>), or null.
        /// The editor and the runtime both give it.
        /// </summary>
        public static string UnknownCommand(string name) =>
            name != null && Commands.TryGetValue(name, out string hint) ? $"KScript has no @{name}. {hint}" : null;
    }
}

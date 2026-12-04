using KScript.Syntax.Text;

namespace KScript.Syntax.Markup
{
    /// <summary>
    /// Yes/no options in a directive's arguments (<c>@on-click(toggle: $open, once)</c>, <c>@bind($name, trim)</c>,
    /// <c>@drag(copy, value: $c)</c>) are bare flags, as they are in calls: the name on its own is true, and
    /// <c>not</c> in front is false. One place for what the readers and the checker say about them.
    /// </summary>
    public static class DirectiveFlags
    {
        /// <summary>The flag spelling of a yes/no option given true or false by name (<c>once: true</c> is <c>once</c>), or null.</summary>
        public static string Spelling(ArgumentNode argument) =>
            argument is { Flag: false, Name: not null, Value: LiteralNode { Kind: LiteralKind.Bool } literal }
                ? literal.Value == "true" ? argument.Name : "not " + argument.Name
                : null;

        /// <summary>What to say about a yes/no option given true or false by name (KS6024).</summary>
        public static string Message(ArgumentNode argument) =>
            $"'{argument.Name}' is a yes/no option, so write it as a flag: {Spelling(argument)}. A flag on its own means true, and not in front means false.";

        /// <summary>What to say about a bare word for an option that takes a value, not yes or no.</summary>
        public static string NotAFlag(string name, string example) =>
            $"{name} isn't a yes/no option, so it needs a value: {example}.";

        /// <summary>
        /// The example of an option a description ends with, from its name to its value: "Saves a record: save: $note
        /// is $note->save()." gives save: $note. The name alone with a colon when the description has none.
        /// </summary>
        public static string Example(string name, string description)
        {
            int at = description.LastIndexOf(name + ": ", StringComparison.Ordinal);
            if (at < 0) return name + ": …";
            string example = description[at..];
            int cut = example.IndexOf(" is ", StringComparison.Ordinal);
            if (cut < 0) cut = example.IndexOf(", or ", StringComparison.Ordinal);
            example = cut < 0 ? example : example[..cut];
            return example.EndsWith('.') && !example.EndsWith("..", StringComparison.Ordinal) ? example[..^1] : example;
        }

        /// <summary>The span to replace with the flag: from the option's name to the end of its value.</summary>
        public static TextSpan Span(ArgumentNode argument) => TextSpan.FromBounds(argument.NameSpan.Start, argument.Value.Span.End);
    }
}

using KScript.Syntax.Text;

namespace KScript.Syntax.Markup
{
    /// <summary>
    /// <c>@bind($query, on: blur, debounce: 300ms, as: int, trim)</c> on a form control: the field it binds, and
    /// optional named arguments for when the value is sent and how it is read. <c>bind="$query"</c> is the same
    /// binding. One reader for the renderer and the checker.
    /// </summary>
    public static class BindDirective
    {
        /// <summary>One option a binding takes.</summary>
        public sealed record Option(string Name, string Description, IReadOnlyList<string> Choices, bool Flag = false)
        {
            /// <summary>How the option is written: a flag on its own (trim), any other with a colon (on:).</summary>
            public string Written => Flag ? Name : Name + ":";
        }

        /// <summary>Every option, in the order completion lists them.</summary>
        public static IReadOnlyList<Option> Options { get; } = new[]
        {
            new Option("on", "When the value is sent: input (as you type, the default for text), change, blur (when focus leaves) or action (with the next action).", new[] { "input", "change", "blur", "action" }),
            new Option("debounce", "Sends the value once typing has stopped for this long: debounce: 300ms.", null),
            new Option("as", "Reads the value as this type before it reaches the field, and refuses one that isn't: as: int.", KScript.Metadata.BasicTypes.Names(t => t.Bindable).ToArray()),
            new Option("trim", "Trims spaces from both ends on the way in: trim.", null, Flag: true),
        };

        /// <summary>A binding as written: the field's path (query, note.title), where it is, and its options.</summary>
        public sealed class Reading
        {
            public string Path { get; internal set; } = string.Empty;
            public TextSpan PathSpan { get; internal set; }

            /// <summary>Where the field is written, quotes and all, when it isn't written <c>$draft</c>; null when it is.</summary>
            public TextSpan? OldPathSpan { get; internal set; }
            public List<ArgumentNode> Options { get; } = new List<ArgumentNode>();
            public List<(TextSpan Span, string Message)> Problems { get; } = new List<(TextSpan, string)>();

            /// <summary>The option of this name as written, or null.</summary>
            public ExprNode Get(string name) => Options.FirstOrDefault(o => o.Name == name)?.Value;

            /// <summary>A word option's value (on: blur, as: int), or null.</summary>
            public string Word(string name) => Get(name) switch
            {
                IdentifierNode id => id.Name,
                LiteralNode { Kind: LiteralKind.String, Template: null } text => text.Value,
                _ => null,
            };

            /// <summary>True when trim is given (or trim: true).</summary>
            public bool Trim => Get("trim") is LiteralNode { Kind: LiteralKind.Bool, Value: "true" };
        }

        /// <summary>Reads a binding's text: <c>$query</c> or <c>$query, on: blur</c>. <c>query</c> and <c>'query'</c> are read, and reported.</summary>
        public static Reading Read(string text)
        {
            var reading = new Reading();
            text ??= string.Empty;
            int comma = TopLevelComma(text);
            int start = 0, end = comma < 0 ? text.Length : comma;
            while (start < end && char.IsWhiteSpace(text[start])) start++;
            while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
            int written = start, writtenEnd = end;
            if (end - start >= 2 && text[start] is '\'' or '"' && text[end - 1] == text[start])
            {
                start++;
                end--;
            }
            if (start < end && text[start] == '$' && written == start) start++;
            else if (start < end)
            {
                reading.OldPathSpan = TextSpan.FromBounds(written, writtenEnd);
                reading.Problems.Add((TextSpan.FromBounds(written, writtenEnd), $"@bind names its field with $: @bind(${text[start..end].TrimStart('$')})."));
                if (text[start] == '$') start++;
            }
            reading.PathSpan = TextSpan.FromBounds(start, end);
            reading.Path = text[start..end];
            if (comma < 0) return reading;

            string rest = text[(comma + 1)..];
            ParseResult parse = ExpressionParser.ParseNamedArguments(rest);
            foreach (SyntaxError error in parse.Errors)
                reading.Problems.Add((new TextSpan(comma + 1 + error.Span.Start, error.Span.Length), "@bind takes the field, then options such as on: blur or trim."));
            foreach (ArgumentNode option in parse.Nodes.OfType<ArgumentNode>().Where(a => a.Name != null))
            {
                Shift(option, comma + 1);
                Option known = Options.FirstOrDefault(o => o.Name == option.Name);
                if (known == null)
                {
                    reading.Problems.Add((option.NameSpan, $"@bind has no '{option.Name}:' option. It takes {string.Join(", ", Options.Select(o => o.Written))}."));
                    continue;
                }
                if (option.Flag && !known.Flag)
                {
                    reading.Problems.Add((option.Span, DirectiveFlags.NotAFlag(option.Name, Example(known))));
                    continue;
                }
                if (reading.Options.Any(o => o.Name == option.Name))
                {
                    reading.Problems.Add((option.NameSpan, $"{option.Name}: is given twice."));
                    continue;
                }
                reading.Options.Add(option);
                string word = reading.Word(option.Name);
                if (known.Choices != null && (word == null || !known.Choices.Contains(word)))
                    reading.Problems.Add((option.Value.Span, $"{option.Name}: takes {string.Join(", ", known.Choices.Take(known.Choices.Count - 1))} or {known.Choices[^1]}."));
                if (option.Name == "trim" && option.Value is not LiteralNode { Kind: LiteralKind.Bool })
                    reading.Problems.Add((option.Value.Span, "trim is a yes/no option: write trim on its own, or not trim."));
            }
            return reading;
        }

        /// <summary>An option as written with a value, from the end of its description: on: blur.</summary>
        private static string Example(Option option) => option.Choices != null
            ? $"{option.Name}: {option.Choices[0]}"
            : DirectiveFlags.Example(option.Name, option.Description);

        /// <summary>Where a binding's text has options (a comma outside brackets and quotes), or -1.</summary>
        private static int TopLevelComma(string text)
        {
            int depth = 0;
            char quote = '\0';
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                    continue;
                }
                if (c is '\'' or '"') quote = c;
                else if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}') depth--;
                else if (c == ',' && depth == 0) return i;
            }
            return -1;
        }

        /// <summary>Moves a parsed option's spans from the options' text to the whole binding's.</summary>
        private static void Shift(ExprNode node, int by)
        {
            node.Span = new TextSpan(node.Span.Start + by, node.Span.Length);
            if (node is ArgumentNode argument) argument.NameSpan = new TextSpan(argument.NameSpan.Start + by, argument.NameSpan.Length);
            foreach (ExprNode child in node.Children.Where(c => c != null)) Shift(child, by);
        }
    }
}

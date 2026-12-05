using System.Text.RegularExpressions;

using KScript.Syntax.Markup;

namespace KScript.Runtime
{
    /// <summary>
    /// <c>.ahead</c> and <c>.behind</c>: inside a type's own methods, the values after and before this one in the typed
    /// list it was read into, so a value can look at its neighbours:
    /// <code>type BackspaceEntry with [MicrowaveButton] {
    ///   one_of: ['[bksp]']
    ///   fn undoes(): MicrowaveButton? => .behind
    /// }
    /// $buttons = $labels->split(' ') as MicrowaveButton[]</code>
    /// A value learns its place when its list is typed (<c>as MicrowaveButton[]</c>, a typed parameter, field or variable),
    /// and keeps the list as it was then. Null past either end. Only lists whose values' types read them pay for this:
    /// a type whose methods never write <c>.ahead</c> or <c>.behind</c> keeps nothing extra. The one place the runtime
    /// and the editor read these rules and their wording from.
    /// </summary>
    public static class Neighbours
    {
        public const string Ahead = "ahead";

        public const string Behind = "behind";

        public static bool IsName(string name) => name is Ahead or Behind;

        /// <summary>What hovering <c>.ahead</c> or <c>.behind</c> says.</summary>
        public static string Description(string name) => name == Ahead
            ? "The value after this one in the typed list it was read into, such as the next button in a MicrowaveButton[]. Null for the last one."
            : "The value before this one in the typed list it was read into, such as the button pressed before it in a MicrowaveButton[]. Null for the first one.";

        /// <summary>A leading <c>.ahead</c> or <c>.behind</c> somewhere in <paramref name="text"/>: a cheap check that may also match a comment, which only costs a little.</summary>
        private static readonly Regex Mention = new Regex(@"(?<![\w$)\]}'""`])\.(?:ahead|behind)\b", RegexOptions.CultureInvariant);

        /// <summary>True when code of a method might read <c>.ahead</c> or <c>.behind</c>.</summary>
        public static bool Mentions(string text) => text != null && text.Contains('.') && Mention.IsMatch(text);

        /// <summary>True when the method's code, any part of it, reads <c>.ahead</c> or <c>.behind</c>.</summary>
        public static bool Mentions(MarkupElement method)
        {
            foreach (MarkupAttribute attribute in method.Attributes)
                if (Mentions(attribute.ValueText)) return true;
            foreach (MarkupNode child in method.Children)
            {
                if (child is MarkupText text && Mentions(text.Value)) return true;
                if (child is MarkupElement element && Mentions(element)) return true;
            }
            foreach (MarkupElement block in method.FunctionBlocks)
                if (Mentions(block)) return true;
            return false;
        }

        /// <summary>
        /// Called with each list a typed list conversion makes: when a value's type reads its neighbours, every value
        /// in the list is given the list as it is now and its place in it. Otherwise the list is left as it is.
        /// </summary>
        internal static void Link(List<object> items)
        {
            bool reads = false;
            for (int i = 0; i < items.Count && !reads; i++) reads = items[i] is RefinedValue { Type.ReadsNeighbours: true };
            if (!reads) return;
            var row = new object[items.Count];
            for (int i = 0; i < row.Length; i++) row[i] = items[i] is RefinedValue value ? value.InRow(row, i) : items[i];
            for (int i = 0; i < row.Length; i++) items[i] = row[i];
        }

        /// <summary>Reads <c>.ahead</c> or <c>.behind</c> of <paramref name="value"/>: its neighbour, or null past the end.</summary>
        internal static object Read(RefinedValue value, string name)
        {
            if (value.Row == null)
                throw new KScriptException(NotInList(value.Type.Name, RootOf(value.Type).Name, name), ErrorTypes.Value);
            int at = value.Index + (name == Ahead ? 1 : -1);
            return at >= 0 && at < value.Row.Length ? value.Row[at] : null;
        }

        /// <summary>The type at the top of <paramref name="type"/>'s with chain: the list type its neighbours are typed as.</summary>
        internal static RefinedType RootOf(RefinedType type)
        {
            while (type.BaseRefinement != null) type = type.BaseRefinement;
            return type;
        }

        /// <summary>The first of .ahead and .behind a method's code reads, for the words when it can't: "behind".</summary>
        public static string FirstRead(MarkupElement method)
        {
            string text = string.Join("\n", Texts(method));
            Match found = Mention.Match(text);
            return found.Success ? found.Value.TrimStart('.') : Behind;
        }

        private static IEnumerable<string> Texts(MarkupElement method)
        {
            foreach (MarkupAttribute attribute in method.Attributes) yield return attribute.ValueText;
            foreach (MarkupNode child in method.Children)
            {
                if (child is MarkupText text) yield return text.Value;
                if (child is MarkupElement element) foreach (string inner in Texts(element)) yield return inner;
            }
            foreach (MarkupElement block in method.FunctionBlocks)
                foreach (string inner in Texts(block)) yield return inner;
        }

        /// <summary>The check's words for <c>BackspaceEntry('&lt;')-&gt;undoes()</c>: the value was made on its own, so the method's neighbour isn't there.</summary>
        public static string MadeAlone(string method, string type, string root, string name) =>
            $"->{method}() reads .{name}, but this {type} was made on its own, not read into a typed list, so it has no neighbours. "
            + $"A value knows its neighbours when its list is typed, such as $labels as {root}[], or a {root}[] parameter, field or variable.";

        /// <summary>The run's words for a value made on its own (MicrowaveButton('[3]')) whose method reads a neighbour.</summary>
        public static string NotInList(string type, string root, string name) =>
            $"This {type} has no .{name}: it wasn't read into a typed list. A value knows its neighbours when its list is typed, "
            + $"such as $labels as {root}[], or a {root}[] parameter, field or variable.";

        /// <summary>The words for .ahead read anywhere but the methods of the value's own types (<c>$button.ahead</c>, a loop, another type).</summary>
        public static string NotRead(string root, string name) =>
            $".{name} is read inside {root}'s own methods, such as fn next(): {root}? => .{name}, where a value knows the list it was read into.";

        /// <summary>
        /// Stops a read of <c>.ahead</c> or <c>.behind</c> outside the methods of <paramref name="value"/>'s types, as the
        /// check does: there the run may not have kept them, so they are only read where it always has.
        /// </summary>
        internal static void Guard(RefinedValue value, string name, Scope scope)
        {
            RefinedType root = RootOf(value.Type);
            if (scope.TryGet("this", out object self) && self is RefinedValue own && RootOf(own.Type) == root) return;
            throw new KScriptException(NotRead(root.Name, name), ErrorTypes.Name);
        }
    }
}

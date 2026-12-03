namespace KScript.Syntax.Markup
{
    /// <summary>
    /// The built-in Mask a type extends to become a shape for <c>-&gt;shapes(like:)</c>:
    /// <c>type Tree extends Mask { layout: ```text ... ``` symbols: { ... } }</c>. The run, the checker and the editor
    /// all read the contract and its wording here.
    /// </summary>
    public static class MaskContract
    {
        public const string Contract = "Mask";
        public const string Layout = "layout";
        public const string Symbols = "symbols";

        public static readonly string Description =
            "A shape you draw, for ->shapes(like:): its layout is a picture, one character a cell, and its symbols say what each character matches.";

        public static bool IsMaskType(MarkupElement type) =>
            type?.Name == "type" && type.GetAttributeValue("extends")?.Trim() == Contract;

        /// <summary>The members a type that extends Mask hasn't written: layout, symbols, or both.</summary>
        public static string Needs(string type, IReadOnlyCollection<string> missing) =>
            $"{type} extends Mask, so it needs {string.Join(" and ", missing)}: layout: ```text ... ``` draws the shape, and symbols: {{ ... }} says what each character matches.";

        public static string Unmapped(string symbol) =>
            $"The mask's layout has '{symbol}', but its symbols don't say what it matches. Add it to symbols, such as '{symbol}': null for anything.";

        public static string NotAMask(string what, string taker = "like:") =>
            $"{taker} takes a mask, a type that extends Mask (type Tree extends Mask {{ layout: ... symbols: ... }}), not {what}.";
    }
}

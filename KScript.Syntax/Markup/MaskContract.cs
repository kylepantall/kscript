namespace KScript.Syntax.Markup
{
    /// <summary>
    /// The built-in Mask a type extends to become a shape for <c>-&gt;shapes(Tree)</c>:
    /// <c>type Tree extends Mask { layout: ```text ... ``` }</c>. The run, the checker and the editor
    /// all read the contract and its wording here.
    /// </summary>
    public static class MaskContract
    {
        public const string Contract = "Mask";
        public const string Layout = "layout";
        public const string Symbols = "symbols";

        public static readonly string Description =
            "A shape you draw, for ->shapes(): its layout is a picture, one character a cell, or a regex that reads cells along a row. In a picture each character matches a cell holding the same character, and symbols says what any other ones match.";

        public static bool IsMaskType(MarkupElement type) =>
            type?.Name == "type" && type.GetAttributeValue("extends")?.Trim() == Contract;

        /// <summary>A type that extends Mask without a layout.</summary>
        public static string Needs(string type) =>
            $"{type} extends Mask, so it needs a layout: layout: ```text ... ``` draws the shape, one character a cell, or layout: /#+/ reads cells along a row.";

        public static readonly string SymbolsHelp = "What a layout character matches, when it is not itself: a value, a regex, a fn(cell), same for cells that all hold one value, or any for a cell that isn't part of the shape.";

        /// <summary>The word a symbol maps to for a cell that isn't part of the shape.</summary>
        public const string Any = "any";

        /// <summary>What <c>any</c> means as a symbol's value.</summary>
        public static readonly string AnyHelp = "Not part of the shape. Can hold anything, and can hang over the edge.";

        /// <summary>The word a symbol maps to for cells that must all hold one value.</summary>
        public const string Same = "same";

        /// <summary>What <c>same</c> means as a symbol's value.</summary>
        public static readonly string SameHelp = "Every cell drawn with this character holds one value, and a different same character holds a different one. same(/[a-z]/) narrows what that value can be.";

        public static readonly string SameTakesOne = "same takes one thing the cells must fit as well: same(/[a-z]/), same('x') or same(fn(cell) => ...).";

        public static readonly string SameQuoted = "Write same without quotes: 'same' matches a cell holding the text same.";

        /// <summary>The flag that stamps a mask again and again over the input.</summary>
        public const string Repeated = "repeated";

        /// <summary>The argument that names the input cells that fit anything.</summary>
        public const string Blank = "blank";

        public static readonly string RepeatedIsForMasks = "repeated is for a mask: ->shapes(Checker, repeated).";

        public static readonly string BlankInSymbols = "blank: goes on the call, because it describes the input: ->shapes(Tree, blank: '?').";

        public static readonly string RegexLayoutNoSymbols = "A regex layout has no characters to give meanings to. Name a part with (?<name>...) instead.";

        public static readonly string RepeatedRegexOneRow = "repeated with a regex layout reads one row, and this has several. Call ->shapes() on each line: $text->lines()->map(fn(line) => $line->shapes(Instructions, repeated)).";

        public static string MaskNotRegex(string method, string mask) => $"->{method}() takes a regex. To look for a mask, write ->shapes({mask}).";


        /// <summary>The ->shapes() call with nothing in its brackets.</summary>
        public static readonly string NameOne = "->shapes() needs a mask or a shape: ->shapes(Tree), or ->shapes(square, of: '#') (square, rectangle, line or circle; name several to find them all).";

        public static string NotAMask(string what, string taker = "->shapes()") =>
            $"{taker} takes a mask, a type that extends Mask (type Tree extends Mask {{ layout: ... }}), not {what}.";

        public static readonly string LikeRemoved = "like: was removed. Write the mask first: ->shapes(Tree), or ->shapes(Tree, rotated).";

        public static readonly string NoMasks = "Name at least one mask: ->shapes([Block, Ell]).";

        public static readonly string EmptyLayout = "The layout is empty. Draw the shape, one character a cell.";

        public static readonly string MixedInput =
            "->shapes() looks through text, a list of values (one row), a grid (a list of rows) or a 3D list (a list of grids), with the same depth all the way through.";

        public static string SymbolsNotAMap(string what) =>
            $"A mask's symbols is a map from a character of its layout to what it matches, not {what}.";

        public static readonly string OnlyMembers = "A mask holds only layout, symbols and methods.";

        public static readonly string LayoutIsText = "layout is a text block (layout: ```text ... ```, one character a cell) or a regex (layout: /#+/).";

        public static readonly string TabInLayout = "A tab is not a cell. Use one character per cell.";

        public static readonly string NullIsAny = "null was renamed to any: '.': any is a cell that isn't part of the shape.";

        public static string WithColon(string member) => $"Write {member}: with a colon. A mask's members are written {member}: ...";

        public static string LayerRows(int layer, int rows, int firstRows) =>
            $"Layer {layer} has {rows} {(rows == 1 ? "row" : "rows")} and layer 1 has {firstRows}. Every layer of a mask has the same number of rows.";

        public static string OneCharacter(string symbol) => $"A symbol is one character, so '{symbol}' can't be in the layout.";

        public static string ListedTwice(string symbol) => $"'{symbol}' is listed twice.";

        public static string NotInLayout(string symbol) => $"The layout has no '{symbol}'.";

        public static string AlreadyItself(string symbol) => $"'{symbol}' already matches '{symbol}'.";


        public static string AllAny(string type) => $"Every character of {type}'s layout is any, so it would match everywhere.";

        public static string TooManyDimensions(string type, int layers, int dimensions, int rows = 1) =>
            layers > 1
                ? $"{type} has {layers} layers, and this is {(dimensions == 1 ? "one row" : "one grid")}."
                : $"{type} has {rows} rows, and this is one row.";
    }
}

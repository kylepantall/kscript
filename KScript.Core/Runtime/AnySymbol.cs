namespace KScript.Runtime
{
    /// <summary>
    /// <c>any</c> in a mask's symbols (<c>{ '.': any }</c>): the cell isn't part of the shape, so it can hold anything,
    /// hang over the edge of the input, and is left out of a match's points.
    /// </summary>
    public sealed class AnySymbol
    {
        public static readonly AnySymbol Instance = new AnySymbol();

        private AnySymbol() { }

        public override string ToString() => KScript.Syntax.Markup.MaskContract.Any;
    }
}

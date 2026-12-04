namespace KScript.Runtime
{
    /// <summary>
    /// <c>same</c> in a mask's symbols (<c>{ x: same }</c>): every cell drawn with that character holds one value, and
    /// two characters that are both <c>same</c> hold different values. <c>same(/[a-z]/)</c> narrows it: each of those
    /// cells must fit the regex too. Called like a function, it gives the narrowed symbol.
    /// </summary>
    public sealed class SameSymbol : ICallable
    {
        public static readonly SameSymbol Plain = new SameSymbol(null);

        private SameSymbol(object narrowed) => Narrowed = narrowed;

        /// <summary>What each cell must fit as well (a value, a regex or a fn(cell)), or null for anything.</summary>
        public object Narrowed { get; }

        public string Name => KScript.Syntax.Markup.MaskContract.Same;

        public object Call(CallContext call)
        {
            if (Narrowed != null || call.Args.Count != 1 || call.Named.Count > 0)
                throw call.Error(KScript.Syntax.Markup.MaskContract.SameTakesOne, ErrorTypes.Argument);
            object what = Values.Unwrap(call.Args[0]);
            if (what is null or AnySymbol or SameSymbol)
                throw call.Error(KScript.Syntax.Markup.MaskContract.SameTakesOne, ErrorTypes.Argument);
            return new SameSymbol(what);
        }

        public override string ToString() => Narrowed == null ? Name : $"{Name}({Values.Describe(Narrowed)})";
    }
}

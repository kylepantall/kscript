using KScript.Syntax.Markup;
using KScript.Syntax;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        /// <summary>Loops and branches that only repeat or choose what they hold, so it still belongs to the element around them.</summary>
        private static readonly HashSet<string> PassThrough = new(StringComparer.OrdinalIgnoreCase) { "for", "if", "elseif", "else", "while" };

        /// <summary>
        /// The element an element is placed in, looking through loops and branches: an Item in a for in a List is
        /// inside the List, as it is when the document is drawn.
        /// </summary>
        private static MarkupElement OwningParent(MarkupElement e)
        {
            MarkupElement parent = e.Parent;
            while (parent != null && PassThrough.Contains(ElementInfo.BareName(parent.Name))) parent = parent.Parent;
            return parent;
        }
    }
}

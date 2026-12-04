using KScript.Metadata;
using KScript.Syntax.Text;

namespace KScript.Syntax.Markup
{
    /// <summary>
    /// A statement such as <c>locale(set: $code)</c> written inside an XML <c>&lt;do&gt;</c>: the call names a statement
    /// (an element), as it does on a line of a .kscript file, so it runs that element and not the command of the
    /// same name (<c>@locale()</c>). This reads it the way the .kscript parser reads the line, into the element the XML
    /// form would write (<c>&lt;locale set="$code" /&gt;</c>). The runtime and the editor both call it, so they agree.
    /// </summary>
    public static class StatementElements
    {
        /// <summary>
        /// The element a statement in <paramref name="text"/> names, or null when it is a call of something else. The
        /// statement is <paramref name="node"/>, a bare call (<c>name(...)</c>) whose name <paramref name="lookup"/>
        /// knows as an element; the caller has already checked that no function or variable has that name. The
        /// element's spans are positions in the document, as if it had been written there.
        /// </summary>
        public static MarkupElement Read(DecodedText text, ExprNode node, Func<string, ElementInfo> lookup)
        {
            if (text == null || node is not CallNode { Callee: IdentifierNode id } || id.Name.Length == 0 || !char.IsLower(id.Name[0])) return null;
            if (lookup(id.Name) is not ElementInfo info) return null;
            int start = node.Span.Start, end = node.Span.End;
            if (start < 0 || end > text.Value.Length || end <= start) return null;

            // Spans can only be document positions when the statement was written without entities (&amp;) in it.
            int sourceStart = text.ToSource(start);
            for (int i = start; i < end; i++)
            {
                if (text.ToSource(i) != sourceStart + (i - start)) return null;
            }

            MarkupDocument parsed = CodeParser.Parse(new string(' ', sourceStart) + text.Value.Substring(start, end - start));
            if (parsed.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)) return null;
            if (parsed.RootElements.SingleOrDefault()?.ChildElements.SingleOrDefault() is not MarkupElement e || e.Name != id.Name) return null;
            e.Parent = null;
            CodeArguments.Normalise(e, info);
            return e;
        }
    }
}

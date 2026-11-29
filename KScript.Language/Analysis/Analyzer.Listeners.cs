using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// <c>listener for OrderPlaced { }</c> and a job's <c>listens_to</c> in the checker: the event they name, and
    /// listener functions that each take the event, as KScript.Queue's runtime requires.
    /// </summary>
    public sealed partial class Analyzer
    {
        private void CheckListeners()
        {
            if (catalog.GetElement("listener")?.Role != ElementRole.Listener) return;
            bool code = result.Markup.Syntax == SourceSyntax.Code;
            foreach (MarkupElement e in result.Markup.DescendantElements().Where(x => IsKScriptElementName(x, "listener")))
            {
                if (e.Parent is MarkupElement parent && parent != result.Markup.RootElements.FirstOrDefault())
                {
                    Report(e.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MisplacedElement,
                        code ? "A listener goes at the top level of a file, not inside a block." : "<listener> must be a direct child of <kscript>.");
                }
                MarkupAttribute forAttr = e.GetAttribute("for");
                string name = forAttr?.ValueText?.Trim();
                if (string.IsNullOrEmpty(name)) continue;
                CheckEventName(forAttr, name);

                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (MarkupElement child in e.ChildElements)
                {
                    if (!IsKScriptElementName(child, "fn"))
                    {
                        Report(child.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MisplacedElement,
                            code ? $"listener for {name} {{ }} holds fn listeners only, not {child.Name}." : $"<listener> holds <fn> elements only, not <{child.Name}>.");
                        continue;
                    }
                    MarkupAttribute nameAttr = child.GetAttribute("name");
                    string fn = nameAttr?.ValueText?.Trim();
                    if (string.IsNullOrEmpty(fn)) continue;
                    if (!seen.Add(fn))
                        Report(TrimmedSpan(nameAttr.Value), DiagnosticSeverity.Error, DiagnosticCodes.DuplicateDeclaration, $"The {name} listener has '{fn}' twice. Keep one.");
                    int count = child.GetAttribute("params")?.Value is DecodedText ps ? ParseParameters(ps, report: false).Count : 0;
                    if (count != 1)
                        Report(TrimmedSpan(nameAttr.Value), DiagnosticSeverity.Error, DiagnosticCodes.ArgumentCount, $"A listener takes the event and nothing else: fn {fn}(event: {name}).");
                }
            }
            foreach (MarkupElement job in result.Markup.DescendantElements().Where(IsJobElement))
            {
                if (job.GetAttribute("listens_to") is MarkupAttribute listensTo && listensTo.ValueText?.Trim() is string name && name.Length > 0)
                    CheckEventName(listensTo, name);
            }
        }

        /// <summary>The event a listener or a job's listens_to names: a type this file declares or imports.</summary>
        private void CheckEventName(MarkupAttribute attribute, string name)
        {
            TextSpan span = TrimmedSpan(attribute.Value);
            Symbol symbol = result.RootScope.Lookup(name, int.MaxValue);
            if (symbol?.Shape?.Type == KType.Type) result.References.Add(new SymbolReference(symbol, span, false, false));
            else Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"There's no event called {name}. Declare it with event {name} {{ }} (in events/), and import it here.");
        }
    }
}

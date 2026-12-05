using System.Text.RegularExpressions;
using KScript.Language.Analysis;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    /// <summary>
    /// Components in a script: the component types declared here or imported, offered as statements where they can
    /// draw (<c>NoteCard(title: $1)</c> in a window), their inputs as named arguments, and the surfaces after
    /// <c>fn render(</c>. Statements of a surface's package are offered only on that surface.
    /// </summary>
    public sealed partial class LanguageService
    {
        private string ElementPackageOf(string element) => Catalog.GetElement(element)?.Package;

        /// <summary>The component types visible at <paramref name="offset"/>: declared in this file or in a file it imports.</summary>
        private IEnumerable<(string Name, MarkupElement Type)> ScriptComponents(DocumentAnalysis analysis, int offset)
        {
            if (analysis.Markup.Syntax != SourceSyntax.Code || analysis.Kind != DocumentKind.Script) yield break;
            Scope scope = analysis.ScopeAt(offset);
            var parsed = new Dictionary<string, MarkupDocument>(StringComparer.Ordinal);
            foreach (Symbol s in scope.VisibleAt(offset).Where(s => s.IsTypeDeclaration && s.Name.Length > 0 && char.IsUpper(s.Name[0])).GroupBy(s => s.Name).Select(g => g.First()))
            {
                MarkupElement type = ComponentTypeOf(analysis, s, parsed);
                if (type != null) yield return (s.Name, type);
            }
        }

        private MarkupElement ComponentTypeOf(DocumentAnalysis analysis, Symbol s, Dictionary<string, MarkupDocument> parsed)
        {
            MarkupDocument doc = analysis.Markup;
            if (s.SourcePath != null)
            {
                if (!parsed.TryGetValue(s.SourcePath, out doc))
                {
                    string text = Files.ReadText(s.SourcePath);
                    doc = text == null ? null : MarkupParser.Parse(new SourceText(text), MarkupParser.KindFromPath(s.SourcePath), s.SourcePath);
                    parsed[s.SourcePath] = doc;
                }
            }
            MarkupElement type = doc == null ? null : ComponentScript.FindType(doc, s.Name);
            return type != null && type.GetAttributeValue("name")?.Trim() == s.Name && !ComponentScript.IsNestedDeclaration(type) ? type : null;
        }

        /// <summary>The components a statement inside <paramref name="parent"/> can draw, as statements with their required inputs.</summary>
        private List<CompletionItem> ComponentStatementItems(DocumentAnalysis analysis, MarkupElement parent, int offset, TextSpan replace)
        {
            var items = new List<CompletionItem>();
            string surface = ComponentScript.SurfaceAt(parent, ElementPackageOf);
            foreach ((string name, MarkupElement type) in ScriptComponents(analysis, offset))
            {
                // A component's own renders don't draw itself.
                if (parent != null && parent.Ancestors().Prepend(parent).Contains(type)) continue;
                var surfaces = ComponentScript.RenderSurfaces(type, ElementPackageOf).ToList();
                if (surface != null && !surfaces.Contains(surface)) continue;
                var inputs = TemplateContracts.Inputs(type).ToList();
                int n = 1;
                // The snippet asks for each input the construct block gives no default.
                string args = string.Join(", ", TypeBody.Inputs(type).Where(f => f.GetAttribute("default") == null && f.GetAttribute("optional") == null)
                    .Select(f => f.GetAttributeValue("name")?.Trim()).Where(name => !string.IsNullOrEmpty(name) && !name.EndsWith('?'))
                    .Select(name => $"{name}: ${{{n++}:{name}}}"));
                bool slot = type.ChildElements.Where(ComponentScript.IsRender).Any(HoldsSlot);
                items.Add(new CompletionItem
                {
                    Label = name,
                    Kind = CompletionKind.Element,
                    Detail = "component",
                    Documentation = $"Draws the component {name}." + (inputs.Count > 0 ? " Inputs: " + string.Join(", ", inputs.Select(i => i.Name + (i.Required ? string.Empty : "?"))) + "." : string.Empty)
                        + (surfaces.Count > 0 ? " Renders for " + string.Join(", ", surfaces) + "." : string.Empty),
                    InsertText = $"{name}({args})" + (slot ? " {\n\t$0\n}" : string.Empty),
                    IsSnippet = true,
                    ReplaceSpan = replace,
                    SortText = "0" + name,
                });
            }
            return items;
        }

        private static bool HoldsSlot(MarkupElement e) => e.ChildElements.Any(c => c.Name == ComponentScript.SlotElement || HoldsSlot(c));

        /// <summary>The inputs of a component written as a statement, as named arguments, or null when the element isn't one.</summary>
        private List<CompletionItem> ComponentInputCompletions(DocumentAnalysis analysis, MarkupElement e, int start, int offset)
        {
            if (Catalog.GetElement(e.Name) != null || e.Name.Length == 0 || !char.IsUpper(e.Name[0])) return null;
            MarkupElement type = ScriptComponents(analysis, offset).FirstOrDefault(c => c.Name == e.Name).Type;
            if (type == null) return null;
            var items = new List<CompletionItem>();
            foreach ((string name, bool required) in TemplateContracts.Inputs(type).Append(("id", false)))
            {
                if (e.Attributes.Any(a => a.Name.Replace('-', '_') == name && a.NameSpan.Start != start)) continue;
                items.Add(new CompletionItem
                {
                    Label = name,
                    Kind = CompletionKind.Attribute,
                    Detail = name == "id" ? "keeps the component's state with its item" : required ? "required input" : "input",
                    InsertText = name + ": $1",
                    IsSnippet = true,
                    ReplaceSpan = TextSpan.FromBounds(start, offset),
                    SortText = (required ? "0" : name == "id" ? "2" : "1") + name,
                });
            }
            return items;
        }

        /// <summary>
        /// True when an element of another surface's package doesn't fit inside <paramref name="parent"/>: a window's
        /// elements in a document or a terminal render, a document's in a window. Outside any render or surface element
        /// (a plain function, the top of a script) every surface's elements fit.
        /// </summary>
        private bool OtherSurface(ElementInfo e, MarkupElement parent)
        {
            string own = ComponentScript.SurfaceOfElement(e.Package);
            if (own == null) return false;
            string here = ComponentScript.SurfaceAround(parent, ElementPackageOf, out _);
            return here != null && here != own;
        }

        private static readonly Regex RenderSurfaceBefore = new Regex(@"\bfn\s+render\(\s*(\w*)$", RegexOptions.Compiled);

        /// <summary>The surfaces after <c>fn render(</c> in a component: window, terminal or document.</summary>
        private List<CompletionItem> RenderSurfaceCompletions(DocumentAnalysis analysis, int offset)
        {
            if (analysis.Markup.Syntax != SourceSyntax.Code) return null;
            string text = analysis.Source.Text;
            int lineStart = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;
            Match m = RenderSurfaceBefore.Match(text, lineStart, offset - lineStart);
            if (!m.Success) return null;
            MarkupElement at = analysis.Markup.FindElementAt(m.Index);
            MarkupElement type = at?.Name == "fn" ? at.Parent : at;
            if (!ComponentScript.IsComponentType(type)) return null;
            TextSpan replace = TextSpan.FromBounds(m.Groups[1].Index, offset);
            return new[] { ComponentScript.Window, ComponentScript.Terminal, ComponentScript.Document }.Select((surface, i) => new CompletionItem
            {
                Label = surface,
                Kind = CompletionKind.Value,
                Detail = "surface",
                Documentation = $"This render draws the component in {ComponentScript.SurfacePhrase(surface)}.",
                ReplaceSpan = replace,
                SortText = i.ToString(),
            }).ToList();
        }
    }
}

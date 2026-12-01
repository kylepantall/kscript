using KScript.Language.Analysis;
using KScript.Language.Catalog;
using KScript.Language.Rules;
using KScript.Syntax.Markup;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    /// <summary>
    /// Editor features over an analysed document: completion, hover, signature help, navigation, rename, outline,
    /// semantic highlighting and quick fixes. Everything works on offsets; the language server converts to LSP.
    /// </summary>
    public sealed partial class LanguageService
    {
        public LanguageService(LanguageCatalog catalog = null, IFileSystem files = null)
        {
            Catalog = catalog ?? LanguageCatalog.Default;
            Files = files ?? DiskFileSystem.Instance;
        }

        public LanguageCatalog Catalog { get; }
        public IFileSystem Files { get; }

        /// <summary>
        /// The editor command that opens the docs for a name (the VS Code extension's <c>kscript.openDocs</c>), or null
        /// when the editor has none. When set, hovers on commands and methods end with an "Open docs" link.
        /// </summary>
        public string DocsCommand { get; set; }

        public DocumentAnalysis Analyze(string text, string path, DocumentKind? kind = null, DocumentRules rules = null) => Analyzer.Analyze(text, path, Files, Catalog, kind, rules);

        #region Cursor context

        /// <summary>Where the cursor is, in markup and expression terms.</summary>
        internal sealed class Cursor
        {
            public int Offset;
            public MarkupElement TagElement;
            public bool InStartTag;
            public bool InElementName;
            public bool InEndTagName;
            public MarkupAttribute Attribute;
            public bool InAttributeName;
            public bool InAttributeValue;
            public ExpressionRegion Region;
            public int LocalIndex = -1;
            public bool InCode;
        }

        internal static Cursor Locate(DocumentAnalysis analysis, int offset)
        {
            Cursor c = new Cursor { Offset = offset };
            var markup = analysis.MarkupAt(offset);
            bool code = markup.Syntax == SourceSyntax.Code;

            foreach (MarkupElement e in markup.DescendantElements())
            {
                // A .kscript statement has no closing '>': a value that ends the line (a: |) is still inside it.
                bool inStart = offset > e.StartTagSpan.Start && (offset < e.StartTagSpan.End || (offset == e.StartTagSpan.End
                    && (!e.StartTagClosed || (code && e.Attributes.Any(a => a.Value.SourceSpan.End == offset)))))
                    // Inside a block function's { } the caret is in one of its statements, not in this one's expression.
                    && !e.FunctionBlocks.Any(b => b.ContentSpan.Start <= offset && offset <= b.ContentSpan.End);
                if (inStart)
                {
                    c.TagElement = e;
                    c.InStartTag = true;
                    c.InElementName = offset >= e.NameSpan.Start && offset <= e.NameSpan.End;
                    foreach (MarkupAttribute a in e.Attributes)
                    {
                        // An attribute a keyword implies (a field's type after ':', or <if $ready>'s test) has no name to complete.
                        if (offset >= a.NameSpan.Start && offset <= a.NameSpan.End && (a.NameSpan.Length > 0 || a.Value == null || !(code || a.IsShorthand)))
                        {
                            c.Attribute = a;
                            c.InAttributeName = true;
                        }
                        else if (a.Value != null && offset >= a.Value.SourceSpan.Start && offset <= a.Value.SourceSpan.End)
                        {
                            c.Attribute = a;
                            c.InAttributeValue = true;
                        }
                    }
                }
                else if (e.EndNameSpan.HasValue && offset >= e.EndNameSpan.Value.Start && offset <= e.EndNameSpan.Value.End)
                {
                    c.TagElement = e;
                    c.InEndTagName = true;
                }
            }

            ExpressionRegion region = analysis.RegionAt(offset);
            if (region != null && code && c.InStartTag && !c.InAttributeName && !c.InAttributeValue && region.Element == c.TagElement)
            {
                // A .kscript statement such as y = @round(1) is all start tag: inside it, the cursor is in its expression.
                c.InStartTag = false;
                c.InElementName = false;
            }
            if (region != null && (!c.InStartTag || c.InAttributeValue))
            {
                c.Region = region;
                c.LocalIndex = region.Source.FromSource(offset);
                c.InCode = c.LocalIndex >= 0 && region.CodeSpans.Any(s => c.LocalIndex >= s.Start && c.LocalIndex <= s.End);
            }
            return c;
        }

        /// <summary>The innermost expression node at a local index in a region.</summary>
        /// <summary>
        /// The smallest node at <paramref name="index"/>; of nodes with the same span (an argument, the item function
        /// it holds and that function's body, as in ->split(.is_empty())), the innermost.
        /// </summary>
        internal static ExprNode NodeAt(ExpressionRegion region, int index) =>
            region.Nodes.SelectMany(n => n.DescendantsAndSelf())
                  .Select((n, order) => (n, order))
                  .Where(x => x.n.Span.Start <= index && index <= x.n.Span.End)
                  .OrderBy(x => x.n.Span.Length).ThenByDescending(x => x.order)
                  .Select(x => x.n)
                  .FirstOrDefault();

        internal TypeShape InferAt(DocumentAnalysis analysis, ExpressionRegion region, ExprNode node) =>
            new TypeInference(Catalog, analysis).Infer(node, region);

        #endregion
    }
}

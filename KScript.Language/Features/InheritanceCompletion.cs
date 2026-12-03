using KScript.Language.Analysis;
using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    public sealed partial class LanguageService
    {
        private static readonly System.Text.RegularExpressions.Regex ExtendsBeforeCaret =
            new(@"\G(?:\([^()]*\))?\s+extends\s+(?=\w*$)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private List<CompletionItem> InheritanceCompletionsAt(DocumentAnalysis analysis, int offset)
        {
            if (offset == 0 || analysis.Kind != DocumentKind.Script || analysis.MarkupAt(offset) != analysis.Markup)
                return null;

            MarkupElement declaration = analysis.Markup.FindElementAt(offset - 1);
            if (declaration?.Name is not ("type" or "model" or "error") || offset > declaration.StartTagSpan.End)
                return null;

            bool model = declaration.Name == "model";
            string text = analysis.Source.Text;
            MarkupAttribute attribute = declaration.GetAttribute(model ? "with" : "extends");
            int start, end;
            string written;
            if (attribute?.Value is DecodedText value)
            {
                start = value.SourceSpan.Start;
                end = value.SourceSpan.End;
                written = value.Value;
                // model Note extends ‸ {: the empty list starts after the caret, at the brace.
                if (written.Trim().Length == 0 && offset <= start && string.IsNullOrWhiteSpace(text.Substring(offset, start - offset)))
                    start = end = offset;
            }
            else if (analysis.Markup.Syntax == SourceSyntax.Code && declaration.GetAttribute("name")?.Span.End is int nameEnd && nameEnd <= offset
                && ExtendsBeforeCaret.Match(text, nameEnd, offset - nameEnd) is { Success: true } keyword)
            {
                // model Note extends ‸ before any base is written.
                start = end = keyword.Index + keyword.Length;
                written = string.Empty;
            }
            else
                return null;

            if (offset < start || offset > end &&
                (analysis.Markup.Syntax != SourceSyntax.Code || !text.AsSpan(end, offset - end).Trim().IsEmpty))
                return null;

            int wordStart = Math.Max(start, WordStart(text, offset));
            int wordEnd = offset;
            while (wordEnd < end && Lexer.IsIdentChar(text[wordEnd])) wordEnd++;
            TextSpan replace = TextSpan.FromBounds(wordStart, wordEnd);
            var previous = Lexer.Tokenize(text, start, wordStart);
            if (previous.Count != 0
                && (!model || (!previous[^1].Is("[") && !previous[^1].Is(","))
                    || previous.Count(t => t.Is("(")) != previous.Count(t => t.Is(")"))))
                return null;

            IEnumerable<Symbol> available = analysis.ScopeAt(offset).VisibleAt(offset)
                .Where(s => s.DeclaringElement != declaration && (s.SourcePath != null || s.DeclarationSpan.Start < declaration.Span.Start));
            if (declaration.Name == "error")
            {
                var names = available.Where(s => s.Shape.Type == KType.ErrorType).Select(s => s.Name)
                    .Concat(Runtime.ErrorTypes.BuiltIn.Keys).ToHashSet(StringComparer.Ordinal);
                return ErrorTypeCompletions(analysis, offset, replace).Where(item => names.Contains(item.Label)).ToList();
            }

            if (analysis.DeclaredTypes.TryGetValue(declaration, out TypeShape shape) && shape.RefinementBase != null)
                return new List<CompletionItem>();

            var entries = new List<CompletionItem>();
            if (!model)
            {
                entries.Add(new CompletionItem
                {
                    Label = ComponentScript.Contract,
                    Kind = CompletionKind.Value,
                    Detail = "web component contract",
                    ReplaceSpan = replace,
                    SortText = "0" + ComponentScript.Contract,
                });
                entries.Add(new CompletionItem
                {
                    Label = MaskContract.Contract,
                    Kind = CompletionKind.Value,
                    Detail = "a shape for ->shapes(like:)",
                    Documentation = MaskContract.Description,
                    ReplaceSpan = replace,
                    SortText = "0" + MaskContract.Contract,
                });
            }

            var chosen = new HashSet<string>(StringComparer.Ordinal);
            if (model && Data.ModelComposition.TryReadBases(written, out var bases, out _))
                chosen.UnionWith(bases.Select(b => b.Name));
            else if (model)
            {
                // An unfinished list can still have complete bases to its left.
                int depth = 0;
                foreach (Token token in previous)
                {
                    if (token.Is("(")) depth++;
                    else if (token.Is(")")) depth--;
                    else if (depth == 0 && token.Kind == TokenKind.Identifier) chosen.Add(token.Text);
                }
            }
            chosen.Remove(text.Substring(wordStart, wordEnd - wordStart));

            foreach (Symbol symbol in available.Where(s => s.Shape.Type == KType.Type
                && s.Shape.Instance is { Type: KType.Map, RefinementBase: null }
                && (model || s.Shape.Instance.Signatures.Count > 0)
                && !chosen.Contains(s.Name)))
            {
                entries.Add(new CompletionItem
                {
                    Label = symbol.Name,
                    Kind = CompletionKind.Value,
                    Detail = model ? "base type" : "type contract",
                    Documentation = SymbolMarkdown(analysis, symbol),
                    ReplaceSpan = replace,
                    SortText = "1" + symbol.Name,
                });
            }
            return entries;
        }
    }
}

using KScript.Language.Analysis;
using KScript.Language.Catalog;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;
using Group = System.Text.RegularExpressions.Group;

namespace KScript.Language.Features
{
    public sealed partial class LanguageService
    {
        private static readonly System.Text.RegularExpressions.Regex ParameterType =
            new System.Text.RegularExpressions.Regex(@"(?<![\w$'""])\$?[A-Za-z_]\w*\s*:\s*([A-Za-z_]\w*)");

        private static readonly HashSet<string> BuiltInTypeNames = new HashSet<string>(KType.Declarable.Append(KType.Any), StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Type names, built-in and declared: params="count: int", &lt;let type="uuid(v: 4)"&gt;, field types, and the
        /// types a &lt;type&gt; is named and built on (<c>type Admin with [User, Auditable]</c>).
        /// </summary>
        private static void AddTypeNameTokens(DocumentAnalysis analysis, List<SemanticToken> tokens)
        {
            HashSet<string> declared = new HashSet<string>(analysis.Symbols.Where(s => s.EnumValues != null || s.Shape?.Type == KType.Type).Select(s => s.Name), StringComparer.Ordinal);
            bool IsType(string name) => BuiltInTypeNames.Contains(name) || declared.Contains(name) || name is ComponentScript.Contract or ComponentScript.StyleContract or MaskContract.Contract;
            HashSet<string> errors = analysis.Symbols.Where(s => s.Shape?.Type == KType.ErrorType).Select(s => s.Name)
                .Concat(KScript.Runtime.ErrorTypes.BuiltIn.Keys).ToHashSet(StringComparer.Ordinal);
            bool code = analysis.Markup.Syntax == SourceSyntax.Code;

            foreach (MarkupElement e in analysis.Markup.DescendantElements())
            {
                if (e.Name == "fn" && e.GetAttribute("params")?.Value is DecodedText ps)
                {
                    foreach (System.Text.RegularExpressions.Match m in ParameterType.Matches(ps.Value))
                    {
                        Group g = m.Groups[1];
                        if (IsType(g.Value))
                        {
                            tokens.Add(new SemanticToken(ps.ToSource(new TextSpan(g.Index, g.Length)), SemanticTokenType.Type, SemanticTokenModifiers.None));
                        }
                    }
                }
                // A migration column's type (Field(type: string), AddField(type: int)) is coloured as a type too.
                if (e.Name is "let" or "set" or "state" or "const" or "field" && e.GetAttribute("type")?.Value is DecodedText type)
                {
                    AddTypeWords(type, IsType, tokens);
                }
                // A migration column's own type words include enum (Field(type: enum, values: [...])).
                if (e.Name is "Field" or "AddField" or "ChangeField" && e.GetAttribute("type")?.Value is DecodedText columnType)
                {
                    AddTypeWords(columnType, name => IsType(name) || KScript.Data.Migrations.ColumnSpec.KindOf(name) != null, tokens);
                }
                if (e.Name == "fn" && e.GetAttribute("returns")?.Value is DecodedText returns)
                {
                    AddTypeWords(returns, IsType, tokens);
                }
                if (e.Name is "type" or "error" or "model")
                {
                    MarkupAttribute inheritance = e.GetAttribute(e.Name == "model" ? "with" : "extends");
                    if (inheritance?.Value is DecodedText bases)
                    {
                        if (code && inheritance.NameSpan.Length > 0)
                            tokens.Add(new SemanticToken(inheritance.NameSpan, SemanticTokenType.Keyword, SemanticTokenModifiers.None));
                        AddTypeWords(bases, e.Name == "error" ? errors.Contains : IsType, tokens);
                    }
                }
                if (e.Name == "type")
                {
                    if (e.GetAttribute("with")?.Value is DecodedText with)
                    {
                        AddTypeWords(with, IsType, tokens);
                    }
                    if (e.GetAttribute("name")?.Value is DecodedText typeName)
                    {
                        AddTypeWords(typeName, IsType, tokens, SemanticTokenModifiers.Declaration);
                    }
                }
                if (e.Name == "enum" && e.GetAttribute("name")?.Value is DecodedText enumName)
                {
                    AddTypeWords(enumName, IsType, tokens, SemanticTokenModifiers.Declaration);
                }
            }
        }

        /// <summary>The type names in a type's text (<c>uuid(v: 4)[]?</c>, <c>User, Auditable</c>), skipping what's inside its arguments.</summary>
        private static void AddTypeWords(DecodedText text, Func<string, bool> isType, List<SemanticToken> tokens, SemanticTokenModifiers modifiers = SemanticTokenModifiers.None)
        {
            string s = text.Value;
            int depth = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '(')
                {
                    depth++;
                    continue;
                }
                if (c == ')')
                {
                    depth = Math.Max(0, depth - 1);
                    continue;
                }
                if (depth > 0 || !Lexer.IsIdentStart(c) || (i > 0 && Lexer.IsIdentChar(s[i - 1])))
                {
                    continue;
                }
                int end = i;
                while (end < s.Length && Lexer.IsIdentChar(s[end]))
                {
                    end++;
                }
                if (isType(s.Substring(i, end - i)))
                {
                    tokens.Add(new SemanticToken(text.ToSource(new TextSpan(i, end - i)), SemanticTokenType.Type, modifiers));
                }
                i = end - 1;
            }
        }

        /// <summary>
        /// Tokens for KScript expressions, page commands, component tags and live directives.
        /// The editor's XML/HTML grammar colours the surrounding markup.
        /// </summary>
        public List<SemanticToken> GetSemanticTokens(DocumentAnalysis analysis)
        {
            List<SemanticToken> tokens = new List<SemanticToken>();
            var bareQuoted = analysis.BareQuotedReferences;
            foreach (TextSpan span in bareQuoted)
                tokens.Add(new SemanticToken(span, SemanticTokenType.String, SemanticTokenModifiers.None));
            foreach (NamedColumn column in analysis.NamedColumns)
                tokens.Add(new SemanticToken(column.Span, SemanticTokenType.Property, SemanticTokenModifiers.None));
            var money = analysis.MoneyLiterals.Values.Distinct().ToDictionary(span => span.Start);
            Dictionary<int, SymbolReference> references = new Dictionary<int, SymbolReference>();
            foreach (SymbolReference r in analysis.References.Where(reference => !reference.InDocComment))
            {
                references.TryAdd(r.Span.Start, r);
            }

            foreach (ExpressionRegion region in analysis.Regions)
            {
                string text = region.Source.Value;
                List<ExprNode> nodes = region.Nodes.SelectMany(n => n.DescendantsAndSelf()).ToList();
                List<CastNode> casts = nodes.OfType<CastNode>().ToList();
                // _ => throw Validation "...": throw is a keyword there, and the name after it an error type.
                List<ThrowNode> throws = nodes.OfType<ThrowNode>().ToList();
                // The lexer returns one token for a quoted string or slash path. The parser has already
                // distinguished its executable parts from literal text (including SQL and escaped braces).
                HashSet<int> interpolated = new HashSet<int>();
                List<TextSpan> codeSpans = region.CodeSpans.Where(span => !bareQuoted.Contains(region.Source.ToSource(span))).ToList();
                foreach (LiteralNode literal in nodes.OfType<LiteralNode>().Where(l => l.Template?.Expressions.Any() == true))
                {
                    List<TemplateSegment> parts = literal.Template.Segments;
                    // Segment spans omit the opening quote. Unlike the literal node's span, they also
                    // exclude any parentheses around the literal, so this is the lexer's token start.
                    interpolated.Add(parts[0].Span.Start - (literal.Kind == LiteralKind.String ? 1 : 0));
                    foreach (TemplateSegment part in parts)
                    {
                        if (part.Kind == TemplateSegmentKind.Text)
                        {
                            tokens.Add(new SemanticToken(region.Source.ToSource(part.Span), SemanticTokenType.String, SemanticTokenModifiers.None));
                        }
                        else if (part.Node != null && !bareQuoted.Contains(region.Source.ToSource(part.Span)))
                        {
                            codeSpans.Add(part.Node.Span);
                        }
                    }
                }
                foreach (TextSpan code in codeSpans)
                {
                    List<Token> list = Lexer.Tokenize(text, code.Start, Math.Min(code.End, text.Length));
                    for (int i = 0; i < list.Count; i++)
                    {
                        Token t = list[i];
                        Token prev = i > 0 ? list[i - 1] : default;
                        Token next = i + 1 < list.Count ? list[i + 1] : default;
                        TextSpan span = region.Source.ToSource(t.Span);
                        if (money.TryGetValue(span.Start, out TextSpan amount))
                        {
                            tokens.Add(new SemanticToken(amount, SemanticTokenType.Number, SemanticTokenModifiers.None));
                            while (i + 1 < list.Count && region.Source.ToSource(list[i + 1].Span.Start) < amount.End) i++;
                            continue;
                        }

                        switch (t.Kind)
                        {
                            case TokenKind.Number:
                            case TokenKind.Duration:
                                tokens.Add(new SemanticToken(span, SemanticTokenType.Number, SemanticTokenModifiers.None));
                                break;
                            case TokenKind.String:
                                if (!interpolated.Contains(t.Span.Start))
                                {
                                    // A quoted value in a native type's form ('application/octet-stream', '/docs', '1.4.2') is coloured as a native.
                                    bool native = NativeLiterals.IsNative(t.Text); // the token's text is what is inside the quotes
                                    tokens.Add(new SemanticToken(span, SemanticTokenType.String, native ? SemanticTokenModifiers.Native : SemanticTokenModifiers.None));
                                }
                                break;
                            case TokenKind.SlashPath:
                            case TokenKind.FilePath:
                            case TokenKind.Email:
                            case TokenKind.Uuid:
                            case TokenKind.Url:
                                if (!interpolated.Contains(t.Span.Start))
                                {
                                    tokens.Add(new SemanticToken(span, SemanticTokenType.String, SemanticTokenModifiers.Native));
                                }
                                break;
                            case TokenKind.Regex:
                                tokens.Add(new SemanticToken(span, SemanticTokenType.Regexp, SemanticTokenModifiers.None));
                                break;
                            case TokenKind.Variable:
                            {
                                references.TryGetValue(span.Start + 1, out SymbolReference r);
                                tokens.Add(new SemanticToken(span, r?.Symbol.Kind == SymbolKind.Parameter ? SemanticTokenType.Parameter : SemanticTokenType.Variable,
                                    (r?.Symbol.IsConst == true ? SemanticTokenModifiers.Readonly : 0)
                                    | (r?.Symbol.Kind == SymbolKind.BuiltIn ? SemanticTokenModifiers.DefaultLibrary : 0)
                                    | (r?.IsDeclaration == true ? SemanticTokenModifiers.Declaration : 0)));
                                break;
                            }
                            case TokenKind.Command:
                            {
                                bool builtIn = Catalog.GetCommand(t.Text) != null && analysis.RootScope.Lookup(t.Text, int.MaxValue)?.Kind != SymbolKind.Function;
                                tokens.Add(new SemanticToken(span, SemanticTokenType.Function, builtIn ? SemanticTokenModifiers.DefaultLibrary : 0));
                                break;
                            }
                            case TokenKind.Identifier:
                                if (references.TryGetValue(span.Start, out SymbolReference literal) && literal.IsPatternLiteral)
                                {
                                    tokens.Add(new SemanticToken(span, SemanticTokenType.String, SemanticTokenModifiers.Native));
                                }
                                else if (t.Text == "throw" && throws.Any(n => n.Span.Start == t.Span.Start))
                                {
                                    tokens.Add(new SemanticToken(span, SemanticTokenType.Keyword, SemanticTokenModifiers.None));
                                }
                                else if (throws.Any(n => n.ErrorType != null && n.ErrorTypeSpan.Start == t.Span.Start))
                                {
                                    tokens.Add(new SemanticToken(span, SemanticTokenType.Type, SemanticTokenModifiers.None));
                                }
                                else if (prev.Text == "as" && casts.Any(c => c.TypeSpan.Start == t.Span.Start))
                                {
                                    tokens.Add(new SemanticToken(span, SemanticTokenType.Type, SemanticTokenModifiers.None));
                                }
                                else if (Lexer.Keywords.Contains(t.Text) || (t.Text == "as" && casts.Any(c => c.OperatorSpan.Start == t.Span.Start)))
                                {
                                    tokens.Add(new SemanticToken(span, SemanticTokenType.Keyword, SemanticTokenModifiers.None));
                                }
                                else if (prev.Is("->") || (prev.Is("!") && i >= 2 && list[i - 2].Is("->")))
                                {
                                    tokens.Add(new SemanticToken(span, SemanticTokenType.Method, SemanticTokenModifiers.DefaultLibrary));
                                }
                                else if (prev.Is(".") || prev.Is("?."))
                                {
                                    tokens.Add(new SemanticToken(span, SemanticTokenType.Property, SemanticTokenModifiers.None));
                                }
                                else if (next.Is(":"))
                                {
                                    tokens.Add(new SemanticToken(span, SemanticTokenType.Property, SemanticTokenModifiers.Key));
                                }
                                else if (next.Is("("))
                                {
                                    tokens.Add(new SemanticToken(span, analysis.RootScope.Lookup(t.Text, int.MaxValue)?.Kind == SymbolKind.Function ? SemanticTokenType.Function : SemanticTokenType.Method, SemanticTokenModifiers.None));
                                }
                                else if (next.Is("."))
                                {
                                    tokens.Add(new SemanticToken(span, SemanticTokenType.Namespace, SemanticTokenModifiers.None));
                                }
                                else if (references.TryGetValue(span.Start, out SymbolReference r))
                                {
                                    // Post->where(...): a type or model by name is a type, as where it is declared.
                                    SemanticTokenType kind = r.Symbol.Kind == SymbolKind.Parameter ? SemanticTokenType.Parameter
                                        : r.Symbol.IsTypeDeclaration || r.Symbol.Shape.Type == KType.Type || r.Symbol.EnumValues != null ? SemanticTokenType.Type
                                        : SemanticTokenType.Variable;
                                    tokens.Add(new SemanticToken(span, kind, r.IsDeclaration ? SemanticTokenModifiers.Declaration : 0));
                                }
                                break;
                            case TokenKind.Punctuation:
                                if (!"()[]{},;:".Contains(t.Text) || t.Text == ":" && false)
                                {
                                    tokens.Add(new SemanticToken(span, SemanticTokenType.Operator, SemanticTokenModifiers.None));
                                }
                                break;
                        }
                    }
                }
            }

            // Names declared in attributes (name="x", each="p", params="a, b") and function references.
            HashSet<int> covered = new HashSet<int>(tokens.Select(t => t.Span.Start));
            TextSpan[] suppressed = bareQuoted.OrderBy(span => span.Start).ToArray();
            int suppressedIndex = 0;
            foreach (SymbolReference r in analysis.References.Where(reference => !reference.InDocComment).OrderBy(reference => reference.Span.Start))
            {
                while (suppressedIndex < suppressed.Length && suppressed[suppressedIndex].End <= r.Span.Start)
                    suppressedIndex++;
                if (covered.Contains(r.Span.Start) || covered.Contains(r.Span.Start - 1)
                    || (suppressedIndex < suppressed.Length && suppressed[suppressedIndex].Contains(r.Span.Start)))
                {
                    continue;
                }
                SemanticTokenType type = r.Symbol.Kind switch
                {
                    SymbolKind.Function => SemanticTokenType.Function,
                    SymbolKind.Parameter => SemanticTokenType.Parameter,
                    SymbolKind.Import => SemanticTokenType.Namespace,
                    SymbolKind.FrontMatter => SemanticTokenType.Property,
                    SymbolKind.Field => SemanticTokenType.Property,
                    // A <type> or <enum> by name (Age in with [Age], or where it is declared) is coloured as a type.
                    _ when r.Symbol.Shape.Type == KType.Type || r.Symbol.EnumValues != null => SemanticTokenType.Type,
                    _ => SemanticTokenType.Variable,
                };
                tokens.Add(new SemanticToken(r.Span, type,
                    (r.IsDeclaration ? SemanticTokenModifiers.Declaration : 0) | (r.Symbol.IsConst ? SemanticTokenModifiers.Readonly : 0)));
            }

            var pages = analysis.ComponentMarkup.Select(fragment => fragment.Markup);
            if (analysis.Kind != DocumentKind.Script) pages = pages.Prepend(analysis.Markup);
            var components = analysis.Links.Where(link => link.Kind == "component").Select(link => link.Span).ToHashSet();
            foreach (MarkupElement element in pages.SelectMany(page => page.DescendantElements()))
            {
                bool component = components.Contains(element.NameSpan);
                bool command = global::KScript.Pages.PageElementNames.KScript.Contains(element.Name);
                foreach (MarkupAttribute attribute in element.Attributes)
                {
                    bool directive = component
                        ? attribute.Name.Equals("live-id", StringComparison.OrdinalIgnoreCase) || global::KScript.Pages.TemplateContract.IsLoadCallback(attribute.Name)
                        : !command && global::KScript.Pages.LiveAttributes.IsDirective(attribute.Name);
                    if (directive)
                        tokens.Add(new SemanticToken(attribute.NameSpan, SemanticTokenType.Keyword, SemanticTokenModifiers.DefaultLibrary));
                    else if (component)
                        tokens.Add(new SemanticToken(attribute.NameSpan, SemanticTokenType.Property, SemanticTokenModifiers.None));
                }
                if (!component && !command) continue;
                var type = component ? SemanticTokenType.Type : SemanticTokenType.Keyword;
                var modifiers = component ? SemanticTokenModifiers.None : SemanticTokenModifiers.DefaultLibrary;
                tokens.Add(new SemanticToken(element.NameSpan, type, modifiers));
                if (element.EndNameSpan is TextSpan end) tokens.Add(new SemanticToken(end, type, modifiers));
            }
            AddTypeNameTokens(analysis, tokens);
            AddMaskLayoutTokens(analysis, tokens);

            // A .kscript statement written as a call (Index(columns: [...]), Get(path: ...), Field(...)) is coloured as
            // the built-in function it reads as. Lower-case statements (if, for, echo) are keywords the grammar colours.
            if (analysis.Markup.Syntax == SourceSyntax.Code)
            {
                foreach (MarkupElement element in analysis.Markup.DescendantElements())
                {
                    if (element.NameSpan.Length > 0 && char.IsUpper(element.Name[0]) && Catalog.GetElement(element.Name) != null
                        && analysis.Source.Text.AsSpan(element.NameSpan.Start, element.NameSpan.Length).SequenceEqual(element.Name))
                        tokens.Add(new SemanticToken(element.NameSpan, SemanticTokenType.Function, SemanticTokenModifiers.DefaultLibrary));
                }
            }

            // One-of groups (add|remove: file) share one colour: their names where declared and passed, and their bars.
            if (analysis.OneOfSpans.Count > 0)
            {
                var oneOf = analysis.OneOfSpans.GroupBy(span => span.Start).ToDictionary(g => g.Key, g => g.First());
                var marked = new HashSet<int>();
                for (int i = 0; i < tokens.Count; i++)
                    if (oneOf.TryGetValue(tokens[i].Span.Start, out TextSpan part) && tokens[i].Span.Length == part.Length)
                    {
                        tokens[i] = new SemanticToken(tokens[i].Span, tokens[i].Type, (tokens[i].Modifiers & ~SemanticTokenModifiers.Key) | SemanticTokenModifiers.OneOf);
                        marked.Add(part.Start);
                    }
                foreach (TextSpan part in oneOf.Values.Where(p => !marked.Contains(p.Start)))
                    tokens.Add(new SemanticToken(part, part.Length == 1 ? SemanticTokenType.Operator : SemanticTokenType.Parameter, SemanticTokenModifiers.OneOf));
            }
            // Method signatures (fn label(): string;) are shown in italics, so a method with no body stands out from one with a body.
            foreach (MarkupElement fn in analysis.Markup.DescendantElements().Where(e => e.Name == "fn" && e.GetAttribute("signature") != null))
            {
                TextSpan whole = fn.Span;
                for (int i = 0; i < tokens.Count; i++)
                    if (tokens[i].Span.Start >= whole.Start && tokens[i].Span.End <= whole.End)
                        tokens[i] = new SemanticToken(tokens[i].Span, tokens[i].Type, tokens[i].Modifiers | SemanticTokenModifiers.Signature);
                if (fn.GetAttribute("name") is { Value: not null } name && !tokens.Any(t => t.Span.Start == name.Value.SourceSpan.Start))
                    tokens.Add(new SemanticToken(name.Value.SourceSpan, SemanticTokenType.Method, SemanticTokenModifiers.Declaration | SemanticTokenModifiers.Signature));
            }
            return WithoutOverlaps(tokens.Where(t => t.Span.Length > 0).GroupBy(t => t.Span.Start).Select(g => g.First()).OrderBy(t => t.Span.Start));
        }

        /// <summary>
        /// A mask's layout is a picture, so each of its characters is coloured by what it matches: itself or a value like
        /// text, a regex like a regex, a fn(cell) like a function, and any (not part of the shape) dimmed like a comment.
        /// </summary>
        private static void AddMaskLayoutTokens(DocumentAnalysis analysis, List<SemanticToken> tokens)
        {
            if (analysis.Markup.Syntax != SourceSyntax.Code) return;
            foreach (MarkupElement type in analysis.Markup.DescendantElements().Where(e => e.Name == "type"))
            {
                if (MaskDeclaration.Read(type) is not MaskDeclaration mask) continue;
                foreach (MaskDeclaration.Cell cell in mask.Cells)
                {
                    SemanticTokenType colour = mask.MeaningOf(cell.Symbol) switch
                    {
                        MaskDeclaration.Meaning.Anything or MaskDeclaration.Meaning.Null => SemanticTokenType.Comment,
                        MaskDeclaration.Meaning.Regex => SemanticTokenType.Regexp,
                        MaskDeclaration.Meaning.Test => SemanticTokenType.Function,
                        _ => SemanticTokenType.String,
                    };
                    tokens.Add(new SemanticToken(cell.Span, colour, SemanticTokenModifiers.None));
                }
            }
        }

        /// <summary>
        /// The protocol doesn't allow overlapping tokens, and editors drop them. Where one token holds another
        /// (@posts.list holding list), the outer one ends where the inner one starts; a token that only partly overlaps
        /// the one before it is left out.
        /// </summary>
        private static List<SemanticToken> WithoutOverlaps(IEnumerable<SemanticToken> sorted)
        {
            List<SemanticToken> kept = new List<SemanticToken>();
            foreach (SemanticToken token in sorted)
            {
                if (kept.Count > 0 && kept[^1] is SemanticToken last && token.Span.Start < last.Span.End)
                {
                    if (token.Span.End > last.Span.End) continue;
                    kept[^1] = new SemanticToken(TextSpan.FromBounds(last.Span.Start, token.Span.Start), last.Type, last.Modifiers);
                    if (kept[^1].Span.Length == 0) kept.RemoveAt(kept.Count - 1);
                }
                kept.Add(token);
            }
            return kept;
        }
    }
}

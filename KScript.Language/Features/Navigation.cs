using KScript.Language.Analysis;
using KScript.Language.Catalog;
using KScript.Syntax.Markup;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    public sealed partial class LanguageService
    {
        #region Signature help

        public SignatureHelpResult GetSignatureHelp(DocumentAnalysis analysis, int offset)
        {
            Cursor cursor = Locate(analysis, offset);
            if (cursor.Region == null || !cursor.InCode)
            {
                return ElementSignatureHelp(analysis, offset);
            }
            return CallSignatureHelp(analysis, cursor) ?? ElementSignatureHelp(analysis, offset);
        }

        /// <summary>
        /// A .kscript statement such as <c>log(level: warn, ‸)</c> or <c>wait(‸)</c>: its element's attributes as the
        /// parameters, with the one being written (or the first not written yet) active.
        /// </summary>
        private SignatureHelpResult ElementSignatureHelp(DocumentAnalysis analysis, int offset)
        {
            if (analysis.Markup.Syntax != SourceSyntax.Code)
            {
                return null;
            }
            string text = analysis.Source.Text;
            foreach (MarkupElement e in analysis.Markup.DescendantNodes().OfType<MarkupElement>().Where(x => x.NameSpan.Length > 0).OrderByDescending(x => x.NameSpan.Start))
            {
                int open = CodeStatementHelp.OptionsFollowName(e.Name) && e.GetAttribute("name")?.Value is DecodedText declaredName
                    ? declaredName.SourceSpan.End : e.NameSpan.End;
                while (open < text.Length && text[open] is ' ' or '\t') open++;
                if (open >= text.Length || text[open] != '(' || offset <= open)
                {
                    continue;
                }
                int close = CloseOf(text, open);
                if (close >= 0 && offset > close)
                {
                    continue;
                }
                ElementInfo info = Catalog.GetElement(e.Name);
                if (info == null) continue;
                List<AttributeInfo> attributes = CodeStatementHelp.Options(info)
                    .Where(a => a.Deprecated == null || e.GetAttribute(a.Name) != null).ToList();
                if (attributes.Count == 0) continue;
                string Label(AttributeInfo a) => a.Name + (a.Required ? string.Empty : "?") + ": " + ShortKind(a);
                SignatureInfo signature = new SignatureInfo
                {
                    Label = e.Name + "(" + string.Join(", ", attributes.Select(Label)) + ")",
                    Documentation = CodeStatementHelp.For(e.Name) ?? info.Description,
                    Parameters = attributes.Select(a => (Label(a), DeprecationLine(a.Deprecated, a.Name) + a.Description + OptionsLine(a) + HereLine(analysis, e, a))).ToList(),
                };

                // The attribute the cursor is in, else the first one not written yet.
                int argStart = LastTopLevelComma(text, open, offset) + 1;
                string written = text.Substring(argStart, offset - argStart).TrimStart();
                int colon = written.IndexOf(':');
                string name = colon > 0 ? written.Substring(0, colon).Trim() : null;
                int active = name != null ? attributes.FindIndex(a => a.Name == name) : -1;
                if (active < 0)
                {
                    active = attributes.FindIndex(a => !e.Attributes.Any(x => x.Name == a.Name && !(x.Span.Start <= offset && offset <= x.Span.End)));
                }
                // Every attribute written: none is active (an index past the end highlights nothing).
                SignatureHelpResult help = new SignatureHelpResult { ActiveParameter = active < 0 ? attributes.Count : active };
                help.Signatures.Add(signature);
                return help;
            }
            return null;
        }

        /// <summary>
        /// What the attribute holds at this element, after its general description: a migration column's
        /// <c>values:</c> names the enum words of the model field it stores. Empty when nothing more is known.
        /// </summary>
        private string HereLine(DocumentAnalysis analysis, MarkupElement e, AttributeInfo a)
        {
            if (a.Name != "values" || !a.IsNameList || Catalog.GetElement(e.Name)?.GetAttribute("references") == null) return string.Empty;
            if (ColumnNames.ModelColumnAt(e, analysis.Path, out _) is not { Words: not null } model) return string.Empty;
            return $"\n\nHere: {model.Field} is {ColumnNames.FieldType(model)}, so the values are [{string.Join(", ", model.Words)}].";
        }

        /// <summary>An attribute's type as a signature shows it: <c>trace|debug|info</c>, <c>string</c>, <c>any</c>, <c>bool</c>.</summary>
        private static string ShortKind(AttributeInfo a) => a.Kind switch
        {
            AttributeKind.Enum when a.Type != null => a.Type,
            // A value of one type, such as a length of time: wait(duration: duration).
            AttributeKind.Expression when a.Type != null => a.Type,
            // The names of fields: hidden: Self.fields[], columns: table.fields[].
            _ when FieldNameType.Of(a) != null => a.Type,
            // A table's name: references: table, DropTable(name: table).
            _ when TableNameType.Is(a) => a.Type,
            AttributeKind.Expression => "any",
            AttributeKind.Template => "string",
            AttributeKind.Bool => "bool",
            _ => KindLabel(a),
        };

        /// <summary>The ')' that closes the '(' at <paramref name="open"/>, or -1 when it isn't closed.</summary>
        private static int CloseOf(string text, int open) => Scan(text, open, text.Length).Close;

        /// <summary>The last comma between the '(' at <paramref name="open"/> and <paramref name="end"/> that separates its arguments, or <paramref name="open"/>.</summary>
        private static int LastTopLevelComma(string text, int open, int end) => Scan(text, open, end).Comma;

        /// <summary>Walks the arguments after the '(' at <paramref name="open"/>, skipping strings and nested brackets.</summary>
        private static (int Comma, int Close) Scan(string text, int open, int end)
        {
            int depth = 0;
            int comma = open;
            char quote = '\0';
            for (int i = open + 1; i < Math.Min(end, text.Length); i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    quote = c == quote ? '\0' : quote;
                }
                else if (c == '\'' || c == '"')
                {
                    quote = c;
                }
                else if (c == '(' || c == '[' || c == '{')
                {
                    depth++;
                }
                else if (c == ')' && depth == 0)
                {
                    return (comma, i);
                }
                else if (c == ')' || c == ']' || c == '}')
                {
                    depth--;
                }
                else if (c == ',' && depth == 0)
                {
                    comma = i;
                }
            }
            return (comma, -1);
        }

        private SignatureHelpResult CallSignatureHelp(DocumentAnalysis analysis, Cursor cursor)
        {

            ExpressionRegion region = cursor.Region;
            int index = cursor.LocalIndex;

            (ExprNode node, ArgumentList args) = InnermostCall(region, index);
            if (node == null)
            {
                return null;
            }

            int active = CountCommas(region.Source.Value, args.Span.Start + 1, index);
            SignatureHelpResult help = new SignatureHelpResult();
            help.Signatures.AddRange(SignaturesFor(analysis, region, node, out int piped));
            active += piped;
            int? form = ShapeForms(node, args, help.Signatures);

            // A named argument (name: value) highlights the parameter of that name.
            ArgumentNode current = args.Arguments.LastOrDefault(a => a.Span.Start <= index);
            if (current?.Name != null && CountCommas(region.Source.Value, current.Span.Start, index) == 0)
            {
                bool Has(SignatureInfo sig) => sig.Parameters.Any(p => ParameterName(p.Label) == current.Name);
                int signature = form is int picked && Has(help.Signatures[picked]) ? picked : help.Signatures.FindIndex(Has);
                if (signature >= 0)
                {
                    help.ActiveSignature = signature;
                    help.ActiveParameter = help.Signatures[signature].Parameters.ToList().FindIndex(p => ParameterName(p.Label) == current.Name);
                    return help;
                }
            }

            if (help.Signatures.Count == 0)
            {
                return null;
            }

            int count = Math.Max(0, active) + 1;
            int best = help.Signatures.FindIndex(s => s.Parameters.Count >= count || s.Parameters.Any(p => p.Label.EndsWith("...")));
            help.ActiveSignature = form ?? (best < 0 ? 0 : best);
            help.ActiveParameter = active;
            SignatureInfo chosen = help.Signatures[help.ActiveSignature];
            if (chosen.ParameterGroups == null && chosen.Details != null)
            {
                // A flag (rotated, not rotated) highlights its own parameter. Anywhere else, the parameter a value written
                // here would fill: flags and names given earlier fill their own, not the next in order. Where no value fits
                // (that parameter is a flag, or every one is filled), the one parameter left, or none.
                bool inCurrent = current != null && CountCommas(region.Source.Value, current.Span.Start, index) == 0;
                int flag = inCurrent && FlagName(current) is string word ? chosen.Details.ToList().FindIndex(d => d.Flag && d.Name == word) : -1;
                help.ActiveParameter = flag >= 0 ? flag : SlotParameter(chosen, args, inCurrent ? current.Span.Start : index, piped);
                return help;
            }
            if (chosen.ParameterGroups is IReadOnlyList<int> groups)
            {
                // A group's members are passed by name, so the nth positional argument is the nth parameter outside a group.
                int positional = piped + args.Arguments.Count(a => a.Name == null && a.Span.End < index);
                List<int> open = Enumerable.Range(0, groups.Count).Where(i => groups[i] < 0).ToList();
                help.ActiveParameter = positional < open.Count ? open[positional] : groups.Count;
            }
            return help;
        }

        private static ArgumentList ArgumentsOf(ExprNode node) => node switch
        {
            CommandCallNode c => c.ArgumentList,
            MethodCallNode m => m.ArgumentList,
            CallNode call => call.ArgumentList,
            _ => null,
        };

        private static int CountCommas(string text, int start, int end)
        {
            int depth = 0;
            int commas = 0;
            char quote = '\0';
            for (int i = start; i < Math.Min(end, text.Length); i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    if (Quotes.IsEscape(text, i, text.Length, quote))
                    {
                        i++;
                    }
                    else if (c == quote)
                    {
                        quote = '\0';
                    }
                }
                else if (c == '\'' || c == '"')
                {
                    quote = c;
                }
                else if (c == '(' || c == '[' || c == '{')
                {
                    depth++;
                }
                else if (c == ')' || c == ']' || c == '}')
                {
                    depth--;
                }
                else if (c == ',' && depth == 0)
                {
                    commas++;
                }
            }
            return commas;
        }

        #endregion

        #region Definition and references

        public List<SourceLocation> GetDefinition(DocumentAnalysis analysis, int offset)
        {
            List<SourceLocation> locations = new List<SourceLocation>();

            if (analysis.ReferenceAt(offset) == null && analysis.NamedColumnAt(offset) is { Declaration: TextSpan declared })
            {
                locations.Add(new SourceLocation(null, declared));
                return locations;
            }

            SymbolReference reference = analysis.ReferenceAt(offset);
            if (reference != null)
            {
                if (DeclarationOf(analysis, reference.Symbol, reference.IsDeclaration) is SourceLocation declaration)
                {
                    locations.Add(declaration);
                }
                return locations;
            }

            DocumentLink link = analysis.LinkAt(offset);
            if (link != null)
            {
                locations.Add(new SourceLocation(link.TargetPath, new LinePosition(0, 0), new LinePosition(0, 0)));
                return locations;
            }

            // A field of a map literal: $person.name -> the 'name:' key.
            Cursor cursor = Locate(analysis, offset);
            if (cursor.Region != null && cursor.InCode && NodeAt(cursor.Region, cursor.LocalIndex) is MemberNode member && member.NameSpan.Contains(cursor.LocalIndex))
            {
                if (ConfigField(analysis, cursor.Region, member) is ConfigKey setting)
                {
                    locations.Add(setting.Location);
                    return locations;
                }
                TypeShape target = InferAt(analysis, cursor.Region, member.Target);
                if (target.Fields.TryGetValue(member.Name, out FieldInfo field) && field.Declaration.HasValue)
                {
                    locations.Add(new SourceLocation(null, field.Declaration.Value));
                }
                else if (member.Target is IdentifierNode alias && analysis.RootScope.Lookup(alias.Name, int.MaxValue) is Symbol import && import.Kind == SymbolKind.Import)
                {
                    if (analysis.ExternalMembers.TryGetValue((import, member.Name), out ExternalLocation ext))
                    {
                        locations.Add(new SourceLocation(ext.Path, ext.Start, ext.End));
                    }
                    else if (import.SourcePath != null)
                    {
                        locations.Add(new SourceLocation(import.SourcePath, new LinePosition(0, 0), new LinePosition(0, 0)));
                    }
                }
            }
            return locations;
        }

        /// <summary>Where a symbol is declared, as go to definition finds it; null for a built-in. In this document when the path is null.</summary>
        private static SourceLocation DeclarationOf(DocumentAnalysis analysis, Symbol s, bool fromDeclaration = false)
        {
            if (analysis.ExternalDeclarations.TryGetValue(s, out ExternalLocation external))
            {
                return new SourceLocation(external.Path, external.Start, external.End);
            }
            if (s.Kind == SymbolKind.Import && fromDeclaration && s.SourcePath != null)
            {
                return new SourceLocation(s.SourcePath, new LinePosition(0, 0), new LinePosition(0, 0));
            }
            if (s.MethodLocation is ExternalLocation method && method.Path != analysis.Path)
            {
                return new SourceLocation(method.Path, method.Start, method.End);
            }
            return s.Kind != SymbolKind.BuiltIn ? new SourceLocation(null, s.DeclarationSpan) : null;
        }

        /// <summary>
        /// The links a hover puts on the names a symbol's doc comment mentions (<c>See also @welcome</c>): each name is
        /// found where the symbol is declared (or, for a member of an import, among the import's other members) and
        /// links to its declaration as a file URI with its line and column (<c>file:///.../main.kscript#L14,4</c>),
        /// which VS Code opens at that place. Null when the document has no path to link to.
        /// </summary>
        internal static DocLinker DocLinks(DocumentAnalysis analysis, Symbol documented)
        {
            if (analysis.Path == null)
            {
                return null;
            }
            Symbol Find(string name)
            {
                if (documented.Alias != null)
                {
                    return documented.Alias.Members.TryGetValue(name, out Symbol sibling) ? sibling : null;
                }
                if (documented.SourcePath != null || documented.DeclarationSpan.Length == 0)
                {
                    return null;
                }
                int at = documented.DeclarationSpan.Start;
                return analysis.ScopeAt(at).Lookup(name, at, includeMethods: true);
            }
            return (name, member) =>
            {
                Symbol target = Find(name);
                if (target == null || target.Kind is not (SymbolKind.Function or SymbolKind.Constant or SymbolKind.Import))
                {
                    return null;
                }
                if (member != null && (target.Kind != SymbolKind.Import || !target.Members.TryGetValue(member, out target)))
                {
                    return null;
                }
                if (target.Kind == SymbolKind.Import && member == null)
                {
                    return target.SourcePath != null ? FileLink(target.SourcePath, new LinePosition(0, 0)) : null;
                }
                if (DeclarationOf(analysis, target) is not SourceLocation location)
                {
                    return null;
                }
                return FileLink(location.Path ?? analysis.Path, location.HasLinePositions ? location.Start : analysis.Source.GetPosition(location.Span.Start));
            };
        }

        /// <summary>A file URI that opens at a line and column (from 1), as VS Code reads <c>#L14,4</c>.</summary>
        private static string FileLink(string path, LinePosition at) =>
            new Uri(System.IO.Path.GetFullPath(path)).AbsoluteUri + "#L" + (at.Line + 1) + "," + (at.Character + 1);

        public List<SymbolReference> GetReferences(DocumentAnalysis analysis, int offset, bool includeDeclaration)
        {
            SymbolReference at = analysis.ReferenceAt(offset);
            if (at == null)
            {
                return new List<SymbolReference>();
            }
            return analysis.ReferencesTo(at.Symbol).Where(r => includeDeclaration || !r.IsDeclaration).OrderBy(r => r.Span.Start).ToList();
        }

        /// <summary>
        /// Find all references across the project: for a function or constant one script declares and others import
        /// (<c>@accounts.show_login</c>, <c>import show_login from "..."</c>), its uses in every file of the project as
        /// well as this one, and its declaration. Anything else gives this document's references, as
        /// <see cref="GetReferences"/> does. Locations in this document have no path.
        /// </summary>
        public List<SourceLocation> GetProjectReferences(DocumentAnalysis analysis, int offset, bool includeDeclaration) =>
            ProjectReferences(analysis, offset, includeDeclaration, everyName: false);

        /// <summary>
        /// The same search, for a rename when <paramref name="everyName"/> is set: every place the name is written, so
        /// also where another file imports it by name (<c>import show_login from "..."</c>), and never a literal that
        /// only has the type's value.
        /// </summary>
        private List<SourceLocation> ProjectReferences(DocumentAnalysis analysis, int offset, bool includeDeclaration, bool everyName)
        {
            SymbolReference at = analysis.ReferenceAt(offset);
            List<SourceLocation> local = at == null ? new List<SourceLocation>() : analysis.ReferencesTo(at.Symbol)
                .Where(r => (includeDeclaration || !r.IsDeclaration) && !(everyName && r.IsPatternLiteral))
                .OrderBy(r => r.Span.Start).Select(r => new SourceLocation(null, r.Span)).ToList();
            if (at == null || analysis.Path == null || at.Symbol.Kind is not (SymbolKind.Function or SymbolKind.Constant or SymbolKind.Field) || at.Symbol.ExtensionOf != null)
            {
                return local;
            }
            Symbol s = at.Symbol;
            string self = Path.GetFullPath(analysis.Path);
            string target = DefinitionPath(analysis, s);
            if (target == null)
            {
                return local;
            }

            IEnumerable<SymbolReference> Matches(DocumentAnalysis doc, string path) =>
                doc.References.Where(r => (!r.IsDeclaration || (includeDeclaration && (everyName || path == target)))
                    && !(everyName && r.IsPatternLiteral)
                    && r.Symbol.Kind == s.Kind && r.Symbol.ProjectUseName == s.ProjectUseName && DefinitionPath(doc, r.Symbol) == target);

            List<SourceLocation> found = Matches(analysis, self).Select(r => new SourceLocation(null, r.Span)).ToList();

            string stem = Path.GetFileName(target).Split('.')[0];
            foreach (string file in ProjectUsage.FilesUnder(ProjectFolder(target) ?? Path.GetDirectoryName(target), Files))
            {
                string full = Path.GetFullPath(file);
                if (full == self)
                {
                    continue;
                }
                string text = Files.ReadText(full);
                // A project-native refinement can be used by a literal in a file that never spells its type name.
                if (text == null || (s.Shape.LiteralPattern == null && (text.IndexOf(s.Name, StringComparison.Ordinal) < 0
                    || (s.MethodLocation == null && full != target && text.IndexOf(stem, StringComparison.OrdinalIgnoreCase) < 0))))
                {
                    continue;
                }
                DocumentAnalysis other = Analyze(text, full);
                found.AddRange(Matches(other, full).Select(r => new SourceLocation(full, other.Source.GetPosition(r.Span.Start), other.Source.GetPosition(r.Span.End))));
            }
            return found;
        }

        private static string DefinitionPath(DocumentAnalysis analysis, Symbol s)
        {
            string path = s.MethodLocation?.Path ?? s.SourcePath;
            if (path == null && s.DeclaringElement != null && (analysis.RootScope.Symbols.Any(r => r.Symbol == s)
                || analysis.RootScope.Children.Any(c => analysis.Markup.RootElements.Any(e => e.ContentSpan.Equals(c.Span)) && c.Symbols.Any(r => r.Symbol == s))))
                path = analysis.Path;
            return path == null ? null : Path.GetFullPath(path);
        }

        /// <summary>The span that would be renamed at the offset, or null if nothing can be renamed there.</summary>
        public TextSpan? PrepareRename(DocumentAnalysis analysis, int offset)
        {
            SymbolReference at = analysis.ReferenceAt(offset);
            return at != null && !at.IsPatternLiteral && at.Symbol.CanRename && at.Symbol.Kind != SymbolKind.FrontMatter ? at.Span : null;
        }

        public RenameResult Rename(DocumentAnalysis analysis, int offset, string newName)
        {
            SymbolReference at = analysis.ReferenceAt(offset);
            if (at == null || at.IsPatternLiteral || !at.Symbol.CanRename || at.Symbol.Kind == SymbolKind.FrontMatter)
            {
                return new RenameResult { Error = "Nothing to rename here." };
            }

            string name = (newName ?? string.Empty).Trim().TrimStart('$', '@');
            if (name.Length == 0 || !Lexer.IsIdentStart(name[0]) || !name.All(Lexer.IsIdentChar) || Lexer.Keywords.Contains(name))
            {
                return new RenameResult { Error = $"'{newName}' isn't a valid name." };
            }

            if (name == at.Symbol.Name)
            {
                return new RenameResult();
            }
            Symbol clash = analysis.Symbols.FirstOrDefault(s => s != at.Symbol && s.Name == name &&
                (s.Kind == SymbolKind.Function) == (at.Symbol.Kind == SymbolKind.Function) &&
                (s.Kind == SymbolKind.BuiltIn || analysis.ReferencesTo(at.Symbol).Any(r => analysis.ScopeAt(r.Span.Start).Lookup(name, r.Span.Start, includeMethods: s.Kind == SymbolKind.Function) == s)
                    || analysis.ReferencesTo(s).Any(r => analysis.ScopeAt(r.Span.Start).Lookup(at.Symbol.Name, r.Span.Start, includeMethods: s.Kind == SymbolKind.Function) == at.Symbol)));
            if (clash != null)
            {
                return new RenameResult { Error = $"'{name}' is already used here." };
            }

            // A function, constant or type that other files use is renamed in all of them, or the project would stop working.
            RenameResult result = new RenameResult { NewName = name };
            foreach (SourceLocation location in ProjectReferences(analysis, offset, includeDeclaration: true, everyName: true))
            {
                if (location.Path == null)
                {
                    if (!result.Changes.Any(c => c.Span.Equals(location.Span))) result.Changes.Add(new TextChange(location.Span, name));
                }
                else if (!result.OtherFiles.Any(o => o.Path == location.Path && o.Start.Equals(location.Start)))
                {
                    result.OtherFiles.Add(location);
                }
            }
            FollowFileConventions(analysis, at.Symbol, name, result);
            if (result.FileRenames.Count > 0)
            {
                // The files that import the renamed one point at its new name.
                string self = analysis.Path == null ? null : Path.GetFullPath(analysis.Path);
                foreach ((string path, TextChange change) in RenameFileEdits(result.FileRenames))
                {
                    if (path == self) result.Changes.Add(change);
                    else result.OtherFileChanges.Add((path, change));
                }
            }
            return result;
        }

        #endregion

        #region Outline

        public List<OutlineItem> GetOutline(DocumentAnalysis analysis)
        {
            Dictionary<MarkupElement, OutlineItem> functions = new Dictionary<MarkupElement, OutlineItem>();
            List<OutlineItem> roots = new List<OutlineItem>();

            // Every import has its <import> element, so the declaring element is always there.
            foreach (Symbol s in analysis.Symbols.Where(s => s.DeclaringElement != null && (s.SourcePath == null || s.Kind == SymbolKind.Import)))
            {

                OutlineKind? kind = s.Kind switch
                {
                    SymbolKind.Function => OutlineKind.Function,
                    SymbolKind.Variable => OutlineKind.Variable,
                    SymbolKind.Constant => OutlineKind.Constant,
                    SymbolKind.Import => OutlineKind.Module,
                    _ => null,
                };
                if (kind == null)
                {
                    continue;
                }

                OutlineItem item = new OutlineItem
                {
                    Name = s.Kind == SymbolKind.Function ? s.Name : s.Kind == SymbolKind.Import || s.IsTypeDeclaration ? s.Name : "$" + s.Name,
                    Detail = s.Kind == SymbolKind.Function ? s.TypedSignature : s.Kind == SymbolKind.Import ? s.Description : s.Shape.ToString(),
                    Kind = kind.Value,
                    Span = s.DeclaringElement.Span,
                    SelectionSpan = s.DeclarationSpan,
                };

                MarkupElement owner = s.DeclaringElement.Ancestors().FirstOrDefault(a => a.Name == "fn");
                if (s.Kind == SymbolKind.Function)
                {
                    functions[s.DeclaringElement] = item;
                }
                if (owner != null && functions.TryGetValue(owner, out OutlineItem parent))
                {
                    parent.Children.Add(item);
                }
                else
                {
                    roots.Add(item);
                }
            }
            return roots;
        }

        #endregion

        #region Quick fixes

        /// <summary>Fixes for the diagnostics that overlap a span.</summary>
        public List<(Diagnostic Diagnostic, QuickFix Fix)> GetQuickFixes(DocumentAnalysis analysis, TextSpan span) =>
            analysis.Diagnostics
                .Where(d => d.Fixes.Count > 0 && d.Span.Start <= span.End && span.Start <= d.Span.End)
                .SelectMany(d => d.Fixes.Select(f => (d, Finish(analysis, f))))
                .ToList();

        /// <summary>
        /// Code actions on the span that fix no problem but write code for you, such as "Override fn hi() from User" on
        /// a joined type or "Add fn failed(err)" on a job.
        /// </summary>
        public List<QuickFix> GetCodeActions(DocumentAnalysis analysis, TextSpan span) =>
            analysis.Actions
                .Where(a => a.Span.Start <= span.End && span.Start <= a.Span.End)
                .Select(a => Finish(analysis, a.Fix))
                .ToList();

        #endregion
    }
}

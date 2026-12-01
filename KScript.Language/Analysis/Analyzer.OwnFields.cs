using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// KS6012: inside a type's own methods the record's fields are written with a leading dot, <c>.title</c> and
    /// <c>.title = ...</c>. The older spellings (<c>$title</c>, <c>title = ...</c>, <c>this.title</c>) are reported, and
    /// <c>kscript check --fix</c> rewrites them. <c>$this</c> stays for the whole record (<c>return $this</c>).
    /// </summary>
    public sealed partial class Analyzer
    {
        /// <summary>How the fix for an older spelling of a record's own field starts: <see cref="Fixer.OwnFields"/> applies only these.</summary>
        internal const string OwnFieldFixTitle = "Change to .";

        /// <summary>True when the region is code in one of the methods of the type that declares <paramref name="field"/>.</summary>
        private bool InOwnMethod(Symbol field, ExpressionRegion region)
        {
            if (!IsCodeFile || field is not { IsField: true } || field.DeclaringElement == null || region == null) return false;
            // A fenced html block in a method is a page template, which keeps $title.
            if (region.Parse == null && region.Template == null || result.MarkupAt(region.SourceSpan.Start) != result.Markup) return false;
            // Handlers and bindings name the field they change (toggle: $open, bind: $name, on_click: count += 1).
            if (region.Attribute is MarkupAttribute attr && (HandlerShorthands.WindowNames.Contains(attr.Name) || attr.Name == "bind"
                || attr.Name.StartsWith("on_", StringComparison.Ordinal))) return false;
            for (MarkupElement e = region.Element; e != null; e = e.Parent as MarkupElement)
            {
                if (e.Name != "fn" && e.Name != CodeParser.ConstructWord) continue;
                MarkupElement owner = e.Name == "fn" ? e.Parent as MarkupElement : e;
                if (owner != null && owner.Name == CodeParser.ConstructWord) owner = owner.Parent as MarkupElement;
                // construct({ ... }) { ... } runs on the new record too.
                return owner == field.DeclaringElement;
            }
            return false;
        }

        /// <summary>How the fix for an older spelling starts when a loop's item could have the same name, so <c>.title</c> would read the item's.</summary>
        internal const string OwnFieldInLoopFixTitle = "Change to $this.";

        /// <summary>The record's own field as written here: <c>.title</c>, or <c>$this.title</c> in a loop whose item may have a title too.</summary>
        private string OwnFieldSpelling(string name, int at) =>
            LoopItemsAt(at).Any(item => Holds(item.Shape, name) != false) ? "$this." + name : "." + name;

        /// <summary><c>$title</c> in a method: <c>.title</c>.</summary>
        private void CheckOwnFieldRead(VariableNode v, Symbol field, ExpressionRegion region)
        {
            if (!InOwnMethod(field, region)) return;
            TextSpan span = region.Source.ToSource(v.Span);
            string spelling = OwnFieldSpelling(v.Name, span.Start);
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.OneSpelling,
                $"Write {spelling} for the record's own field: ${v.Name} isn't used inside its methods.",
                new[] { new QuickFix($"Change to {spelling}", new TextChange(span, spelling)) });
        }

        /// <summary><c>title = ...</c> in a method: <c>.title = ...</c>.</summary>
        private void CheckOwnFieldWrite(string name, TextSpan nameSpan, Symbol field, ExpressionRegion region)
        {
            if (!InOwnMethod(field, region)) return;
            string spelling = OwnFieldSpelling(name, nameSpan.Start);
            Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.OneSpelling,
                $"Write {spelling} = ... to set the record's own field.",
                new[] { new QuickFix($"Change to {spelling}", new TextChange(nameSpan, spelling)) });
        }

        /// <summary><c>this.title</c> in a method (not <c>$this</c>, and not <c>.title</c>, which is read the same way): <c>.title</c>.</summary>
        private void CheckThisMember(MemberNode member, ExpressionRegion region, Scope scope)
        {
            if (!IsCodeFile || member.Target is not IdentifierNode { Name: "this" } self || region.Parse == null) return;
            string text = region.Source.Value;
            if (self.Span.Start < text.Length && text[self.Span.Start] == '.') return;
            if (scope.Lookup("this", region.Source.ToSource(self.Span.Start)) == null) return;
            TextSpan span = region.Source.ToSource(TextSpan.FromBounds(self.Span.Start, member.NameSpan.End));
            string spelling = OwnFieldSpelling(member.Name, span.Start);
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.OneSpelling,
                $"Write {spelling} for the record's own field.",
                new[] { new QuickFix($"Change to {spelling}", new TextChange(span, spelling)) });
        }
    }
}

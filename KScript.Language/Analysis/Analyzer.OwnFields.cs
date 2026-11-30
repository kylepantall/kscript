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

        /// <summary><c>$title</c> in a method: <c>.title</c>.</summary>
        private void CheckOwnFieldRead(VariableNode v, Symbol field, ExpressionRegion region)
        {
            if (!InOwnMethod(field, region)) return;
            TextSpan span = region.Source.ToSource(v.Span);
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.OneSpelling,
                $"Write .{v.Name} for the record's own field: ${v.Name} isn't used inside its methods.",
                new[] { new QuickFix($"{OwnFieldFixTitle}{v.Name}", new TextChange(span, "." + v.Name)) });
        }

        /// <summary><c>title = ...</c> in a method: <c>.title = ...</c>.</summary>
        private void CheckOwnFieldWrite(string name, TextSpan nameSpan, Symbol field, ExpressionRegion region)
        {
            if (!InOwnMethod(field, region)) return;
            Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.OneSpelling,
                $"Write .{name} = ... to set the record's own field.",
                new[] { new QuickFix($"{OwnFieldFixTitle}{name}", new TextChange(nameSpan, "." + name)) });
        }

        /// <summary><c>this.title</c> in a method (not <c>$this</c>, and not <c>.title</c>, which is read the same way): <c>.title</c>.</summary>
        private void CheckThisMember(MemberNode member, ExpressionRegion region, Scope scope)
        {
            if (!IsCodeFile || member.Target is not IdentifierNode { Name: "this" } self || region.Parse == null) return;
            string text = region.Source.Value;
            if (self.Span.Start < text.Length && text[self.Span.Start] == '.') return;
            if (scope.Lookup("this", region.Source.ToSource(self.Span.Start)) == null) return;
            TextSpan span = region.Source.ToSource(TextSpan.FromBounds(self.Span.Start, member.NameSpan.End));
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.OneSpelling,
                $"Write .{member.Name} for the record's own field.",
                new[] { new QuickFix($"{OwnFieldFixTitle}{member.Name}", new TextChange(span, "." + member.Name)) });
        }
    }
}

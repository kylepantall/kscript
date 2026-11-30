using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>Types made from other types in the checker: <c>Post.fields</c>, <c>Post.title</c>, <c>draft|live</c>.</summary>
    public sealed partial class Analyzer
    {
        /// <summary>Reports what is wrong with a derived type (an unknown type or field, Self outside a type), or returns true.</summary>
        private bool CheckDerivedType(string text, TextSpan span)
        {
            string name = TypeBase(text);
            if (KScript.Runtime.TypeRef.Parse(text) == null)
            {
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, $"'{text}' isn't a type. Write a name such as string, Post.fields or draft|live, with [] for a list and ? to allow null.");
                return false;
            }
            if (result.RootScope.Derived.Problem(name, span.Start) is string problem)
            {
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, problem);
                return false;
            }
            return true;
        }

        /// <summary>Links the type and field names in a derived type to their declarations, for hover, go to definition and colour.</summary>
        private void ReferenceDerivedType(string text, TextSpan span)
        {
            // Only text that is written as it reads (no entities) maps one to one onto the source.
            if (span.Length != text.Length) return;
            foreach (DerivedTypeSymbols.Part part in result.RootScope.Derived.Parts(text, span.Start))
            {
                var at = new TextSpan(span.Start + part.Start, part.Length);
                if (part.Type != null)
                {
                    if (part.Type.SourcePath == null) result.References.Add(new SymbolReference(part.Type, at, false, false));
                    continue;
                }
                result.NamedColumns.Add(new NamedColumn(at, part.Field.Name, part.Owner, "field", part.Field.DeclaredType ?? part.Field.Shape?.Display(), part.Field.Declaration));
                ReferenceField(part.Field, at);
            }
        }
    }
}

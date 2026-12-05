using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// A type's ordered variants, <c>variants: [NumberEntry, MultiplierEntry]</c>: each name must be a type made directly
    /// from the type, listed once. Names are found in this file, the files it imports and the project's native type files,
    /// so a parent and its variants can live in separate files. The words are the runtime's (<see cref="TypeVariants"/>).
    /// </summary>
    public sealed partial class Analyzer
    {
        private void CheckVariants(MarkupElement e, TypeShape instance)
        {
            if (instance?.RefinementBase == null || e.GetAttribute(TypeVariants.Rule) is not MarkupAttribute attribute || attribute.Value == null) return;
            string owner = instance.Name;
            DecodedText value = attribute.Value;
            if (NameList.EmptySlots(value.Value).FirstOrDefault(-1) is int comma && comma >= 0)
            {
                Report(value.ToSource(new TextSpan(comma, 1)), DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, TypeVariants.Problem(owner, value.Value));
                return;
            }
            List<TypeVariants.Written> written = TypeVariants.Check(value.Value).ToList();
            if (written.Count == 0)
            {
                Report(OptionSpan(attribute), DiagnosticSeverity.Error, DiagnosticCodes.MissingAttribute, TypeVariants.Missing(owner));
                return;
            }
            var names = new List<string>();
            foreach (TypeVariants.Written variant in written)
            {
                TextSpan span = value.ToSource(new TextSpan(variant.Start, variant.Name.Length));
                if (variant.Problem != null)
                {
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue, variant.Problem);
                    continue;
                }
                MarkupElement child = TypeElementNamed(variant.Name);
                if (child == null)
                {
                    IEnumerable<string> children = VariantCandidates(owner);
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                        TypeVariants.NotDeclared(owner, variant.Name, children.Concat(TypeNames())),
                        SuggestFix(span, variant.Name, children.Concat(TypeNames()), x => x));
                    continue;
                }
                List<string> bases = WithNames(child);
                string made = bases.Count == 1 ? TypeText.WithoutOptional(TypeInference.WithoutTypeArguments(bases[0])) : null;
                if (made != owner || IsModelElement(child))
                {
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                        TypeVariants.NotAChild(owner, variant.Name, bases.Count == 0 ? null : string.Join(", ", bases)));
                }
                names.Add(variant.Name);
                ReferenceVariantName(variant.Name, span);
            }
            result.TypeVariantNames[owner] = names;
        }

        /// <summary>
        /// The types made directly from <paramref name="parent"/> (<c>type X with [Parent]</c>) in this file, the files it
        /// imports and the project's native type files, in the order they are found: what <c>variants: [‸]</c> offers.
        /// </summary>
        internal IEnumerable<string> VariantCandidates(string parent)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (MarkupDocument doc in ImportedDocuments().Prepend(result.Markup))
            {
                foreach (MarkupElement type in doc.DescendantElements().Where(t => IsKScriptElementName(t, "type")))
                {
                    List<string> bases = WithNames(type);
                    string name = type.GetAttributeValue("name")?.Trim();
                    if (bases.Count == 1 && TypeInference.WithoutTypeArguments(bases[0]) == parent && !string.IsNullOrEmpty(name) && seen.Add(name))
                        yield return name;
                }
            }
        }

        /// <summary>A type's name written in a list (a variant): go to definition, references and rename reach the type.</summary>
        private void ReferenceVariantName(string name, TextSpan span)
        {
            Symbol local = result.Symbols.FirstOrDefault(s => s.Shape?.Type == KType.Type && s.Name == name && s.SourcePath == null);
            if (local != null)
            {
                result.References.Add(new SymbolReference(local, span, false, false));
                return;
            }
            ReferenceImportedType(name, span);
        }
    }
}

using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        /// <summary>
        /// The checks a strict file turns from warnings into errors: a value of the wrong type, a field or method the
        /// value doesn't have, a value that doesn't fit its type, a value that may be null used unchecked, and a
        /// parameter with no type.
        /// </summary>
        internal static readonly IReadOnlySet<string> StrictCodes = new HashSet<string>(StringComparer.Ordinal)
        {
            DiagnosticCodes.UnknownMethod,
            DiagnosticCodes.TypeMismatch,
            DiagnosticCodes.UnknownField,
            DiagnosticCodes.InvalidTypedValue,
            DiagnosticCodes.MaybeNull,
            DiagnosticCodes.MissingParameterType,
            DiagnosticCodes.UnprovenType,
        };

        /// <summary>True when the file is strict: it starts with <c>strict</c>, or its project says <c>"strict": true</c>.</summary>
        internal bool IsStrictFile
        {
            get
            {
                if (Kind != DocumentKind.Script) return false;
                MarkupElement root = result.Markup.RootElements.FirstOrDefault();
                if (KScript.Runtime.StrictTypes.Declares(root)) return true;
                return result.Path != null && ProjectFor(out _) is { Strict: true };
            }
        }

        /// <summary>
        /// Strict types. <c>strict</c> goes at the top of the file. In a strict file, the type checks are errors that
        /// stop the script before it runs, and every value needs a type the checker can prove (KS5020): a variable
        /// takes its type from its value or says it, a parameter says it, a function's result is known, and a list's
        /// items have one type.
        /// </summary>
        private void CheckStrict()
        {
            CheckStrictPlacement();
            result.IsStrict = IsStrictFile;
            if (!result.IsStrict) return;

            CheckProvenTypes();
            for (int i = 0; i < result.Diagnostics.Count; i++)
            {
                Diagnostic d = result.Diagnostics[i];
                if (!StrictCodes.Contains(d.Code) || d.Severity == DiagnosticSeverity.Hint) continue;
                result.Diagnostics[i] = new Diagnostic(d.Span, DiagnosticSeverity.Error, d.Code, d.Message, d.Fixes) { Strict = true };
            }
        }

        private void CheckStrictPlacement()
        {
            MarkupElement root = result.Markup.RootElements.FirstOrDefault();
            foreach (MarkupElement e in result.Markup.RootElements.SelectMany(Descendants).Where(e => e.Name == KScript.Runtime.StrictTypes.Element))
            {
                bool first = root != null && e.Parent == root && root.ChildElements.TakeWhile(c => c != e).All(c => c.Name is "import" or KScript.Runtime.StrictTypes.Element);
                if (first) continue;
                Report(e.NameSpan, DiagnosticSeverity.Error, DiagnosticCodes.MisplacedElement, IsCode
                    ? "strict goes at the top of the file, before anything but imports."
                    : "<strict /> goes at the top of <kscript>, before anything but <import>.");
            }
        }

        /// <summary>KS5020: every variable, parameter, result, list and field of a strict file has a type the checker can prove.</summary>
        private void CheckProvenTypes()
        {
            foreach (Symbol symbol in result.Symbols.ToList())
            {
                if (symbol.DeclaringElement == null || symbol.DeclarationSpan.Length == 0 || result.ExternalDeclarations.ContainsKey(symbol) || symbol.SourcePath != null)
                    continue;
                if (symbol.DeclarationSpan.End > source.Length) continue;
                string problem = symbol.Kind switch
                {
                    SymbolKind.Variable or SymbolKind.LoopVariable => UnprovenVariable(symbol),
                    SymbolKind.Parameter when !symbol.IsField => UnprovenParameter(symbol),
                    SymbolKind.Function => UnprovenResult(symbol),
                    _ => null,
                };
                if (problem != null) Report(symbol.DeclarationSpan, DiagnosticSeverity.Error, DiagnosticCodes.UnprovenType, problem);
            }

            foreach (MarkupElement field in result.Markup.RootElements.SelectMany(Descendants).Where(e => e.Name == "field"))
            {
                if (field.Parent == null || field.GetAttribute("type") != null || field.GetAttribute("default") != null || field.GetAttribute("value") != null) continue;
                MarkupAttribute name = field.GetAttribute("name");
                if (name?.Value == null) continue;
                string owner = field.Parent.GetAttributeValue("name") ?? field.Parent.Name;
                Report(name.Value.SourceSpan, DiagnosticSeverity.Error, DiagnosticCodes.UnprovenType,
                    $"Give {owner}'s {name.ValueText.Trim()} field a type, such as {name.ValueText.Trim()}: string, or a default to take one from. In a strict file every field has one.");
            }
        }

        private string UnprovenVariable(Symbol symbol)
        {
            if (symbol.DeclaredType != null) return Unproven(symbol.Shape, "$" + symbol.Name, declared: true);
            if (symbol.HoldsSeveralTypes)
                return $"${symbol.Name} is given values of different types. In a strict file a variable keeps one type: write it, such as ${symbol.Name}: number = 0, or use another variable.";
            return Unproven(symbol.Shape, "$" + symbol.Name, declared: false);
        }

        private string UnprovenParameter(Symbol symbol)
        {
            // A function's own parameters say their type (KS6007 asks for it), or take it from their default.
            if (symbol.ParameterType != null) return null;
            bool lambda = symbol.DeclaringElement.Name != "fn" || !functionParameters.TryGetValue(symbol.DeclaringElement, out List<Symbol> own) || !own.Contains(symbol);
            if (!lambda)
            {
                return symbol.Shape.IsVague && result.Diagnostics.All(d => d.Code != DiagnosticCodes.MissingParameterType || !d.Span.Equals(symbol.DeclarationSpan))
                    ? $"Give {symbol.Name} a type, such as {symbol.Name}: string. In a strict file every parameter has one."
                    : null;
            }
            if (!symbol.Shape.IsVague) return Unproven(symbol.Shape, symbol.Name, declared: false);
            return $"The checker can't tell what {symbol.Name} is here. In a strict file it needs a type: write fn({symbol.Name}: string) => ..., or call the function on a list whose items have a type.";
        }

        private string UnprovenResult(Symbol symbol)
        {
            MarkupElement fn = symbol.DeclaringElement;
            if (fn.Name != "fn" || fn.GetAttribute("returns") != null || fn.GetAttribute("signature") != null) return null;
            if (!GivesValue(fn)) return null;
            if (symbol.ReturnShape.IsVague)
                return $"The checker can't tell what {symbol.Name} gives back. In a strict file write it: fn {symbol.Name}(...): string.";
            return symbol.ReturnShape.Type == KType.List && (symbol.ReturnShape.Element == null || symbol.ReturnShape.Element.IsVague)
                ? $"The checker can't tell what the items of the list {symbol.Name} gives back are. In a strict file write it: fn {symbol.Name}(...): string[]."
                : null;
        }

        /// <summary>True when a function gives a value: an expression body, or a return with a value of its own (not a nested function's).</summary>
        private static bool GivesValue(MarkupElement fn)
        {
            if (fn.GetAttribute("value") != null) return true;
            return Returns(fn).Any();

            static IEnumerable<MarkupElement> Returns(MarkupElement e) => e.ChildElements.SelectMany(c =>
                c.Name == "fn" ? Enumerable.Empty<MarkupElement>()
                : c.Name == "return" && c.GetAttribute("value") != null ? new[] { c }
                : Returns(c));
        }

        /// <summary>The problem with a value's proven type, or null when the type is known all the way down.</summary>
        private static string Unproven(TypeShape shape, string name, bool declared)
        {
            if (declared)
            {
                // A written type is the proof, any included: the run converts each value to it or stops.
                return null;
            }
            if (shape == null || shape.Type == KType.Null)
                return $"{name} starts as null, so the checker can't tell what it holds. In a strict file write its type: {name}: string? = null.";
            if (shape.IsVague)
                return $"The checker can't tell what {name} holds. In a strict file write its type, such as {name}: string = ..., or give it a value whose type is known.";
            if (shape.Type is KType.List or KType.Set && (shape.Element == null || shape.Element.IsVague))
                return $"The checker can't tell what the items of {name} are. In a strict file write the item type, such as {name}: string[] = [].";
            return null;
        }
    }
}

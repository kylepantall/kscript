using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    public sealed partial class Analyzer
    {
        /// <summary>
        /// Why a value of <paramref name="actual"/>'s shape can't go where <paramref name="expected"/> is declared (a
        /// parameter, a return type), or null when it fits or the editor can't tell. Only kinds the runtime never turns
        /// into one another are reported: a list or map for text, text or a number for a list, a list for a number. A
        /// number for text is fine (the runtime writes it as text), and so is anything of no known type.
        /// </summary>
        internal static string AssignProblem(TypeShape actual, string expected)
        {
            if (actual == null || expected == null || actual.Type is KType.Any or null)
            {
                return null;
            }
            string type = TypeText.WithoutOptional(expected).Trim();
            if (actual.Type == KType.Null)
            {
                return null; // Null for a required type has its own check.
            }
            string kind = actual.Type switch
            {
                KType.List => "a list",
                KType.Map => actual.Instance == null && actual.Name == null ? "a map" : null,
                KType.String => actual.Enum == null && actual.Spelling == null ? "text" : null,
                KType.Number => "a number",
                KType.Bool => "true or false",
                _ => null,
            };
            if (kind == null)
            {
                return null;
            }
            if (TypeText.IsList(type))
            {
                return actual.Type is KType.String or KType.Number or KType.Bool or KType.Map ? $"this value is {kind}, not a list" : null;
            }
            return type switch
            {
                "string" when actual.Type is KType.List or KType.Map => $"this value is {kind}, not text",
                "int" or "float" or "number" when actual.Type is KType.List or KType.Map or KType.Bool => $"this value is {kind}, not a number",
                "bool" when actual.Type is KType.List or KType.Map => $"this value is {kind}, not true or false",
                _ => null,
            };
        }

        /// <summary>
        /// <c>$post.rank == '2'</c>: a number compared with quoted text. Numeric text still compares equal, so it is a
        /// warning that says to write the number; other text never equals a number, so the comparison is always the same.
        /// Only a value declared as a number is checked: '3' == 3 and 1 !== '1' are deliberate.
        /// </summary>
        private void CheckEqualityKinds(BinaryNode compare, ExpressionRegion region)
        {
            if (compare.Operator is not ("==" or "!=")) return;
            (ExprNode number, LiteralNode text) = compare.Right is LiteralNode { Kind: LiteralKind.String, Template: null } right ? (compare.Left, right)
                : compare.Left is LiteralNode { Kind: LiteralKind.String, Template: null } left ? (compare.Right, left) : (null, null);
            if (number == null || number is LiteralNode || Infer(number, region) is not { Type: KType.Number, Declared: true } shape || shape.ValueChoices != null)
            {
                return;
            }
            string written = region.Source.Value.Substring(number.Span.Start, number.Span.Length).Trim();
            bool numeric = double.TryParse(text.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _);
            bool equal = compare.Operator == "==";
            Report(region.Source.ToSource(text.Span), DiagnosticSeverity.Warning, DiagnosticCodes.TypeMismatch, numeric
                ? $"{written} is a number, so compare it with {text.Value.Trim()}, not the text '{text.Value}'."
                : $"{written} is a number and '{text.Value}' is text, so this is always {(equal ? "false" : "true")}.");
        }
    }
}

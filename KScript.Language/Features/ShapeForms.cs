using KScript.Syntax;

namespace KScript.Language.Features
{
    /// <summary>
    /// Signature help for <c>-&gt;shapes()</c>, one form per way it is called, so the helper never shows arguments that
    /// don't go together (a mask's call has no <c>of:</c>, a circle no <c>size:</c>):
    /// <c>shapes(mask, rotated?, repeated?, blank?)</c>, <c>shapes(square | rectangle, of:, rotated?, blank?)</c>,
    /// <c>shapes(line, of:, size:, rotated?, blank?)</c> and <c>shapes(circle, of:, radius:, distance?, blank?)</c>.
    /// All four are listed while the brackets are empty; the arguments written pick the one shown.
    /// </summary>
    public sealed partial class LanguageService
    {
        /// <summary>Each form's parameters, by name, and the text each highlights (null for its own label).</summary>
        private static readonly (string Name, string Highlight)[][] ShapeFormParameters =
        {
            new[] { ("mask", (string)null), ("rotated", null), ("repeated", null), ("blank", null) },
            new[] { ("square", "square | rectangle"), ("rectangle", "square | rectangle"), ("of", null), ("rotated", null), ("blank", null) },
            new[] { ("line", (string)null), ("of", null), ("size", null), ("rotated", null), ("blank", null) },
            new[] { ("circle", (string)null), ("of", null), ("radius", null), ("distance", null), ("blank", null) },
        };

        /// <summary>The label each form's parameter shows: the shape words bare, the rest as the catalog writes them.</summary>
        private static string ShapeFormLabel(string name, string catalogLabel) => name switch
        {
            "mask" => "mask: Mask | Mask[]",
            "square" or "rectangle" or "line" or "circle" => name,
            "of" or "size" or "radius" => catalogLabel.Replace("?:", ":", StringComparison.Ordinal),
            _ => catalogLabel,
        };

        /// <summary>
        /// Replaces the one catalog signature of <c>-&gt;shapes()</c> in <paramref name="signatures"/> with its four
        /// forms, and returns the form the written arguments pick; null for any other call.
        /// </summary>
        private static int? ShapeForms(ExprNode node, ArgumentList args, List<SignatureInfo> signatures)
        {
            if (node is not MethodCallNode { Name: "shapes" } || signatures.Count != 1) return null;
            SignatureInfo catalog = signatures[0];
            List<string> names = catalog.Details?.Select(d => d.Name).ToList();
            if (names == null || ShapeFormParameters.SelectMany(f => f).Any(p => !names.Contains(p.Name))) return null;

            string prefix = catalog.Label.Substring(0, catalog.Label.IndexOf('(') + 1);
            signatures.Clear();
            foreach ((string Name, string Highlight)[] form in ShapeFormParameters)
            {
                int[] at = form.Select(p => names.IndexOf(p.Name)).ToArray();
                var labels = form.Select((p, i) => ShapeFormLabel(p.Name, catalog.Parameters[at[i]].Label)).ToList();
                // square | rectangle is one slot in the label: either word fills it.
                var shown = new List<string>();
                for (int i = 0; i < form.Length; i++)
                {
                    string text = form[i].Highlight ?? labels[i];
                    if (shown.LastOrDefault() != text) shown.Add(text);
                }
                signatures.Add(new SignatureInfo
                {
                    Label = prefix + string.Join(", ", shown) + ")",
                    Documentation = catalog.Documentation,
                    Parameters = at.Select((index, i) => (labels[i], catalog.Parameters[index].Documentation)).ToList(),
                    Highlights = form.Select(p => p.Highlight).ToList(),
                    Details = at.Select(index => catalog.Details[index]).ToList(),
                    ParameterTypes = catalog.ParameterTypes == null ? null : at.Select(index => catalog.ParameterTypes[index]).ToList(),
                    DeprecatedParameters = catalog.DeprecatedParameters,
                    ModelParameters = catalog.ModelParameters,
                });
            }

            // The first argument that only one form takes picks it: a mask (by name, or any value that isn't a shape
            // word or a flag), a shape word, or a name only that form has. Nothing written yet: the mask form, first.
            foreach (ArgumentNode a in args.Arguments)
            {
                string word = a.Name ?? FlagName(a);
                if (a.Name == null && word == null || word == "mask") return 0;
                int only = Enumerable.Range(0, ShapeFormParameters.Length)
                    .Where(f => ShapeFormParameters[f].Any(p => p.Name == word)).DefaultIfEmpty(-1).ToList() is { Count: 1 } one ? one[0] : -1;
                if (only >= 0) return only;
                if (a.Name == null && !names.Contains(word)) return 0;
            }
            return 0;
        }
    }
}

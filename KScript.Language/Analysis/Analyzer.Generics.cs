using KScript.Syntax;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// Type parameters, <c>fn same&lt;T&gt;(a: T, b: T)</c>: one call gives each one type, so <c>@same(1, 'x')</c> is the
    /// error the run would stop with. What a call returns is worked out in <see cref="TypeInference.GenericReturn"/>.
    /// </summary>
    public sealed partial class Analyzer
    {
        private void CheckGenericCall(Symbol fn, CommandCallNode call, ExpressionRegion region)
        {
            IReadOnlyList<string> names = TypeInference.TypeParametersOf(fn.DeclaringElement);
            if (names.Count == 0) return;
            TypeInference inference = types ??= new TypeInference(catalog, result);
            Dictionary<string, (TypeShape Shape, ArgumentNode From)> bound = inference.BindTypeParameters(fn, call, region);
            foreach ((FunctionParameter parameter, ArgumentNode argument) in TypeInference.ArgumentsOf(fn, call))
            {
                string name = parameter.Type?.Trim().TrimEnd('?').Trim();
                if (name == null || !names.Contains(name, StringComparer.Ordinal) || !bound.TryGetValue(name, out var first) || ReferenceEquals(first.From, argument)) continue;
                TypeShape given = Infer(argument.Value, region);
                if (given.IsVague || first.Shape.IsVague || SameKind(given, first.Shape)) continue;
                string from = first.From.Name ?? TypeInference.ArgumentsOf(fn, call).First(x => ReferenceEquals(x.Argument, first.From)).Parameter.Name;
                Report(region.Source.ToSource(argument.Value.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    $"@{fn.Name}() takes one type for {name}: '{from}' is {Described(first.Shape)}, so '{parameter.Name}' must be too, but this is {Described(given)}.");
            }
        }

        /// <summary>Two shapes the run counts as one type: both numbers, both text, or records of one type.</summary>
        private static bool SameKind(TypeShape a, TypeShape b) =>
            a.Type == b.Type && (a.Name == null || b.Name == null || a.Name == b.Name);

        private static string Described(TypeShape shape) => shape.Name != null ? $"a {shape.Name}" : shape.Type switch
        {
            KType.Number => "a number",
            KType.String => "text",
            KType.Bool => "true or false",
            KType.List => "a list",
            KType.Map => "a map",
            _ => "a " + shape.Type,
        };
    }
}

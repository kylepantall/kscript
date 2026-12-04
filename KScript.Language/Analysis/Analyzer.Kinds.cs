using System.Globalization;
using KScript.Metadata;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// Checks for values of the wrong kind, found before the script runs: a misspelt field of a map, arithmetic on text
    /// or a list, and text given where a number is needed. They only speak up when the value is certain (a literal, or
    /// a variable that only ever holds one), so a value that might be right at run time is left alone.
    /// </summary>
    public sealed partial class Analyzer
    {
        /// <summary>Variables declared with plain text: <c>name = 'Joan'</c>.</summary>
        private readonly Dictionary<Symbol, string> literalTexts = new Dictionary<Symbol, string>();

        /// <summary>Field names the document assigns somewhere: <c>$person.email = ...</c>, <c>$person['email'] = ...</c>.</summary>
        private readonly HashSet<string> writtenFields = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Warnings that only hold if something stays true to the end of the document.</summary>
        private readonly List<(Func<bool> StillTrue, Action Report)> deferred = new List<(Func<bool>, Action)>();

        private void ReportDeferred()
        {
            foreach ((Func<bool> stillTrue, Action report) in deferred)
            {
                if (stillTrue())
                {
                    report();
                }
            }
            deferred.Clear();
        }

        /// <summary>True while the variable is never given another value after it is declared.</summary>
        private bool NeverChanges(Symbol symbol) =>
            !result.References.Any(r => r.Symbol == symbol && r.IsWrite && !r.IsDeclaration);

        private static bool IsNumberText(string text) => NumberText.IsNumber(text);

        /// <summary>
        /// Says what <paramref name="node"/> is when it can't be a number: text that isn't one (<c>'Joan'</c>, or a
        /// variable that only holds it), a list, a map or a function. Null when it could be a number.
        /// </summary>
        private string NotANumber(ExprNode node, ExpressionRegion region, out Symbol holder)
        {
            holder = null;
            switch (node)
            {
                case LiteralNode { Kind: LiteralKind.String, Template: null } text:
                    return IsNumberText(text.Value) ? null : $"'{Shown(text.Value)}' is text";

                case VariableNode v:
                {
                    int offset = region.Source.ToSource(v.Span).Start;
                    Symbol symbol = result.RootScope.Innermost(offset).Lookup(v.Name, offset);
                    if (symbol != null && literalTexts.TryGetValue(symbol, out string held))
                    {
                        holder = symbol;
                        return IsNumberText(held) ? null : $"${v.Name} holds the text '{Shown(held)}'";
                    }
                    break;
                }

                case ListNode _:
                    return "this is a list";

                case MapNode _:
                    return "this is a map";

                case LambdaNode { DotName: not null }:
                    // .count in a method is the record's field; .red is an enum's word. Neither is a function here.
                    break;

                case LambdaNode _:
                    return "this is a function";
            }

            TypeShape shape = Infer(node, region);
            return shape.Type == KType.List ? (node is VariableNode list ? $"${list.Name} is a list" : "this is a list")
                : shape.Type == KType.Map && shape.Name == null ? (node is VariableNode map ? $"${map.Name} is a map" : "this is a map")
                : null;
        }

        private static string Shown(string text) => text.Length > 24 ? text.Substring(0, 23) + "…" : text;

        private void WarnUnless(Symbol holder, TextSpan span, string code, string message, IReadOnlyList<QuickFix> fixes = null)
        {
            if (holder == null)
            {
                Report(span, DiagnosticSeverity.Warning, code, message, fixes);
                return;
            }
            deferred.Add((() => NeverChanges(holder), () => Report(span, DiagnosticSeverity.Warning, code, message, fixes)));
        }

        /// <summary>
        /// <c>'Joan' - 1</c>, <c>$names / 2</c>, <c>[1, 2] + 3</c>: arithmetic that stops the script when it runs. Text
        /// that reads as a number (<c>'5' - 1</c>), text joined with + and text repeated with * are all fine.
        /// </summary>
        private void CheckArithmetic(BinaryNode binary, ExpressionRegion region)
        {
            string op = binary.Operator;
            // A date moves only by a duration (or a native type whose operators move it); date - date is a duration.
            if (op is "+" or "-" && Infer(binary.Left, region).Type == KType.Date
                && TypeInference.OperandType(Infer(binary.Right, region)) is string by && (by != KType.String || op == "-")
                && !(op == "-" && by == KType.Date) && NativeTypes.Operator(op, KType.Date, by) == null)
            {
                Report(region.Source.ToSource(binary.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    by == KType.Number ? KScript.Runtime.Values.DatePlusNumber : KScript.Runtime.Values.DateMovesOnlyByDuration(Described(binary.Right, by, region)));
                return;
            }
            if (CheckNativeArithmetic(binary, region))
            {
                return;
            }
            if (op is "+" or "-" && Infer(binary.Left, region).Type == KType.Set)
            {
                // A set's + and - take a set or a list: $colours - ['?'].
                string other = TypeInference.OperandType(Infer(binary.Right, region));
                if (binary.Right is not ListNode && other is not (null or KType.List or KType.Set or KType.Any))
                {
                    Report(region.Source.ToSource(binary.Right.Span), DiagnosticSeverity.Warning, DiagnosticCodes.TypeMismatch, KScript.Runtime.SetValue.OperatorNeedsItems(op));
                }
                return;
            }
            if (op == "+")
            {
                CheckAddition(binary, region);
                return;
            }

            string left = NotANumber(binary.Left, region, out Symbol leftHolder);
            string right = NotANumber(binary.Right, region, out Symbol rightHolder);
            bool repeats = op == "*" && left != null && left.Contains("text", StringComparison.Ordinal);
            if (repeats && right == null)
            {
                return; // 'ab' * 3 repeats the text.
            }
            if (right != null)
            {
                bool swapped = op == "*" && left == null && right.Contains("text", StringComparison.Ordinal);
                WarnUnless(rightHolder, region.Source.ToSource(binary.Right.Span), DiagnosticCodes.TypeMismatch,
                    $"'{binary.OperatorText}' needs a number here, but {right}." + (swapped ? " To repeat text, put the text first: 'ab' * 3." : string.Empty));
            }
            if (left != null && !repeats)
            {
                WarnUnless(leftHolder, region.Source.ToSource(binary.Left.Span), DiagnosticCodes.TypeMismatch,
                    $"'{binary.OperatorText}' needs a number here, but {left}.");
            }
        }

        /// <summary>
        /// Arithmetic with a native value on a side (<c>1h + 30m</c>, <c>@now() + 1h</c>, <c>1h * 1h</c>): fine when a
        /// native type declares the pair, and a warning that says what the type does take when none does, as the
        /// runtime would stop with. True when a native value is on a side, so the number checks don't apply.
        /// </summary>
        private bool CheckNativeArithmetic(BinaryNode binary, ExpressionRegion region)
        {
            TypeShape left = Infer(binary.Left, region);
            TypeShape right = Infer(binary.Right, region);
            string lt = TypeInference.OperandType(left), rt = TypeInference.OperandType(right);
            NativeTypeInfo native = NativeTypes.Get(lt) ?? NativeTypes.Get(rt);
            if (native == null)
            {
                return false;
            }
            // Text joins with + ('took ' + $d), text on the other side may be parsed ($d - '15m'), and an unknown side may fit.
            if (lt is null or KType.String || rt is null or KType.String || NativeTypes.Operator(binary.Operator, lt, rt) != null)
            {
                return true;
            }
            List<string> takes = NativeTypes.OperatorsFor(binary.Operator, native.Name).Where(o => o.Left != null && o.Operator != "..").Select(o => o.Display).ToList();
            Report(region.Source.ToSource(binary.Span), DiagnosticSeverity.Warning, DiagnosticCodes.TypeMismatch,
                $"'{binary.Operator}' doesn't work on {Described(binary.Left, lt, region)} and {Described(binary.Right, rt, region)}."
                + (takes.Count > 0 ? $" With {native.Name} it takes {string.Join(", ", takes)}." : $" {NativeValues(native)} have no '{binary.Operator}'."));
            return true;
        }

        /// <summary>
        /// <c>$a &lt; $b</c> on a native type with no order: the runtime stops with "Sku values have no order", so the
        /// editor says it first.
        /// </summary>
        private void CheckNativeOrdering(BinaryNode binary, ExpressionRegion region)
        {
            string lt = TypeInference.OperandType(Infer(binary.Left, region));
            string rt = TypeInference.OperandType(Infer(binary.Right, region));
            NativeTypeInfo native = NativeTypes.Get(lt) ?? NativeTypes.Get(rt);
            if (native == null || native.Ordering != "none")
            {
                return;
            }
            Report(region.Source.ToSource(binary.Span), DiagnosticSeverity.Warning, DiagnosticCodes.TypeMismatch,
                $"{NativeValues(native)} have no order, so '{binary.Operator}' can't compare them. Compare a field, or the text with ->to_string().");
        }

        /// <summary>"Duration values", for messages that match the runtime's.</summary>
        private static string NativeValues(NativeTypeInfo native) => char.ToUpperInvariant(native.Name[0]) + native.Name[1..] + " values";

        /// <summary>A side as the runtime describes a value: a duration (1h), a number ($n).</summary>
        private static string Described(ExprNode node, string type, ExpressionRegion region)
        {
            TextSpan span = node.Span;
            string text = span.End <= region.Source.Value.Length ? region.Source.Value.Substring(span.Start, span.End - span.Start).Trim() : string.Empty;
            string kind = NativeTypes.Get(type)?.WithArticle ?? (type == KType.Number ? "a number" : "a " + type);
            return text.Length == 0 ? kind : $"{kind} ({Shown(text)})";
        }

        /// <summary>Values that are never a function, a list, a map or text, whatever they hold.</summary>
        private static bool IsPlainScalar(string type) => type is KType.Number or KType.Bool or KType.Date or KType.Null;

        private static string ScalarKind(string type) => type switch
        {
            KType.Bool => "true or false",
            KType.Null => "null",
            _ => Article(type),
        };

        /// <summary><c>$count(1)</c>: a number, true/false or date held in a variable can't be called, so the run stops there.</summary>
        private void CheckCallable(CallNode call, ExpressionRegion region)
        {
            TypeShape callee = Infer(call.Callee, region);
            string written = region.Source.Value.Substring(call.Callee.Span.Start, call.Callee.Span.Length).Trim();
            int given = call.Arguments.Count(a => a.Name == null);
            if (callee.Type == KType.Fn && callee.Arity >= 0 && given > callee.Arity && call.Arguments.Count == given)
            {
                // $f = fn(a) => $a, then $f(1, 2): the run stops, because the 2 has nowhere to go.
                Report(region.Source.ToSource(call.Arguments[callee.Arity].Value.Span), DiagnosticSeverity.Error, DiagnosticCodes.ArgumentCount,
                    KScript.Runtime.Lambda.TooManyArguments(written, callee.Arity, given));
                return;
            }
            if (!IsPlainScalar(callee.Type)) return;
            Report(region.Source.ToSource(call.Callee.Span), DiagnosticSeverity.Warning, DiagnosticCodes.TypeMismatch,
                $"{written} is {ScalarKind(callee.Type)}, not a function, so it can't be called.");
        }

        /// <summary><c>$count[0]</c>: a number, true/false or date has no items, so the run stops there.</summary>
        private void CheckIndexable(IndexNode index, ExpressionRegion region)
        {
            TypeShape target = Infer(index.Target, region);
            if (!IsPlainScalar(target.Type) || target.Type == KType.Null) return;
            Report(region.Source.ToSource(index.Target.Span), DiagnosticSeverity.Warning, DiagnosticCodes.TypeMismatch,
                $"Can't index into {ScalarKind(target.Type)}: only a list, a map and text have items to read with [ ].");
        }

        /// <summary><c>$list + 1</c>: + joins two lists, two maps or text, but a list and a number is an error.</summary>
        private void CheckAddition(BinaryNode binary, ExpressionRegion region)
        {
            TypeShape left = Infer(binary.Left, region);
            TypeShape right = Infer(binary.Right, region);
            if (left.Type == KType.List && right.Type == KType.Number)
            {
                Report(region.Source.ToSource(binary.Right.Span), DiagnosticSeverity.Warning, DiagnosticCodes.TypeMismatch,
                    "'+' joins two lists, but this is a number. To add an item to a list, use ->push(item).");
            }
            else if (left.Type == KType.Number && right.Type == KType.List)
            {
                Report(region.Source.ToSource(binary.Left.Span), DiagnosticSeverity.Warning, DiagnosticCodes.TypeMismatch,
                    "'+' joins two lists, but this is a number. To add an item to the start of a list, use ->prepend(item).");
            }
        }

        /// <summary>An argument that reached a parameter which needs a number: <c>->repeat('x')</c>, <c>@double('five')</c> for <c>fn double(n: int)</c>.</summary>
        private void CheckNumberArgument(ArgumentNode a, ParameterSlot slot, ExpressionRegion region)
        {
            if (slot.Type is not ("number" or "int" or "float") || a.Value == null)
            {
                return;
            }
            string problem = NotANumber(a.Value, region, out Symbol holder);
            if (problem == null)
            {
                return;
            }
            // Written right here (text that isn't a number, a list, a map), it never converts: the binder refuses it at run time.
            if (holder == null && a.Value is LiteralNode { Kind: LiteralKind.String, Template: null } or ListNode or MapNode)
            {
                Report(region.Source.ToSource(a.Value.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, $"The '{slot.Name}' argument needs a number, but {problem}.");
                return;
            }
            WarnUnless(holder, region.Source.ToSource(a.Value.Span), DiagnosticCodes.TypeMismatch,
                $"The '{slot.Name}' argument needs a number, but {problem}.");
        }

        /// <summary>
        /// <c>$person.nmae</c> where $person was written as <c>{ name: ..., age: ... }</c>: a field the map doesn't have
        /// reads as nothing, so a near miss of a field it does have is almost always a typo.
        /// </summary>
        private void CheckMapField(TypeShape target, MemberNode member, ExpressionRegion region)
        {
            if (target.Type == KType.String || target.Type == KType.Number || target.Type == KType.Bool || (target.Type == KType.List && member.Name is "count" or "length"))
            {
                // $name.upper: a method needs -> and ( ).
                TextSpan at = region.Source.ToSource(TextSpan.FromBounds(member.NameSpan.Start - 1, member.NameSpan.End));
                // .length is the habit from other languages: the method is ->count().
                string called = member.Name == "length" && target.Type is KType.String or KType.List ? "count" : member.Name;
                bool method = catalog.GetMethods(called, target.Type).Any(m => KType.AcceptsMethod(m.ReceiverType, m.Name, target.Type));
                string what = target.Type == KType.String ? "Text has" : target.Type == KType.List ? "A list has" : target.Type == KType.Number ? "A number has" : "A true/false value has";
                Report(at, DiagnosticSeverity.Warning, DiagnosticCodes.UnknownField,
                    $"{what} no fields, so .{member.Name} stops the script." + (method ? $" To call the method, write ->{called}()." : string.Empty),
                    method && !member.NullSafe ? new[] { new QuickFix($"Change to ->{called}()", new TextChange(at, "->" + called + "()")) } : null);
                return;
            }
            if (target.Type != KType.Map || target.Name != null || target.Closed || target.Kind != null || target.IsFrozen || member.Name.Length == 0
                || target.Fields.Count == 0 || target.Fields.ContainsKey(member.Name) || target.Fields.Values.Any(f => f.Declaration == null))
            {
                return;
            }
            // Short names (x and y, a and b) are close to each other without being typos.
            string close = member.Name.Length < 3 ? null : Spelling.Closest(member.Name, target.Fields.Keys.Where(k => k.Length >= 3));
            if (close == null)
            {
                return;
            }
            TextSpan span = region.Source.ToSource(member.NameSpan);
            string name = member.Name;
            IReadOnlyList<QuickFix> fixes = new[] { new QuickFix($"Change to {close}", new TextChange(span, close)) };
            deferred.Add((() => !writtenFields.Contains(name), () => Report(span, DiagnosticSeverity.Warning, DiagnosticCodes.UnknownField,
                $"This map has no field '{name}', so this reads as nothing. Did you mean {close}?", fixes)));
        }
    }
}

using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// Null rules: a field read or a method called on a value that may be null (a function declared <c>: Repo?</c>, a
    /// field declared <c>license?</c>, a variable or parameter typed <c>Repo?</c>) stops the run when it is null, unless
    /// something on the way checks it: <c>if $repo != null { … }</c>, <c>if $repo == null { return }</c> above it,
    /// <c>$repo and $repo.name</c>, <c>$repo ? $repo.name : ''</c>, or <c>$repo?.name</c>.
    /// </summary>
    public sealed partial class Analyzer
    {
        /// <summary>The method names that take null as their receiver (<c>$x->or(1)</c>), from the catalog's any-methods.</summary>
        private HashSet<string> nullReceiverMethods;

        /// <summary>Reports <paramref name="target"/> when it may be null here and nothing checked it.</summary>
        private void CheckMaybeNull(ExprNode target, string access, ExpressionRegion region)
        {
            if (region?.Parse?.Root == null || target == null) return;
            if (NullSource(target, region, 0) is not string why) return;
            string text = region.Source.Value;
            string written = Squeeze(text, target.Span);
            if (written.Length == 0 || GuardedWithin(region.Parse.Root, target, written, text)) return;
            if (GuardedByStatements(region.Element, written)) return;
            string shown = text.Substring(target.Span.Start, target.Span.Length).Trim();
            string advice = target is VariableNode or MemberNode
                ? $"Check it first (if {shown} != null), or give a default with ??."
                : "Keep it in a variable and check that first, or give a default with ??.";
            Report(region.Source.ToSource(target.Span), DiagnosticSeverity.Warning, DiagnosticCodes.MaybeNull,
                $"{shown} may be null ({why}), and {access} on null stops the script. {advice}");
        }

        /// <summary>True when a method of this name runs on null as well (<c>->or()</c>, <c>->is_a()</c>).</summary>
        private bool TakesNull(string method)
        {
            nullReceiverMethods ??= new HashSet<string>(catalog.Methods.Where(m => m.ReceiverType == KType.Any).Select(m => m.Name), StringComparer.Ordinal);
            return nullReceiverMethods.Contains(method);
        }

        /// <summary>Why the value may be null, in words, or null when it can't be (or the editor can't tell).</summary>
        private string NullSource(ExprNode node, ExpressionRegion region, int depth)
        {
            if (depth > 4) return null;
            switch (node)
            {
                case CommandCallNode call:
                {
                    int offset = region.Source.ToSource(call.Span.Start);
                    Symbol function = region.Scope?.Lookup(call.Name, offset);
                    string returns = function?.Kind == SymbolKind.Function ? function.DeclaringElement?.GetAttributeValue("returns")?.Trim() : null;
                    return returns != null && returns.EndsWith('?') ? $"@{call.Name}() returns {returns}" : null;
                }
                case MemberNode { NullSafe: false } member when member.Name.Length > 0:
                {
                    TypeShape owner = Infer(member.Target, region);
                    // A model's fields are the database's: a relation or a column is loaded, and the run says so if it is missing.
                    if (owner.Table != null || !owner.Fields.TryGetValue(member.Name, out FieldInfo field) || !field.MayBeNull || IsCollection(field.ValueType ?? string.Empty)) return null;
                    // $rule = Rule(recipient: 'desk'), then $rule.recipient: it was given just above.
                    if (member.Target is VariableNode built && GivenWhenMade(built, member.Name, region)) return null;
                    return $"{owner.Name ?? "its type"}.{member.Name} is {field.ValueType}";
                }
                case VariableNode variable:
                    return VariableNullSource(variable, region, depth);
                default:
                    return null;
            }
        }

        /// <summary>An optional list, set or map field is empty, not null, when it isn't given.</summary>
        private static bool IsCollection(string type)
        {
            string t = type.Trim().TrimEnd('?').Trim();
            return t.EndsWith("[]", StringComparison.Ordinal) || t is KType.List or KType.Map or KType.Set
                || t.StartsWith("set(", StringComparison.Ordinal) || t.StartsWith("map(", StringComparison.Ordinal) || t.StartsWith("list(", StringComparison.Ordinal);
        }

        /// <summary>The variable was last made by a constructor call that gives <paramref name="field"/> a value other than null.</summary>
        private bool GivenWhenMade(VariableNode variable, string field, ExpressionRegion region)
        {
            int offset = region.Source.ToSource(variable.Span.Start);
            if (region.Scope?.Lookup(variable.Name, offset) is not Symbol symbol) return false;
            (ExprNode value, _) = LastAssignment(symbol, offset);
            IEnumerable<ArgumentNode> arguments = value switch
            {
                CallNode call => call.Arguments,
                CommandCallNode command => command.Arguments,
                _ => Enumerable.Empty<ArgumentNode>(),
            };
            foreach (ArgumentNode argument in arguments)
            {
                if (argument.Name == field) return argument.Value is not LiteralNode { Kind: LiteralKind.Null };
                if (argument.Name == null && argument.Value is MapNode map
                    && map.Entries.FirstOrDefault(e => e.Key == field) is MapEntryNode entry) return entry.Value is not LiteralNode { Kind: LiteralKind.Null };
            }
            return false;
        }

        private string VariableNullSource(VariableNode variable, ExpressionRegion region, int depth)
        {
            int offset = region.Source.ToSource(variable.Span.Start);
            Symbol symbol = region.Scope?.Lookup(variable.Name, offset);
            if (symbol == null || symbol.Kind is not (SymbolKind.Variable or SymbolKind.Parameter)) return null;
            string declared = symbol.Kind == SymbolKind.Parameter ? symbol.ParameterType : symbol.DeclaredType;
            (ExprNode value, ExpressionRegion valueRegion) = LastAssignment(symbol, offset);
            if (value != null)
            {
                // $repo = null: the read already says it is null, with the run's own words.
                if (value is LiteralNode { Kind: LiteralKind.Null }) return null;
                return NullSource(value, valueRegion, depth + 1);
            }
            return declared != null && declared.Trim().EndsWith('?') ? $"${variable.Name} is declared {declared.Trim()}" : null;
        }

        /// <summary>The last value given to the variable above <paramref name="before"/>, in the order the source reads.</summary>
        private (ExprNode Value, ExpressionRegion Region) LastAssignment(Symbol symbol, int before)
        {
            (ExprNode, ExpressionRegion) last = default;
            int at = -1;
            foreach (ExpressionRegion r in result.Regions)
            {
                if (r.Parse?.Root == null || r.Scope == null) continue;
                // <let name="x" value="…"> and <set>: the value attribute is the region.
                if (r.Element?.Name is "let" or "set" && r.Attribute?.Name == "value" && r.Element.GetAttributeValue("name")?.Trim().TrimStart('$') == symbol.Name)
                {
                    int start = r.Element.Span.Start;
                    if (start < before && start > at && SameSymbol(r, symbol, r.Element.Span.End))
                    {
                        at = start;
                        last = (r.Parse.Root, r);
                    }
                    continue;
                }
                foreach (AssignmentNode assign in Descendants(r.Parse.Root).OfType<AssignmentNode>())
                {
                    if (assign.Name != symbol.Name || assign.Target is not (VariableNode or IdentifierNode) || assign.Operator != "=") continue;
                    int start = r.Source.ToSource(assign.Span.Start);
                    if (start < before && start > at && SameSymbol(r, symbol, r.Source.ToSource(assign.Span.End)))
                    {
                        at = start;
                        last = (assign.Value, r);
                    }
                }
            }
            return last;
        }

        private static bool SameSymbol(ExpressionRegion region, Symbol symbol, int offset) =>
            ReferenceEquals(region.Scope.Innermost(offset).Lookup(symbol.Name, offset), symbol) || ReferenceEquals(region.Scope.Lookup(symbol.Name, offset), symbol);

        private static IEnumerable<ExprNode> Descendants(ExprNode node)
        {
            if (node == null) yield break;
            yield return node;
            foreach (ExprNode child in node.Children)
                foreach (ExprNode d in Descendants(child))
                    yield return d;
        }

        /// <summary>The text of a node with its spaces taken out, so <c>$a . b</c> and <c>$a.b</c> are the same value.</summary>
        private static string Squeeze(string text, TextSpan span)
        {
            if (span.End > text.Length) return string.Empty;
            return new string(text.Substring(span.Start, span.Length).Where(c => !char.IsWhiteSpace(c)).ToArray());
        }

        /// <summary>
        /// Whether <paramref name="test"/> having the outcome <paramref name="whenTrue"/> means the value written as
        /// <paramref name="written"/> isn't null: <c>$x != null</c>, <c>$x</c>, <c>$x is Repo</c>, <c>not ($x == null)</c>,
        /// and <c>and</c> / <c>or</c> of those.
        /// </summary>
        private static bool Guards(ExprNode test, string written, bool whenTrue, string text)
        {
            switch (test)
            {
                case BinaryNode { Operator: "!=" or "!==" or "==" or "===" } compare:
                {
                    ExprNode other = compare.Right is LiteralNode { Kind: LiteralKind.Null } ? compare.Left
                        : compare.Left is LiteralNode { Kind: LiteralKind.Null } ? compare.Right : null;
                    if (other == null || Squeeze(text, other.Span) != written) return false;
                    return compare.Operator is "!=" or "!==" ? whenTrue : !whenTrue;
                }
                case BinaryNode { Operator: "&&" or "and" } both:
                    return whenTrue && (Guards(both.Left, written, true, text) || Guards(both.Right, written, true, text));
                case BinaryNode { Operator: "||" or "or" } either:
                    return !whenTrue && (Guards(either.Left, written, false, text) || Guards(either.Right, written, false, text));
                case BinaryNode { Operator: "is" } kind:
                    return whenTrue && Squeeze(text, kind.Left.Span) == written;
                case UnaryNode { Operator: "!" or "not" } negated:
                    return Guards(negated.Operand, written, !whenTrue, text);
                case CastNode or LambdaNode:
                    return false;
                default:
                    // if $x { … }: null is false. So are 0 and '', which only makes the branch run less often.
                    return whenTrue && Squeeze(text, test.Span) == written;
            }
        }

        /// <summary>A check inside the same expression: <c>$x and $x.name</c>, <c>$x == null or $x.name == ''</c>, <c>$x ? $x.name : ''</c>.</summary>
        private static bool GuardedWithin(ExprNode node, ExprNode target, string written, string text)
        {
            if (node == null || ReferenceEquals(node, target) || !node.Span.Contains(target.Span.Start)) return false;
            switch (node)
            {
                case BinaryNode { Operator: "&&" or "and" } both when both.Right.Span.Contains(target.Span.Start) && Guards(both.Left, written, true, text):
                case BinaryNode { Operator: "||" or "or" } either when either.Right.Span.Contains(target.Span.Start) && Guards(either.Left, written, false, text):
                case ConditionalNode c when c.WhenTrue != null && c.WhenTrue.Span.Contains(target.Span.Start) && Guards(c.Condition, written, true, text):
                case ConditionalNode d when d.WhenFalse != null && d.WhenFalse.Span.Contains(target.Span.Start) && Guards(d.Condition, written, false, text):
                    return true;
            }
            foreach (ExprNode child in node.Children)
                if (child != null && GuardedWithin(child, target, written, text)) return true;
            return false;
        }

        /// <summary>
        /// A check in the statements around: an <c>if</c> or <c>while</c> the read is inside, an <c>else</c> after
        /// <c>if $x == null</c>, or an earlier <c>if $x == null { return }</c> in the same body. Stops at a function.
        /// </summary>
        private bool GuardedByStatements(MarkupElement element, string written)
        {
            for (MarkupElement e = element; e?.Parent != null; e = e.Parent)
            {
                MarkupElement parent = e.Parent;
                // The read is in the body of parent: its own test, and for elif/else every test before it.
                if (parent.Name is "if" or "elif" or "while" && TestGuards(parent, written, true)) return true;
                if (parent.Name is "elif" or "else" && EarlierTests(parent).Any(t => TestGuards(t, written, false))) return true;
                foreach (MarkupElement before in SiblingsBefore(e))
                {
                    if (before.Name == "if" && ExitsAlways(before) && !HasElse(before) && TestGuards(before, written, false)) return true;
                }
                if (parent.Name is "fn" or "method" or "construct" || parent.GetAttribute("params") != null) return false;
            }
            return false;
        }

        private bool TestGuards(MarkupElement statement, string written, bool whenTrue)
        {
            ExpressionRegion test = result.Regions.FirstOrDefault(r => ReferenceEquals(r.Element, statement) && r.Attribute?.Name == "test");
            return test?.Parse?.Root is ExprNode root && Guards(root, written, whenTrue, test.Source.Value);
        }

        /// <summary>The if and elif elements before an elif or else, nearest first.</summary>
        private static IEnumerable<MarkupElement> EarlierTests(MarkupElement branch)
        {
            for (MarkupElement e = PreviousElement(branch); e != null && e.Name is "if" or "elif"; e = PreviousElement(e))
            {
                yield return e;
                if (e.Name == "if") yield break;
            }
        }

        private static IEnumerable<MarkupElement> SiblingsBefore(MarkupElement e)
        {
            foreach (MarkupNode node in e.Parent?.Children ?? new List<MarkupNode>())
            {
                if (ReferenceEquals(node, e)) yield break;
                if (node is MarkupElement other) yield return other;
            }
        }

        private static bool HasElse(MarkupElement statement) => NextElement(statement)?.Name is "elif" or "else";

        /// <summary>A body whose last statement leaves it: return, throw, break, continue or exit.</summary>
        private static bool ExitsAlways(MarkupElement body) =>
            body.Children.OfType<MarkupElement>().LastOrDefault()?.Name is "return" or "throw" or "break" or "continue" or "exit";
    }
}

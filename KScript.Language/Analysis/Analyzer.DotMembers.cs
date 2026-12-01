using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// <c>.name</c>: a member of whatever the place it is written expects. In a slot typed by an enum (an argument, a
    /// field default, a comparison, a match arm, a typed return) it is one of the enum's words: <c>color: .red</c>. In a
    /// function slot it reads each item's field: <c>->map(.name)</c>. Inside a type's method it is the record's own
    /// field or method: <c>.title</c>, <c>.save()</c>. In a <c>for</c> loop it is the item's (<c>for account in $rows { .id }</c>),
    /// the innermost item that has it first, then the record. Anywhere else it has nothing to belong to, which is an error.
    /// The slot is tried first: in a method, <c>.red</c> in a NoteColor slot is NoteColor.red, and <c>.color</c>, which NoteColor hasn't, is the record's own field.
    /// </summary>
    public sealed partial class Analyzer
    {
        /// <summary>Bare dots (<c>.red</c>) outside arguments, by where they start, waiting for a typed slot around them to claim them.</summary>
        private readonly Dictionary<int, (LambdaNode Dot, ExpressionRegion Region, Scope Scope)> unclaimedDots = new();

        /// <summary>Where each dot a slot claimed starts: some slots are checked before the dot's own expression is walked.</summary>
        private readonly HashSet<int> claimedDots = new();

        /// <summary>Dot arguments (<c>@paint(color: .red)</c>), waiting for their call to say what the parameter is.</summary>
        private readonly Dictionary<ArgumentNode, (LambdaNode Dot, Scope Scope)> pendingDots = new();

        /// <summary>The record a method's <c>.name</c> belongs to, or null outside a type's method.</summary>
        private static TypeShape ThisAt(Scope scope, int offset) => scope?.Lookup("this", offset)?.Shape;

        /// <summary>Each script <c>for</c> loop's body and its item variable, by loop: <c>.name</c> in the body reads the item.</summary>
        private readonly Dictionary<MarkupElement, (TextSpan Body, Symbol Item)> loopItems = new();

        /// <summary>The items of the loops around a place, innermost first.</summary>
        private List<Symbol> LoopItemsAt(int offset) => loopItems.Values
            .Where(l => l.Body.Start <= offset && offset <= l.Body.End).OrderBy(l => l.Body.Length).Select(l => l.Item).ToList();

        /// <summary>How sure <see cref="OwnerAt"/> must be that the owner has the member.</summary>
        private enum OwnerMode
        {
            /// <summary>Only an owner known to have it.</summary>
            Has,
            /// <summary>Also an owner whose members aren't known (a date, an untyped row), as the run does.</summary>
            Maybe,
            /// <summary>Also, when nothing has it, the innermost loop item or the record, so a misspelt name is reported on it.</summary>
            Any,
        }

        /// <summary>Whose member <c>.name</c> is: the innermost loop item that has it, then the record a method runs on (see DotMembers at run time).</summary>
        private (TypeShape Shape, Symbol Loop)? OwnerAt(Scope scope, int offset, string name, OwnerMode mode)
        {
            List<Symbol> loops = LoopItemsAt(offset);
            TypeShape self = ThisAt(scope, offset);
            foreach (Symbol item in loops)
                if (Holds(item.Shape, name) == true) return (item.Shape, item);
            if (self != null && (mode == OwnerMode.Has ? Holds(self, name) == true : HasDotMember(self, name))) return (self, null);
            if (mode == OwnerMode.Has) return null;
            foreach (Symbol item in loops)
                if (Holds(item.Shape, name) == null) return (item.Shape ?? TypeShape.Unknown, item);
            if (mode == OwnerMode.Maybe) return null;
            if (loops.Count > 0) return (loops[0].Shape ?? TypeShape.Unknown, loops[0]);
            return self != null ? (self, null) : null;
        }

        /// <summary>
        /// <c>.id = ...</c> in a loop whose item has <c>id</c>: checked as <c>$account.id = ...</c>, as it runs. Null when
        /// the target is the record's own field, or not a dot.
        /// </summary>
        private AssignmentNode OnLoopItem(AssignmentNode assign, ExpressionRegion region, Scope scope)
        {
            if (assign == null || region.Parse == null) return null;
            ExprNode root = assign.Target;
            string first = null;
            while (root is MemberNode or IndexNode)
            {
                if (root is MemberNode m) first = m.Name;
                root = root is MemberNode mm ? mm.Target : ((IndexNode)root).Target;
            }
            if (root is not IdentifierNode { Name: "this", Span.Length: 0 } self || first == null) return null;
            int at = region.Source.ToSource(self.Span.Start);
            if (OwnerAt(scope, at, first, OwnerMode.Any) is not { Loop: Symbol item }) return null;
            var variable = new VariableNode { Name = item.Name, Span = self.Span };
            return new AssignmentNode { Name = item.Name, NameSpan = self.Span, Target = Retarget(assign.Target, variable), Operator = assign.Operator, Value = assign.Value, Span = assign.Span };
        }

        private static ExprNode Retarget(ExprNode node, VariableNode item) => node switch
        {
            IdentifierNode { Name: "this", Span.Length: 0 } => item,
            MemberNode m => new MemberNode { Target = Retarget(m.Target, item), Name = m.Name, NameSpan = m.NameSpan, NullSafe = m.NullSafe, Span = m.Span },
            IndexNode i => new IndexNode { Target = Retarget(i.Target, item), Index = i.Index, Span = i.Span },
            _ => node,
        };

        /// <summary>The other places <c>.name</c> could read from here, for suggestions: outer loop items and the record.</summary>
        private List<TypeShape> OwnersAt(Scope scope, int offset)
        {
            var owners = LoopItemsAt(offset).Select(l => l.Shape).Where(s => s != null && (s.Fields.Count > 0 || s.Methods.Count > 0)).ToList();
            if (ThisAt(scope, offset) is TypeShape self) owners.Add(self);
            return owners;
        }

        /// <summary>True when the shape has the member, false when its members are known and it hasn't, null when they aren't known.</summary>
        private bool? Holds(TypeShape shape, string name)
        {
            if (shape == null || shape.Fields.Count == 0 && shape.Methods.Count == 0) return null;
            return shape.Fields.ContainsKey(name) || shape.Methods.ContainsKey(name) || result.DeclaredMethod(shape, name) != null;
        }

        /// <summary>True when the record has a field or a method by this name, or isn't a record whose members are known (an extend on date).</summary>
        private bool HasDotMember(TypeShape self, string name) =>
            self.Fields.Count == 0 && self.Methods.Count == 0 || self.Fields.ContainsKey(name) || result.DeclaredMethod(self, name) != null || self.Methods.ContainsKey(name);

        /// <summary>A <c>.name</c> written where nothing has said yet what it belongs to.</summary>
        private void AnalyzeDot(LambdaNode dot, ExpressionRegion region, Scope scope)
        {
            int at = region.Source.ToSource(dot.Span.Start);
            if (claimedDots.Contains(at)) return;
            if (OwnerAt(scope, at, dot.DotName, dot.IsBareDot ? OwnerMode.Maybe : OwnerMode.Any) is { } owner)
            {
                AnalyzeOnThis(dot, region, scope, owner.Shape);
                return;
            }
            unclaimedDots[at] = (dot, region, scope);
        }

        /// <summary><c>.title->upper()</c> in a method: the chain on the record, with <c>.save()</c> as its method.</summary>
        private void AnalyzeOnThis(LambdaNode dot, ExpressionRegion region, Scope scope, TypeShape self)
        {
            var onThis = new LambdaNode { Body = ExpressionParser.DotMethodCalls(dot.Body), Span = dot.Span };
            onThis.Parameters.AddRange(dot.Parameters);
            AnalyzeLambda(onThis, region, scope, new[] { self });
            result.DotShapes[dot] = null;
            int at = region.Source.ToSource(dot.Span.Start);
            result.DotSlots[at] = new DotSlot(null, null, self, Others: OwnersAt(scope, at).Where(o => o != self).ToList());
            // .id in a loop reads the loop's variable, so it is used.
            if (LoopItemsAt(at).FirstOrDefault(item => ReferenceEquals(item.Shape ?? TypeShape.Unknown, self)) is Symbol read) boundVariables.Add(read);
        }

        /// <summary>
        /// A dot in a slot of type <paramref name="type"/>: one of the enum's words when the type is an enum (an error,
        /// with the closest word, when it isn't one). Returns false when the type isn't an enum, so the dot stays for the
        /// record or the error at the end.
        /// </summary>
        private bool ClaimDot(ExprNode node, string type, DecodedText source, Scope scope, int offset, string context = null)
        {
            if (node is not LambdaNode { DotName: not null } dot || type == null) return false;
            int at = source.ToSource(dot.Span.Start);
            Scope inside = scope ?? (unclaimedDots.TryGetValue(at, out var pending) ? pending.Scope : null);
            if ((scope != null ? EnumOf(type, scope, offset) : EnumOf(type, inside, int.MaxValue)) is not Symbol named) return false;
            if (result.DotSlots.TryGetValue(at, out DotSlot read) && read.Owner != null && !read.Item) return true;
            if (RecordTakes(dot, named.EnumValues, inside ?? result.ScopeAt(at), at)) return false;
            if (!claimedDots.Add(at)) return true;
            unclaimedDots.Remove(at);
            CheckDotWord(dot, named.Name, named.EnumValues, named, source, context);
            return true;
        }

        /// <summary>The same, for a slot whose shape says what it holds (<c>$note.color == .red</c>, <c>match .color { .red => ... }</c>).</summary>
        private bool ClaimDot(ExprNode node, TypeShape expected, ExpressionRegion region)
        {
            if (node is not LambdaNode { DotName: not null } dot || expected?.ValueChoices is not { Count: > 0 } words) return false;
            int at = region.Source.ToSource(dot.Span.Start);
            if (result.DotSlots.TryGetValue(at, out DotSlot read) && read.Owner != null && !read.Item) return true;
            if (RecordTakes(dot, words, result.ScopeAt(at), at)) return false;
            if (!claimedDots.Add(at)) return true;
            unclaimedDots.Remove(at);
            Scope scope = result.ScopeAt(at);
            Symbol named = expected.Enum ?? (expected.Spelling != null ? EnumOf(expected.Spelling, scope, at) : null)
                ?? scope.VisibleAt(at).FirstOrDefault(s => s.EnumValues != null && s.EnumValues.SequenceEqual(words, StringComparer.Ordinal));
            CheckDotWord(dot, named?.Name ?? expected.Spelling ?? expected.Display(), words, named, region.Source, null);
            return true;
        }

        /// <summary>
        /// The slot is tried first: <c>.red</c> is the enum's value when it has one by that name. When it hasn't and the
        /// record in whose method the dot is written has (<c>fn color(): NoteColor => .color</c>), it is the record's.
        /// </summary>
        private bool RecordTakes(LambdaNode dot, IReadOnlyList<string> words, Scope scope, int at) =>
            dot.IsBareDot && !words.Contains(dot.DotName, StringComparer.Ordinal) && OwnerAt(scope, at, dot.DotName, OwnerMode.Has) != null;

        private Symbol EnumOf(string type, Scope scope, int offset)
        {
            string name = TypeInference.WithoutTypeArguments(TypeText.WithoutOptional(type ?? string.Empty).Trim());
            if (name.Length == 0 || TypeText.IsList(name) || IsBuiltInTypeName(name)) return null;
            Symbol symbol = scope?.Lookup(name, offset) ?? result.RootScope.Lookup(name, int.MaxValue);
            return symbol?.EnumValues != null ? symbol : null;
        }

        /// <summary><c>.red</c> for NoteColor: one of its words, or an error that names them.</summary>
        private void CheckDotWord(LambdaNode dot, string typeName, IReadOnlyList<string> words, Symbol named, DecodedText source, string context)
        {
            TextSpan whole = source.ToSource(dot.Span);
            TextSpan word = source.ToSource(dot.DotNameSpan);
            result.DotSlots[whole.Start] = new DotSlot(words, named, null);
            if (named != null) result.DotShapes[dot] = TypeInference.EnumMember(named);
            if (!dot.IsBareDot)
            {
                Report(whole, DiagnosticSeverity.Error, DiagnosticCodes.InvalidTypedValue,
                    $"This takes {typeName}: write one of its values, such as .{words.FirstOrDefault()}.");
                return;
            }
            if (words.Contains(dot.DotName, StringComparer.Ordinal))
            {
                if (named != null) result.References.Add(new SymbolReference(named, word, false, false));
                result.DotTargets.Add((whole, $"{typeName}.{dot.DotName}", named));
                return;
            }
            Report(word, DiagnosticSeverity.Error, DiagnosticCodes.InvalidTypedValue,
                $"{typeName} has no '{dot.DotName}'. Use one of: {string.Join(", ", words)}." + (context != null ? " " + context : string.Empty),
                SuggestFix(word, dot.DotName, words, n => n));
        }

        /// <summary>
        /// A dot argument once its parameter is known: an enum's word, an item function for a function parameter, the
        /// record's member in a method, or an error. A built-in word list takes its words bare (<c>level: info</c>).
        /// </summary>
        private void ClaimDotArgument(string display, ArgumentNode a, ParameterSlot slot, ExpressionRegion region)
        {
            if (!pendingDots.Remove(a, out var pending)) return;
            (LambdaNode dot, Scope scope) = pending;
            int at = region.Source.ToSource(dot.Span.Start);
            claimedDots.Add(at);
            string type = slot.Type;
            if (slot.IsEnum && !slot.ScriptParameter && dot.IsBareDot)
            {
                result.DotSlots[at] = new DotSlot(null, null, null);
                TextSpan span = region.Source.ToSource(dot.Span);
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidArgumentValue,
                    $"'{slot.Name}' of {display} takes its words bare, without the dot: {dot.DotName}.",
                    new[] { new QuickFix($"Change to {dot.DotName}", new TextChange(span, dot.DotName)) });
                return;
            }
            if (EnumOf(type, scope, at) is Symbol slotEnum && RecordTakes(dot, slotEnum.EnumValues, scope, at) && OwnerAt(scope, at, dot.DotName, OwnerMode.Has) is { } owner)
            {
                AnalyzeOnThis(dot, region, scope, owner.Shape);
                return;
            }
            if (EnumOf(type, scope, at) is Symbol named)
            {
                CheckDotWord(dot, named.Name, named.EnumValues, named, region.Source, null);
                return;
            }
            if (TypeText.ItemOf(type ?? string.Empty) is string item && EnumOf(item, scope, at) is Symbol listOf)
            {
                Report(region.Source.ToSource(dot.Span), DiagnosticSeverity.Error, DiagnosticCodes.InvalidTypedValue,
                    $"'{slot.Name}' takes a list of {listOf.Name}: write them in brackets, [.{(dot.IsBareDot ? dot.DotName : listOf.EnumValues.FirstOrDefault())}].");
                return;
            }
            // An untyped parameter (@format_number(.amount, 2)) takes the loop item's or the record's own member.
            if (MayTakeFunction(slot) && dot.DotName != null && OwnerAt(scope, at, dot.DotName, OwnerMode.Maybe) is { } own)
            {
                AnalyzeOnThis(dot, region, scope, own.Shape);
                return;
            }
            if (TakesFunction(slot))
            {
                result.DotSlots[at] = new DotSlot(null, null, TypeShape.Unknown, Item: true);
                AnalyzeLambda(dot, region, scope);
                return;
            }
            if (OwnerAt(scope, at, dot.DotName, OwnerMode.Any) is { } self)
            {
                AnalyzeOnThis(dot, region, scope, self.Shape);
                return;
            }
            ReportNeedsType(dot, region, scope, $"'{slot.Name}' is {type}, which has no members to pick from.");
        }

        private static bool MayTakeFunction(ParameterSlot slot) =>
            slot.FunctionSignature == null && !slot.OptionalNativeCallback && (slot.Type == null || slot.Type == KType.Any);

        private static bool TakesFunction(ParameterSlot slot) =>
            slot.FunctionSignature != null || slot.OptionalNativeCallback || slot.Type == null
            || slot.Type is KType.Any or KType.Fn || slot.Type.StartsWith("fn", StringComparison.Ordinal) || slot.Type.Contains("|fn", StringComparison.Ordinal);

        /// <summary>A dot argument no call claimed (a callee this file can't see): the record's member in a method, else an item function.</summary>
        private void FlushDot(ArgumentNode a, ExpressionRegion region)
        {
            if (!pendingDots.Remove(a, out var pending)) return;
            (LambdaNode dot, Scope scope) = pending;
            if (dot.IsBareDot && OwnerAt(scope, region.Source.ToSource(dot.Span.Start), dot.DotName, OwnerMode.Maybe) is { } self)
                AnalyzeOnThis(dot, region, scope, self.Shape);
            else
            {
                result.DotSlots[region.Source.ToSource(dot.Span.Start)] = new DotSlot(null, null, TypeShape.Unknown, Item: true);
                AnalyzeLambda(dot, region, scope);
            }
        }

        /// <summary>After the walk: a dot no slot claimed is the record's member in a method, or an error.</summary>
        private void ReportUnclaimedDots()
        {
            foreach ((int at, (LambdaNode dot, ExpressionRegion region, Scope scope)) in unclaimedDots.ToList())
            {
                unclaimedDots.Remove(at);
                if (OwnerAt(scope, at, dot.DotName, OwnerMode.Any) is { } self)
                    AnalyzeOnThis(dot, region, scope, self.Shape);
                else
                    ReportNeedsType(dot, region, scope, null);
            }
        }

        private void ReportNeedsType(LambdaNode dot, ExpressionRegion region, Scope scope, string why)
        {
            result.DotSlots[region.Source.ToSource(dot.Span.Start)] = new DotSlot(null, null, null);
            string shown = region.Source.Value.Substring(dot.Span.Start, dot.Span.Length).Trim();
            Symbol example = VisibleEnumsWith(dot.DotName, scope).FirstOrDefault();
            Report(region.Source.ToSource(dot.Span), DiagnosticSeverity.Error, DiagnosticCodes.ExpressionSyntax,
                $"{shown} needs a type here: nothing around it says what {dot.DotName} belongs to." + (why != null ? " " + why : string.Empty)
                + (example != null ? $" Write it in full, such as {example.Name}.{dot.DotName}." : $" Write it on a value, such as $row.{dot.DotName}, or inside a for loop or a type's method."),
                NeedsTypeFixes(dot, region, scope));
        }

        /// <summary>"Change to NoteColor.red" for each enum here that has the word.</summary>
        private QuickFix[] NeedsTypeFixes(LambdaNode dot, ExpressionRegion region, Scope scope)
        {
            if (!dot.IsBareDot) return null;
            TextSpan span = region.Source.ToSource(dot.Span);
            QuickFix[] fixes = VisibleEnumsWith(dot.DotName, scope)
                .Select(e => new QuickFix($"Change to {e.Name}.{dot.DotName}", new TextChange(span, $"{e.Name}.{dot.DotName}"))).ToArray();
            return fixes.Length > 0 ? fixes : null;
        }

        private IEnumerable<Symbol> VisibleEnumsWith(string word, Scope scope) =>
            (scope ?? result.RootScope).VisibleAt(int.MaxValue).Where(s => s.EnumValues != null && s.EnumValues.Contains(word, StringComparer.Ordinal))
                .GroupBy(s => s.Name, StringComparer.Ordinal).Select(g => g.First()).OrderBy(s => s.Name, StringComparer.Ordinal);
    }
}

using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// <c>.name</c>: a member of whatever the place it is written expects. In a slot typed by an enum (an argument, a
    /// field default, a comparison, a match arm, a typed return) it is one of the enum's words: <c>color: .red</c>. In a
    /// function slot it reads each item's field: <c>->map(.name)</c>. Inside a type's method it is the record's own
    /// field or method: <c>.title</c>, <c>.save()</c>. Anywhere else it has nothing to belong to, which is an error.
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

        /// <summary>True when the record has a field or a method by this name, or isn't a record whose members are known (an extend on date).</summary>
        private bool HasDotMember(TypeShape self, string name) =>
            self.Fields.Count == 0 && self.Methods.Count == 0 || self.Fields.ContainsKey(name) || result.DeclaredMethod(self, name) != null || self.Methods.ContainsKey(name);

        /// <summary>A <c>.name</c> written where nothing has said yet what it belongs to.</summary>
        private void AnalyzeDot(LambdaNode dot, ExpressionRegion region, Scope scope)
        {
            int at = region.Source.ToSource(dot.Span.Start);
            if (claimedDots.Contains(at)) return;
            if (ThisAt(scope, at) is TypeShape self && (!dot.IsBareDot || HasDotMember(self, dot.DotName)))
            {
                AnalyzeOnThis(dot, region, scope, self);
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
            result.DotSlots[region.Source.ToSource(dot.Span.Start)] = new DotSlot(null, null, self);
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
            dot.IsBareDot && !words.Contains(dot.DotName, StringComparer.Ordinal) && ThisAt(scope, at) is TypeShape self
            && (self.Fields.ContainsKey(dot.DotName) || self.Methods.ContainsKey(dot.DotName) || result.DeclaredMethod(self, dot.DotName) != null);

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
            if (EnumOf(type, scope, at) is Symbol slotEnum && RecordTakes(dot, slotEnum.EnumValues, scope, at) && ThisAt(scope, at) is TypeShape owner)
            {
                AnalyzeOnThis(dot, region, scope, owner);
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
            // An untyped parameter (@format_number(.amount, 2)) takes the record's own member inside its method.
            if (MayTakeFunction(slot) && ThisAt(scope, at) is TypeShape own && dot.DotName != null
                && (own.Fields.Count == 0 && own.Methods.Count == 0 || own.Fields.ContainsKey(dot.DotName) || own.Methods.ContainsKey(dot.DotName) || result.DeclaredMethod(own, dot.DotName) != null))
            {
                AnalyzeOnThis(dot, region, scope, own);
                return;
            }
            if (TakesFunction(slot))
            {
                result.DotSlots[at] = new DotSlot(null, null, TypeShape.Unknown, Item: true);
                AnalyzeLambda(dot, region, scope);
                return;
            }
            if (ThisAt(scope, at) is TypeShape self)
            {
                AnalyzeOnThis(dot, region, scope, self);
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
            if (ThisAt(scope, region.Source.ToSource(dot.Span.Start)) is TypeShape self && dot.IsBareDot && HasDotMember(self, dot.DotName))
                AnalyzeOnThis(dot, region, scope, self);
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
                if (ThisAt(scope, at) is TypeShape self)
                    AnalyzeOnThis(dot, region, scope, self);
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
                + $" Write it in full, such as {example?.Name ?? "NoteColor"}.{dot.DotName}.",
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

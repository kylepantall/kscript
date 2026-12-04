using KScript.Metadata;
using KScript.Language.Catalog;
using KScript.Runtime;
using KScript.Syntax;
using KScript.Syntax.Text;
using KScript.Syntax.Markup;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// Checks call arguments the way the runtime binds them: positional arguments fill parameters in order, each
    /// <c>name: value</c> fills the parameter of that name, positional arguments after named ones fill the
    /// parameters still empty, a bare word is a value of an enum parameter (<c>@known_folder(downloads)</c>) or a
    /// yes/no flag (<c>recursive</c>, <c>not recursive</c>).
    /// </summary>
    public sealed partial class Analyzer
    {
        /// <remarks><paramref name="RawText"/>: how a bare word is read for the parameter's type, as text ("word") or a handle ("handle").</remarks>
        internal readonly record struct ParameterSlot(string Name, bool Required, bool Variadic, bool Flag = false, IReadOnlyList<string> Values = null, string TypeName = null,
            IReadOnlyList<string> ItemValues = null, string RawText = null, string Type = null, bool AcceptsModel = false, bool OptionalNativeCallback = false,
            bool ScriptParameter = false, TypeArgumentConstraint TypeConstraint = TypeArgumentConstraint.None, Signature FunctionSignature = null, bool NonEmptyText = false,
            int Group = -1, bool GroupOptional = false, bool PositionalOnly = false, bool UsesResult = false)
        {
            /// <summary>The parameter as <see cref="BindingPlan"/> sees it, as the runtime binds it.</summary>
            public BindingSlot Plan => new BindingSlot(Name, Required, Variadic, IsEnum ? Values : null, RawText) { NamedOnly = InGroup, PositionalOnly = PositionalOnly };

            /// <summary>A member of a one-of group (<c>add|remove: file</c>): passed by name, and at most one per group.</summary>
            public bool InGroup => Group >= 0;

            public bool IsEnum => Values != null && Values.Count > 0;

            /// <summary>A list of an enum (<c>sizes: Size[]</c>): its items can be written bare, <c>[large, small]</c>.</summary>
            public bool IsEnumList => ItemValues != null && ItemValues.Count > 0;

            public string Match(string word)
            {
                if (IsEnum)
                {
                    return Values.FirstOrDefault(v => string.Equals(v, word.Trim(), StringComparison.OrdinalIgnoreCase));
                }
                return RawText != null && (RawText == "handle" || !word.StartsWith('@')) ? word : null;
            }

            public string MatchItem(string word) => IsEnumList ? ItemValues.FirstOrDefault(v => string.Equals(v, word.Trim(), StringComparison.OrdinalIgnoreCase)) : null;

        }

        /// <summary>Bare words inside an array argument (<c>[large, small]</c>), waiting for their call to say whether the parameter is a list of an enum.</summary>
        private readonly Dictionary<ArgumentNode, List<IdentifierNode>> pendingBareItems = new Dictionary<ArgumentNode, List<IdentifierNode>>();

        /// <summary>Bare-word arguments (<c>downloads</c>, <c>not recursive</c>) waiting for their call to say what they are.</summary>
        private readonly HashSet<ArgumentNode> pendingBare = new HashSet<ArgumentNode>();

        /// <summary>Words joined by - . + or / (<c>dd-MM-yyyy</c>, <c>1.4.2</c>) waiting for their call: text for a parameter whose type reads it.</summary>
        private readonly HashSet<ArgumentNode> pendingRaw = new HashSet<ArgumentNode>();

        internal static List<List<ParameterSlot>> SlotsOf(IEnumerable<CallableInfo> callables, bool knownReceiver = true) =>
            callables.SelectMany(c => c.Signatures.Select(s => s.Parameters.Select(p => new ParameterSlot(p.Name, !p.Optional && !p.Variadic && !p.InGroup, p.Variadic, p.IsFlag, p.Values.Count > 0 ? p.Values : null,
                    RawText: p.RawText,
                    Type: p.Type, AcceptsModel: knownReceiver && p.AcceptsModel, OptionalNativeCallback: p.Optional && p.Type == KType.Fn,
                    TypeConstraint: p.TypeConstraint, FunctionSignature: p.FunctionSignature,
                    NonEmptyText: p.IsNonEmptyText, Group: p.Group, GroupOptional: p.GroupOptional, PositionalOnly: p.PositionalOnly,
                    UsesResult: c.Kind == CallableKind.Method && !c.IgnoresCallbackResult)).ToList()))
                .ToList();

        private List<List<ParameterSlot>> SlotsOf(Symbol fn, Scope scope) =>
            new List<List<ParameterSlot>>
            {
                // A group's members are named only, so they come after the others, as the interpreter binds them.
                fn.Parameters.OrderBy(p => p.InGroup ? 1 : 0).Select(p =>
                {
                    // Self.fields is the type of the declaration the function is in.
                    int at = p.Type != null && KScript.Runtime.DerivedTypes.IsDerivedName(p.Type) ? fn.DeclarationSpan.Start : int.MaxValue;
                    Symbol type = p.Type != null && !KType.Declarable.Contains(p.Type) && p.Type != KType.Any
                        ? scope?.Lookup(p.Type, at) ?? (TypeText.ItemOf(p.Type) == null ? p.TypeSymbol : null) : null;
                    string raw = type?.EnumValues == null ? RawTextKindOf(p.Type, scope, at) : null;
                    string itemType = TypeText.ItemOf(p.Type);
                    Symbol item = itemType != null && !KType.Declarable.Contains(itemType) ? scope?.Lookup(itemType, at) ?? p.TypeSymbol : null;
                    return new ParameterSlot(p.Name, !p.HasDefault && !p.InGroup, false, p.Type == KType.Bool, type?.EnumValues, type?.EnumValues != null ? type.Noun ?? type.Name : item?.EnumValues != null ? item.Noun ?? item.Name : null,
                        item?.EnumValues, raw, p.Type, ScriptParameter: true, Group: p.Group, GroupOptional: p.GroupOptional);
                }).ToList(),
            };

        /// <summary>The word of a bare-word argument, and whether it was negated, or null.</summary>
        internal static (string Word, bool Negated, IdentifierNode Node)? BareWord(ArgumentNode a)
        {
            ExprNode v = a.Value;
            bool negated = false;
            if (v is UnaryNode { Operator: "not", Operand: IdentifierNode inner })
            {
                v = inner;
                negated = true;
            }
            return v is IdentifierNode id && id.Name != "_" ? (id.Name, negated, id) : null;
        }

        /// <summary>Reports the bare words of a call that nothing claimed, as before: they aren't values.</summary>
        /// <summary>Arguments such as <c>@kyle</c> that name no function: a handle, if the parameter takes one.</summary>
        private readonly HashSet<ArgumentNode> pendingHandles = new HashSet<ArgumentNode>();

        /// <summary>Each model scope's symbol, and the fn symbol it was made from.</summary>
        private readonly Dictionary<Symbol, Symbol> scopeDeclarations = new Dictionary<Symbol, Symbol>();

        /// <summary>True for <c>@name</c> (no parentheses) where nothing is called name: it can only be a handle.</summary>
        private bool IsUnknownReference(ExprNode node, Scope scope, ExpressionRegion region) =>
            node is CommandCallNode { ArgumentList: null } c && !c.Name.Contains('.')
            && catalog.GetCommand(c.Name) == null && catalog.GetRetiredCommand(c.Name) == null
            && scope.Lookup(c.Name, region.Source.ToSource(c.Span.Start))?.Kind != SymbolKind.Function;

        private void CheckTypeConstraint(ExprNode value, ParameterSlot slot, ExpressionRegion region)
        {
            if (!slot.Required && value is LiteralNode { Kind: LiteralKind.Null }) return;
            TypeShape supplied = Infer(value, region);
            TypeShape shape = supplied.Instance;
            if (slot.TypeConstraint != TypeArgumentConstraint.DeclaredRecord && value is LiteralNode { Kind: LiteralKind.String } literal)
                shape = new TypeInference(catalog, result).TypeNamed(literal.Value, region.Source.ToSource(value.Span.Start));
            if (supplied.Type == KType.Any && shape == null) return;
            bool accepts = slot.TypeConstraint switch
            {
                TypeArgumentConstraint.DeclaredRecord => shape is { Type: KType.Map, Name: not null, Kind: null },
                TypeArgumentConstraint.Array => shape?.Type == KType.List,
                TypeArgumentConstraint.Mappable => shape?.Type is KType.List or KType.Map,
                TypeArgumentConstraint.Iterable => shape?.Type is (KType.List or KType.Map or KType.Number or KType.String)
                    || (shape != null && NativeTypes.Get(shape.Type)?.Iterates != null),
                _ => true,
            };
            if (!accepts)
                Report(region.Source.ToSource(value.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    $"The '{slot.Name}' argument requires a type with the {slot.TypeConstraint} constraint.");
        }

        /// <summary>
        /// <c>least: { }</c>, <c>count: fn() => 1</c>, <c>by: 5</c>: a value whose kind is certain (written right here, or
        /// declared) that its parameter's type never takes, by the core's one rule (<see cref="ArgumentKinds"/>), which
        /// the run's binder also applies. True when it was reported.
        /// </summary>
        /// <summary>The call whose arguments are being checked: what it is called, where it is and how many arguments it has.</summary>
        private (string Display, TextSpan Span, int Count) argumentCall;

        /// <summary>Just past the ) that closes a call whose last argument ends at <paramref name="from"/>, or null.</summary>
        private int? CallEnd(int from)
        {
            int i = from;
            while (i < source.Text.Length && char.IsWhiteSpace(source.Text[i])) i++;
            return i < source.Text.Length && source.Text[i] == ')' ? i + 1 : null;
        }

        private bool CheckArgumentKind(ArgumentNode a, ParameterSlot slot, ExpressionRegion region)
        {
            if (a.Value == null || slot.Type == null || slot.IsEnum) return false;
            TypeShape shape = Infer(a.Value, region);
            // Content (csv, json, Markdown) only comes from a fence or a declaration, so its type is certain too.
            bool certain = a.Value is LiteralNode or ListNode or MapNode or LambdaNode || shape.Declared || ArgumentKinds.IsContent(shape.Type);
            if (!certain) return false;
            string text = a.Value is LiteralNode { Kind: LiteralKind.String, Template: null, FenceTag: null } literal ? literal.Value : null;
            if (ArgumentKinds.Problem(slot.Type, shape.Type, text) is not string problem) return false;
            TextSpan at = region.Source.ToSource(a.Value.Span);
            QuickFix[] fixes = null;
            // least: { } for a flag: the flag on its own says true.
            if (slot.Flag && a.Name != null)
                fixes = new[] { new QuickFix($"Write {a.Name} on its own", new TextChange(region.Source.ToSource(a.Span), a.Name)) };
            // @read_csv($data) with csv in $data: the csv reads itself.
            if (shape.Type == KType.Csv && argumentCall is ("@read_csv()", TextSpan name, 1) && CallEnd(at.End) is int end)
                fixes = new[] { new QuickFix("Read the csv with ->cells()", new TextChange(TextSpan.FromBounds(name.Start, end), source.Text.Substring(at.Start, at.Length) + "->cells()")) };
            Report(at, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch, ArgumentKinds.Message(slot.Name, problem, slot.Type), fixes);
            return true;
        }

        /// <summary>A parameter declared <c>string(min: 1)</c>: text with something in it, as the binder requires at run time.</summary>
        private void CheckNonEmptyText(ExprNode value, ParameterSlot slot, ExpressionRegion region)
        {
            TypeShape actual = Infer(value, region);
            if (actual.Type is not (KType.Any or KType.String)
                || value is LiteralNode { Kind: LiteralKind.String, Template: null } text && string.IsNullOrWhiteSpace(text.Value))
            {
                Report(region.Source.ToSource(value.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    $"'{slot.Name}' needs nonempty text, but this value is {(actual.Type == KType.String ? "empty" : actual.Type)}.");
            }
        }

        /// <summary>Adds an argument's value to the expected-type map, with its parameter's type.</summary>
        private void NoteExpected(ArgumentNode a, ParameterSlot slot, ExpressionRegion region)
        {
            if (a.Value != null && slot.Type != null && region != null)
                result.ExpectedTypes.Add(new ExpectedType(region.Source.ToSource(a.Value.Span), slot.Type, slot.Values ?? slot.ItemValues));
        }

        /// <summary>An argument that reached its parameter: a waiting <c>@kyle</c> is a handle there, and a literal is checked against the type.</summary>
        private void ClaimTyped(ArgumentNode a, ParameterSlot slot, ExpressionRegion region, string display = null)
        {
            if (slot.TypeConstraint != TypeArgumentConstraint.None && a.Value != null)
                CheckTypeConstraint(a.Value, slot, region);

            if (CheckArgumentKind(a, slot, region)) return;

            if (slot.NonEmptyText && a.Value != null)
            {
                CheckNonEmptyText(a.Value, slot, region);
                return;
            }
            if (slot.Type is "fn" or "fn?" && a.Value != null)
            {
                if (slot.FunctionSignature is Signature contract)
                {
                    Signature actualSignature = a.Value switch
                    {
                        LambdaNode lambda => new Signature(lambda.Parameters.Select(p => new ParameterInfo(p.Name)).ToArray()),
                        CommandCallNode { ArgumentList: null } command => region.Scope.Lookup(command.Name, region.Source.ToSource(command.Span.Start))?.PositionalSignature,
                        _ => null,
                    };
                    if (actualSignature != null && !(methodReceiver != null && FillsPicks(methodReceiver, actualSignature.Parameters.Count)) && (contract.IsCallback
                        ? !ParameterInfo.FitsCallback(actualSignature, contract) : !actualSignature.AcceptsPositionalCall(contract)))
                        Report(region.Source.ToSource(a.Value.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                            KScript.Syntax.ParameterList.CallbackDoesNotFit(display ?? "The call", slot.PositionalOnly ? null : slot.Name, contract, actualSignature));
                }
                if (slot.UsesResult && a.Value is LambdaNode { Body: FunctionBlockNode block }
                    && result.Markup.FunctionBlockAt(region.Source.ToSource(block.Span.Start)) is MarkupElement body && !BlockFunctions.GivesValue(body))
                    Report(region.Source.ToSource(new TextSpan(block.Span.Start, 1)), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                        BlockFunctions.NoValue(slot.Name, body));
                string actual = Infer(a.Value, region).Type;
                bool acceptsNull = slot.Type == "fn?" || slot.OptionalNativeCallback;
                if (actual is not (KType.Any or KType.Fn) && !(actual == KType.Null && acceptsNull))
                    Report(region.Source.ToSource(a.Value.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                        ArgumentKinds.Message(slot.Name, ArgumentKinds.Problem(KType.Fn, actual) ?? $"a function, but this value is {actual}", KType.Fn));
                return;
            }
            if (slot.AcceptsModel)
            {
                CheckModelArgument(a.Value, region, slot.Type == ParameterInfo.ModelOrString);
                return;
            }
            if (slot.ScriptParameter && a.Value is LiteralNode { Kind: LiteralKind.Null }
                && TypeRef.Parse(slot.Type) is { Optional: false } parameterType
                && parameterType is not { IsSimple: true, IsBuiltIn: true, Name: KType.Any or KType.String }
                // fn same<T>(a: T, b: T): T is any type, so null is one of them.
                && TypeNamed(slot.Type, region.Source.ToSource(a.Value.Span.Start)) != null)
            {
                // Plain string coerces null to empty text. A refinement, record or list goes through shape validation.
                Report(region.Source.ToSource(a.Value.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    $"The '{slot.Name}' argument needs {slot.Type}, but this value is null.");
                return;
            }
            if (slot.ScriptParameter && TypeRef.Parse(slot.Type) is { } maskType && maskType.Name == MaskContract.Contract
                && result.RootScope.Lookup(MaskContract.Contract, int.MaxValue) == null)
            {
                // fn count(shape: Mask) takes any type that extends Mask (Mask[] a list of them).
                CheckMasksNamed(a.Value, region, $"The '{slot.Name}' argument");
                return;
            }
            if (slot.Type is "number" or "int" or "float")
            {
                CheckNumberArgument(a, slot, region);
                return;
            }
            if (pendingRaw.Contains(a))
            {
                if (slot.RawText == null || slot.RawText == "handle")
                {
                    return;
                }
                pendingRaw.Remove(a);
                if (slot.Type != null)
                {
                    string written = region.Source.Value.Substring(a.Value.Span.Start, a.Value.Span.Length).Trim();
                    CheckLiteralFits(written, slot.Type, region.Source.ToSource(a.Value.Span), null, 0);
                }
                return;
            }
            if (pendingHandles.Contains(a))
            {
                if (slot.RawText != "handle")
                {
                    return;
                }
                pendingHandles.Remove(a);
                CheckLiteralFits("@" + ((CommandCallNode)a.Value).Name, slot.Type, region.Source.ToSource(a.Value.Span), null, 0);
                return;
            }
            if (slot.Type == null || slot.IsEnum)
            {
                return;
            }
            // KS6018: timeout: 30 and ttl: '10m' are written 30s and 10m.
            if (slot.Type == DurationType && a.Value is LiteralNode { Kind: LiteralKind.Number or LiteralKind.String, Template: null } time
                && DurationAsWritten(time.Value) is string duration)
            {
                ReportDurationUnit(region.Source.ToSource(time.Span), slot.Name, duration);
                return;
            }
            if (BareWord(a) is (string word, false, IdentifierNode node) && slot.RawText != null)
            {
                CheckLiteralFits(word, slot.Type, region.Source.ToSource(node.Span), null, 0);
            }
            else if (slot.ScriptParameter && Infer(a.Value, region) is var given
                && (AssignProblem(given, slot.Type) ?? RecordProblem(given, slot.Type, region.Source.ToSource(a.Value.Span.Start))) is string problem)
            {
                // @tag($author, $id, [1]) or @count_trees(1) for name: string: a list or a number never becomes the text the function expects.
                Report(region.Source.ToSource(a.Value.Span), DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    $"The '{slot.Name}' argument needs {slot.Type}, but {problem}.", TextFixes(a.Value, given, slot.Type, region));
            }
            else
            {
                CheckTypedLiteral(a.Value, slot.Type, region.Source, null, 0);
            }
        }

        /// <summary>
        /// For calls that read bare words themselves, such as column names in KScript.Data (<c>->pluck(email)</c>,
        /// <c>->where(role: admin)</c>): the words are values, so they aren't reported as unknown names.
        /// </summary>
        private void KeepBareWords(IEnumerable<ArgumentNode> args)
        {
            foreach (ArgumentNode a in args)
            {
                pendingBare.Remove(a);
                pendingBareItems.Remove(a);
            }
        }

        private void FlushBare(IEnumerable<ArgumentNode> args, ExpressionRegion region, Scope scope)
        {
            foreach (ArgumentNode a in args)
            {
                FlushDot(a, region);
                if (pendingHandles.Remove(a))
                {
                    AnalyzeExpr(a.Value, region, scope, ExprContext.Argument);
                    continue;
                }
                if (pendingRaw.Remove(a))
                {
                    AnalyzeExpr(a.Value, region, scope, ExprContext.Argument);
                    continue;
                }
                if (pendingBareItems.Remove(a, out List<IdentifierNode> items))
                {
                    foreach (IdentifierNode item in items)
                    {
                        AnalyzeBareIdentifier(item, region, scope, ExprContext.Value);
                    }
                }
                if (!pendingBare.Remove(a))
                {
                    continue;
                }
                if (BareWord(a) is var (_, negated, node))
                {
                    AnalyzeBareIdentifier(node, region, scope, ExprContext.Argument, allowPattern: !negated);
                }
                else
                {
                    // posts.tags that no method claimed.
                    AnalyzeExpr(a.Value, region, scope, ExprContext.Argument);
                }
            }
        }

        /// <summary>
        /// Checks a call's arguments against its signatures, with the <see cref="BindingPlan"/> the runtime binds them
        /// with, and reports its problems. Returns true when it checked the argument count itself (the call names
        /// arguments or uses bare words), so the caller skips its plain count check.
        /// </summary>
        private bool CheckNamedArguments(string display, IReadOnlyList<ArgumentNode> args, int piped, List<List<ParameterSlot>> signatures, ExpressionRegion region, TextSpan callSpan)
        {
            // f(square, ‸, of: '#'): an empty slot holds no value and fills no parameter. Its comma is reported already.
            args = args.Where(a => a.Name != null || a.Value is not ErrorNode { Span.Length: 0 }).ToList();
            argumentCall = (display, callSpan, args.Count);
            // Every command, method and function has at least one signature.
            bool special = args.Any(a => a.Name != null || BareWord(a) != null || pendingRaw.Contains(a))
                || signatures.Any(s => s.Any(p => p.InGroup));

            // The arguments as written: the piped value first, then each argument. A bare word is one no name claimed.
            var shapes = new List<ArgumentShape>();
            for (int i = 0; i < piped; i++) shapes.Add(new ArgumentShape(ArgumentForm.Piped));
            bool seenNamed = false;
            foreach (ArgumentNode a in args)
            {
                var bare = pendingBare.Contains(a) ? BareWord(a) : null;
                if (a.Name != null)
                {
                    seenNamed = true;
                    shapes.Add(new ArgumentShape(ArgumentForm.Named, a.Name, bare is (string word, false, _) ? word : null));
                }
                else if (bare is var (w, negated, _))
                    shapes.Add(new ArgumentShape(ArgumentForm.Bare, Word: w, Negated: negated, AfterNamed: seenNamed));
                else
                    shapes.Add(new ArgumentShape(seenNamed ? ArgumentForm.Late : ArgumentForm.Value));
            }
            ArgumentNode NodeAt(int i) => i < piped ? null : args[i - piped];

            List<List<BindingSlot>> plans = signatures.Select(s => s.Select(p => p.Plan).ToList()).ToList();
            (int chosen, BindingPlan plan) = BindingPlan.Choose(plans.Cast<IReadOnlyList<BindingSlot>>().ToList(), shapes, new BindingOptions
            {
                // A word a pattern type or money reads, where no enum claims it, as at run time.
                Infers = (i, slot) => !shapes[i].Negated && NodeAt(i)?.Value is IdentifierNode literal && TryPatternLiteral(literal, region, record: false),
            });
            List<ParameterSlot> signature = signatures[chosen];
            ParameterSlot? SlotOf(int slot) => slot >= 0 && slot < signature.Count ? signature[slot] : null;

            // Names the signature doesn't have: nothing else is checked, as no signature fits.
            List<BindingProblem> unknown = plan.Problems.Where(p => p.Kind == BindingProblemKind.UnknownName).ToList();
            if (unknown.Count > 0)
            {
                List<string> known = signatures.SelectMany(s => s).Where(p => !p.Variadic).Select(p => p.Name).Distinct().ToList();
                foreach (BindingProblem problem in unknown)
                {
                    ArgumentNode a = NodeAt(problem.Argument);
                    // A removed argument has its own error where the call is checked, with a fix: ->shapes(like: Tree) in CheckShapesCall.
                    if (KScript.Runtime.RetiredMembers.Argument(display, a.Name) != null) continue;
                    TextSpan span = region.Source.ToSource(a.NameSpan);
                    string suggestion = Spelling.Closest(a.Name, known);
                    Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UnknownParameter,
                        $"{display} has no parameter named '{a.Name}'." + (suggestion != null ? $" Did you mean '{suggestion}'?" : string.Empty)
                        + (known.Count > 0 ? $" Its parameters are: {string.Join(", ", known)}." : $" {display} takes no named arguments."),
                        suggestion != null ? new[] { new QuickFix($"Change to {suggestion}", new TextChange(span, suggestion)) } : null);
                }
                // With only a removed argument wrong, its fix keeps the rest: the flags beside it (rotated) are still flags.
                if (unknown.All(p => NodeAt(p.Argument) is ArgumentNode r && KScript.Runtime.RetiredMembers.Argument(display, r.Name) != null))
                    foreach (ArgumentNode flag in args.Where(a => pendingBare.Contains(a) && BareWord(a) is (string word, _, _) && known.Contains(word)).ToList())
                        pendingBare.Remove(flag);
                return true;
            }

            var notAValue = plan.Problems.Where(p => p.Kind == BindingProblemKind.NotAValue).Select(p => p.Argument).ToHashSet();
            var twice = plan.Problems.Where(p => p.Kind == BindingProblemKind.GivenTwice).ToDictionary(p => p.Argument);
            var namedOnly = plan.Problems.Where(p => p.Kind == BindingProblemKind.NamedOnly).Select(p => p.Argument).ToHashSet();
            foreach (BindingProblem byName in plan.Problems.Where(p => p.Kind == BindingProblemKind.PositionalOnly))
            {
                ArgumentNode a = NodeAt(byName.Argument);
                if (a == null) continue;
                TextSpan nameSpan = region.Source.ToSource(a.NameSpan);
                Report(nameSpan, DiagnosticSeverity.Error, DiagnosticCodes.NamedArgument,
                    KScript.Syntax.ParameterList.CallbackByName(display, SlotOf(byName.Slot)?.FunctionSignature),
                    new[] { new QuickFix("Pass the function in its place", new TextChange(region.Source.ToSource(new TextSpan(a.NameSpan.Start, a.Value.Span.Start - a.NameSpan.Start)), string.Empty)) });
            }
            var filled = new Dictionary<int, ArgumentNode>();
            foreach (ArgumentBinding b in plan.Bindings)
            {
                ArgumentNode a = NodeAt(b.Argument);
                ArgumentShape shape = shapes[b.Argument];
                if (twice.TryGetValue(b.Argument, out BindingProblem given))
                {
                    ArgumentNode previous = NodeAt(given.First);
                    string name = a.Name ?? shape.Word ?? SlotOf(b.Slot)?.Name;
                    Report(region.Source.ToSource(a.Name != null ? a.NameSpan : a.Span), DiagnosticSeverity.Error, DiagnosticCodes.NamedArgument,
                        previous == null && given.First >= 0 && given.First < piped ? $"'{name}' is already given as argument 1 (the piped value)."
                        : previous != null && shapes[given.First].Form is ArgumentForm.Value ? $"'{name}' is already given as argument {b.Slot + 1}."
                        : $"'{name}' is given twice.");
                    // least, not least: the second is the mistake, so its word isn't also an unknown value.
                    if (a != null) pendingBare.Remove(a);
                    continue;
                }
                if (b.Position >= 0) filled.TryAdd(b.Position, a);
                if (a == null || b.Role == BindingRole.Rest) continue;
                ParameterSlot? slot = SlotOf(b.Slot);
                if (namedOnly.Contains(b.Argument) && slot is ParameterSlot member && shape.Form is ArgumentForm.Value or ArgumentForm.Late)
                {
                    Report(region.Source.ToSource(a.Span), DiagnosticSeverity.Error, DiagnosticCodes.NamedArgument,
                        $"{display} takes '{member.Name}' by name, as one of a group: write {member.Name}: and the value.");
                    continue;
                }
                if (notAValue.Contains(b.Argument))
                {
                    ReportNotAValue(display, a, shape, slot, signature, region);
                    continue;
                }
                if (slot is ParameterSlot dotSlot && pendingDots.ContainsKey(a))
                {
                    ClaimDotArgument(display, a, dotSlot, region);
                    continue;
                }
                switch (b.Role)
                {
                    case BindingRole.Flag:
                        pendingBare.Remove(a);
                        // ->cells(row) where rows is the flag: a value is wanted for row, and rows means every row.
                        string plural = signature.FirstOrDefault(p => p.Flag && p.Name == shape.Word + "s").Name;
                        if (slot is ParameterSlot target && !target.Flag && (plural != null || target.IsEnum || target.TypeName != null || target.NonEmptyText || target.Type is "number" or "int" or "float" or "string"))
                        {
                            TextSpan wordSpan = region.Source.ToSource(a.Span);
                            Report(wordSpan, DiagnosticSeverity.Error, DiagnosticCodes.NamedArgument,
                                plural != null
                                    ? $"'{shape.Word}' picks one {shape.Word}, so it needs a value: {shape.Word}: 0. For every {shape.Word}, write {plural}."
                                    : $"'{shape.Word}' isn't a true/false parameter of {display}, so it can't be written as a flag. Give it a value: {shape.Word}: ...",
                                plural != null && !shape.Negated ? new[] { new QuickFix($"Change to {plural}", new TextChange(wordSpan, plural)) } : null);
                        }
                        break;
                    case BindingRole.Word:
                        pendingBare.Remove(a);
                        if (slot != null)
                        {
                            NoteExpected(a, slot.Value, region);
                            if (CheckTypeWords(a, slot.Value, region)) break;
                            ClaimTyped(a, slot.Value, region, display);
                        }
                        break;
                    case BindingRole.Inferred:
                        pendingBare.Remove(a);
                        TryPatternLiteral((IdentifierNode)a.Value, region);
                        if (shape.Form != ArgumentForm.Late && slot is { AcceptsModel: true } model) ClaimTyped(a, model, region, display);
                        break;
                    default:
                        if (slot is ParameterSlot s)
                        {
                            NoteExpected(a, s, region);
                            CheckFlagLiteral(a, s, region);
                            CheckEnumLiteral(display, a, s, region);
                            ClaimTyped(a, s, region, display);
                            ResolveEnumItems(display, a, s, region);
                        }
                        break;
                }
            }

            if (!special)
            {
                return false;
            }
            if (plan.Problems.FirstOrDefault(p => p.Kind == BindingProblemKind.TooMany) is BindingProblem tooMany)
            {
                int max = signature.Count;
                Report(callSpan, DiagnosticSeverity.Error, DiagnosticCodes.ArgumentCount,
                    $"{display} takes at most {max} argument{(max == 1 ? string.Empty : "s")}, but {tooMany.Count} {(tooMany.Count == 1 ? "was" : "were")} given.");
                return true;
            }
            foreach (BindingProblem problem in plan.Problems.Where(p => p.Kind == BindingProblemKind.NoSlotLeft))
            {
                Report(region.Source.ToSource(NodeAt(problem.Argument).Span), DiagnosticSeverity.Error, DiagnosticCodes.ArgumentCount, $"{display} has no parameter left for this argument.");
            }
            List<string> missing = plan.Problems.Where(p => p.Kind == BindingProblemKind.Missing).Select(p => p.Name).ToList();
            if (missing.Count > 0)
            {
                Report(callSpan, DiagnosticSeverity.Error, DiagnosticCodes.ArgumentCount,
                    $"{display} needs a value for {string.Join(" and ", missing.Select(m => "'" + m + "'"))}.");
            }
            CheckGroups(display, signature, filled, region, callSpan);
            return true;
        }

        /// <summary>
        /// KS6024: a yes/no option given true or false by name, <c>header: false</c>, is written as a bare flag:
        /// <c>not header</c>, or <c>header</c> for true. Calls read like a sentence that way. Style, so it still runs.
        /// </summary>
        private void CheckFlagLiteral(ArgumentNode a, ParameterSlot slot, ExpressionRegion region)
        {
            if (!IsCodeFile || !slot.Flag || a.Name == null || a.Value is not LiteralNode { Kind: LiteralKind.Bool } literal) return;
            string flag = literal.Value == "true" ? a.Name : "not " + a.Name;
            TextSpan span = region.Source.ToSource(TextSpan.FromBounds(a.NameSpan.Start, a.Value.Span.End));
            Report(span, DiagnosticSeverity.Warning, DiagnosticCodes.FlagValue,
                $"'{a.Name}' is a yes/no option, so write it as a flag: {flag}. A flag on its own means true, and not in front means false.",
                new[] { new QuickFix($"Write {flag}", new TextChange(span, flag)) });
        }

        /// <summary>
        /// A bare word nothing claimed. On an enum parameter it is a value that isn't one of its values; named, or after
        /// a named argument, it isn't a value at all; in its place it may be a misspelt flag. Otherwise it is left to be
        /// reported as an unknown name after the call.
        /// </summary>
        private void ReportNotAValue(string display, ArgumentNode a, ArgumentShape shape, ParameterSlot? slot, List<ParameterSlot> signature, ExpressionRegion region)
        {
            if (shape.Form == ArgumentForm.Named || shape.AfterNamed)
            {
                if (slot is ParameterSlot target) ResolveEnumWord(display, a, target, shape.Word, region);
                return;
            }
            if (slot is { IsEnum: true } values)
            {
                ResolveEnumWord(display, a, values, shape.Word, region);
                return;
            }
            string close = Spelling.Closest(shape.Word, signature.Where(p => !p.Variadic && !p.PositionalOnly).Select(p => p.Name));
            if (close != null)
            {
                pendingBare.Remove(a);
                TextSpan span = region.Source.ToSource(BareWord(a).Value.Node.Span);
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UnknownParameter, $"{display} has no flag '{shape.Word}'. Did you mean '{close}'?",
                    new[] { new QuickFix($"Change to {close}", new TextChange(span, close)) });
            }
        }

        /// <summary>
        /// One-of groups: two members passed is an error at the second, and none of a required group an error at the
        /// call, worded as the interpreter words them. A member given null counts as not passed.
        /// </summary>
        private void CheckGroups(string display, List<ParameterSlot> signature, Dictionary<int, ArgumentNode> filled, ExpressionRegion region, TextSpan callSpan)
        {
            foreach (var group in signature.Select((p, i) => (Slot: p, Index: i)).Where(x => x.Slot.InGroup).GroupBy(x => x.Slot.Group))
            {
                foreach (var x in group)
                    if (filled.TryGetValue(x.Index, out ArgumentNode named) && named?.Name != null)
                        result.OneOfSpans.Add(region.Source.ToSource(named.NameSpan));
                List<string> names = group.Select(x => x.Slot.Name).ToList();
                var given = group.Where(x => filled.TryGetValue(x.Index, out ArgumentNode a) && a != null && a.Value is not LiteralNode { Kind: LiteralKind.Null } && a.Value is not LiteralNode { Kind: LiteralKind.Bool, Value: "false" })
                    .Select(x => filled[x.Index]).OrderBy(a => a.Span.Start).ToList();
                // A variable or call may be null (a helper passing its own post: $post, put: $put straight on), so two
                // members are only an error here when both are values; the interpreter checks the rest when it runs.
                // A bare flag (rows) counts as passed; not rows doesn't.
                var passed = given.Where(a => a.Value is LiteralNode or ListNode or MapNode or LambdaNode || (a.Name == null && BareWord(a) is (_, false, _))).ToList();
                string problem = given.Count == 0
                    ? KScript.Syntax.ParameterList.GroupProblem(display, names, group.First().Slot.GroupOptional, 0)
                    : passed.Count > 1 ? KScript.Syntax.ParameterList.GroupProblem(display, names, group.First().Slot.GroupOptional, passed.Count) : null;
                if (problem == null) continue;
                ArgumentNode extra = passed.Count > 1 ? passed[1] : null;
                Report(extra != null ? region.Source.ToSource(extra.Name != null ? extra.NameSpan : extra.Span) : callSpan, DiagnosticSeverity.Error,
                    passed.Count > 1 ? DiagnosticCodes.NamedArgument : DiagnosticCodes.ArgumentCount, problem,
                    extra != null ? new[] { new QuickFix($"Remove {extra.Name ?? "this argument"}", new TextChange(ArgumentRemovalSpan(extra, region), string.Empty)) } : null);
            }
        }

        /// <summary>An argument with the comma and space before it, so removing it leaves the call tidy.</summary>
        private static TextSpan ArgumentRemovalSpan(ArgumentNode a, ExpressionRegion region)
        {
            TextSpan span = region.Source.ToSource(a.Span);
            string text = region.Source.Value;
            int start = a.Span.Start;
            while (start > 0 && char.IsWhiteSpace(text[start - 1])) start--;
            if (start > 0 && text[start - 1] == ',') start--;
            TextSpan from = region.Source.ToSource(new TextSpan(start, a.Span.Start - start));
            return new TextSpan(from.Start, span.End - from.Start);
        }

        /// <summary>A bare word on an enum parameter: fine if it is one of the values, otherwise a diagnostic with the closest.</summary>
        private void ResolveEnumWord(string display, ArgumentNode a, ParameterSlot slot, string word, ExpressionRegion region)
        {
            pendingBare.Remove(a);
            IdentifierNode node = BareWord(a)?.Node;
            TextSpan span = region.Source.ToSource(node?.Span ?? a.Value.Span);
            if (slot.Match(word) != null)
            {
                return;
            }
            if (!slot.IsEnum && slot.Flag && a.Name != null && CodeArguments.IsBoolWord(word))
            {
                // least: yes: yes/no is XML's spelling of true/false, and a true/false option is written as a flag.
                string flag = FlagText.IsYes(word) ? slot.Name : "not " + slot.Name;
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.BoolWords,
                    $"Write {flag}: in a .kscript file yes and no aren't true and false, and a true/false option is a flag ({slot.Name} on its own for true, not {slot.Name} for false).",
                    new[] { new QuickFix($"Write {flag}", new TextChange(region.Source.ToSource(a.Span), flag)) });
                return;
            }
            if (!slot.IsEnum)
            {
                if (a.Value is IdentifierNode literal && TryPatternLiteral(literal, region)) return;
                Report(span, DiagnosticSeverity.Error, DiagnosticCodes.BareIdentifier,
                    $"'{word}' isn't a value. '{slot.Name}' of {display} isn't an enum, so write text in quotes ('{word}') or a variable (${word}).",
                    new[] { new QuickFix($"Quote as '{word}'", new TextChange(span, "'" + word + "'")) });
                return;
            }
            ReportBadValue(display, slot, word, span, quoted: false);
        }

        /// <summary>
        /// <c>as: int</c>, <c>as: Price[]</c>: a type parameter reads a bare name as a type, written as a declaration
        /// writes it, as the run does. The name must be a type here; a quoted type or [Price] is an error with a fix.
        /// True when it was a type argument.
        /// </summary>
        private bool CheckTypeWords(ArgumentNode a, ParameterSlot slot, ExpressionRegion region)
        {
            if (slot.Type != KType.Type || a.Value == null) return false;
            int offset = region.Source.ToSource(a.Span.Start);
            pendingBareItems.Remove(a);
            pendingBare.Remove(a);
            TextSpan at = region.Source.ToSource(a.Value.Span);
            // as: 'Price[]' is written as: Price[]: a type is a type, not text.
            if (a.Value is LiteralNode { Kind: LiteralKind.String, Template: null, FenceTag: null } quoted
                && System.Text.RegularExpressions.Regex.IsMatch(quoted.Value.Trim(), @"^[A-Za-z_]\w*(?:\[\])*$"))
            {
                string written = quoted.Value.Trim();
                Report(at, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    $"A type is written without quotes: {slot.Name}: {written}.", new[] { new QuickFix($"Change to {written}", new TextChange(at, written)) });
                return true;
            }
            // as: [Price] is a list holding the type, not the type of a list.
            if (a.Value is ListNode list)
            {
                string written = list.Items.Count == 1 && list.Items[0] is IdentifierNode only ? only.Name + "[]" : null;
                Report(at, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                    $"A list type is written as a declaration writes it: {slot.Name}: {written ?? "Price[]"}.",
                    written == null ? null : new[] { new QuickFix($"Change to {written}", new TextChange(at, written)) });
                return true;
            }
            if (a.Value is IdentifierNode word && Infer(word, region) is not { Type: KType.Type }
                && (types ??= new TypeInference(catalog, result)).TypeNamed(word.Name, offset) == null)
            {
                Report(at, DiagnosticSeverity.Error, DiagnosticCodes.InvalidAttributeValue,
                    $"Unknown type '{word.Name}'. Write a type such as string, int or one you declared, with [] for a list: int[].");
            }
            return true;
        }

        private void ClaimRawListItems(ArgumentNode argument, string type, ExpressionRegion region, Scope scope, int offset)
        {
            if (TypeText.ItemOf(type) is not string itemType || !pendingBareItems.ContainsKey(argument)) return;
            if (RawTextKindOf(itemType, scope, offset) == null) return;
            foreach (IdentifierNode item in pendingBareItems[argument])
            {
                CheckLiteralFits(item.Name, itemType, region.Source.ToSource(item.Span), scope, offset);
            }
            pendingBareItems.Remove(argument);
        }

        /// <summary>
        /// Bare words in an array on a list-of-enum parameter (<c>@pack([large, small])</c> for <c>sizes: Size[]</c>):
        /// each must be one of the values. On any other parameter they stay pending and are reported as unknown names.
        /// </summary>
        private void ResolveEnumItems(string display, ArgumentNode a, ParameterSlot slot, ExpressionRegion region)
        {
            if (CheckTypeWords(a, slot, region)) return;
            if (a.Value is not ListNode) return;
            if (!slot.IsEnumList)
            {
                int offset = region.Source.ToSource(a.Span.Start);
                ClaimRawListItems(a, slot.Type, region, result.ScopeAt(offset), offset);
                return;
            }
            List<IdentifierNode> items = pendingBareItems.Remove(a, out List<IdentifierNode> pending) ? pending : new List<IdentifierNode>();
            var asItems = slot with { Values = slot.ItemValues };
            int at = region.Source.ToSource(a.Span.Start);
            foreach (LambdaNode dot in ((ListNode)a.Value).Items.OfType<LambdaNode>())
                ClaimDot(dot, TypeText.ItemOf(slot.Type ?? string.Empty), region.Source, result.ScopeAt(at), at);
            foreach (IdentifierNode item in items)
            {
                if (slot.MatchItem(item.Name) == null)
                {
                    ReportBadValue(display, asItems, item.Name, region.Source.ToSource(item.Span), quoted: false);
                }
            }
            foreach (ExprNode literal in ((ListNode)a.Value).Items)
            {
                if (literal is LiteralNode { Kind: LiteralKind.String } text && slot.MatchItem(text.Value) == null)
                {
                    ReportBadValue(display, asItems, text.Value, region.Source.ToSource(text.Span), quoted: true);
                }
            }
        }

        /// <summary>A text literal on an enum parameter must be one of its values.</summary>
        private void CheckEnumLiteral(string display, ArgumentNode a, ParameterSlot slot, ExpressionRegion region)
        {
            if (slot.IsEnum && a.Value is LiteralNode { Kind: LiteralKind.String } literal && slot.Match(literal.Value) == null)
            {
                ReportBadValue(display, slot, literal.Value, region.Source.ToSource(literal.Span), quoted: true);
            }
        }

        private void ReportBadValue(string display, ParameterSlot slot, string word, TextSpan span, bool quoted)
        {
            string suggestion = Spelling.Closest(word, slot.Values);
            string what = slot.TypeName != null ? (slot.TypeName.StartsWith("one of ", StringComparison.Ordinal) ? slot.TypeName : $"a {slot.TypeName}") : $"a valid {slot.Name} for {display}";
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.InvalidArgumentValue,
                $"'{word}' isn't {what}." + (suggestion != null ? $" Did you mean {suggestion}?" : string.Empty) + $" Use one of: {string.Join(", ", slot.Values)}.",
                suggestion != null ? new[] { new QuickFix($"Change to {suggestion}", new TextChange(span, quoted ? "'" + suggestion + "'" : suggestion)) } : null);
        }
    }
}

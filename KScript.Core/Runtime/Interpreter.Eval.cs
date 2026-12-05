using KScript.Metadata;
using System.Globalization;
using System.Text;

using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Runtime
{
    /// <summary>The value a field starts with, for the reset: handler shorthand; false when the field has none.</summary>
    public delegate bool FieldDefault(string name, out object value);

    public sealed partial class Interpreter
    {
        #region Entry points

        /// <summary>Evaluates an attribute or element text as one expression.</summary>
        /// <summary>What a loop's <c>in</c> walks: as <see cref="EvaluateText"/>, but a range's numbers are made as the loop goes.</summary>
        internal object EvaluateLoopSource(DecodedText text, Scope scope, Module module)
        {
            ParseResult parsed = GetParse(module, text, ParseMode.Expression);
            var ctx = new EvalContext(module, text);
            if (parsed.Root is not RangeNode { Start: not null, End: not null } range) return Evaluate(parsed.Root, scope, ctx);
            object from = Evaluate(range.Start, scope, ctx), to = Evaluate(range.End, scope, ctx);
            return LoopRange(range, from, to, range.Step != null ? Evaluate(range.Step, scope, ctx) : null, ctx);
        }

        public object EvaluateText(DecodedText text, Scope scope, Module module)
        {
            ParseResult parsed = GetParse(module, text, ParseMode.Expression);
            return Evaluate(parsed.Root, scope, new EvalContext(module, text));
        }

        /// <summary>
        /// Evaluates a value written for a declared type. Where the type is read from text (a handle, an enum or a type with a
        /// pattern), a bare word such as <c>@kyle</c>, <c>red</c> or <c>H4cmW12in</c> is taken as the text itself, the way a
        /// regex literal needs no quotes. Anything else is evaluated as usual.
        /// </summary>
        public object EvaluateTyped(DecodedText text, Scope scope, Module module, string type) => EvaluateTyped(text, scope, module, TypeRef.Parse(type));

        /// <inheritdoc cref="EvaluateTyped(DecodedText, Scope, Module, string)"/>
        internal object EvaluateTyped(DecodedText text, Scope scope, Module module, TypeRef typeRef)
        {
            string kind = Shapes.RawTextKind(typeRef, scope, module);
            // semver[] = [1.0.0, 1.0.1-rc]: in a list of a type read from text, each item may be written raw too.
            if (kind == null && typeRef is { ListDepth: 1 } && RawListItems(text.Value) is List<string> items
                && Shapes.RawTextKind(typeRef.Item, scope, module) is string itemKind)
                return items.Select(item => RawOrEvaluated(item, itemKind, text, scope, module)).ToList();
            if (kind == null) return EvaluateText(text, scope, module);
            ParseResult parsed = ExpressionParser.ParseExpression(text.Value);
            if (!parsed.Success || IsRawWord(parsed.Root, kind, scope, module, typed: true) || LooksRaw(text.Value, kind)) return text.Value.Trim();
            return EvaluateText(text, scope, module);
        }

        private object RawOrEvaluated(string item, string kind, DecodedText whole, Scope scope, Module module)
        {
            ParseResult parsed = ExpressionParser.ParseExpression(item);
            if (!parsed.Success || IsRawWord(parsed.Root, kind, scope, module, typed: true) || LooksRaw(item, kind)) return item.Trim();
            return Evaluate(parsed.Root, scope, new EvalContext(module, whole));
        }

        /// <summary>
        /// A parsed value written for a declared type, read as <see cref="EvaluateTyped(DecodedText, Scope, Module, string)"/>
        /// reads text: a bare word (<c>yellow</c>, <c>example.com</c>) for a type read from text is the word itself.
        /// </summary>
        internal object EvaluateTyped(ExprNode node, Scope scope, EvalContext ctx, TypeRef typeRef)
        {
            if (Shapes.RawTextKind(typeRef, scope, ctx.Module) is string kind && IsRawWord(node, kind, scope, ctx.Module, typed: true))
            {
                switch (node)
                {
                    case IdentifierNode id: return id.Name;
                    case MemberNode { DottedName: string dotted }: return dotted;
                }
            }
            return Evaluate(node, scope, ctx);
        }

        /// <summary>
        /// The items of a list literal <c>[a, b]</c>, split at its top-level commas (not inside quotes or brackets), or
        /// null when the text isn't one list literal.
        /// </summary>
        internal static List<string> RawListItems(string text)
        {
            string t = text.Trim();
            if (t.Length < 2 || t[0] != '[' || t[^1] != ']') return null;
            var items = new List<string>();
            int depth = 0, start = 1;
            char quote = '\0';
            for (int i = 1; i < t.Length - 1; i++)
            {
                char c = t[i];
                if (quote != '\0') { if (c == '\\') i++; else if (c == quote) quote = '\0'; continue; }
                switch (c)
                {
                    case '\'': case '"': quote = c; break;
                    case '[': case '(': case '{': depth++; break;
                    case ']': case ')': case '}': if (--depth < 0) return null; break;
                    case ',' when depth == 0: items.Add(t[start..i]); start = i + 1; break;
                }
            }
            if (depth != 0 || quote != '\0') return null;
            string last = t[start..^1];
            if (last.Trim().Length > 0 || items.Count > 0) items.Add(last);
            return items.Any(x => x.Trim().Length == 0) ? null : items;
        }

        private static readonly System.Text.RegularExpressions.Regex RawHandle = new System.Text.RegularExpressions.Regex(@"^@[\w.\-]+$");

        /// <summary>
        /// Text that is plainly a raw value: a handle (<c>@a--b</c>, which would otherwise read as @a - -b) for a handle type,
        /// or anything starting with / for a slash_path (<c>/My Apps/Notes</c>, <c>/blog/</c>, which would read as a regex)
        /// that fills nothing in (<c>/people/$id</c> is worked out).
        /// </summary>
        internal static bool LooksRaw(string text, string kind) =>
            kind == "handle" && RawHandle.IsMatch(text.Trim()) || kind == "slash" && text.TrimStart().StartsWith('/') && !Lexer.SlashPathFillsIn(text);

        /// <summary>True if <paramref name="node"/> is only bare words, numbers and the operators between them (<c>my-post</c>, <c>H4cmW12in</c>, <c>Europe/London</c>).</summary>
        internal static bool IsRawWord(ExprNode node, string kind, Scope scope, Module module, bool typed = false)
        {
            switch (node)
            {
                case IdentifierNode id:
                    return !(module != null && module.Aliases.ContainsKey(id.Name)) && (typed || !MoneyLiterals.IsAmountName(id.Name));
                case CommandCallNode { ArgumentList: null }:
                    return kind == "handle";
                case LiteralNode { Kind: LiteralKind.SlashPath or LiteralKind.Regex, Template: null } when kind == "slash":
                    // /docs/start, and /blog/ (which reads as a regex)
                    return true;
                case MemberNode { NullSafe: false } member when kind is "word" or "slash":
                    // example.com, api.example.co.uk; but NoteColor.yellow names a declared type's member.
                    if (member.Target is IdentifierNode owner && scope != null && scope.TryGet(owner.Name, out object declared) && declared is IDeclaredType)
                        return false;
                    return IsRawPart(member.Target, kind, scope, module);
                case BinaryNode { Operator: "." } dots when kind != "handle":
                    // 1.4.2 and 10.0.0.1: numbers joined by dots are never arithmetic.
                    return IsRawPart(dots.Left, kind, scope, module) && IsRawPart(dots.Right, kind, scope, module);
                case BinaryNode bin when bin.Operator == "-" || bin.Operator == "+" || bin.Operator == "/":
                    return IsRawWord(bin.Left, kind, scope, module) && IsRawPart(bin.Right, kind, scope, module)
                        || IsRawPart(bin.Left, kind, scope, module) && IsRawWord(bin.Right, kind, scope, module);
                default:
                    return false;
            }
        }

        private static bool IsRawPart(ExprNode node, string kind, Scope scope, Module module) =>
            node is LiteralNode { Kind: LiteralKind.Number } || IsRawWord(node, kind, scope, module);

        /// <summary>Evaluates comma separated expressions (<c>is="2, 3"</c>).</summary>
        public List<object> EvaluateList(DecodedText text, Scope scope, Module module)
        {
            ParseResult parsed = GetParse(module, text, ParseMode.List);
            var ctx = new EvalContext(module, text);
            return parsed.Nodes.Select(n => Evaluate(n, scope, ctx)).ToList();
        }

        /// <summary>Runs <c>x = 3; total += $price</c> statements. With <paramref name="declare"/>, plain names are declared (as &lt;let&gt; does).</summary>
        /// <summary>
        /// Runs assignment statements and calls. <paramref name="declare"/> declares every assigned name in this scope
        /// (&lt;let&gt;); <paramref name="declareNew"/> declares only names not yet in scope and changes the rest
        /// (.kscript files, where <c>x = 3</c> is the one way to assign).
        /// </summary>
        public void ExecuteStatements(DecodedText text, Scope scope, Module module, bool declare, bool declareNew = false)
        {
            ParseResult parsed = GetParse(module, text, ParseMode.Statements);
            var ctx = new EvalContext(module, text);
            foreach (ExprNode node in parsed.Nodes)
            {
                if (node is AssignmentNode assignment) Assign(assignment, scope, ctx, declare || (declareNew && assignment.Operator == "=" && assignment.Target is VariableNode or IdentifierNode && !scope.Has(assignment.Name)));
                else if (StatementElement(node, text, scope, module) is MarkupElement statement) ExecuteElement(statement, scope, module, null);
                else Evaluate(node, scope, ctx);
            }
        }

        /// <summary>
        /// locale(set: $code) in a &lt;do&gt;: a call that names a statement runs it, as the same line does in a .kscript
        /// file, unless the script has a function or value of that name (see <see cref="StatementElements"/>).
        /// </summary>
        internal MarkupElement StatementElement(ExprNode node, DecodedText text, Scope scope, Module module)
        {
            if (node is not CallNode { Callee: IdentifierNode id } call || scope.Has(id.Name) || !module.Elements.TryGetValue(id.Name, out ElementDefinition definition)) return null;
            return statementElements.GetValue(call, _ =>
            {
                MarkupElement e = StatementElements.Read(text, call, _ => definition.Info);
                if (e != null) CheckElement(module, e);
                return new StatementSite(e);
            }).Element;
        }

        private sealed class StatementSite
        {
            public StatementSite(MarkupElement element) => Element = element;
            public MarkupElement Element { get; }
        }

        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<CallNode, StatementSite> statementElements = new();

        /// <summary>
        /// Runs an event handler: statements (<c>count += 1</c>), a function or method to call (<c>$save</c>), or
        /// shorthands (<c>toggle: $open</c>, <c>add: $draft, to: $tags</c>; see <see cref="HandlerShorthands"/>) run
        /// left to right. In a window a lone bool flips too (<c>on_click: $open</c>); on a page, with
        /// <paramref name="bareBool"/> false, it is an error that names toggle:.
        /// </summary>
        public void RunHandler(DecodedText text, Scope scope, Module module, bool bareBool = true)
        {
            if (HandlerShorthands.IsShorthand(text?.Value))
            {
                RunShorthands(text, scope, module, page: !bareBool);
                return;
            }
            ParseResult parsed = GetParse(module, text, ParseMode.Statements);
            if (parsed.Nodes.Count == 1 && parsed.Nodes[0] is VariableNode variable)
            {
                if (scope.TryGet(variable.Name, out object value) && value is bool flag)
                {
                    if (!bareBool)
                    {
                        throw Fail(variable, new EvalContext(module, text), HandlerShorthands.BareBoolMessage("$" + variable.Name), ErrorTypes.Syntax);
                    }
                    scope.Assign(variable.Name, !flag);
                    return;
                }
                if (!CallHandlerValue(variable, text, scope, module, Array.Empty<object>()))
                {
                    ExecuteStatements(text, scope, module, declare: false);
                }
                return;
            }
            ExecuteStatements(text, scope, module, declare: false);
        }

        /// <summary>
        /// Calls the function a handler names: a variable holding one, or a method of the component the handler belongs
        /// to. False when the name is neither (the caller reports it as an unknown variable).
        /// </summary>
        private bool CallHandlerValue(VariableNode variable, DecodedText text, Scope scope, Module module, object[] args)
        {
            if (!scope.TryGet(variable.Name, out object value))
            {
                // $save names a method of the component the handler belongs to.
                if (scope.TryGet("this", out object self) && self is Record record
                    && record.Type.OwnMethods.TryGetValue(variable.Name, out MarkupElement method))
                {
                    RecordType owner = record.Type.MethodOwner(variable.Name, method);
                    Scope methodScope = CatchClauses.BindReceiver(owner.Closure, record, recordFields: true);
                    Call(DeclareFunction(method, methodScope, owner.Module, record.Type.Catches, record), args, null, scope, module);
                    return true;
                }
                return false;
            }
            if (value is ICallable function)
            {
                Call(function, args, null, scope, module);
                return true;
            }
            throw Fail(variable, new EvalContext(module, text),
                $"A handler that is one value calls a function, and ${variable.Name} is {Values.Describe(value)}. Write statements instead, such as {variable.Name} = ….", ErrorTypes.Type);
        }

        /// <summary>The values of the enum a component field is declared as (size: Size), or null.</summary>
        private static IReadOnlyList<string> EnumValuesOf(ExprNode field, Scope scope)
        {
            if (FieldName(field) is not string name || !scope.TryGet("this", out object self) || self is not Record record) return null;
            string type = record.Type.Field(name)?.Type?.Name;
            return type != null && scope.TryGet(type, out object declared) && declared is EnumType e ? e.Names : null;
        }

        /// <summary>
        /// The smallest value a component's number field allows (<c>stock: int(min: 0)</c>, or a refinement type with
        /// min:), for decrement:, which stops there. Null when it has none.
        /// </summary>
        private static double? MinOf(ExprNode field, Scope scope)
        {
            if (FieldName(field) is not string name || !scope.TryGet("this", out object self) || self is not Record record) return null;
            TypeRef type = record.Type.Field(name)?.Type;
            object min = null;
            if (type?.Args != null && type.Args.TryGetValue("min", out object given)) min = given;
            else if (type != null && scope.TryGet(type.Name, out object declared) && declared is RefinedType refined) refined.Rules.Options.TryGetValue("min", out min);
            return min != null && Values.TryNumber(Values.ToStr(min), out double floor) ? floor : null;
        }

        /// <summary>The name a variable is assigned by ($draft, $.draft), or null for anything else.</summary>
        /// <summary>What a date was asked to move by, when it isn't a duration: a plain number, a bool (true), a list ([1])...</summary>
        private static string DateMove(object by) =>
            Values.Unwrap(by) is double ? Values.DatePlusNumber : Values.DateMovesOnlyByDuration(Values.Describe(by));

        private static string FieldName(ExprNode node) => node is VariableNode v ? v.Name : null;

        /// <summary>Assigns a value to the field a shorthand names: $draft, $.draft or $note.title.</summary>
        private void Assign(ExprNode field, object value, Scope scope, EvalContext ctx)
        {
            string target = ctx.Origin.Value.Substring(field.Span.Start, field.Span.Length);
            if (field is VariableNode variable && !target.StartsWith("$.", StringComparison.Ordinal))
            {
                scope.Assign(variable.Name, value);
                return;
            }
            var holder = new Scope(scope);
            holder.Declare(HandlerShorthands.ValueVariable, value);
            target = target.StartsWith("$.", StringComparison.Ordinal) ? target[2..] : target.StartsWith('$') ? target[1..] : target;
            string statement = target + " = $" + HandlerShorthands.ValueVariable;
            int at = ctx.ToSource(field.Span.Start) ?? 0;
            ExecuteStatements(new DecodedText(statement, Enumerable.Repeat(at, statement.Length + 1).ToArray()), holder, ctx.Module, declare: false);
        }

        /// <summary>
        /// The value a field starts with, for reset:: a live block's &lt;state&gt; (through the page's
        /// <see cref="HandlerShorthands.DefaultsVariable"/>), else a component's declared default.
        /// </summary>
        private bool DefaultOf(Scope scope, string name, out object value)
        {
            value = null;
            if (scope.TryGet(HandlerShorthands.DefaultsVariable, out object found) && found is FieldDefault defaults && defaults(name, out value)) return true;
            return scope.TryGet("this", out object self) && self is Record record && record.Type.TryDefault(this, name, out value);
        }

        /// <summary>Runs a handler written as shorthands, one step at a time.</summary>
        private void RunShorthands(DecodedText text, Scope scope, Module module, bool page)
        {
            HandlerShorthands.Reading reading = HandlerShorthands.Read(text.Value);
            if (reading.Parse.Errors.FirstOrDefault() is { } syntax)
            {
                throw new KScriptException(syntax.Message, ErrorTypes.Syntax) { Offset = text.ToSource(syntax.Span.Start), OffsetModule = module };
            }
            if (reading.Problems.Count > 0)
            {
                throw new KScriptException(reading.Problems[0].Message, ErrorTypes.Syntax) { Offset = text.ToSource(reading.Problems[0].Span.Start), OffsetModule = module };
            }
            var ctx = new EvalContext(module, text);
            if (!page && reading.Modifiers.Count > 0)
            {
                ArgumentNode modifier = reading.Modifiers[0].Argument;
                throw Fail(modifier, ctx, HandlerShorthands.WindowModifierMessage(modifier.Name), ErrorTypes.Syntax);
            }
            // key: enter runs only for that key. The browser checks it too; this keeps a page honest without one.
            if (reading.ModifierArgument("key") is ArgumentNode key
                && !HandlerShorthands.KeyMatches(key.Value, scope.TryGet("event", out object ev) ? ev as IReadOnlyDictionary<string, object> : null))
            {
                return;
            }
            foreach (HandlerShorthands.Step step in reading.Steps)
            {
                if (step.Action.Name == HandlerShorthands.Reset)
                {
                    foreach (ExprNode field in step.Value.Value is ListNode fields ? fields.Items : new List<ExprNode> { step.Value.Value })
                    {
                        string name = FieldName(field) ?? throw Fail(field, ctx, "reset: takes a field, such as reset: $draft, or a list of them: reset: [$title, $done].", ErrorTypes.Syntax);
                        if (!DefaultOf(scope, name, out object start))
                        {
                            throw Fail(field, ctx, $"reset: puts a field back to the value it starts with, and ${name} has none here. Use set: ${name}, to: … instead.", ErrorTypes.Name);
                        }
                        Assign(field, start, scope, ctx);
                    }
                    continue;
                }
                if (step.Action.Name == HandlerShorthands.Cycle)
                {
                    object current = Evaluate(step.Value.Value, scope, ctx);
                    List<object> values = step.Companion != null
                        ? Evaluate(step.Companion.Value, scope, ctx) as List<object> ?? throw Fail(step.Companion.Value, ctx, "through: takes a list of the values to go through: through: ['list', 'grid'].", ErrorTypes.Type)
                        : EnumValuesOf(step.Value.Value, scope) is IReadOnlyList<string> names ? names.Cast<object>().ToList()
                        : throw Fail(step.Value.Value, ctx, $"cycle: goes through an enum's values, and {text.Value.Substring(step.Value.Value.Span.Start, step.Value.Value.Span.Length)} is {Values.Describe(current)}. Give the values with through: [...].", ErrorTypes.Type);
                    if (values.Count == 0) throw Fail(step.Companion.Value, ctx, "through: needs at least one value.", ErrorTypes.Value);
                    int at = values.FindIndex(v => Values.LooseEquals(v, current));
                    Assign(step.Value.Value, values[(at + 1) % values.Count], scope, ctx);
                    continue;
                }
                if (step.Action.Name == HandlerShorthands.Call)
                {
                    object[] args = step.Companion == null ? Array.Empty<object>()
                        : Evaluate(step.Companion.Value, scope, ctx) is List<object> list ? list.ToArray() : new[] { Evaluate(step.Companion.Value, scope, ctx) };
                    if (step.Value.Value is VariableNode called)
                    {
                        if (!CallHandlerValue(called, text, scope, module, args))
                        {
                            throw Fail(called, ctx, $"call: needs a function or one of the component's methods, and ${called.Name} is not defined.", ErrorTypes.Name);
                        }
                    }
                    else if (Evaluate(step.Value.Value, scope, ctx) is ICallable function)
                    {
                        Call(function, args, null, scope, module);
                    }
                    else
                    {
                        throw Fail(step.Value.Value, ctx, "call: needs a function or one of the component's methods.", ErrorTypes.Type);
                    }
                    continue;
                }
                if (step.Action.FieldType is string type)
                {
                    object current = Evaluate(step.Field, scope, ctx);
                    bool fits = type switch
                    {
                        KType.Bool => current is bool,
                        KType.Number => current is double or int or long or decimal or System.Numerics.BigInteger,
                        KType.List => current is List<object>,
                        _ => true,
                    };
                    if (!fits)
                    {
                        string field = text.Value.Substring(step.Field.Span.Start, step.Field.Span.Length);
                        throw Fail(step.Field, ctx, HandlerShorthands.FieldTypeMessage(step.Action, field, Values.Describe(current)), ErrorTypes.Type);
                    }
                }
                if (step.Action.Name == HandlerShorthands.Decrement && MinOf(step.Field, scope) is double floor)
                {
                    // decrement: never takes a field below its min:.
                    double by = step.Companion == null ? 1 : Values.ToNumber(Evaluate(step.Companion.Value, scope, ctx), "by:");
                    double next = Values.ToNumber(Evaluate(step.Field, scope, ctx), "decrement:") - by;
                    Assign(step.Field, Math.Max(next, floor), scope, ctx);
                    continue;
                }
                (string statement, int[] map) = HandlerShorthands.Statement(step, text.Value).Value;
                ExecuteStatements(new DecodedText(statement, map.Select(text.ToSource).ToArray()), scope, module, declare: false);
            }
        }

        /// <summary>Replaces <c>{ expr }</c> (and, in element text, bare <c>$name</c>) in text. <paramref name="escape"/> is applied to inserted values, except <c>{! raw }</c>.</summary>
        public string Interpolate(DecodedText text, Scope scope, Module module, bool bareReferences, Func<string, string> escape = null) =>
            Interpolate(text, scope, module, bareReferences, escape, Values.ToStr);

        /// <summary>As <see cref="Interpolate(DecodedText, Scope, Module, bool, Func{string, string})"/>, turning each value into text with <paramref name="format"/>.</summary>
        public string Interpolate(DecodedText text, Scope scope, Module module, bool bareReferences, Func<string, string> escape, Func<object, string> format, TextLiterals literals = TextLiterals.None)
        {
            if (text == null) return string.Empty;
            Template template = GetTemplate(module, text, bareReferences, literals: literals);
            if (!template.Expressions.Any()) return string.Concat(template.Segments.Select(s => s.Text));
            var ctx = new EvalContext(module, text);
            var sb = new StringBuilder(text.Value.Length + 16);
            foreach (TemplateSegment segment in template.Segments)
            {
                switch (segment.Kind)
                {
                    case TemplateSegmentKind.Text:
                        sb.Append(segment.Text);
                        break;
                    case TemplateSegmentKind.RawInterpolation:
                        sb.Append(format(Evaluate(segment.Node, scope, ctx)));
                        break;
                    default:
                        string value = format(Evaluate(segment.Node, scope, ctx));
                        sb.Append(escape != null ? escape(value) : value);
                        break;
                }
            }
            return sb.ToString();
        }

        /// <summary>True if the text is one value and nothing else: <c>{ $person }</c> or a bare <c>$person</c> in element text.</summary>
        public bool IsSingleValue(DecodedText text, Module module, bool bareReferences)
        {
            if (text == null) return false;
            Template template = GetTemplate(module, text, bareReferences);
            return template.Expressions.Count() == 1 && template.Segments.All(s => s.Kind != TemplateSegmentKind.Text || string.IsNullOrWhiteSpace(s.Text));
        }

        /// <summary>
        /// If the text is exactly one <c>{ expr }</c>, evaluates it to a value (a list stays a list); otherwise
        /// interpolates it to text. Used for attributes that pass values, such as component props.
        /// </summary>
        public object InterpolateValue(DecodedText text, Scope scope, Module module)
        {
            if (text == null) return null;
            Template template = GetTemplate(module, text, bareReferences: false);
            if (template.IsSingleInterpolation)
            {
                return Evaluate(template.Expressions.First().Node, scope, new EvalContext(module, text));
            }
            return Interpolate(text, scope, module, bareReferences: false);
        }

        #endregion

        #region Evaluation

        internal KScriptException Fail(ExprNode node, EvalContext ctx, Wording message, string type = "Error")
        {
            return new KScriptException(message, type) { Offset = node == null ? null : ctx.ToSource(PointAt(node, null, ctx.Origin?.Value)), OffsetModule = ctx.Module };
        }

        /// <summary>
        /// Where in <paramref name="node"/> an error about it points, as the editor points: at the argument it names
        /// (<c>@greet(whom: 'x')</c>), at the method or field (<c>'abc'->uper()</c>, <c>$user.name</c>), at a
        /// variable's name without its <c>$</c>, and otherwise at the start of the expression.
        /// </summary>
        internal static int PointAt(ExprNode node, KScriptException error, string text)
        {
            IReadOnlyList<ArgumentNode> arguments = node switch
            {
                CommandCallNode command => command.Arguments,
                MethodCallNode method => method.Arguments,
                CallNode call => call.Arguments,
                _ => null,
            };
            if (arguments != null && error?.Argument is ArgumentPlace place && Written(arguments, place) is ArgumentNode argument)
            {
                if (place.AtName || argument.Value == null) return argument.Span.Start;
                // @pack(.huge): the member's name, after its dot.
                int start = argument.Value.Span.Start;
                return text != null && start + 1 < text.Length && text[start] == '.' && Lexer.IsIdentChar(text[start + 1]) ? start + 1 : start;
            }
            return node switch
            {
                MethodCallNode method when method.NameSpan.Length > 0 => method.NameSpan.Start,
                MemberNode member when member.NameSpan.Length > 0 => member.NameSpan.Start,
                VariableNode variable when variable.Name is { Length: > 0 } => variable.NameSpan.Start,
                _ => node.Span.Start,
            };
        }

        /// <summary>The argument <paramref name="place"/> names: the one given by that name, else the one written in that place.</summary>
        private static ArgumentNode Written(IReadOnlyList<ArgumentNode> arguments, ArgumentPlace place)
        {
            if (place.Name != null && arguments.FirstOrDefault(a => a.Name == place.Name) is ArgumentNode named) return named;
            List<ArgumentNode> inPlace = arguments.Where(a => a.Name == null).ToList();
            return place.Position >= 0 && place.Position < inPlace.Count ? inPlace[place.Position] : null;
        }

        /// <summary><c>1 / 0</c>: the error points at the 0, as the check does.</summary>
        private KScriptException DivisionByZero(ExprNode node, EvalContext ctx, string where)
        {
            ExprNode divisor = node is BinaryNode binary ? binary.Right : node;
            return Fail(divisor ?? node, ctx, $"Division by zero{where}.", ErrorTypes.Math);
        }

        internal static string SourceOf(ExprNode node, EvalContext ctx)
        {
            string text = ctx.Origin?.Value;
            if (text == null || node.Span.End > text.Length) return null;
            return text.Substring(node.Span.Start, node.Span.Length).Trim();
        }

        /// <summary>Evaluates an expression node.</summary>
        public object Evaluate(ExprNode node, Scope scope, EvalContext ctx)
        {
            Step();
            try
            {
                return EvaluateCore(node, scope, ctx);
            }
            catch (KScriptException ex) when (ex.Offset == null && !ex.HasLocation)
            {
                ex.Offset = ctx.ToSource(PointAt(node, ex, ctx.Origin?.Value));
                ex.OffsetModule = ctx.Module;
                throw;
            }
            catch (Exception ex) when (ex is not ControlSignal && ex is not KScriptException && Wrap(ex) is KScriptException wrapped)
            {
                wrapped.Offset = ctx.ToSource(PointAt(node, null, ctx.Origin?.Value));
                wrapped.OffsetModule = ctx.Module;
                throw wrapped;
            }
        }

        private object EvaluateCore(ExprNode node, Scope scope, EvalContext ctx)
        {
            if (MoneyLiterals.TryRead(node, out string moneyName, out string money) && CanBeLiteral(moneyName, scope, ctx.Module))
                return MoneyLiterals.Read(money);
            // my-post, api.corp.com, 1.4.2: words read as the type whose pattern fits them.
            if (node is BinaryNode or MemberNode && MayBeCompound(node) && CompoundLiteral(node, scope, ctx) is Func<object> compound) return compound();
            switch (node)
            {
                case LiteralNode { FenceTag: not null } fence when StringBlock.ValueType(fence.FenceTag) == KType.Csv:
                    return CsvBlock(fence.Value);

                case LiteralNode { FenceTag: not null } fence:
                    return new FencedFile(fence.FenceTag, fence.Value);

                case LiteralNode lit:
                    return lit.Kind switch
                    {
                        LiteralKind.Number => lit.Memo ??= WholeNumbers.TryParseBig(lit.Value, out object big) ? big : double.Parse(lit.Value, NumberStyles.Float, CultureInfo.InvariantCulture),
                        LiteralKind.String => lit.Template == null ? lit.Value : FillIn(lit.Template, scope, ctx),
                        LiteralKind.Bool => lit.Value == "true",
                        LiteralKind.Regex or LiteralKind.Email or LiteralKind.Uuid or LiteralKind.Url or LiteralKind.SlashPath or LiteralKind.FilePath or LiteralKind.Duration => TypedLiteral(lit, scope, ctx),
                        _ => null,
                    };

                case VariableNode v:
                    if (scope.TryGet(v.Name, out object value))
                    {
                        // $Repo for the declared type Repo: a type is named bare. (t = Repo; $t is a variable, read with $.)
                        if (value is IDeclaredType declared && declared.Name == v.Name && v.Span.Length > 1 && ctx.Module?.IsCode == true)
                            throw Fail(node, ctx, KScript.Syntax.Markup.OldSpellings.TypeIsBare(v.Name), ErrorTypes.Syntax);
                        return value;
                    }
                    // A package's variable ($config, $session) in a page or other document that isn't run as a script.
                    if (ctx.Module != null && ctx.Module.Variables.TryGetValue(v.Name, out VariableDefinition packageVariable)) return packageVariable.Value(this, ctx.Module);
                    throw Fail(node, ctx, UndefinedMessage(v.Name, scope), ErrorTypes.Name);

                case IdentifierNode id:
                    if (ctx.Module != null && ctx.Module.Aliases.TryGetValue(id.Name, out ImportNamespace ns)) return ns;
                    // A declared type (type, model, enum, error, job) is named bare: as: Repo, User->find(1), Size.small.
                    if (scope.TryGet(id.Name, out object declaredType) && declaredType is IDeclaredType)
                    {
                        Dependencies.DependencyTrace.Reached(declaredType);
                        return declaredType;
                    }
                    // So is an error type: catch NotFound, $err->is(NotFound).
                    if (ErrorTypes.FindExact(id.Name, scope) is ErrorType errorType)
                    {
                        Dependencies.DependencyTrace.Reached(errorType);
                        return errorType;
                    }
                    if (InferredLiteral(id.Name, scope, ctx.Module) is PatternLiteral literal) return literal.Convert(this);
                    // A mask's symbols: { '.': any } for a cell that isn't part of the shape.
                    if (id.Name == KScript.Syntax.Markup.MaskContract.Any) return AnySymbol.Instance;
                    // { x: same }: cells that all hold one value.
                    if (id.Name == KScript.Syntax.Markup.MaskContract.Same) return SameSymbol.Plain;
                    throw Fail(node, ctx, $"Unknown name '{id.Name}'. Variables start with $ (${id.Name}) and commands with @ (@{id.Name}(...)).", ErrorTypes.Name);

                case ListNode list:
                    return list.Items.Select(i => Evaluate(i, scope, ctx)).ToList();

                case MapNode map:
                {
                    var dict = new Dictionary<string, object>();
                    foreach (MapEntryNode entry in map.Entries) dict[entry.Key] = Evaluate(entry.Value, scope, ctx);
                    return dict;
                }

                case MemberNode member:
                {
                    object target = Evaluate(member.Target, scope, ctx);
                    if (target == null)
                    {
                        if (member.NullSafe) return null;
                        throw Fail(member, ctx, NullFieldMessage(member.Name, SourceOf(member.Target, ctx)), ErrorTypes.Null);
                    }
                    GuardPrivate(target, member.Name, method: false, scope, member, ctx);
                    if (target is RefinedValue placed && Neighbours.IsName(member.Name)) GuardNeighbour(placed, member, scope, ctx);
                    // Size.huge: an enum has only its words, as the check says.
                    if (target is EnumType words && !words.ContainsKey(member.Name) && member.Name.Length > 0)
                        throw Fail(member, ctx, EnumType.NoMember(words.Name, member.Name, words.Keys.ToList()), ErrorTypes.Name);
                    return GetMember(target, member.Name, member, ctx);
                }

                case IndexNode index:
                {
                    object target = Evaluate(index.Target, scope, ctx);
                    object key = Evaluate(index.Index, scope, ctx);
                    if (key is string field) GuardPrivate(target, field, method: false, scope, index, ctx);
                    return GetIndex(target, key, index, ctx);
                }

                case MethodCallNode method:
                {
                    object target = Evaluate(method.Target, scope, ctx);
                    (List<object> args, Dictionary<string, object> named) = EvaluateArguments(method.Arguments, scope, ctx, method.Name);
                    return InvokeMethod(target, method.Name, args, named, scope, ctx, method);
                }

                case CommandCallNode command:
                {
                    if (command.ArgumentList == null)
                    {
                        // @greet without parentheses is the function itself: $people->map(@greet).
                        object found = ResolveCallable(command.Name, scope, ctx, command);
                        return found is CommandDefinition cmd ? new NativeFunction(cmd.Name, call => InvokeCommand(cmd, call)) : found;
                    }
                    (List<object> args, Dictionary<string, object> named) = EvaluateArguments(command.Arguments, scope, ctx, command.Name);
                    object target = ResolveCallable(command.Name, scope, ctx, command);
                    // A function given only values in their places skips the context the call would make (see CallPlain).
                    if (named is not { Count: > 0 } && target is UserFunction fn && Options.Debugger == null && fn.TakesPlain(args))
                        return CallPlain(fn, args.ToArray());
                    return CallResolved(target, command.Name, args, named, scope, ctx, command, new CallSite(command, command.Arguments, ctx));
                }

                case CallNode call:
                    return EvaluateCall(call, NotPiped, scope, ctx);

                case PipeNode pipe:
                    return EvaluatePipe(pipe, scope, ctx);

                case CastNode cast:
                {
                    CastSite site = castSites.GetValue(cast, static node => new CastSite(node));
                    TypeRef type = site.Target ?? TypeRef.Parse(cast.TypeName)
                        ?? throw Fail(cast, ctx, $"'{cast.TypeName}' isn't a valid cast type.", ErrorTypes.Type);
                    object input = cast.Value is IdentifierNode word && CanBeLiteral(word.Name, scope, ctx.Module)
                        && Shapes.RawTextKind(type, scope, ctx.Module) != null
                        ? word.Name : Evaluate(cast.Value, scope, ctx);
                    // Validate the target even when a null or an empty list has no values to convert.
                    if (!Values.IsDeclarable(type.Name))
                    {
                        object target = Shapes.Resolve(type, scope, ctx.Module);
                        if (type.IsSimple && type.Args == null && target is RefinedType refined && refined.StaticStringRoot != null
                            && input is string text && text.Length <= MaxCachedTextLength)
                        {
                            return ConvertRepeatedText(site, refined, text);
                        }
                    }
                    if (type.Args != null) type.Refined(scope, ctx.Module);
                    return Shapes.Convert(this, input, type, "The value", scope, ctx.Module);
                }

                case UnaryNode unary:
                {
                    object operand = Values.Unwrap(Evaluate(unary.Operand, scope, ctx));
                    switch (unary.Operator)
                    {
                        case "not": return !Values.Truthy(operand);
                        case "-" when NativeTypeRegistry.TryNegate(operand, out object negated): return negated;
                        case "-" when operand is System.Numerics.BigInteger big: return WholeNumbers.Settle(-big);
                        case "-": return -Values.ToNumber(operand, $"'-'{Where(unary, ctx)}");
                        default: return Values.ToNumber(operand, $"'+'{Where(unary, ctx)}");
                    }
                }

                case BinaryNode binary:
                    return EvaluateBinary(binary, scope, ctx);

                case ChainNode chain:
                {
                    // 0 <= $score < 100: each value once, stopping at the first comparison that is false.
                    object left = Evaluate(chain.Operands[0], scope, ctx);
                    for (int i = 0; i < chain.Links.Count; i++)
                    {
                        object right = Evaluate(chain.Operands[i + 1], scope, ctx);
                        if (!Values.Truthy(Binary(chain.Links[i].Operator, left, right, chain.Links[i], ctx))) return false;
                        left = right;
                    }
                    return true;
                }

                case ConditionalNode conditional:
                    return Values.Truthy(Evaluate(conditional.Condition, scope, ctx))
                        ? Evaluate(conditional.WhenTrue, scope, ctx)
                        : Evaluate(conditional.WhenFalse, scope, ctx);

                case CatchExpressionNode attempt:
                    try
                    {
                        return Evaluate(attempt.Protected, scope, ctx);
                    }
                    catch (KScriptException error) when (attempt.ErrorType == null || ErrorTypes.Matches(error, attempt.ErrorType))
                    {
                        Scope handler = scope.Child();
                        handler.Declare(attempt.Binding, error.ToValue());
                        object fallback;
                        using (ErrorTypes.Handle(error)) fallback = Evaluate(attempt.Fallback, handler, ctx);
                        if (Values.Unwrap(fallback) == null) throw;
                        return fallback;
                    }

                case LambdaNode { DotName: not null } dot:
                    // .name outside a call's arguments: the record's member in a type's method, else the word.
                    return DotMembers.Resolve(this, dot, scope, ctx);

                case LambdaNode lambda:
                    return new Lambda(lambda, scope, ctx, SourceOf(lambda, ctx));

                case RangeNode range:
                    return EvaluateRange(range, scope, ctx);

                case TryEachNode tryEach:
                    return EvaluateTryEach(tryEach, scope, ctx);

                case MatchNode match:
                {
                    object subject = Evaluate(match.Subject, scope, ctx);
                    // As in a match statement, $it is the value being matched.
                    Scope arms = scope.Child();
                    arms.Declare("it", subject);
                    foreach (MatchArmNode arm in match.Arms)
                    {
                        if ((arm.Patterns.Count == 0 || arm.Patterns.Any(p => Matches(subject, p, arms, ctx)))
                            && (arm.Guard == null || Values.Truthy(Evaluate(arm.Guard, arms, ctx))))
                        {
                            return Evaluate(arm.Result, arms, ctx);
                        }
                    }
                    return null;
                }

                case FunctionBlockNode block:
                    // _ => { statements }: a match arm's block, whose return gives the arm's value.
                    return Lambda.RunStatements(this, ctx.ToSource(block.Span.Start) is int at ? ctx.Module?.Document?.FunctionBlockAt(at) : null, scope, ctx.Module);

                case ThrowNode thrown:
                    throw Thrown(thrown, scope, ctx);

                case AssignmentNode assignment:
                    throw Fail(assignment, ctx, $"Assignment isn't allowed here. Use == (or ===) to compare; assign with <let>, <set> or <do>.", ErrorTypes.Syntax);

                case ErrorNode:
                    throw Fail(node, ctx, "This expression has a syntax error.", ErrorTypes.Syntax);
            }
            throw Fail(node, ctx, $"Can't evaluate {node.GetType().Name}.");
        }

        /// <summary>
        /// What <c>throw</c> written as a value throws (<c>_ =&gt; throw Validation "Unknown"</c>): the same error the
        /// throw statement makes, pointing at the throw.
        /// </summary>
        private KScriptException Thrown(ThrowNode node, Scope scope, EvalContext ctx)
        {
            KScriptException Locate(KScriptException ex)
            {
                ex.Offset ??= ctx.ToSource(node.Span.Start);
                ex.OffsetModule ??= ctx.Module;
                return ex;
            }
            if (node.Value != null)
            {
                return CorePackage.ThrownValue(this, Evaluate(node.Value, scope, ctx), (message, type) => Fail(node.Value, ctx, message, type), Locate);
            }
            string message = node.Message == null ? null : Values.ToStr(Evaluate(node.Message, scope, ctx));
            return CorePackage.NewError(this, scope, node.ErrorType, message, null, (words, type, _) => Fail(node, ctx, words, type), Locate);
        }

        /// <summary>Reading a field of null (<c>$user.name</c> when <c>$user</c> is null): the run and the check say this.</summary>
        internal static string NullFieldMessage(string field, string target) =>
            string.IsNullOrEmpty(target)
                ? $"Can't read .{field} of null."
                : $"Can't read .{field} of null in '{target}'. Use ?. if it may be missing: {target}?.{field}";

        internal static string Where(ExprNode node, EvalContext ctx)
        {
            string source = SourceOf(node, ctx);
            return string.IsNullOrEmpty(source) ? string.Empty : $" in '{source}'";
        }

        private static Wording UndefinedMessage(string name, Scope scope)
        {
            string close = Spelling.Closest(name, scope.Names());
            return Wording.Of($"${name} is not defined.") + (close != null ? $" Did you mean ${close}?" : Wording.Of($" Declare it with <let name=\"{name}\" value=\"...\" />."));
        }

        private bool Matches(object subject, ExprNode pattern, Scope scope, EvalContext ctx)
        {
            object p = Evaluate(pattern, scope, ctx);
            if ((pattern is ListNode || pattern is RangeNode) && p is List<object> options) return options.Any(o => Values.LooseEquals(o, subject));
            return Values.LooseEquals(p, subject);
        }

        /// <summary>"Hello $name, { $n * 2 }": each part worked out and joined.</summary>
        private string FillIn(Template template, Scope scope, EvalContext ctx)
        {
            var sb = new StringBuilder();
            foreach (TemplateSegment segment in template.Segments)
            {
                sb.Append(segment.Kind == TemplateSegmentKind.Text ? segment.Text : Values.ToStr(Evaluate(segment.Node, scope, ctx)));
            }
            return sb.ToString();
        }

        /// <summary>The text of a call that reads it itself (@sql binds each { } as a parameter), as written; null for anything else.</summary>
        internal static string TextAsWritten(ExprNode node, string callName) =>
            callName != null && TemplateParser.KeepsText(callName) && node is LiteralNode { Kind: LiteralKind.String } text ? text.Value : null;

        private static bool CanBeLiteral(string word, Scope scope, Module module) =>
            scope != null && word != "_" && !Lexer.Keywords.Contains(word) && !scope.Has(word)
            && module?.Commands.ContainsKey(word) != true && module?.Variables.ContainsKey(word) != true
            && module?.Aliases.ContainsKey(word) != true && ErrorTypes.FindExact(word, null) == null;

        /// <summary>
        /// A word joined by - + / or . (<see cref="PatternLiterals.WordOf"/>): its value as the type whose pattern fits it,
        /// or, when none fits, the unknown name error at its first name, so no part of it (api in api.corp.com) is read
        /// as a type on its own. Null when the node isn't such a word.
        /// </summary>
        private static readonly object Compound = new object(), NotCompound = new object();

        // Whether the node is shaped like a compound word (my-post, 1.4.2) at all: that much follows from the node
        // alone, so it is worked out once, and the scope is only asked about the few that are.
        internal static bool MayBeCompound(ExprNode node)
        {
            if (node.Memo == Compound) return true;
            if (node.Memo == NotCompound) return false;
            bool shaped = node is BinaryNode { Operator: "-" or "+" or "/" or "." } or MemberNode { NullSafe: false }
                && IsRawWord(node, "word", null, null)
                && (node is BinaryNode { Operator: "." } || node.DescendantsAndSelf().OfType<IdentifierNode>().Any());
            node.Memo = shaped ? Compound : NotCompound;
            return shaped;
        }

        private Func<object> CompoundLiteral(ExprNode node, Scope scope, EvalContext ctx)
        {
            if (!scope.PatternTypes().Any) return null;
            string word = PatternLiterals.WordOf(node, ctx.Origin?.Value, name => CanBeLiteral(name, scope, ctx.Module));
            if (word == null) return null;
            if (InferredLiteral(word, scope, ctx.Module) is PatternLiteral literal) return () => literal.Convert(this);
            IdentifierNode first = node.DescendantsAndSelf().OfType<IdentifierNode>().FirstOrDefault();
            return first == null ? null : () => throw Fail(first, ctx, $"Unknown name '{first.Name}'. Variables start with $ (${first.Name}) and commands with @ (@{first.Name}(...)).", ErrorTypes.Name);
        }

        internal static PatternLiteral InferredLiteral(string word, Scope scope, Module module) =>
            CanBeLiteral(word, scope, module) ? scope.PatternTypes().Resolve(word) : null;

        internal (List<object>, Dictionary<string, object>) EvaluateArguments(IReadOnlyList<ArgumentNode> arguments, Scope scope, EvalContext ctx, string callName = null)
        {
            var args = new List<object>(arguments.Count);
            Dictionary<string, object> named = null;
            foreach (ArgumentNode a in arguments)
            {
                // A bare word (downloads, recursive, not recursive) means something only to the parameter it lands on.
                object value = a.Value is LambdaNode { DotName: not null } dot
                    // .name as an argument: the parameter it lands on says whether it is a function, a member or the record's.
                    ? new DotMember(new Lambda(dot, scope, ctx, SourceOf(dot, ctx)), this, scope, ctx)
                    : TextAsWritten(a.Value, callName) ?? BareWordOf(a.Value, scope, ctx, afterNamed: named != null && a.Name == null) ?? BareListOf(a.Value, scope, ctx) ?? Evaluate(a.Value, scope, ctx);
                if (a.Name != null)
                {
                    named ??= new Dictionary<string, object>(StringComparer.Ordinal);
                    if (!named.TryAdd(a.Name, value)) throw Fail(a, ctx, $"'{a.Name}' is given twice.", ErrorTypes.Argument);
                }
                else if (named != null && !(value is BareWord)) args.Add(new LatePositional(value));
                else args.Add(value);
            }
            return (args, named);
        }

        /// <summary>An array with bare words in it, <c>[large, small]</c>, for the binder to resolve against the parameter; null otherwise.</summary>
        private BareList BareListOf(ExprNode node, Scope scope, EvalContext ctx)
        {
            if (!(node is ListNode list) || !list.Items.Any(i => i is IdentifierNode)) return null;
            var words = list.Items.Select(i => i is IdentifierNode ? BareWordOf(i, scope, ctx, afterNamed: false) : null).ToList();
            if (words.All(w => w == null)) return null;
            return new BareList(list.Items.Select((item, n) => words[n] ?? Evaluate(item, scope, ctx)).ToList());
        }

        private BareWord BareWordOf(ExprNode node, Scope scope, EvalContext ctx, bool afterNamed)
        {
            if (MoneyLiterals.TryRead(node, out string name, out _) && CanBeLiteral(name, scope, ctx.Module))
                return node is IdentifierNode ? new BareWord(name, false, afterNamed) { IsIdentifier = true, IsMoney = true } : null;
            if (node is MemberNode moneyField && MoneyLiterals.AmountReceiverName(moneyField) is string amount
                && CanBeLiteral(amount, scope, ctx.Module)) return null;
            // @kyle names a function when there is one; otherwise it can only be a handle, for a parameter that takes one.
            if (node is CommandCallNode { ArgumentList: null } reference && !CanResolve(reference, scope, ctx))
                return new BareWord("@" + reference.Name, false, afterNamed);
            // small-box and v1.2 read as words for a parameter whose type is read from text.
            if (node is BinaryNode && ctx.Origin != null && IsRawWord(node, "word", scope, ctx.Module)
                && node.DescendantsAndSelf().OfType<IdentifierNode>().All(i => !scope.TryGet(i.Name, out _))
                && node.Span.Start >= 0 && node.Span.Start + node.Span.Length <= ctx.Origin.Value.Length)
            {
                return new BareWord(ctx.Origin.Value.Substring(node.Span.Start, node.Span.Length).Trim(), false, afterNamed)
                    { IsCompound = PatternLiterals.WordOf(node, ctx.Origin.Value, name => CanBeLiteral(name, scope, ctx.Module)) != null };
            }
            // Size.large is an enum member. Unresolved paths such as posts.tags remain names for ->with().
            if (node is MemberNode member && member.DottedName is string path)
                return IsEnumMember(member, scope, ctx.Module) ? null : new BareWord(path, false, afterNamed);
            bool negated = false;
            if (node is UnaryNode { Operator: "not", Operand: IdentifierNode inner })
            {
                node = inner;
                negated = true;
            }
            if (node is IdentifierNode id && id.Name != "_" && !(ctx.Module != null && ctx.Module.Aliases.ContainsKey(id.Name))
                && !(!negated && scope.TryGet(id.Name, out object value) && value is IDeclaredType)
                && !(!negated && ErrorTypes.FindExact(id.Name, null) != null))
            {
                return new BareWord(id.Name, negated, afterNamed) { IsIdentifier = !negated };
            }
            return null;
        }

        private static bool IsEnumMember(MemberNode member, Scope scope, Module module)
        {
            object target = member.Target switch
            {
                IdentifierNode type when module?.TryGetAlias(type.Name, out _) != true && scope.TryGet(type.Name, out var local) => local,
                MemberNode { Target: IdentifierNode alias } type when module?.TryGetAlias(alias.Name, out var ns) == true
                    && ns.TryGet(type.Name, out var export) => export,
                _ => null,
            };
            return target is EnumType declared && declared.ContainsKey(member.Name);
        }

        private bool CanResolve(CommandCallNode reference, Scope scope, EvalContext ctx)
        {
            try
            {
                ResolveCallable(reference.Name, scope, ctx, reference);
                return true;
            }
            catch (KScriptException)
            {
                return false;
            }
        }

        /// <summary>
        /// What <c>for i in a..b</c> walks, with the range's ends worked out: the numbers as a <see cref="NumberRange"/>,
        /// made as the loop goes, or a native type's values (dates by a day) as a list.
        /// </summary>
        internal object LoopRange(RangeNode range, object from, object to, object by, EvalContext ctx)
        {
            try
            {
                if (NativeTypeRegistry.TryRange(from, to, by, range.Inclusive, out List<object> values)) return values;
            }
            catch (KScriptException ex) when (ex.Line == 0)
            {
                throw Fail(range, ctx, ex.Words, ex.Type);
            }
            double start = Values.ToNumber(from, "The start of a range");
            double end = Values.ToNumber(to, "The end of a range");
            double step = by != null ? Values.ToNumber(by, "The step of a range") : (end >= start ? 1 : -1);
            if (step == 0) throw Fail(range, ctx, "A range can't have a step of 0.", ErrorTypes.Argument);
            double count = NumberRange.CountOf(start, end, step, range.Inclusive);
            if (double.IsNaN(count) || count > NumberRange.Limit) throw Fail(range, ctx, "The range is too large for a loop (more than 2 billion numbers).", ErrorTypes.Limit);
            return new NumberRange(start, step, (int)Math.Max(0, count));
        }

        private object EvaluateRange(RangeNode range, Scope scope, EvalContext ctx)
        {
            object from = Evaluate(range.Start, scope, ctx), to = Evaluate(range.End, scope, ctx);
            object by = range.Step != null ? Evaluate(range.Step, scope, ctx) : null;
            // A range of a native type's values, or of dates by a duration, is declared by the type.
            try
            {
                if (NativeTypeRegistry.TryRange(from, to, by, range.Inclusive, out List<object> values)) return values;
            }
            catch (KScriptException ex) when (ex.Line == 0)
            {
                throw Fail(range, ctx, ex.Words, ex.Type);
            }
            double start = Values.ToNumber(from, "The start of a range");
            double end = Values.ToNumber(to, "The end of a range");
            double step = by != null ? Values.ToNumber(by, "The step of a range") : (end >= start ? 1 : -1);
            if (step == 0) throw Fail(range, ctx, "A range can't have a step of 0.", ErrorTypes.Argument);
            var list = new List<object>();
            // Each number is worked out from the start, so a step such as 0.1 doesn't drift past the end.
            double count = NumberRange.CountOf(start, end, step, range.Inclusive);
            if (double.IsNaN(count) || count > 10_000_000) throw Fail(range, ctx, "The range is too large (more than 10 million numbers).", ErrorTypes.Limit);
            for (int i = 0; i < count; i++) list.Add(start + i * step);
            return list;
        }

        /// <summary>What the run and the checker say about <c>1.2.3</c> where no type reads it as text.</summary>
        internal static string DottedNumberMessage(string written) =>
            $"{written} isn't a number. Without quotes it works only where the type reads text, such as an ip or a semver; anywhere else, put it in quotes: '{written}'.";

        private object EvaluateBinary(BinaryNode bin, Scope scope, EvalContext ctx)
        {
            switch (bin.Operator)
            {
                case "and":
                    return Values.Truthy(Evaluate(bin.Left, scope, ctx)) && Values.Truthy(Evaluate(bin.Right, scope, ctx));
                case "or":
                    return Values.Truthy(Evaluate(bin.Left, scope, ctx)) || Values.Truthy(Evaluate(bin.Right, scope, ctx));
                case "??":
                {
                    object left = bin.Left is VariableNode or MemberNode ? EvaluateOrNull(bin.Left, scope, ctx) : Evaluate(bin.Left, scope, ctx);
                    return left ?? Evaluate(bin.Right, scope, ctx);
                }
                case ".":
                {
                    string written = ctx.Origin != null && bin.Span.Start >= 0 && bin.Span.End <= ctx.Origin.Value.Length
                        ? ctx.Origin.Value.Substring(bin.Span.Start, bin.Span.Length) : "It";
                    throw Fail(bin, ctx, DottedNumberMessage(written), ErrorTypes.Syntax);
                }
            }

            if (bin.Operator is "==" or "!=" or "===" or "!==")
            {
                // $user.handle == @kyle: next to a handle, an @name that isn't a function is a handle.
                if (bin.Right is CommandCallNode { ArgumentList: null } r && !CanResolve(r, scope, ctx))
                    return HandleCompare(bin, Evaluate(bin.Left, scope, ctx), r, ctx);
                if (bin.Left is CommandCallNode { ArgumentList: null } l && !CanResolve(l, scope, ctx))
                    return HandleCompare(bin, Evaluate(bin.Right, scope, ctx), l, ctx);
            }
            object a = Evaluate(bin.Left, scope, ctx);
            object b = Evaluate(bin.Right, scope, ctx);
            return Binary(bin.Operator, a, b, bin, ctx);
        }

        /// <summary>
        /// The left of ??: a variable that was never declared, or a field read through null, gives null
        /// ($maybe ?? 'default', $user.address.city ?? '-'). A call in the chain runs as usual, so an error
        /// inside the function it calls is still reported.
        /// </summary>
        /// <summary>
        /// Refuses a private field or method of a record to code outside the type that declares it. Inside one of
        /// the type's own methods <c>$this</c> is a record of that type, and that is how the caller is known.
        /// </summary>
        internal void GuardPrivate(object target, string name, bool method, Scope scope, ExprNode node, EvalContext ctx)
        {
            if (target is not Record record || record.Type.PrivateOwner(name, method) is not RecordType owner) return;
            if (scope.TryGet("this", out object self) && self is Record inside && inside.Type.IsA(owner)) return;
            throw Fail(node, ctx, TypeBody.PrivateMessage(name, owner.Name), ErrorTypes.Context);
        }

        private object EvaluateOrNull(ExprNode node, Scope scope, EvalContext ctx)
        {
            ExprNode root = node;
            while (root is MemberNode or IndexNode) root = root is MemberNode m ? m.Target : ((IndexNode)root).Target;
            if (root is CommandCallNode or CallNode or MethodCallNode)
            {
                switch (node)
                {
                    case MemberNode member:
                    {
                        object target = EvaluateOrNull(member.Target, scope, ctx);
                        if (target == null) return null;
                        GuardPrivate(target, member.Name, method: false, scope, member, ctx);
                        try
                        {
                            return GetMember(target, member.Name, member, ctx);
                        }
                        catch (KScriptException ex) when (ex.Type == "Name")
                        {
                            return null;
                        }
                    }
                    case IndexNode index:
                    {
                        object target = EvaluateOrNull(index.Target, scope, ctx);
                        return target == null ? null : GetIndex(target, Evaluate(index.Index, scope, ctx), index, ctx);
                    }
                    default:
                        return Evaluate(node, scope, ctx);
                }
            }
            try
            {
                return Evaluate(node, scope, ctx);
            }
            catch (KScriptException ex) when ((ex.Type == "Name" || ex.Type == "Null") && node is VariableNode or MemberNode)
            {
                return null;
            }
        }

        /// <summary>The longest text 'ab' * n makes.</summary>
        private const int MaxRepeatedLength = 100_000_000;

        /// <summary>The most items a list made with + may hold, so a few doublings can't fill the memory.</summary>
        private const int MaxJoinedItems = 50_000_000;

        private object HandleCompare(BinaryNode bin, object other, CommandCallNode word, EvalContext ctx)
        {
            if (Values.Unwrap(other) is not HandleName) throw Fail(word, ctx, $"Unknown command @{word.Name}(). An @name without a function is a handle only next to a handle, such as $user.handle == @{word.Name}.", ErrorTypes.Name);
            object handle = SemanticTypes.TryConvert(SemanticTypes.Handle, "@" + word.Name, out object h, out string reason) ? h : throw Fail(word, ctx, reason, ErrorTypes.Type);
            return Binary(bin.Operator, other, handle, bin, ctx);
        }

        internal object Binary(string op, object a, object b, ExprNode node, EvalContext ctx)
        {
            a = Values.Unwrap(a);
            b = Values.Unwrap(b);
            if (a is double x0 && b is double y0 && PlainNumbers(op, x0, y0) is object plain) return plain;
            // An operator a native type declares (duration + duration, date - duration, ip in cidr) runs as it says.
            if (NativeOperators.BinaryOperators.Contains(op))
            {
                try
                {
                    if (NativeTypeRegistry.TryBinary(op, a, b, Host, ctx.Module?.Directory, out object native)) return native;
                }
                catch (KScriptException ex) when (ex.Line == 0)
                {
                    throw Fail(node, ctx, ex.Words, ex.Type);
                }
                if (NativeTypeRegistry.BinaryProblem(op, a, b) is string problem) throw Fail(node, ctx, problem, ErrorTypes.Type);
            }
            switch (op)
            {
                case "==": return Values.LooseEquals(a, b);
                case "!=": return !Values.LooseEquals(a, b);
                case "===": return Values.StrictEquals(a, b);
                case "!==": return !Values.StrictEquals(a, b);
                case "<": return Values.CompareRelation(a, b, "<") < 0;
                case "<=": return Values.CompareRelation(a, b, "<=") <= 0;
                case ">": return Values.CompareRelation(a, b, ">") > 0;
                case ">=": return Values.CompareRelation(a, b, ">=") >= 0;
                case "in":
                    return b switch
                    {
                        List<object> list => list.Any(x => Values.LooseEquals(x, a)),
                        SetValue set => set.Contains(a),
                        Dictionary<string, object> map => map.ContainsKey(Values.ToStr(a)),
                        string s => s.Contains(Values.ToStr(a), StringComparison.Ordinal),
                        null => false,
                        _ => throw Fail(node, ctx, $"'in' needs a list, set, map or text on the right, but got {Values.Describe(b)}{Where(node, ctx)}.", ErrorTypes.Type),
                    };
                case "+":
                    if (WholeNumbers.TryExact("+", a, b, out object exactSum)) return exactSum;
                    if (a is double x && b is double y) return x + y;
                    if (a is List<object> la && b is List<object> lb)
                    {
                        if ((long)la.Count + lb.Count > MaxJoinedItems) throw Fail(node, ctx, $"Joining these lists would make one of more than {MaxJoinedItems} items{Where(node, ctx)}.", ErrorTypes.Limit);
                        return la.Concat(lb).ToList();
                    }
                    // $mine + $yours: every item of both sets, each once. The right side may be a list.
                    if (a is SetValue union) return SetValue.ItemsOf(b) is IEnumerable<object> added ? union.AddAll(added)
                        : throw Fail(node, ctx, SetValue.OperatorNeedsItems("+") + $" Got {Values.Describe(b)}{Where(node, ctx)}.", ErrorTypes.Type);
                    if (b is SetValue && a is List<object>) throw Fail(node, ctx, $"A list can't add a set with '+'. Make the left side a set first: ($list as set) + $set{Where(node, ctx)}.", ErrorTypes.Type);
                    if (a is Dictionary<string, object> ma && b is Dictionary<string, object> mb)
                    {
                        var merged = new Dictionary<string, object>(ma);
                        foreach (var kv in mb) merged[kv.Key] = kv.Value;
                        return merged;
                    }
                    if (a is string || b is string)
                    {
                        string left = Values.ToStr(a), right = Values.ToStr(b);
                        // As for '*' and ->repeat(): a few doublings must not fill the memory of a server.
                        if ((long)left.Length + right.Length > MaxRepeatedLength) throw Fail(node, ctx, $"Joining this text would make it longer than {MaxRepeatedLength} characters{Where(node, ctx)}.", ErrorTypes.Limit);
                        return left + right;
                    }
                    // A duration moved the date already (the duration type's operators); nothing else does.
                    if (a is DateTime && b is not string) throw Fail(node, ctx, DateMove(b), ErrorTypes.Type);
                    return WholeNumbers.Apply("+", a, b, $"'+'{Where(node, ctx)}");
                case "-":
                    // $finish - $start: the time between two dates, as a duration (dates without an offset use local time).
                    if (a is DateTime finish && b is DateTime start) return DurationType.Of(CorePackage.Elapsed(start, finish).TotalSeconds);
                    if (a is DateTime) throw Fail(node, ctx, DateMove(b), ErrorTypes.Type);
                    // $colours - ['?']: the items that aren't on the right. The right side may be a list.
                    if (a is SetValue difference) return SetValue.ItemsOf(b) is IEnumerable<object> removed ? difference.RemoveAll(removed)
                        : throw Fail(node, ctx, SetValue.OperatorNeedsItems("-") + $" Got {Values.Describe(b)}{Where(node, ctx)}.", ErrorTypes.Type);
                    return WholeNumbers.Apply("-", a, b, $"'-'{Where(node, ctx)}");
                case "*":
                    if (a is string rs && b is double times)
                    {
                        if (times * rs.Length > MaxRepeatedLength) throw Fail(node, ctx, $"Repeating the text {Values.FormatNumber(times)} times would make it too long.", ErrorTypes.Limit);
                        return double.IsNaN(times) || times < 1 ? string.Empty : string.Concat(Enumerable.Repeat(rs, (int)times));
                    }
                    return WholeNumbers.Apply("*", a, b, $"'*'{Where(node, ctx)}");
                case "/":
                {
                    double divisor = Values.ToNumber(b, $"'/'{Where(node, ctx)}");
                    if (divisor == 0) throw DivisionByZero(node, ctx, Where(node, ctx));
                    return WholeNumbers.Apply("/", a, b, $"'/'{Where(node, ctx)}");
                }
                case "%":
                {
                    double divisor = Values.ToNumber(b, $"'%'{Where(node, ctx)}");
                    if (divisor == 0) throw DivisionByZero(node, ctx, Where(node, ctx));
                    return WholeNumbers.Apply("%", a, b, $"'%'{Where(node, ctx)}");
                }
                case "%%":
                {
                    double divisor = Values.ToNumber(b, $"'%%'{Where(node, ctx)}");
                    if (divisor == 0) throw DivisionByZero(node, ctx, Where(node, ctx));
                    return WholeNumbers.Apply("%%", a, b, $"'%%'{Where(node, ctx)}");
                }
                case "~/":
                {
                    double divisor = Values.ToNumber(b, $"'~/'{Where(node, ctx)}");
                    if (divisor == 0) throw DivisionByZero(node, ctx, Where(node, ctx));
                    return WholeNumbers.Apply("~/", a, b, $"'~/'{Where(node, ctx)}");
                }
                case "**":
                    return WholeNumbers.Apply("**", a, b, $"'**'{Where(node, ctx)}");
            }
            throw Fail(node, ctx, $"Unknown operator '{op}'.", ErrorTypes.Syntax);
        }

        // Two plain numbers, the commonest case by far: the answer the general path below gives, without its lookups.
        // Null when that path has more to say (a sum past 2 ** 53 is worked out exactly; dividing by zero is an error).
        internal static object PlainNumbers(string op, double x, double y)
        {
            switch (op)
            {
                case "+": { double r = x + y; return Math.Abs(r) >= WholeNumbers.SafeLimit ? null : Boxes.Of(r); }
                case "-": { double r = x - y; return Math.Abs(r) >= WholeNumbers.SafeLimit ? null : Boxes.Of(r); }
                case "*": { double r = x * y; return Math.Abs(r) >= WholeNumbers.SafeLimit ? null : Boxes.Of(r); }
                case "<": return Boxes.Of(x.CompareTo(y) < 0);
                case "<=": return Boxes.Of(x.CompareTo(y) <= 0);
                case ">": return Boxes.Of(x.CompareTo(y) > 0);
                case ">=": return Boxes.Of(x.CompareTo(y) >= 0);
                case "==": return Boxes.Of(x == y);
                case "!=": return Boxes.Of(x != y);
                case "/": return y == 0 ? null : Boxes.Of(x / y);
                case "%": return y == 0 ? null : Boxes.Of(x % y);
                case "%%":
                {
                    if (y == 0) return null;
                    double r = x % y;
                    return Boxes.Of(r != 0 && (r < 0) != (y < 0) ? r + y : r);
                }
                case "~/": return y == 0 ? null : Boxes.Of(Math.Floor(x / y));
                default: return null;
            }
        }

        #endregion

        #region Members and indexes

        internal object GetMember(object target, string name, Module module) =>
            target == null ? throw new KScriptException($"Can't read .{name} of null.", ErrorTypes.Null)
                : GetMember(target, name, null, new EvalContext(module, null));

        /// <summary><c>.ahead</c> outside the methods of the value's own types stops the run, as the check says.</summary>
        internal void GuardNeighbour(RefinedValue value, MemberNode member, Scope scope, EvalContext ctx)
        {
            try
            {
                Neighbours.Guard(value, member.Name, scope);
            }
            catch (KScriptException ex)
            {
                throw Fail(member, ctx, ex.Words, ex.Type);
            }
        }

        internal object GetMember(object target, string name, ExprNode node, EvalContext ctx)
        {
            // .ahead and .behind in a type's method: the values beside this one in the typed list it was read into.
            if (target is RefinedValue refined && Neighbours.IsName(name))
            {
                try
                {
                    return Neighbours.Read(refined, name);
                }
                catch (KScriptException ex) when (node != null)
                {
                    throw Fail(node, ctx, ex.Words, ex.Type);
                }
            }
            target = Values.Unwrap(target);
            switch (target)
            {
                case Record record:
                    try
                    {
                        if (record.Type.Tag is IRecordKind kind && kind.TryGetMember(this, record, name, out object loaded)) return loaded;
                        return record.Get(name);
                    }
                    catch (KScriptException ex)
                    {
                        throw Fail(node, ctx, ex.Words, ex.Type);
                    }
                case Dictionary<string, object> map:
                    return map.TryGetValue(name, out object v) ? v : null;
                case List<object> or string when name is "count" or "length":
                    // A list or text has no fields: the number of items or characters is the method, as for a map.
                    throw Fail(node, ctx, $".{name} isn't a field of {Values.Describe(target)}. The number of {(target is string ? "characters" : "items")} is ->count().", ErrorTypes.Name);
                case ImportNamespace ns:
                    if (ns.TryGet(name, out object member))
                    {
                        return member switch
                        {
                            CommandDefinition cmd => new NativeFunction(cmd.Name, call => InvokeCommand(cmd, call)),
                            VariableDefinition variable => variable.Value(this, ctx.Module),
                            _ => member,
                        };
                    }
                    throw Fail(node, ctx, $"{ns.Display} has no '{name}'." + Suggest(name, ns.Names), ErrorTypes.Name);
                case IKObject obj:
                    if (obj.TryGetMember(name, out object field)) return field;
                    break;
            }
            // A field a package gives the type: $response.status, $date.year.
            if (TryFindField(target, name, ctx.Module, out ValueFieldDefinition definition)) return definition.Handler(target, this);
            if (TryFindMethod(target, name, ctx.Module, out MethodDefinition asMethod) && asMethod.Receiver != "any")
                throw Fail(node, ctx, $"{name} is a method of {Values.Describe(target)}, not a field. Call it with ->{name}().", ErrorTypes.Name);
            throw Fail(node, ctx, $"{Values.Describe(target)} has no field '{name}'." + (target is string || target is double ? $" To call a method, write ->{name}()." : string.Empty), ErrorTypes.Name);
        }

        internal object GetIndex(object target, object key, ExprNode node, EvalContext ctx)
        {
            target = Values.Unwrap(target);
            key = Values.Unwrap(key);
            switch (target)
            {
                case null:
                    throw Fail(node, ctx, $"Can't index into null{Where(node, ctx)}.", ErrorTypes.Null);
                case List<object> list:
                {
                    int i = Values.ToInt(key, "A list index");
                    if (i < 0) i += list.Count;
                    return i >= 0 && i < list.Count ? list[i] : null;
                }
                case Dictionary<string, object> map:
                    return map.TryGetValue(Values.ToStr(key), out object v) ? v : null;
                case string s:
                {
                    int i = Values.ToInt(key, "A text index");
                    if (i < 0) i += s.Length;
                    if (i < 0 || i >= s.Length) return null;
                    // Either half of a character that takes two places gives the whole character, never half of one.
                    if (char.IsLowSurrogate(s[i]) && i > 0 && char.IsHighSurrogate(s[i - 1])) return s.Substring(i - 1, 2);
                    return char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? s.Substring(i, 2) : s[i].ToString();
                }
                case IKObject obj when obj.TryGetMember(Values.ToStr(key), out object field):
                    return field;
                // A field a package gives the type, by name: $file['size'].
                case IKObject when key is string name && TryFindField(target, name, ctx.Module, out ValueFieldDefinition definition):
                    return definition.Handler(target, this);
            }
            throw Fail(node, ctx, $"Can't index into {Values.Describe(target)}.", ErrorTypes.Type);
        }

        #endregion

        #region Assignment

        /// <summary>
        /// <c>.id = ...</c> sets the member of whatever <c>.id</c> reads (see <see cref="DotMembers"/>): in a <c>for</c> loop
        /// whose item has it, the item's, otherwise the record's own.
        /// </summary>
        internal Scope DotAssignmentScope(ExprNode target, Scope scope)
        {
            ExprNode root = target;
            string first = null;
            while (root is MemberNode or IndexNode)
            {
                if (root is MemberNode m) first = m.Name;
                root = root is MemberNode mm ? mm.Target : ((IndexNode)root).Target;
            }
            if (root is not IdentifierNode { Name: "this", Span.Length: 0 } || first == null) return scope;
            // A new key on a loop's item that no one has yet is set on the item too.
            if (!DotMembers.Owner(this, scope, first, out object owner) && !DotMembers.InnermostLoopItem(scope, out owner)) return scope;
            if (scope.TryGet("this", out object self) && ReferenceEquals(self, owner)) return scope;
            Scope onOwner = scope.Child();
            onOwner.Declare("this", owner);
            return onOwner;
        }

        /// <summary>
        /// $count = 'abc' after $count: int = 1: a variable keeps the type it was declared with, so the new value is
        /// converted to it, or the run stops with the words the check gives.
        /// </summary>
        internal object KeepDeclaredType(string name, object value, Scope scope, Module module)
        {
            return scope.DeclaredType(name) is string type ? Shapes.Convert(this, value, type, "$" + name, scope, module) : value;
        }

        /// <summary>
        /// $scores[0] = 'high' after $scores: int[] = [...]: an item of a typed list keeps the list's item type, so it is
        /// converted to it, or the run stops as a declaration with that type would.
        /// </summary>
        internal object KeepItemType(string name, object value, Scope scope, Module module)
        {
            return scope.DeclaredType(name) is string type && KScript.Syntax.Text.TypeText.ItemOf(KScript.Syntax.Text.TypeText.WithoutOptional(type).Trim()) is string item
                ? Shapes.Convert(this, value, item, $"An item of ${name}", scope, module) : value;
        }

        internal void Assign(AssignmentNode node, Scope scope, EvalContext ctx, bool declare) =>
            AssignValue(node, Evaluate(node.Value, scope, ctx), scope, ctx, declare);

        /// <summary>An assignment whose value has been worked out already.</summary>
        internal void AssignValue(AssignmentNode node, object value, Scope scope, EvalContext ctx, bool declare)
        {
            ExprNode target = node.Target;

            // $max = 11 for a const, $count += 1 before it is declared: the error points at the name, as the check does.
            void AtName(Action assign)
            {
                try
                {
                    assign();
                }
                catch (KScriptException e) when (e.Offset == null && !e.HasLocation)
                {
                    e.Offset = ctx.ToSource(PointAt(target, null, ctx.Origin?.Value));
                    e.OffsetModule = ctx.Module;
                    throw;
                }
            }

            if (target is VariableNode || target is IdentifierNode)
            {
                string name = node.Name;
                if (node.Operator != "=")
                {
                    if (!scope.TryGet(name, out object current)) throw Fail(target, ctx, $"${name} is not defined, so '{node.Operator}' can't update it.", ErrorTypes.Name);
                    value = Combine(current, node.Operator, value, node, ctx);
                    AtName(() => scope.Assign(name, KeepDeclaredType(name, value, scope, ctx.Module)));
                    return;
                }
                if (declare) AtName(() => scope.Declare(name, value));
                else
                {
                    try
                    {
                        value = KeepDeclaredType(name, value, scope, ctx.Module);
                    }
                    catch (KScriptException e) when (e.Offset == null && !e.HasLocation)
                    {
                        // $count = 'abc' for an int: the value is what doesn't fit.
                        e.Offset = ctx.ToSource(node.Value.Span.Start);
                        e.OffsetModule = ctx.Module;
                        throw;
                    }
                    AtName(() => scope.Assign(name, value));
                }
                return;
            }

            if (scope.IsConst(node.Name)) throw Fail(target, ctx, $"${node.Name} is const, so it can't be changed.", ErrorTypes.Const);
            scope = DotAssignmentScope(target, scope);

            switch (target)
            {
                case MemberNode member:
                {
                    object container = Values.Unwrap(Evaluate(AssignedThrough(member.Target), scope, ctx));
                    if (container is not Dictionary<string, object> map)
                        throw Fail(member, ctx, $"Only map fields can be set, but {ReadSourceOf(member.Target, ctx)} is {Values.Describe(container)}.", ErrorTypes.Type);
                    GuardPrivate(map, member.Name, method: false, scope, member, ctx);
                    if (node.Operator != "=") value = Combine(map.TryGetValue(member.Name, out object cur) ? cur : null, node.Operator, value, node, ctx);
                    SetKey(map, member.Name, value, member, ctx);
                    return;
                }
                case IndexNode index:
                {
                    object container = Values.Unwrap(Evaluate(AssignedThrough(index.Target), scope, ctx));
                    object key = Evaluate(index.Index, scope, ctx);
                    switch (container)
                    {
                        case Dictionary<string, object> map:
                        {
                            string k = Values.ToStr(key);
                            GuardPrivate(map, k, method: false, scope, index, ctx);
                            if (node.Operator != "=") value = Combine(map.TryGetValue(k, out object cur) ? cur : null, node.Operator, value, node, ctx);
                            SetKey(map, k, value, index, ctx);
                            return;
                        }
                        case List<object> list:
                        {
                            int i = Values.ToInt(key, "A list index");
                            if (i < 0) i += list.Count;
                            string typed = index.Target is VariableNode v ? v.Name : (index.Target as IdentifierNode)?.Name;
                            if (i == list.Count && node.Operator == "=")
                            {
                                list.Add(typed == null ? value : KeepItemType(typed, value, scope, ctx.Module));
                                return;
                            }
                            if (i < 0 || i >= list.Count) throw Fail(index, ctx, $"Index {Values.ToStr(key)} is outside the list (it has {list.Count} items).", ErrorTypes.Index);
                            if (node.Operator != "=") value = Combine(list[i], node.Operator, value, node, ctx);
                            list[i] = typed == null ? value : KeepItemType(typed, value, scope, ctx.Module);
                            return;
                        }
                    }
                    throw Fail(index, ctx, $"Only list items and map keys can be set, but {ReadSourceOf(index.Target, ctx)} is {Values.Describe(container)}.", ErrorTypes.Type);
                }
            }
            throw Fail(target, ctx, "Only a variable, a map field or a list item can be assigned to.", ErrorTypes.Syntax);
        }

        /// <summary>How an assignment's target is read, for a message: <c>s.a = 1</c> sets a field of <c>$s</c>.</summary>
        internal string ReadSourceOf(ExprNode node, EvalContext ctx)
        {
            ExprNode root = node;
            while (root is MemberNode or IndexNode) root = root is MemberNode m ? m.Target : ((IndexNode)root).Target;
            return (root is IdentifierNode ? "$" : string.Empty) + SourceOf(node, ctx);
        }

        /// <summary>
        /// What a field or item is set on, as an expression to read: the name an assignment starts with is written
        /// bare (<c>user.name = 'Ada'</c>, <c>totals[0] += 1</c>), and it is the variable.
        /// </summary>
        internal static ExprNode AssignedThrough(ExprNode node) => node switch
        {
            IdentifierNode id => new VariableNode { Name = id.Name, Span = id.Span },
            MemberNode m when AssignedThrough(m.Target) is ExprNode inner && !ReferenceEquals(inner, m.Target) =>
                new MemberNode { Target = inner, Name = m.Name, NameSpan = m.NameSpan, NullSafe = m.NullSafe, Span = m.Span },
            IndexNode i when AssignedThrough(i.Target) is ExprNode inner && !ReferenceEquals(inner, i.Target) =>
                new IndexNode { Target = inner, Index = i.Index, Span = i.Span },
            _ => node,
        };

        /// <summary>Sets a map key. A record checks the key is one of its fields and converts the value.</summary>
        internal void SetKey(Dictionary<string, object> map, string key, object value, ExprNode node, EvalContext ctx)
        {
            if (map is not Record record)
            {
                map[key] = value;
                return;
            }
            try
            {
                record.Set(this, key, value);
            }
            catch (KScriptException ex)
            {
                throw Fail(node, ctx, ex.Words, ex.Type);
            }
        }

        /// <summary>Mod, wrapping round like a clock: the answer has the sign of <paramref name="divisor"/>, so -3 %% 12 is 9.</summary>
        internal static double Mod(double value, double divisor)
        {
            double r = value % divisor;
            return r != 0 && (r < 0) != (divisor < 0) ? r + divisor : r;
        }

        internal object Combine(object current, string op, object value, ExprNode node, EvalContext ctx)
        {
            switch (op)
            {
                case "??=": return current ?? value;
                case "+=":
                    if (Values.Unwrap(current) is List<object> list && Values.Unwrap(value) is not List<object>) return list.Append(value).ToList();
                    // $seen += $place adds one item; a list or set on the right adds each of its items.
                    if (Values.Unwrap(current) is SetValue set) return SetValue.ItemsOf(value) is IEnumerable<object> items ? set.AddAll(items) : set.Add(value);
                    return Binary("+", current, value, node, ctx);
                case "-=" when Values.Unwrap(current) is SetValue taken && SetValue.ItemsOf(value) == null:
                    // $waiting -= $done takes one item away.
                    return taken.Remove(value);
                case "=": return value;
            }
            // -= *= /= %%= ...: the operator the table says it applies.
            if (KScript.Syntax.Grammar.OperatorTable.Find(op)?.Applies is string applies) return Binary(applies, current, value, node, ctx);
            throw Fail(node, ctx, $"Unknown assignment operator '{op}'.", ErrorTypes.Syntax);
        }

        /// <summary>Combines a value with an operator, as op="+=" on &lt;set&gt; does.</summary>
        public object Combine(object current, string op, object value) => Combine(current, op, value, null, default);

        #endregion

        #region Calls

        private static string Suggest(string name, IEnumerable<string> names)
        {
            string close = Spelling.Closest(name, names);
            return close != null ? $" Did you mean {close}?" : string.Empty;
        }

        /// <summary>Finds what <c>@name</c> refers to: a function in scope, an imported script's export, or a command.</summary>
        internal object ResolveCallable(string name, Scope scope, EvalContext ctx, ExprNode node)
        {
            Module module = ctx.Module;
            int dot = name.IndexOf('.');
            if (dot > 0)
            {
                string alias = name.Substring(0, dot), member = name.Substring(dot + 1);
                if (module == null || !module.Aliases.TryGetValue(alias, out ImportNamespace ns))
                {
                    string close = module == null ? null : Spelling.Closest(alias, module.Aliases.Keys);
                    throw Fail(node, ctx, Wording.Of($"@{name}: nothing is imported as '{alias}'.") + (close != null ? $" Did you mean {close}?" : Wording.Of($" Import it with <import package=\"...\" as=\"{alias}\" /> or <import path=\"...\" as=\"{alias}\" />.")), ErrorTypes.Name);
                }
                if (ns.TryGet(member, out object found))
                {
                    if (found is VariableDefinition v) return v.Value(this, module);
                    return found;
                }
                throw Fail(node, ctx, $"{ns.Display} has no command '{member}'." + Suggest(member, ns.Names), ErrorTypes.Name);
            }
            return ResolveUndotted(name, scope, ctx, node);
        }

        /// <summary><see cref="ResolveCallable"/> for a name with no dot in it, which a call site can tell once.</summary>
        internal object ResolveUndotted(string name, Scope scope, EvalContext ctx, ExprNode node)
        {
            Module module = ctx.Module;
            if (scope.TryGet(name, out object stored, includeMethods: true) && (stored is UserFunction || Values.Unwrap(stored) is ICallable)) return stored;
            if (module != null && module.Commands.TryGetValue(name, out CommandDefinition command)) return command;

            if (Retired.Commands.TryGetValue(name, out var retired))
                throw Fail(node, ctx, $"@{name}() was removed in KScript 2. {Wording.Prose(retired.Replacement)}", ErrorTypes.Retired);

            string importedAs = module?.Aliases.FirstOrDefault(pair => pair.Value.Package?.Commands.ContainsKey(name) == true).Key;
            if (importedAs != null)
                throw Fail(node, ctx, $"Call @{importedAs}.{name}() through its package alias, or add {ImportHint(module, module.Aliases[importedAs].Package.Name)}.", ErrorTypes.Import);

            KScriptPackage owner = Packages.FindCommand(name, module?.Packages).FirstOrDefault();
            if (owner != null)
                throw Fail(node, ctx, $"@{name}() is part of {owner.Name}. Add {ImportHint(module, owner.Name)} at the top of the script.", ErrorTypes.Import);

            // { x: same(/[a-z]/) }: the narrowed same of a mask's symbols.
            if (name == KScript.Syntax.Markup.MaskContract.Same) return SameSymbol.Plain;

            // A habit from another language (@len($list)) gets the hint the editor gives.
            if (ForeignHabits.UnknownCommand(name) is string foreign)
                throw Fail(node, ctx, foreign, ErrorTypes.Name);

            IEnumerable<string> known = (module?.Commands.Keys ?? Enumerable.Empty<string>()).Concat(scope.Names().Where(n => scope.TryGet(n, out object f) && Values.Unwrap(f) is ICallable));
            throw Fail(node, ctx, $"Unknown command @{name}()." + Suggest(name, known).Replace("Did you mean ", "Did you mean @"), ErrorTypes.Name);
        }

        internal object CallCommand(string name, List<object> args, Dictionary<string, object> named, Scope scope, EvalContext ctx, ExprNode node, CallSite site = null)
        {
            object target = ResolveCallable(name, scope, ctx, node);
            return CallResolved(target, name, args, named, scope, ctx, node, site);
        }

        internal object CallResolved(object target, string name, List<object> args, Dictionary<string, object> named, Scope scope, EvalContext ctx, ExprNode node, CallSite site = null)
        {
            switch (Values.Unwrap(target))
            {
                case CommandDefinition command:
                    return InvokeCommand(command, new CallContext(this, command.Name, args, named, scope, ctx.Module) { Site = site });
                case Lambda lambda when (named == null || named.Count == 0) && args.Count > lambda.Parameters.Count
                    && !args.Any(a => a is BareWord or BareList or LatePositional):
                    // $f(1, 2) for fn(a) => ...: the 2 has nowhere to go. (A built-in passing more than a callback reads is fine.)
                    throw new KScriptException(Lambda.TooManyArguments(name, lambda.Parameters.Count, args.Count), ErrorTypes.Argument).AtArgument(null, lambda.Parameters.Count);
                case ICallable fn:
                    return Call(fn, args, named, scope, ctx.Module);
            }
            throw Fail(node, ctx, $"{name} is {Values.Describe(target)}, not a function.", ErrorTypes.Type);
        }

        internal object InvokeCommand(CommandDefinition command, CallContext call)
        {
            CallSite site = call.Site;
            call = ArgumentBinder.Bind(command.Info, call);
            call.Site = site;
            CallableInfoCheck(command.Info, call);
            Timing.TimingFrame timing = Timing.Timings.Recorder?.EnterCall(Timing.TimingKind.Command, command, Timing.TimingNames.Command);
            try
            {
                return command.Handler(call);
            }
            finally
            {
                timing?.Leave();
            }
        }

        private static void CallableInfoCheck(Metadata.CallableInfo info, CallContext call)
        {
            int count = call.Args.Count - call.Skipped.Count + call.Named.Count;
            if (count < info.MinArgs)
                throw new KScriptException($"{call.Display} needs {(info.MinArgs == info.MaxArgs ? string.Empty : "at least ")}{info.MinArgs} argument{(info.MinArgs == 1 ? string.Empty : "s")}: {info.Labels.First()}.", ErrorTypes.Argument);
            if (call.Args.Count > info.MaxArgs)
                throw new KScriptException($"{call.Display} takes at most {info.MaxArgs} argument{(info.MaxArgs == 1 ? string.Empty : "s")}: {info.Labels.First()}.", ErrorTypes.Argument);
        }

        private object EvaluateCall(CallNode call, object pipedValue, Scope scope, EvalContext ctx)
        {
            (List<object> args, Dictionary<string, object> named) = EvaluateArguments(call.Arguments, scope, ctx, (call.Callee as IdentifierNode)?.Name);
            bool piped = pipedValue != NotPiped;
            if (piped) args.Insert(0, pipedValue);

            switch (call.Callee)
            {
                case IdentifierNode id:
                {
                    // filter(...) after a pipe is a method of the value; slugify() is a function or command.
                    if (scope.TryGet(id.Name, out object stored) && Values.Unwrap(stored) is ICallable fn) return Call(fn, args, named, scope, ctx.Module);
                    // Repo($data), Repo(name: 'x'), Email('a@b.co'), Size('small'): calling a type makes a value of it. A type the
                    // script declares wins over a built-in error type of the same name (type Config, type Name).
                    if (stored is RecordType or RefinedType or EnumType)
                    {
                        return Construct(stored, args, named, scope, ctx);
                    }
                    // NotFound(id: 42) makes an error, for throw.
                    if (!piped && ErrorTypes.FindExact(id.Name, scope) is ErrorType error)
                    {
                        try
                        {
                            return error.Create(this, args, named).ToValue();
                        }
                        catch (KScriptException ex)
                        {
                            throw Fail(call, ctx, ex.Words, ex.Type);
                        }
                    }
                    if (!piped && id.Name == SemanticTypes.Uuid)
                        throw Fail(call, ctx, "Use 'value as uuid' to validate text as a UUID. Use @uuid() to generate a UUID.", ErrorTypes.Argument);
                    object receiver = pipedValue;
                    if (piped && pipedValue is RefinedValue refined)
                    {
                        if (refined.Type.TryFindMethod(id.Name, out RefinedType owner, out MarkupElement declaration))
                            return Call(BindRefinedMethod(refined, owner, declaration), args.Skip(1).ToList(), named, scope, ctx.Module);
                        pipedValue = refined.Value;
                    }
                    if (piped && Extensions.TryFind(pipedValue, id.Name, ctx.Module, out ExtensionMethod extension))
                    {
                        return Extensions.Call(this, extension, pipedValue, args.Skip(1).ToList(), named, scope, ctx.Module);
                    }
                    if (piped && TryFindMethod(pipedValue, id.Name, ctx.Module, out MethodDefinition method))
                    {
                        return InvokeMethodDefinition(method, receiver, args.Skip(1).ToList(), named, scope, ctx);
                    }
                    if (piped && pipedValue is IKObject obj
                        && obj.TryCallMethod(ArgumentBinder.Plain(new CallContext(this, id.Name, args.Skip(1).ToList(), named, scope, ctx.Module, isMethod: true)), id.Name, out object objResult))
                    {
                        return objResult;
                    }
                    if (ctx.Module != null && ctx.Module.Commands.TryGetValue(id.Name, out CommandDefinition command))
                    {
                        return InvokeCommand(command, new CallContext(this, command.Name, args, named, scope, ctx.Module) { Site = piped ? null : new CallSite(call, call.Arguments, ctx) });
                    }
                    if (piped) return InvokeMethod(pipedValue, id.Name, args.Skip(1).ToList(), named, scope, ctx, call);
                    return CallCommand(id.Name, args, named, scope, ctx, call.Callee, new CallSite(call, call.Arguments, ctx));
                }

                case MemberNode member when member.Target is IdentifierNode alias && ctx.Module != null && ctx.Module.Aliases.ContainsKey(alias.Name):
                    return CallCommand(alias.Name + "." + member.Name, args, named, scope, ctx, call.Callee, new CallSite(call, call.Arguments, ctx));
            }

            object callee = Evaluate(call.Callee, scope, ctx);
            return CallResolved(callee, SourceOf(call.Callee, ctx), args, named, scope, ctx, call.Callee);
        }

        private static readonly object NotPiped = new object();

        /// <summary>Calling a declared type: a record of a type or model, a checked value of a refined type or an enum.</summary>
        /// <summary>
        /// <c>try each $label |&gt; NumberEntry, MultiplierEntry, _ =&gt; fallback</c>: the first item's result for the value.
        /// An item the value doesn't fit throws a Shape or Validation error, which passes the value on to the next; any
        /// other error goes on up. With no item left and no fallback, one Shape error names every item tried.
        /// </summary>
        private object EvaluateTryEach(TryEachNode node, Scope scope, EvalContext ctx)
        {
            object subject = Evaluate(node.Subject, scope, ctx);
            var tried = new List<string>();
            foreach (ExprNode item in node.Items)
            {
                object callee = Values.Unwrap(Evaluate(item, scope, ctx));
                tried.Add(callee switch { RefinedType t => t.Name, RecordType t => t.Name, EnumType t => t.Name, _ => SourceOf(item, ctx) });
                try
                {
                    return callee is ICallable fn
                        ? Call(fn, new[] { subject }, scope: scope, module: ctx.Module)
                        : Construct(callee, new List<object> { subject }, new Dictionary<string, object>(StringComparer.Ordinal), scope, ctx);
                }
                catch (KScriptException error) when (ErrorTypes.Matches(error, ErrorTypes.Shape) || ErrorTypes.Matches(error, ErrorTypes.Validation))
                {
                    // The value isn't one of these: the next item gets it.
                }
            }
            if (node.Fallback != null) return Evaluate(node.Fallback, scope, ctx);
            throw Fail(node, ctx, KScript.Metadata.TypeFactory.NoneFits(Values.Describe(subject), tried), ErrorTypes.Shape);
        }

        private object Construct(object type, List<object> args, Dictionary<string, object> named, Scope scope, EvalContext ctx)
        {
            named ??= new Dictionary<string, object>();
            switch (type)
            {
                case RecordType record:
                    foreach (string name in named.Keys.Where(k => named[k] is BareWord or BareList).ToArray())
                    {
                        TypeRef field = record.Fields.FirstOrDefault(f => f.Name == name)?.Type;
                        named[name] = ConstructorValue(named[name], field, record.Closure, record.Module);
                    }
                    if (args.Count == 1 && args[0] is BareWord or BareList)
                        args[0] = ConstructorValue(args[0], TypeRef.Of(record), record.Closure, record.Module);
                    return record.Construct(this, args, named);
                case RefinedType refined:
                    if (args.Count != 1 || named.Count > 0) throw new KScriptException($"{refined.Name}() takes one value to check: {refined.Name}($value).", ErrorTypes.Argument);
                    TypeRef target = TypeRef.Of(refined);
                    return Shapes.Convert(this, ConstructorValue(args[0], target, refined.Closure, refined.Module), target, "The value", refined.Closure, refined.Module);
                case EnumType e:
                    if (args.Count != 1 || named.Count > 0) throw new KScriptException($"{e.Name}() takes one value to check: {e.Name}($value).", ErrorTypes.Argument);
                    return e.Check(args[0] is BareWord { IsIdentifier: true } word ? word.Name : args[0], "The value");
                default:
                    throw new KScriptException($"{Values.Describe(type)} can't be called.", ErrorTypes.Type);
            }

            object ConstructorValue(object value, TypeRef expected, Scope closure, Module module)
            {
                if (value is BareList list)
                {
                    TypeRef item = expected?.ListDepth > 0 ? expected.Item : null;
                    return list.Items.Select(i => ConstructorValue(i, item, closure, module)).ToList();
                }
                if (value is not BareWord { IsIdentifier: true } word) return value;
                if (Shapes.RawTextKind(expected, closure, module) != null) return word.Name;
                if (word.IsMoney) return MoneyLiterals.Read(word.Name);
                return InferredLiteral(word.Name, scope, ctx.Module)?.Convert(this) ?? value;
            }
        }

        private object EvaluatePipe(PipeNode pipe, Scope scope, EvalContext ctx)
        {
            // "select ... {$id}" |> @sql(): the text reaches @sql as written, like an argument does.
            string piped = pipe.Right switch
            {
                CommandCallNode c => c.Name,
                CallNode { Callee: IdentifierNode id } => id.Name,
                _ => null,
            };
            object left = TextAsWritten(pipe.Left, piped) ?? Evaluate(pipe.Left, scope, ctx);
            switch (pipe.Right)
            {
                case CommandCallNode command:
                {
                    (List<object> args, Dictionary<string, object> named) = EvaluateArguments(command.Arguments, scope, ctx, command.Name);
                    args.Insert(0, left);
                    return CallCommand(command.Name, args, named, scope, ctx, command);
                }
                case CallNode call:
                    return EvaluateCall(call, left, scope, ctx);
                case MethodCallNode:
                    throw Fail(pipe.Right, ctx, "After |> write the method name without ->: $list |> filter(fn(x) => ...).", ErrorTypes.Syntax);
            }
            object right = Evaluate(pipe.Right, scope, ctx);
            return CallResolved(right, SourceOf(pipe.Right, ctx), new List<object> { left }, null, scope, ctx, pipe.Right);
        }

        #endregion

        #region Methods

        /// <summary>The field a package adds to values like <paramref name="target"/>: <c>$response.status</c>.</summary>
        private bool TryFindField(object target, string name, Module module, out ValueFieldDefinition field)
        {
            field = null;
            if (target == null || target is Dictionary<string, object>) return false;
            string type = Values.TypeOf(target);
            if (module != null && module.Fields.TryGetValue(type + ":" + name, out field)) return true;
            // A value can reach a script that doesn't import the package it came from.
            field = Packages.FindField(type, name);
            return field != null;
        }

        private bool TryFindMethod(object target, string name, Module module, out MethodDefinition method)
        {
            method = null;
            if (module == null) return false;
            // The facts of ReceiverFactsOf, kept apart until a lookup needs them all.
            bool isError = target is ErrorValue;
            string recordKind = target is Record record ? record.Type.RecordKind : null;
            string listItem = target is List<object> items ? ListFilters.ElementTypeOf(items)?.Name : null;
            bool mayBeNumber = target is string s && Values.TryNumber(s, out _);
            string type = Values.TypeOf(target);
            // A plain value (a number, a map, a list of plain items) finds the same method every time, so it asks once.
            bool plain = !isError && recordKind == null && listItem == null && !mayBeNumber;
            if (plain)
            {
                // Read without a lock; only starting the lookup again takes one.
                if (Volatile.Read(ref module.MethodLookupBasis) != module.Methods.Count)
                {
                    lock (module.MethodLookup)
                    {
                        if (module.MethodLookupBasis != module.Methods.Count)
                        {
                            module.MethodLookup.Clear();
                            Volatile.Write(ref module.MethodLookupBasis, module.Methods.Count);
                        }
                    }
                }
                if (module.MethodLookup.TryGetValue((type, name), out method)) return method != null;
            }
            MethodDefinition found = null;
            var facts = new ReceiverFacts { IsError = isError, RecordKind = recordKind, ListItem = listItem, MayBeNumber = mayBeNumber };
            foreach (string receiver in MethodReceivers.CandidatesFor(type, name, facts))
                if (module.Methods.TryGetValue(receiver + ":" + name, out found)) break;
            if (plain)
            {
                lock (module.MethodLookup) module.MethodLookup[(type, name)] = found;
            }
            method = found;
            return found != null;
        }

        /// <summary>What <see cref="CoreMethod"/> gives when it leaves the call to <see cref="InvokeMethod"/>.</summary>
        internal static readonly object NotCore = new object();

        /// <summary>The methods <see cref="CoreMethod"/> knows, by a number a call site works out once.</summary>
        internal static int CoreMethodCode(string name, int count) => (name, count) switch
        {
            ("count", 0) => 1,
            ("has", 1) => 2,
            ("to_string", 0) => 3,
            _ => 0,
        };

        /// <summary>
        /// value->count(), ->has(key) or ->to_string() as InvokeMethod would answer it, for a plain list, map or number
        /// in a module with no extension methods whose lookup finds the core's own method for that type. Anything else
        /// is <see cref="NotCore"/>, for InvokeMethod. Runs no script code and never fails.
        /// </summary>
        internal object CoreMethod(object target, int code, object arg, Module module)
        {
            if (code == 0 || target == null || module == null || module.Extensions.Count != 0
                || module.ProjectExtensions != null && module.ProjectExtensions.Modules.Count != 0) return NotCore;
            CoreMethodsFound found = module.CoreMethods;
            if (found == null || found.Basis != Volatile.Read(ref module.MethodLookupBasis) || found.Basis != module.Methods.Count)
                found = FindCoreMethods(module);
            Type type = target.GetType();
            if (type == typeof(List<object>))
            {
                var list = (List<object>)target;
                // A list whose items are all one native type looks its methods up under that type first.
                return code == 1 && found.ListCount && ListFilters.ElementTypeOf(list) == null ? (double)list.Count : NotCore;
            }
            if (type == typeof(Dictionary<string, object>))
            {
                var map = (Dictionary<string, object>)target;
                if (code == 1 && found.MapCount) return (double)map.Count;
                if (code == 2 && found.MapHas && arg is string key) return map.ContainsKey(key);
                return NotCore;
            }
            return code == 3 && type == typeof(double) && found.NumberToString ? Values.ToStr(target) : NotCore;
        }

        private CoreMethodsFound FindCoreMethods(Module module)
        {
            // Looked up as InvokeMethod looks them up, so both answer from the same entries of the module's lookup.
            bool Core(object sample, string name, MethodHandler handler) =>
                TryFindMethod(sample, name, module, out MethodDefinition method) && ReferenceEquals(method.Handler, handler);
            var found = new CoreMethodsFound
            {
                ListCount = Core(new List<object> { 0d }, "count", CorePackage.ListCount),
                MapCount = Core(new Dictionary<string, object>(), "count", CorePackage.MapCount),
                MapHas = Core(new Dictionary<string, object>(), "has", CorePackage.MapHas),
                NumberToString = Core(0d, "to_string", CorePackage.AnyToString),
            };
            found.Basis = Volatile.Read(ref module.MethodLookupBasis);
            module.CoreMethods = found;
            return found;
        }

        /// <summary>What decides where a value's methods are looked up besides its type: see <see cref="MethodReceivers"/>.</summary>
        internal static ReceiverFacts ReceiverFactsOf(object target) => new ReceiverFacts
        {
            IsError = target is ErrorValue,
            // A package's records (a model's) have its methods as well as maps'.
            RecordKind = target is Record record ? record.Type.RecordKind : null,
            // A list of one native type has that type's list methods too: $versions->latest().
            ListItem = target is List<object> items ? ListFilters.ElementTypeOf(items)?.Name : null,
            MayBeNumber = target is string s && Values.TryNumber(s, out _),
        };

        private object InvokeMethodDefinition(MethodDefinition method, object target, List<object> args, Dictionary<string, object> named, Scope scope, EvalContext ctx)
        {
            var call = ArgumentBinder.Bind(method.Info, new CallContext(this, method.Name, args, named, scope, ctx.Module, isMethod: true) { Target = target });
            CallableInfoCheck(method.Info, call);
            if (method.Receiver != KType.Any) target = Values.Unwrap(target);
            if (method.Receiver == "number" && target is string s) target = Values.ToNumber(s, call.Display);
            if (method.Receiver == "string" && target is ISemanticText text) target = text.Text;
            Timing.TimingFrame timing = Timing.Timings.Recorder?.EnterCall(Timing.TimingKind.Method, method, Timing.TimingNames.Method);
            try
            {
                return method.Handler(target, call);
            }
            finally
            {
                timing?.Leave();
            }
        }

        /// <summary>A regex, email, UUID, URL, slash path or duration written without quotes. One that isn't valid fails at the literal.</summary>
        /// <summary>A <c>```csv</c> block: a csv value, or an error when a line doesn't read as CSV.</summary>
        private static object CsvBlock(string text)
        {
            (object value, string reason) = NativeTypeRegistry.Get(KType.Csv).Parse(text);
            return value ?? throw new KScriptException($"This ```csv block isn't csv: {reason}.", ErrorTypes.Format);
        }

        private object TypedLiteral(LiteralNode lit, Scope scope, EvalContext ctx)
        {
            string type = LiteralKinds.TypeName(lit.Kind);
            string text = lit.Template != null ? FillIn(lit.Template, scope, ctx) : lit.Value;
            if (SemanticTypes.TryConvert(type, text, out object value, out string reason)) return value;
            throw Fail(lit, ctx, $"{text} isn't {KScript.Metadata.NativeTypes.Get(type).WithArticle}: {reason}.", ErrorTypes.Syntax);
        }

        /// <summary>Calls <c>value->name(args)</c>.</summary>
        public object InvokeMethod(object target, string name, List<object> args, Dictionary<string, object> named, Scope scope, EvalContext ctx, ExprNode node)
        {
            object receiver = target;
            if (target is RefinedValue refined)
            {
                if (refined.Type.TryFindMethod(name, out RefinedType declaringType, out MarkupElement declaration))
                    return Call(BindRefinedMethod(refined, declaringType, declaration), args, named, scope, ctx.Module);
                // .group(1) inside a type with a pattern: what the pattern captured, rather than slicing the text.
                if (name == PatternGroups.Method && PatternGroups.PatternOf(refined.Type) is RegexValue pattern)
                    return PatternGroups.Call(refined, pattern, new CallContext(this, name, args, named, scope, ctx.Module, isMethod: true) { Target = refined });
                target = refined.Value;
            }
            // extend date { fn api_date() => ... }: methods the script (its imports, its project) adds to the type come first.
            if (Extensions.TryFind(target, name, ctx.Module, out ExtensionMethod extension))
            {
                return Extensions.Call(this, extension, target, args, named, scope, ctx.Module);
            }

            // A <type>'s own methods: fn inside the type, with the record's fields (and $this) as variables.
            if (target is Record record && record.Type.OwnMethods.TryGetValue(name, out MarkupElement methodElement))
            {
                GuardPrivate(record, name, method: true, scope, node, ctx);
                RecordType methodOwner = record.Type.MethodOwner(name, methodElement);
                Scope methodScope = CatchClauses.BindReceiver(methodOwner.Closure, record, recordFields: true);
                var fn = DeclareFunction(methodElement, methodScope, methodOwner.Module, record.Type.Catches, record);
                return Call(fn, args, named, scope, ctx.Module);
            }

            // Methods the record's kind adds, such as a model record's relations: $user->posts().
            if (target is Record kindRecord && kindRecord.Type.Tag is IRecordKind kind && kind.HasMethod(kindRecord, name)
                && kind.TryCallMethod(ArgumentBinder.Plain(new CallContext(this, name, args, named, scope, ctx.Module, isMethod: true)), kindRecord, name, out object added))
            {
                return added;
            }

            // A package's methods for its own objects come first, so their arguments are bound by name (and flags) like commands'.
            bool defined = TryFindMethod(target, name, ctx.Module, out MethodDefinition method);
            // A renamed method says so before its arguments are looked at: User->avg(age) is told about ->average(), not about age.
            if (!defined && target != null && RetiredMembers.Method(Values.TypeOf(target), name) is KScript.Metadata.RetiredInfo retiredMethod)
                throw Fail(node, ctx, $"->{name}() is no longer part of KScript. {retiredMethod.Replacement}", ErrorTypes.Name);
            if (defined && target is IKObject && method.Receiver != "any") return InvokeMethodDefinition(method, receiver, args, named, scope, ctx);
            // A NativeText has no methods of its own, so an any-method (->is_a(semver)) binds its bare words as declared.
            if (defined && target is NativeText) return InvokeMethodDefinition(method, receiver, args, named, scope, ctx);
            // So does an any-method given bare words on an object, such as $response->convert(from: json): the object has no
            // method of that name (its own would have been found first), and its words need the declared parameters.
            if (defined && target is IKObject && args.Concat(named?.Values ?? Enumerable.Empty<object>()).Any(a => a is BareWord or BareList))
                return InvokeMethodDefinition(method, receiver, args, named, scope, ctx);
            if (target is IKObject obj && obj.TryCallMethod(ArgumentBinder.Plain(new CallContext(this, name, args, named, scope, ctx.Module, isMethod: true)), name, out object result))
            {
                return result;
            }
            if (defined)
            {
                return InvokeMethodDefinition(method, receiver, args, named, scope, ctx);
            }

            if (TryFindField(target, name, ctx.Module, out _))
                throw Fail(node, ctx, $"{name} is a field of {Values.Describe(target)}, not a method. Read it with a dot and no brackets: .{name}", ErrorTypes.Name);

            if (target == null)
                throw Fail(node, ctx, $"Can't call ->{name}() on null. Use ?? to give a default, such as ($value ?? '')->{name}().", ErrorTypes.Null);

            if (target is Record typed && !(ctx.Module?.Methods.Values.Any(m => m.Name == name && m.Receiver == "map") ?? false))
            {
                string fields = typed.Type.OwnMethods.Count > 0 ? Suggest(name, typed.Type.OwnMethods.Keys).Replace("Did you mean ", "Did you mean ->").Replace("?", "()?") : string.Empty;
                throw Fail(node, ctx, $"A {typed.Type.Name} has no method ->{name}().{fields} Methods are added with fn inside the type.", ErrorTypes.Name);
            }

            string type = Values.TypeOf(target);
            KScriptPackage owner = Packages.FindMethod(name, ctx.Module?.Packages).FirstOrDefault(p => p.Methods.Any(m => m.Name == name && (m.Receiver == type || m.Receiver == "any")));
            if (owner != null)
                throw Fail(node, ctx, $"->{name}() on a {type} is part of {owner.Name}. Add {ImportHint(ctx.Module, owner.Name)} at the top of the script.", ErrorTypes.Import);

            IEnumerable<string> known = ctx.Module?.Methods.Values.Where(m => m.Receiver == type || m.Receiver == "any").Select(m => m.Name) ?? Enumerable.Empty<string>();
            string noun = type switch { "list" => "Lists", "map" => "Maps", "string" => "Text values", "number" => "Numbers", "date" => "Dates", "bool" => "Bools", "fn" => "Functions", _ => $"Values of type {type}" };
            string hint = target is Dictionary<string, object> ? $" To read a key, write .{name} or ['{name}']."
                : !(ctx.Module?.Methods.ContainsKey("string:" + name) ?? false) ? string.Empty
                : target is ISemanticText ? $" Use ->to_string()->{name}() to work on its text."
                : !(target is DateTime or double or bool || type == KType.File) ? string.Empty
                : $" Use ->to_string()->{name}() to work on its text.";
            throw Fail(node, ctx, $"{noun} have no method ->{name}()." + Suggest(name, known).Replace("Did you mean ", "Did you mean ->").Replace("?", "()?") + hint, ErrorTypes.Name);
        }

        internal UserFunction BindRefinedMethod(object target, RefinedType owner, MarkupElement method, RefinedType normalizing = null)
        {
            Scope closure = CatchClauses.BindReceiver(owner.Closure, target, recordFields: false);
            var type = normalizing ?? ((RefinedValue)target).Type;
            return DeclareFunction(method, closure, owner.Module, type.Catches, target);
        }

        #endregion

        private static string ImportHint(Module module, string package) =>
            module?.ImportHint(package) ?? $"<import package=\"{package}\" />";
    }
}

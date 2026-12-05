using KScript.Syntax.Text;

namespace KScript.Syntax
{
    /// <summary>
    /// A node of a KScript expression. Spans are offsets into the string that was parsed; use
    /// <see cref="Markup.DecodedText.ToSource(TextSpan)"/> to map them into the document.
    /// </summary>
    public abstract class ExprNode
    {
        public TextSpan Span { get; internal set; }

        /// <summary>
        /// What the interpreter worked out about this node once and keeps for the next time it runs it (a number
        /// literal's value, say). Only ever something that follows from the node itself, never from a scope.
        /// </summary>
        public object Memo { get; set; }

        public virtual IEnumerable<ExprNode> Children => Array.Empty<ExprNode>();

        /// <summary>This node and every node below it, parents first.</summary>
        public IEnumerable<ExprNode> DescendantsAndSelf()
        {
            yield return this;
            foreach (ExprNode child in Children)
            {
                if (child == null)
                {
                    continue;
                }
                foreach (ExprNode d in child.DescendantsAndSelf())
                {
                    yield return d;
                }
            }
        }
    }

    public enum LiteralKind
    {
        Number,
        String,
        Bool,
        Null,

        /// <summary><c>/pattern/flags</c>: the value is the whole literal.</summary>
        Regex,

        /// <summary><c>kyle@example.com</c>, written without quotes.</summary>
        Email,

        /// <summary><c>3f2a8c1e-9b7d-4c2a-8e1f-0a9b8c7d6e5f</c>, written without quotes.</summary>
        Uuid,

        /// <summary><c>https://example.com/docs</c>, written without quotes.</summary>
        Url,

        /// <summary>A length of time written without quotes: <c>30s</c>, <c>500ms</c>, <c>1h30m</c>.</summary>
        Duration,

        /// <summary><c>/docs/getting-started</c>, a slash path written without quotes.</summary>
        SlashPath,

        /// <summary><c>./data/input.txt</c>, a file path written without quotes.</summary>
        FilePath,
    }

    /// <summary>What each kind of literal is: the one map from <see cref="LiteralKind"/> to a type name.</summary>
    public static class LiteralKinds
    {
        /// <summary>The type a literal of <paramref name="kind"/> has: <c>30s</c> is a duration, <c>/a/</c> a regex.</summary>
        public static string TypeName(LiteralKind kind) => kind switch
        {
            LiteralKind.Number => KScript.Metadata.KType.Number,
            LiteralKind.String => KScript.Metadata.KType.String,
            LiteralKind.Bool => KScript.Metadata.KType.Bool,
            LiteralKind.Regex => KScript.Metadata.KType.Regex,
            LiteralKind.Email => KScript.Metadata.KType.Email,
            LiteralKind.Uuid => KScript.Metadata.KType.Uuid,
            LiteralKind.Url => "url",
            LiteralKind.SlashPath => "slash_path",
            LiteralKind.FilePath => "file_path",
            LiteralKind.Duration => "duration",
            _ => KScript.Metadata.KType.Null,
        };
    }

    public sealed class LiteralNode : ExprNode
    {
        public LiteralKind Kind { get; internal set; }

        /// <summary>The original header of a fenced source literal, or null for ordinary literals.</summary>
        public string FenceTag { get; internal set; }

        /// <summary>The literal's value as text: the unquoted string, the number as written, "true"/"false", or "null".</summary>
        public string Value { get; internal set; }

        /// <summary>
        /// For text in "double quotes" that holds <c>$name</c> or <c>{ $expr }</c>: its parts, filled in when the
        /// literal is evaluated. Null for 'single quotes', which are kept as written, and for text with nothing to fill in.
        /// </summary>
        public Template Template { get; internal set; }

        public override IEnumerable<ExprNode> Children =>
            Template == null ? Array.Empty<ExprNode>() : Template.Expressions.Select(s => s.Node).Where(n => n != null);
    }

    /// <summary>A scope lookup written as <c>$name</c> or <c>$.name</c>.</summary>
    public sealed class VariableNode : ExprNode
    {
        public string Name { get; internal set; }
        public TextSpan NameSpan => TextSpan.FromBounds(Math.Max(Span.Start, Span.End - Name.Length), Span.End);
    }

    /// <summary>A bare identifier: a function name in <c>|&gt; slugify()</c>, an import alias, or <c>_</c>.</summary>
    public sealed class IdentifierNode : ExprNode
    {
        public string Name { get; internal set; }
    }

    public sealed class ArgumentNode : ExprNode
    {
        /// <summary>The name of a named argument (<c>system: '...'</c>), or null.</summary>
        public string Name { get; internal set; }

        public TextSpan NameSpan { get; internal set; }
        public ExprNode Value { get; internal set; }

        /// <summary>True for a bare flag in a directive's options, <c>once</c> or <c>not once</c>: its value is true or false.</summary>
        public bool Flag { get; internal set; }
        public override IEnumerable<ExprNode> Children => new[] { Value };
    }

    /// <summary>The parenthesised argument list of a call, with its span for signature help.</summary>
    public sealed class ArgumentList
    {
        public List<ArgumentNode> Arguments { get; } = new List<ArgumentNode>();

        /// <summary>From '(' to ')' inclusive (to the end of input if unclosed).</summary>
        public TextSpan Span { get; internal set; }

        public bool Closed { get; internal set; }
    }

    /// <summary><c>@name(args)</c>: a built-in command or a <c>&lt;fn&gt;</c> function.</summary>
    public sealed class CommandCallNode : ExprNode
    {
        public string Name { get; internal set; }

        /// <summary>The span of <c>@name</c>.</summary>
        public TextSpan NameSpan { get; internal set; }

        /// <summary>Null for a function reference without parentheses (<c>$people-&gt;map(@greet)</c>).</summary>
        public ArgumentList ArgumentList { get; internal set; }

        public IReadOnlyList<ArgumentNode> Arguments => (IReadOnlyList<ArgumentNode>)ArgumentList?.Arguments ?? Array.Empty<ArgumentNode>();
        public override IEnumerable<ExprNode> Children => Arguments;
    }

    /// <summary><c>target-&gt;name(args)</c>.</summary>
    public sealed class MethodCallNode : ExprNode
    {
        public ExprNode Target { get; internal set; }
        public string Name { get; internal set; }
        public TextSpan NameSpan { get; internal set; }
        public ArgumentList ArgumentList { get; internal set; }
        public IReadOnlyList<ArgumentNode> Arguments => (IReadOnlyList<ArgumentNode>)ArgumentList?.Arguments ?? Array.Empty<ArgumentNode>();
        public override IEnumerable<ExprNode> Children => new[] { Target }.Concat(Arguments);
    }

    /// <summary><c>callee(args)</c>, where the callee is a bare name (<c>filter(...)</c> after a pipe), a member (<c>str.slugify()</c>) or a value.</summary>
    public sealed class CallNode : ExprNode
    {
        public ExprNode Callee { get; internal set; }
        public ArgumentList ArgumentList { get; internal set; }
        public IReadOnlyList<ArgumentNode> Arguments => ArgumentList.Arguments;
        public override IEnumerable<ExprNode> Children => new[] { Callee }.Concat(Arguments);
    }

    /// <summary><c>target.name</c> or <c>target?.name</c>.</summary>
    public sealed class MemberNode : ExprNode
    {
        public ExprNode Target { get; internal set; }
        public string Name { get; internal set; }
        public TextSpan NameSpan { get; internal set; }
        public bool NullSafe { get; internal set; }
        public override IEnumerable<ExprNode> Children => new[] { Target };

        /// <summary><c>posts.tags</c> when this is bare names joined by dots (no variable, call or <c>?.</c>), for a parameter that reads names; otherwise null.</summary>
        public string DottedName
        {
            get
            {
                if (NullSafe) return null;
                string left = Target is IdentifierNode id && id.Name != "_" ? id.Name : (Target as MemberNode)?.DottedName;
                return left == null ? null : left + "." + Name;
            }
        }
    }

    /// <summary><c>target[index]</c>.</summary>
    public sealed class IndexNode : ExprNode
    {
        public ExprNode Target { get; internal set; }
        public ExprNode Index { get; internal set; }
        public override IEnumerable<ExprNode> Children => new[] { Target, Index };
    }

    /// <summary><c>value as Type</c>, using the same target type as a typed declaration.</summary>
    public sealed class CastNode : ExprNode
    {
        public ExprNode Value { get; internal set; }
        public string TypeName { get; internal set; }
        public TextSpan TypeSpan { get; internal set; }
        public TextSpan OperatorSpan { get; internal set; }
        public override IEnumerable<ExprNode> Children => new[] { Value };
    }

    public sealed class UnaryNode : ExprNode
    {
        /// <summary><c>-</c>, <c>+</c> or <c>not</c>.</summary>
        public string Operator { get; internal set; }

        public ExprNode Operand { get; internal set; }
        public override IEnumerable<ExprNode> Children => new[] { Operand };
    }

    /// <summary>
    /// <c>0 &lt;= $score &lt; 100</c>: comparisons that all point one way, read as in maths. Each value in the middle is
    /// worked out once, and the chain stops at the first comparison that is false.
    /// </summary>
    public sealed class ChainNode : ExprNode
    {
        /// <summary>The values, left to right: one more than there are comparisons.</summary>
        public List<ExprNode> Operands { get; } = new List<ExprNode>();

        /// <summary>
        /// Each comparison as its own node: <c>0 &lt;= $score</c>, then <c>$score &lt; 100</c>. Neighbours share the
        /// operand between them, so the checks that read a comparison read these, and nothing is visited twice.
        /// </summary>
        public List<BinaryNode> Links { get; } = new List<BinaryNode>();

        public override IEnumerable<ExprNode> Children => Operands;
    }

    public sealed class BinaryNode : ExprNode
    {
        /// <summary>The operator in its canonical form: word operators are normalised (<c>eq</c> → <c>==</c>, <c>lt</c> → <c>&lt;</c>...).</summary>
        public string Operator { get; internal set; }

        /// <summary>The operator as written.</summary>
        public string OperatorText { get; internal set; }

        public TextSpan OperatorSpan { get; internal set; }
        public ExprNode Left { get; internal set; }
        public ExprNode Right { get; internal set; }
        public override IEnumerable<ExprNode> Children => new[] { Left, Right };
    }

    public sealed class CatchExpressionNode : ExprNode
    {
        public ExprNode Protected { get; internal set; }
        public ExprNode Fallback { get; internal set; }
        public string ErrorType { get; internal set; }
        public TextSpan ErrorTypeSpan { get; internal set; }
        public string Binding { get; internal set; } = "err";
        public TextSpan BindingSpan { get; internal set; }
        public override IEnumerable<ExprNode> Children => new[] { Protected, Fallback };
    }

    /// <summary>
    /// <c>try each $label |&gt; NumberEntry, MultiplierEntry, _ =&gt; fallback</c>: calls each item with the value, in order,
    /// and gives back the first result. An item the value doesn't fit (a Shape or Validation error) passes it on to the
    /// next; any other error goes on up. <see cref="Fallback"/>, the <c>_ =&gt;</c> line, is the value when none fits.
    /// </summary>
    public sealed class TryEachNode : ExprNode
    {
        public ExprNode Subject { get; internal set; }
        public List<ExprNode> Items { get; } = new List<ExprNode>();
        public ExprNode Fallback { get; internal set; }
        public override IEnumerable<ExprNode> Children => new[] { Subject }.Concat(Items).Concat(Fallback != null ? new[] { Fallback } : Array.Empty<ExprNode>());
    }

    /// <summary>
    /// <c>throw</c> where a value goes: <c>_ =&gt; throw Validation "Unknown button"</c>, <c>$user ?? throw NotFound(id: $id)</c>.
    /// It never gives a value, so it fits any type. The forms are the throw statement's: a type and a message
    /// (<see cref="ErrorType"/>, <see cref="Message"/>), a message alone, an error value (<c>NotFound(id: 1)</c>,
    /// <c>$err</c>) in <see cref="Value"/>, or nothing at all to rethrow the error a catch is handling.
    /// </summary>
    public sealed class ThrowNode : ExprNode
    {
        public string ErrorType { get; internal set; }
        public TextSpan ErrorTypeSpan { get; internal set; }
        public ExprNode Message { get; internal set; }
        public ExprNode Value { get; internal set; }
        public override IEnumerable<ExprNode> Children => new[] { Message, Value };
    }

    public sealed class ConditionalNode : ExprNode
    {
        public ExprNode Condition { get; internal set; }
        public ExprNode WhenTrue { get; internal set; }
        public ExprNode WhenFalse { get; internal set; }
        public override IEnumerable<ExprNode> Children => new[] { Condition, WhenTrue, WhenFalse };
    }

    /// <summary><c>left |&gt; right</c>: calls right with left as its first argument.</summary>
    public sealed class PipeNode : ExprNode
    {
        public ExprNode Left { get; internal set; }
        public ExprNode Right { get; internal set; }
        public override IEnumerable<ExprNode> Children => new[] { Left, Right };
    }

    public sealed class ParameterNode : ExprNode
    {
        public string Name { get; internal set; }

        /// <summary>The type written after the name, <c>fn(n: int) =&gt; ...</c>, as written; null when there is none.</summary>
        public string Type { get; internal set; }

        /// <summary>Where <see cref="Type"/> is written.</summary>
        public TextSpan TypeSpan { get; internal set; }
    }

    /// <summary><c>fn(a, b) =&gt; body</c>.</summary>
    public sealed class LambdaNode : ExprNode
    {
        public List<ParameterNode> Parameters { get; } = new List<ParameterNode>();
        public ExprNode Body { get; internal set; }

        /// <summary>True for a short function such as <c>.price</c> or <c>->trim()</c>, whose one parameter has no name in the source.</summary>
        public bool ItemShorthand { get; internal set; }

        /// <summary>
        /// For <c>.name</c> (a short function that starts with a dot), the name: a member of whatever the place it is
        /// written expects. In a function slot (<c>->map(.name)</c>) it reads each item's field; in a typed slot
        /// (<c>color: .red</c>) it is that type's member; inside a type's method it is the record's own field or method
        /// (<c>.title</c> for <c>$this.title</c>). Null for any other function, <c>->trim()</c> included.
        /// </summary>
        public string DotName { get; internal set; }

        /// <summary>The span of <see cref="DotName"/> in the source, after the dot.</summary>
        public TextSpan DotNameSpan { get; internal set; }

        /// <summary>True when the whole function is <c>.name</c> and nothing after it, so it can stand for a single word.</summary>
        public bool IsBareDot => DotName != null && Body is MemberNode { Target: VariableNode { Name: ExpressionParser.ItemParameter } };

        /// <summary>True for <c>fn(n) { statements }</c>, whose body is a <see cref="FunctionBlockNode"/>.</summary>
        public bool IsBlock => Body is FunctionBlockNode;

        public override IEnumerable<ExprNode> Children => Parameters.Cast<ExprNode>().Append(Body);
    }

    /// <summary>
    /// The <c>{ ... }</c> of a block function, <c>fn(n) { doubled = $n * 2; return $doubled }</c>: the body of its
    /// <see cref="LambdaNode"/>. Its statements are read by the .kscript parser into
    /// <see cref="Markup.MarkupDocument.FunctionBlocks"/>, found by the source offset of this node's <c>{</c>.
    /// </summary>
    public sealed class FunctionBlockNode : ExprNode
    {
    }

    public sealed class ListNode : ExprNode
    {
        public List<ExprNode> Items { get; } = new List<ExprNode>();
        public override IEnumerable<ExprNode> Children => Items;
    }

    public sealed class MapEntryNode : ExprNode
    {
        public string Key { get; internal set; }
        public TextSpan KeySpan { get; internal set; }
        public ExprNode Value { get; internal set; }
        public override IEnumerable<ExprNode> Children => new[] { Value };
    }

    public sealed class MapNode : ExprNode
    {
        public List<MapEntryNode> Entries { get; } = new List<MapEntryNode>();
        public override IEnumerable<ExprNode> Children => Entries;
    }

    /// <summary><c>start..end</c> or <c>start..end step n</c> (end exclusive).</summary>
    public sealed class RangeNode : ExprNode
    {
        public ExprNode Start { get; internal set; }
        public ExprNode End { get; internal set; }
        public ExprNode Step { get; internal set; }

        /// <summary>True for <c>1..=10</c>, which stops on the end when a step lands on it; false for <c>0..10</c>.</summary>
        public bool Inclusive { get; internal set; }

        /// <summary>Where <c>..</c> or <c>..=</c> is written.</summary>
        public TextSpan OperatorSpan { get; internal set; }

        public override IEnumerable<ExprNode> Children => new[] { Start, End, Step };
    }

    /// <summary>One arm of a match: <c>1, 2 =&gt; result</c>, <c>_ when $n &gt; 9 =&gt; result</c> or <c>_ =&gt; result</c>.</summary>
    public sealed class MatchArmNode : ExprNode
    {
        /// <summary>The values the arm matches (<c>1, 2 =&gt;</c>); empty for <c>_</c>, which matches anything.</summary>
        public List<ExprNode> Patterns { get; } = new List<ExprNode>();

        /// <summary>The test after <c>when</c>, which must also hold; null if the arm has none.</summary>
        public ExprNode Guard { get; internal set; }

        public ExprNode Result { get; internal set; }
        public override IEnumerable<ExprNode> Children => Patterns.Append(Guard).Append(Result);
    }

    /// <summary><c>match subject { pattern =&gt; result, a, b =&gt; result, _ =&gt; fallback }</c>.</summary>
    public sealed class MatchNode : ExprNode
    {
        public ExprNode Subject { get; internal set; }
        public List<MatchArmNode> Arms { get; } = new List<MatchArmNode>();
        public override IEnumerable<ExprNode> Children => new[] { Subject }.Concat(Arms);
    }

    /// <summary><c>x = 3</c>, <c>$total += $price</c>. Only valid as a statement.</summary>
    public sealed class AssignmentNode : ExprNode
    {
        /// <summary>The variable being assigned (with or without <c>$</c> in the source).</summary>
        public string Name { get; internal set; }

        public TextSpan NameSpan { get; internal set; }

        /// <summary>The full target, which may include <c>.field</c> or <c>[index]</c> parts.</summary>
        public ExprNode Target { get; internal set; }

        public string Operator { get; internal set; }
        public ExprNode Value { get; internal set; }
        public override IEnumerable<ExprNode> Children => new[] { Target, Value };
    }

    /// <summary>A placeholder where the parser could not read an expression.</summary>
    public sealed class ErrorNode : ExprNode
    {
    }

    public sealed class SyntaxError
    {
        public SyntaxError(TextSpan span, Wording message, string code = DiagnosticCodes.ExpressionSyntax)
        {
            Span = span;
            Words = message;
            Code = code;
        }

        public TextSpan Span { get; }

        /// <summary>The message as an XML script reads it.</summary>
        public string Message => Words?.Xml;

        /// <summary>The message for either form of script: an expression doesn't know which file it is in.</summary>
        public Wording Words { get; }
        public string Code { get; }

        /// <summary>True when the fix is to remove the text at <see cref="Span"/>, such as a comma out of place.</summary>
        public bool RemovesText { get; init; }

        /// <summary>A fix that replaces the text at <see cref="Span"/>, such as joining <c>* *</c> into <c>**</c>; or null.</summary>
        public SyntaxFix Fix { get; init; }

        public override string ToString() => $"{Span}: {Message}";
    }

    /// <summary>A quick fix a syntax error carries: replace the error's text with <paramref name="Text"/>.</summary>
    public sealed record SyntaxFix(string Title, string Text);

    /// <summary>The result of parsing one expression or statement list.</summary>
    public sealed class ParseResult
    {
        public ParseResult(string text, List<ExprNode> nodes, List<SyntaxError> errors)
        {
            Text = text;
            Nodes = nodes;
            Errors = errors;
        }

        public string Text { get; }

        /// <summary>One node for an expression; one per statement for a statement list.</summary>
        public List<ExprNode> Nodes { get; }

        public ExprNode Root => Nodes.Count > 0 ? Nodes[0] : null;
        public List<SyntaxError> Errors { get; }
        public bool Success => Errors.Count == 0;
    }
}

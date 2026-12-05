namespace KScript.Syntax.Grammar
{
    /// <summary>What a .kscript statement word starts.</summary>
    public enum StatementKind
    {
        /// <summary>Control flow: <c>if</c>, <c>for</c>, <c>return</c>, <c>break</c>.</summary>
        Flow,

        /// <summary>A part that follows another statement's closing brace: <c>elif</c>, <c>else</c>, <c>catch</c>, <c>finally</c>.</summary>
        Continuation,

        /// <summary>A declaration: <c>fn</c>, <c>type</c>, <c>const</c>, <c>import</c>.</summary>
        Declaration,

        /// <summary>A statement that only gives a value somewhere: <c>echo</c>.</summary>
        Value,
    }

    /// <summary>What comes straight after a statement word.</summary>
    public enum StatementFollows
    {
        /// <summary>A name, a block or nothing: <c>fn name</c>, <c>try {</c>, <c>break</c>.</summary>
        Other,

        /// <summary>A value that runs to the end of the statement, which may be a map: <c>return { a: 1 }</c>.</summary>
        Value,

        /// <summary>A condition or subject that a block follows: <c>if $ready {</c>, <c>match $n {</c>.</summary>
        Condition,
    }

    /// <summary>One word that starts a statement in a .kscript file.</summary>
    public sealed record Statement(string Word, StatementKind Kind)
    {
        /// <summary>For a continuation, the statement whose closing brace it follows.</summary>
        public string ContinuesAfter { get; init; }

        public StatementFollows Follows { get; init; }

        /// <summary>An expression starts straight after the word, so a <c>/</c> there opens a regex.</summary>
        public bool ExpressionFollows => Follows != StatementFollows.Other;

        /// <summary>The statement declares a type (or adds to one) named after the word: <c>type Repo</c>, <c>policy for Post</c>.</summary>
        public bool DeclaresType { get; init; }

        /// <summary>The editor snippet that writes the statement.</summary>
        public string Snippet { get; init; }

        /// <summary>How the statement is written, for hover and the docs.</summary>
        public string Help { get; init; }

        /// <summary>A short form for the docs' element list, when the element is written another way than its name.</summary>
        public string CodeForm { get; init; }
    }

    /// <summary>
    /// The words and symbols of a .kscript file, as data. The parser, lexer, formatter, completion, help and docs
    /// read these tables, and the editor grammar is checked against them, so a word is added in one place.
    /// </summary>
    /// <summary>How a model setting is written: text (<c>table: people</c>), a flag that is on when written bare (<c>timestamps</c>), or a list of fields (<c>hidden: [password]</c>).</summary>
    public enum ModelSettingForm { Text, Flag, List }

    /// <summary>
    /// One of a model's settings. <paramref name="Inherited"/> settings pass from a mixin or parent model to the models
    /// that extend it.
    /// </summary>
    public sealed record ModelSetting(string Name, ModelSettingForm Form, bool Inherited = false);

    public static class Lexicon
    {
        private const StatementKind Flow = StatementKind.Flow;
        private const StatementKind Continuation = StatementKind.Continuation;
        private const StatementKind Declaration = StatementKind.Declaration;

        /// <summary>Every statement word, in the order the docs list them.</summary>
        public static IReadOnlyList<Statement> Statements { get; } = new[]
        {
            new Statement("import", Declaration)
            {
                Snippet = "import $0",
                Help = """Imports a package with `import KScript.IO`, or another script with `import "./helpers.kscript"`.""",
            },
            new Statement("strict", Declaration)
            {
                Snippet = "strict",
                Help = "Turns on strict types: every value needs a type the checker can prove, and a type mistake stops the script before it runs. Write `strict` at the top of the file, before anything but imports.",
            },
            new Statement("const", Declaration)
            {
                Snippet = "const \\$${1:name} = $0", CodeForm = "const $name = value",
                Help = "Defines a constant. Write `const limit = 10`.",
            },
            new Statement("echo", StatementKind.Value) { Follows = StatementFollows.Value, Snippet = "echo $0" },
            new Statement("if", Flow)
            {
                Follows = StatementFollows.Condition, Snippet = "if ${1:condition} {\n\t$0\n}",
                Help = "Runs a block when its condition is true. Write `if $ready { ... }`, or `if $ready => @start()` for one statement on the same line, followed by optional `elif condition { ... }` and `else { ... }` branches.",
            },
            new Statement("elif", Continuation)
            {
                ContinuesAfter = "if", Follows = StatementFollows.Condition, Snippet = "elif ${1:condition} {\n\t$0\n}",
                Help = "Tests another condition after an if or elif branch. Write `elif $ready { ... }`, or `elif $ready => @start()` for one statement.",
            },
            new Statement("else", Continuation)
            {
                ContinuesAfter = "if", Snippet = "else {\n\t$0\n}",
                Help = "Runs the fallback branch. Write `else { ... }` after an if, elif, or for block, or `else => @stop()` for one statement.",
            },
            new Statement("guard", Flow)
            {
                Follows = StatementFollows.Condition, Snippet = "guard ${1:condition} else {\n\t${2:return}\n}",
                Help = "Checks a precondition. Write `guard $ready else { return }`. The failure block leaves with return, throw, break, continue or exit.",
            },
            new Statement("while", Flow)
            {
                Follows = StatementFollows.Condition, Snippet = "while ${1:condition} {\n\t$0\n}",
                Help = "Repeats while its condition is true. Write `while $remaining > 0 { ... }`.",
            },
            new Statement("for", Flow)
            {
                Snippet = "for ${1:item} in ${2:\\$list} {\n\t$0\n}", CodeForm = "for item in list",
                Help = "Loops over values. Write `for item in $items { ... }`.",
            },
            new Statement("match", Flow)
            {
                Follows = StatementFollows.Condition, Snippet = "match ${1:\\$value} {\n\t$0\n}",
                Help = "Selects the first matching arm. Write `match $n { 0 => 'zero', _ => 'other' }`.",
            },
            new Statement("try", Flow)
            {
                Snippet = "try {\n\t$0\n} catch err {\n\t\n}",
                Help = "Runs statements with one or more error handlers and optional cleanup. Write `try { ... } catch Validation as err { ... }`.",
            },
            new Statement("catch", Continuation)
            {
                ContinuesAfter = "try", Snippet = "catch err {\n\t$0\n}", CodeForm = "catch err",
                Help = "Recovers from errors. Use `@load() catch Validation => $err.message` for a fallback value or append `catch Validation { return $err.message }` to a declaration. Omit the type to catch any error.",
            },
            new Statement("finally", Continuation)
            {
                ContinuesAfter = "try", Snippet = "finally {\n\t$0\n}",
                Help = "Runs cleanup after the try body and any catch. Append `finally { ... }` after the preceding block.",
            },
            new Statement("break", Flow) { Help = "Exits the enclosing loop. Write `break`." },
            new Statement("continue", Flow) { Help = "Starts the next iteration of the enclosing loop. Write `continue`." },
            new Statement("return", Flow)
            {
                Follows = StatementFollows.Value, Snippet = "return $0",
                Help = "Leaves the current function. Write `return $result` to send a value to the caller, or `return` to return null.",
            },
            new Statement("exit", Flow)
            {
                Follows = StatementFollows.Value,
                Help = "Stops the script. Write `exit 3` to set the process exit status or `exit` for status zero.",
            },
            new Statement("throw", Flow)
            {
                Follows = StatementFollows.Value, Snippet = "throw '$0'",
                Help = """Raises an error when the statement runs. Use `throw Validation "Invalid age"` for a message, or `throw Error(message: 'Oops', value: $age, cause: $original)` for named fields. To throw a payload map, write `throw $payload`. Inside a catch, bare `throw` rethrows the current error. Use `throw if condition { ... }` for a conditional throw.""",
            },
            new Statement("wait", Flow) { Follows = StatementFollows.Value },
            new Statement("fn", Declaration)
            {
                Snippet = "fn ${1:name}($2) {\n\t$0\n}",
                Help = """Declares a function. Write `fn greet(name: string) => "Hi {$name}"` or give it a statement body with braces. Call it with `@greet('Joan')`.""",
            },
            new Statement("override", Declaration),
            new Statement("type", Declaration)
            {
                DeclaresType = true, Snippet = "type ${1:Name} {\n\t${2:field}: ${3:string}\n}",
                Help = "Declares a type. Write `type Person { name: string }` for a record, or `type Key with [string] { min: 3 }` for a refinement.",
            },
            new Statement("model", Declaration)
            {
                DeclaresType = true,
                Help = "Declares a persisted record. Write `model Person(key: id) { id: int }`. Model options follow the name and fields go in the body.",
            },
            new Statement("enum", Declaration)
            {
                DeclaresType = true, Snippet = "enum ${1:Name} { ${2:a}, ${3:b} }",
                Help = "Declares a set of named values. Write `enum Size { small, large }`.",
            },
            new Statement("error", Declaration)
            {
                DeclaresType = true, Snippet = "error ${1:Name} {\n\t$0\n}",
                Help = "Declares an error type. Write `error InvalidAge extends Validation { age: int }`, then `throw InvalidAge(age: $age)`.",
            },
            new Statement("job", Declaration)
            {
                DeclaresType = true,
                Help = "Declares a background job. Put its fields and a `fn handle() { ... }` method inside `job SendMessage { ... }`.",
            },
            new Statement("extend", Declaration)
            {
                DeclaresType = true, Snippet = "extend ${1:string} {\n\tfn ${2:name}() => $0\n}",
                Help = "Adds methods to a type. Write `extend string { fn example() => $this }`.",
            },
            new Statement("event", Declaration)
            {
                DeclaresType = true, Snippet = "event ${1:OrderPlaced} {\n\t${2:order_id}: ${3:int}\n}",
                Help = "Declares an app event (KScript.Queue). Write `event OrderPlaced { order_id: int }`, then `@dispatch_event(OrderPlaced(order_id: 7))`.",
            },
            new Statement("listener", Declaration)
            {
                DeclaresType = true, Snippet = "listener for ${1:OrderPlaced} {\n\tfn ${2:send_receipt}(event: ${1:OrderPlaced}) {\n\t\t$0\n\t}\n}",
                Help = "Listens for an event (KScript.Queue). Write `listener for OrderPlaced { fn send_receipt(event: OrderPlaced) { } }`.",
            },
            new Statement("policy", Declaration)
            {
                DeclaresType = true, Snippet = "policy for ${1:Post} {\n\tfn ${2:update}(user: User, ${3:post}: ${1:Post}) => $0\n}",
                Help = "Says who may do what to a model's records. Write `policy for Post { fn update(user: User, post: Post) => $user.id == $post.author_id }`.",
            },
        };

        private static readonly Dictionary<string, Statement> ByWord = Statements.ToDictionary(s => s.Word, StringComparer.Ordinal);

        /// <summary>The statement a word starts, or null.</summary>
        public static Statement Statement(string word) => word != null && ByWord.TryGetValue(word, out Statement s) ? s : null;

        public static bool IsStatement(string word) => Statement(word) != null;

        /// <summary>Flow words inside a statement: <c>for x in</c>, <c>for x at i in</c>, the <c>when</c> of a match arm.</summary>
        public static IReadOnlyList<string> ClauseWords { get; } = new[] { "in", "at", "when" };

        /// <summary>
        /// Words inside a declaration's or statement's header that aren't statements of their own, with what each does
        /// and the docs entry its hover links to: the <c>with</c> of <c>type Percent with [int]</c>, <c>extends</c>,
        /// <c>override fn</c>, <c>private</c>, and the <c>in</c>/<c>at</c> of a for loop.
        /// </summary>
        public static IReadOnlyDictionary<string, (string Help, string Docs)> HeaderWords { get; } = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["with"] = ("Builds this type from others. `type Percent with [int] { min: 0 }` makes a native type of your own: an int that also follows the rules in its block (min:, max:, pattern:, validate:...). `type Admin with [User, Auditable]` joins record types, so it has all their fields.", "type"),
            ["extends"] = ("Builds on another declaration: an error extends the error type it is a kind of (`error Missing extends NotFound`), a model extends mixins (`extends Timestamps`), and a type extends a type whose method signatures it implements.", "type"),
            ["override"] = ("Replaces a method that already exists, such as one of a built-in type's methods in an extend block: `override fn format() => ...`.", "extend"),
            ["private"] = ("Only the type's own code can use this field or method: `private count: int`, `private fn tally() { }`.", "type"),
            ["in"] = ("Names the list a for loop goes through: `for item in $items { }`.", "for"),
            ["at"] = ("Names the position in a for loop, counted from 0: `for item at i in $items { }`.", "for"),
        };

        /// <summary>Every word the editor colours as control flow: the flow statements, their continuations and clause words.</summary>
        public static IEnumerable<string> FlowWords =>
            Statements.Where(s => s.Kind is StatementKind.Flow or StatementKind.Continuation).Select(s => s.Word).Concat(ClauseWords);

        /// <summary>Statements that follow another's closing brace on the same line: <c>} else {</c>.</summary>
        public static IReadOnlySet<string> ContinuationWords { get; } =
            Statements.Where(s => s.Kind == StatementKind.Continuation).Select(s => s.Word).ToHashSet(StringComparer.Ordinal);

        #region Continuations

        /// <summary>A line that ends with one of these carries on onto the next line.</summary>
        public static IReadOnlyList<string> TrailingContinuations { get; } = new[]
        {
            "|>", "->", "=>", "??", "==", "!=", ">=", "<=", "+", "-", "*", "/", "%", ",", "?", ":", "=", "<", ">", "..",
        };

        /// <summary>A line that starts with one of these continues the line before.</summary>
        public static IReadOnlyList<string> LeadingContinuations { get; } = new[] { "|>", "->", "??", "?.", "?", ":", "." };

        /// <summary>Words that carry a statement on at the end of a line or the start of the next.</summary>
        public static IReadOnlyList<string> WordContinuations { get; } = new[] { "and", "or", "not", "step", "in" };

        #endregion

        #region Values

        /// <summary>Word operators, which a value follows: logic, <c>in</c>, <c>step</c>, a match arm's <c>is</c> and <c>when</c>, and the XML comparison spellings.</summary>
        public static IReadOnlyList<string> OperatorWords { get; } = new[]
        {
            "and", "or", "not", "in", "step", "is", "when", "eq", "ne", "lt", "le", "gt", "ge",
        };

        /// <summary>
        /// Words after which a value starts, so a <c>/</c> opens a regex rather than dividing: the operator words and
        /// every statement that an expression follows.
        /// </summary>
        public static IReadOnlySet<string> ValueWords { get; } =
            OperatorWords.Concat(Statements.Where(s => s.ExpressionFollows).Select(s => s.Word)).ToHashSet(StringComparer.Ordinal);

        /// <summary>Words after which a <c>{</c> opens a map, not a block: <c>return { ok: true }</c>.</summary>
        public static IReadOnlySet<string> MapWords { get; } =
            OperatorWords.Concat(Statements.Where(s => s.Follows == StatementFollows.Value).Select(s => s.Word)).ToHashSet(StringComparer.Ordinal);

        /// <summary>True when a value can start after <paramref name="c"/>, so a <c>/</c> after it opens a regex.</summary>
        public static bool RegexCanFollow(char c) =>
            c is '\n' or '=' or '(' or ',' or ':' or '[' or '{' or '!' or '&' or '|' or '?' or ';' or '>' or '<' or '+' or '-' or '*' or '%';

        #endregion

        #region Literals

        /// <summary>The units a duration literal may use (<c>30s</c>, <c>1h30m</c>), with their length in seconds.</summary>
        public static IReadOnlyList<(string Unit, double Seconds)> DurationUnits { get; } = new[]
        {
            ("w", 604800d), ("d", 86400d), ("h", 3600d), ("min", 60d), ("m", 60d), ("s", 1d), ("ms", 0.001),
        };

        /// <summary>
        /// The calendar units a duration literal may use (<c>1y</c>, <c>5y10mo</c>), in months. A month or a year has no
        /// fixed length, so they move dates by the calendar and can't be used where a fixed length is needed.
        /// </summary>
        public static IReadOnlyList<(string Unit, int Months)> CalendarUnits { get; } = new[] { ("y", 12), ("mo", 1) };

        /// <summary>Every unit word a duration literal may use: <see cref="CalendarUnits"/> and <see cref="DurationUnits"/>.</summary>
        public static IReadOnlyList<string> DurationUnitWords { get; } = CalendarUnits.Select(u => u.Unit).Concat(DurationUnits.Select(u => u.Unit)).ToArray();

        /// <summary>
        /// A model's settings besides its fields (KScript.Data's <c>model</c> attributes, checked against this table when
        /// the package registers): written as lines of its block (<c>table: people</c>, <c>unique: [email]</c>) or as
        /// options (<c>model User(timestamps, unique: [email])</c>). In a model, a line starting with one is always a
        /// setting. The parser, the converter, KScript.Data and the agent docs all read this one table.
        /// </summary>
        public static IReadOnlyList<ModelSetting> ModelSettings { get; } = new ModelSetting[]
        {
            new("table", ModelSettingForm.Text),
            new("connection", ModelSettingForm.Text),
            new("key", ModelSettingForm.Text, Inherited: true),
            new("timestamps", ModelSettingForm.Flag, Inherited: true),
            new("soft_deletes", ModelSettingForm.Flag, Inherited: true),
            new("unique", ModelSettingForm.List, Inherited: true),
            new("index", ModelSettingForm.List, Inherited: true),
            new("hidden", ModelSettingForm.List, Inherited: true),
            new("guarded", ModelSettingForm.List, Inherited: true),
            new("mixin", ModelSettingForm.Flag),
            new("auto_create", ModelSettingForm.Flag),
        };

        /// <summary>The names of <see cref="ModelSettings"/>, in order.</summary>
        public static IReadOnlyList<string> ModelSettingNames { get; } = ModelSettings.Select(s => s.Name).ToArray();

        /// <summary>The model setting with this name, or null.</summary>
        public static ModelSetting ModelSetting(string name) => ModelSettings.FirstOrDefault(s => s.Name == name);

        /// <summary>Rules every type can have, as attributes of a type or field and as type arguments: <c>string(min: 3)</c>.</summary>
        public static IReadOnlyList<string> TypeRuleAttributes { get; } = new[] { "min", "max", "pattern", "one_of", "not" };

        /// <summary>
        /// Rules a type body gives as code: <c>validate: ...</c>, <c>normalize: ...</c>, <c>parse: ...</c>, and
        /// <c>value: ...</c>, what a value of a type made from one other type reads as once its rules have passed.
        /// </summary>
        public static IReadOnlyList<string> TypeRuleMethods { get; } = new[] { "validate", "normalize", "value", "parse" };

        /// <summary>
        /// Rules only a type's own declaration has, never a type argument: <c>factory: try each $value |&gt; NumberEntry, MultiplierEntry</c>
        /// (see <see cref="KScript.Metadata.TypeFactory"/>).
        /// </summary>
        public static IReadOnlyList<string> TypeDeclarationRules { get; } = new[] { KScript.Metadata.TypeFactory.Rule };

        /// <summary>Every word a rule line in a type body starts with.</summary>
        public static IReadOnlyList<string> TypeRuleWords { get; } = TypeRuleAttributes.Concat(TypeDeclarationRules).Concat(TypeRuleMethods).ToArray();

        /// <summary>Well-known languages of a fenced block (<c>```sql</c>), suggested at the fence header.</summary>
        public static IReadOnlyList<string> FenceLanguages { get; } = new[]
        {
            "text", "sql", "html", "css", "js", "javascript", "json", "md", "markdown", "latex", "tex", "yaml", "yml", "xml",
            "string", "kscript", "scss", "ks.css", "ks.scss", "ts", "typescript", "jsonc", "ps1", "csv",
        };

        /// <summary>Fence languages that are plain text, which the editor shows without another language's colours.</summary>
        public static IReadOnlyList<string> PlainFenceLanguages { get; } = new[] { "text", "string", "csv" };

        #endregion
    }
}

using KScript.Syntax.Text;

namespace KScript.Syntax
{
    public enum DiagnosticSeverity
    {
        Error = 1,
        Warning = 2,
        Information = 3,
        Hint = 4,
    }

    /// <summary>A replacement of a span of the document.</summary>
    public sealed class TextChange
    {
        public TextChange(TextSpan span, string newText)
        {
            Span = span;
            NewText = newText;
        }

        public TextSpan Span { get; }
        public string NewText { get; }
    }

    /// <summary>What a fix does to a file other than the one it is offered in.</summary>
    public enum FileChangeKind
    {
        /// <summary>Makes a new file with <see cref="FileChange.Contents"/>.</summary>
        Create,

        /// <summary>Changes an existing file: <see cref="FileChange.Changes"/> are spans of its text.</summary>
        Edit,

        /// <summary>Moves a file to <see cref="FileChange.NewPath"/>.</summary>
        Rename,
    }

    /// <summary>A file a fix makes, changes or moves, by its full path.</summary>
    public sealed class FileChange
    {
        private FileChange(FileChangeKind kind, string path)
        {
            Kind = kind;
            Path = path;
        }

        public FileChangeKind Kind { get; }
        public string Path { get; }
        public string NewPath { get; private init; }
        public string Contents { get; private init; }
        public IReadOnlyList<TextChange> Changes { get; private init; } = Array.Empty<TextChange>();

        public static FileChange Create(string path, string contents) => new FileChange(FileChangeKind.Create, path) { Contents = contents };

        public static FileChange Edit(string path, params TextChange[] changes) => new FileChange(FileChangeKind.Edit, path) { Changes = changes };

        public static FileChange Rename(string path, string newPath) => new FileChange(FileChangeKind.Rename, path) { NewPath = newPath };

        public override string ToString() => Kind == FileChangeKind.Rename ? $"{Kind} {Path} -> {NewPath}" : $"{Kind} {Path}";
    }

    /// <summary>A one-click fix offered for a diagnostic.</summary>
    public sealed class QuickFix
    {
        public QuickFix(string title, params TextChange[] changes)
        {
            Title = title;
            Changes = changes;
        }

        public string Title { get; }

        /// <summary>The changes to the document the fix is offered in.</summary>
        public IReadOnlyList<TextChange> Changes { get; }

        /// <summary>The other files the fix makes, changes or moves, applied before <see cref="Changes"/>.</summary>
        public IReadOnlyList<FileChange> Files { get; init; } = Array.Empty<FileChange>();

        /// <summary>
        /// The declaration the fix moves to the file it creates, or null. The editor also imports that file in
        /// the other files that use the name.
        /// </summary>
        public string Moves { get; init; }
    }

    /// <summary>A problem found in a document.</summary>
    public sealed class Diagnostic
    {
        public Diagnostic(TextSpan span, DiagnosticSeverity severity, string code, string message, IReadOnlyList<QuickFix> fixes = null)
        {
            Span = span;
            Severity = severity;
            Code = code;
            Message = message;
            Fixes = fixes ?? Array.Empty<QuickFix>();
        }

        public TextSpan Span { get; }
        public DiagnosticSeverity Severity { get; }

        /// <summary>A stable identifier, such as <c>KS1001</c>, listed in <see cref="DiagnosticCodes"/>.</summary>
        public string Code { get; }

        public string Message { get; }
        public IReadOnlyList<QuickFix> Fixes { get; }

        /// <summary>
        /// True for a type error in a strict file: the script doesn't run with it, so no lint setting turns it off or
        /// makes it a warning.
        /// </summary>
        public bool Strict { get; init; }

        public override string ToString() => $"{Severity} {Code} {Span}: {Message}";
    }

    /// <summary>Diagnostic codes. KS1xxx are markup, KS2xxx expressions, KS3xxx elements, KS4xxx names, KS5xxx calls and KS6xxx style.</summary>
    public static class DiagnosticCodes
    {
        private static readonly HashSet<string> BuiltInCodes = typeof(DiagnosticCodes).GetFields()
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue())
            .ToHashSet(StringComparer.Ordinal);

        public const string MarkupSyntax = "KS1001";
        public const string MismatchedEndTag = "KS1002";
        public const string UnclosedElement = "KS1003";
        public const string InvalidAttribute = "KS1004";
        public const string DuplicateAttribute = "KS1005";
        public const string InvalidToolingRule = "KS1006";

        public const string ExpressionSyntax = "KS2001";
        public const string AssignmentNotAllowed = "KS2002";
        public const string StatementSyntax = "KS2003";
        public const string BareIdentifier = "KS2004";

        /// <summary>A 'single quoted' string that holds <c>$name</c> or <c>{ }</c>: single quotes keep text as written, double quotes fill it in.</summary>
        public const string TextNotFilledIn = "KS2005";

        /// <summary>A fn printed or filled into text as it is (<c>echo fn(a, b) =&gt; $a * $b |&gt; call(6, 7)</c>): nothing calls it, so its own code is printed.</summary>
        public const string FunctionNotCalled = "KS2006";

        public const string UnknownElement = "KS3001";
        public const string RetiredElement = "KS3002";
        public const string UnknownAttribute = "KS3003";
        public const string RetiredAttribute = "KS3004";
        public const string MissingAttribute = "KS3005";
        public const string InvalidAttributeValue = "KS3006";
        public const string MisplacedElement = "KS3007";
        public const string StrayText = "KS3008";
        public const string MissingImport = "KS3009";
        public const string UnknownPackage = "KS3010";

        /// <summary>An import that leads back to the script that makes it: imports can't go round in a circle.</summary>
        public const string ImportCycle = "KS3011";

        /// <summary>An import of a script file that isn't there: running the script stops on it.</summary>
        public const string ImportNotFound = "KS3012";

        public const string UndefinedVariable = "KS4001";
        public const string SetUndeclared = "KS4002";
        public const string AssignConst = "KS4003";
        public const string DuplicateDeclaration = "KS4004";
        public const string UndefinedFunction = "KS4005";
        public const string RetiredSigil = "KS4006";
        public const string DocParameter = "KS4007";
        public const string Deprecated = "KS4008";

        public const string UnknownCommand = "KS5001";
        public const string RetiredCommand = "KS5002";
        public const string UnknownMethod = "KS5003";
        public const string ArgumentCount = "KS5004";
        public const string TypeMismatch = "KS5005";
        /// <summary>An element or command the catalog describes but no package runs yet (render, on, @dom).</summary>
        public const string PlannedFeature = "KS5006";
        public const string UnknownParameter = "KS5007";
        public const string NamedArgument = "KS5008";
        public const string InvalidArgumentValue = "KS5009";
        public const string UnknownField = "KS5010";
        /// <summary>A catch, throw or extends that names an error type nobody declared.</summary>
        public const string UnknownErrorType = "KS5011";

        /// <summary>A literal that can't be the type it is written for: a bad email, an Age of 200, a word not in an enum.</summary>
        public const string InvalidTypedValue = "KS5012";

        /// <summary>A KScript.Data query, create or update that names a column the model doesn't have, or @db() a table nothing makes.</summary>
        public const string UnknownColumn = "KS5013";

        /// <summary>A model whose table the migrations don't make as it is now: kscript db diff writes the migration.</summary>
        public const string ModelDrift = "KS5014";

        /// <summary>Two visible text refinements declare the same pattern for unquoted literals.</summary>
        public const string DuplicateLiteralPattern = "KS5015";

        /// <summary>A script statement can let a known error escape its outermost calling code.</summary>
        public const string UnhandledError = "KS5016";

        /// <summary>@inject() takes a record of a model that has a policy without asking the policy.</summary>
        public const string UncheckedInjection = "KS5017";

        /// <summary>A field read or a method called on a value that may be null (<c>: Repo?</c>), with nothing checking it first.</summary>
        public const string MaybeNull = "KS5018";

        /// <summary>A script's top-level code calls its entry function (<c>@main()</c>), which runs by itself afterwards: it would run twice.</summary>
        public const string EntryFunctionCalled = "KS5019";

        /// <summary>In a strict file: a value whose type the checker can't prove.</summary>
        public const string UnprovenType = "KS5020";

        /// <summary>An else or elif in a script, where an early return, continue or break reads better.</summary>
        public const string PreferEarlyExit = "KS6001";

        /// <summary>A function that nothing calls: not its own file, and not any file in the project that imports it.</summary>
        public const string UnusedFunction = "KS6002";

        /// <summary>A variable or constant whose value is never read.</summary>
        public const string UnusedVariable = "KS6003";

        /// <summary>A function or lambda parameter the body never reads.</summary>
        public const string UnusedParameter = "KS6004";

        /// <summary>An import (a script, a name from one, or a package) that nothing uses.</summary>
        public const string UnusedImport = "KS6005";

        /// <summary>A list of names written as one string in a .kscript file (<c>use: "log, cors"</c>) rather than an array (<c>use: [log, cors]</c>).</summary>
        public const string PreferArrayList = "KS6006";

        /// <summary>A function parameter with no type and no default: <c>fn cached(key)</c> rather than <c>fn cached(key: string)</c>.</summary>
        public const string MissingParameterType = "KS6007";

        /// <summary>A script in a project that declares more than one type, model, enum or error type: each goes in its own file.</summary>
        public const string OneTypePerFile = "KS6008";

        /// <summary>Text given to a .kscript argument as a bare word; text goes in quotes: <c>title: "Report"</c>.</summary>
        public const string QuoteText = "KS6009";

        /// <summary>An assignment or lambda parameter written with <c>$</c>; names are declared bare: <c>total = 3</c>, <c>fn(n) =&gt; $n * 2</c>.</summary>
        public const string BareDeclaration = "KS6010";

        /// <summary>yes/no (or on/off) in a .kscript file; booleans are <c>true</c> and <c>false</c>.</summary>
        public const string BoolWords = "KS6011";

        /// <summary>A second spelling the parser accepts: <c>else if</c>, <c>key = value</c> in arguments, <c>catch A, B</c>, <c>lt</c>/<c>gt</c> for comparisons in .kscript.</summary>
        public const string OneSpelling = "KS6012";

        /// <summary>A name that doesn't follow the naming rules: snake_case for functions, variables, fields and arguments; PascalCase for types.</summary>
        public const string NamingStyle = "KS6013";

        /// <summary>A type name written with <c>$</c> (<c>$Repo</c>), or an optional field marked on its type (<c>age: int?</c>) rather than its name.</summary>
        public const string TypeForm = "KS6014";

        /// <summary>A length of time written without its unit (<c>timeout: 30</c>) or in quotes (<c>ttl: '10m'</c>); a duration is <c>30s</c>.</summary>
        public const string DurationUnit = "KS6018";

        /// <summary>A reference in a .kscript double-quoted string should be enclosed in interpolation braces.</summary>
        public const string BareStringInterpolation = "KS6019";

        /// <summary>Text in "double quotes" with nothing in it to fill in; text kept as written goes in 'single quotes'.</summary>
        public const string PlainTextQuotes = "KS6020";

        /// <summary><c>($hour + 24) % 24</c>, the old way to wrap a number round, which <c>$hour %% 24</c> does.</summary>
        public const string PreferWrapAround = "KS6021";

        /// <summary><c>$minutes // 60</c>: a comment that holds only a number or a variable, straight after a value. Whole-number division is <c>~/</c>.</summary>
        public const string CommentedDivision = "KS6022";

        /// <summary><c>-2 ** 2</c>: the power is worked out before the minus, so it is -4. Brackets say which is meant.</summary>
        public const string MinusBeforePower = "KS6023";

        /// <summary><c>header: false</c>: a yes/no option given true or false by name is written as a flag, <c>not header</c>.</summary>
        public const string FlagValue = "KS6024";

        /// <summary>A mask's symbols entry that maps a character to itself (<c>'#': '#'</c>): every character already matches itself.</summary>
        public const string MaskSymbolItself = "KS6025";

        /// <summary>A mask's symbols entry for a character its layout doesn't use.</summary>
        public const string UnusedMaskSymbol = "KS6026";

        /// <summary>Where a code is explained: its section of docs/errors.md.</summary>
        public static string HelpUrl(string code) =>
            "https://github.com/kylepantall/kscript/blob/master/docs/errors.md#" + (code ?? string.Empty).ToLowerInvariant();

        public static bool IsBuiltIn(string code) => BuiltInCodes.Contains(code);

        /// <summary>
        /// True for the unused-code rules (KS6002-KS6005, KS6026). Editors show their code faded, as unnecessary, as well as
        /// (or instead of) underlining it.
        /// </summary>
        public static bool IsUnnecessary(string code) =>
            code == UnusedFunction || code == UnusedVariable || code == UnusedParameter || code == UnusedImport || code == UnusedMaskSymbol;
    }
}

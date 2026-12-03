using KScript.Language.Analysis;
using KScript.Syntax.Text;

namespace KScript.Language.Features
{
    public enum CompletionKind
    {
        Element,
        Attribute,
        Value,
        Variable,
        Parameter,
        Constant,
        Function,
        Command,
        Method,
        Field,
        Keyword,
        File,
        Snippet,
        Folder,
        Module,
    }

    public sealed class CompletionItem
    {
        public string Label { get; init; }
        public CompletionKind Kind { get; init; }
        public string Detail { get; init; }

        /// <summary>Markdown.</summary>
        public string Documentation { get; init; }

        /// <summary>The text to insert (a snippet when <see cref="IsSnippet"/>), or null to insert the label.</summary>
        public string InsertText { get; init; }

        public bool IsSnippet { get; init; }

        /// <summary>The span the insert text replaces (the word typed so far).</summary>
        public TextSpan ReplaceSpan { get; init; }

        public string SortText { get; init; }
        public string FilterText { get; init; }
        public bool Deprecated { get; init; }

        /// <summary>True when the editor should suggest again straight after the insert, as after <c>size: </c> for an enum's values.</summary>
        public bool SuggestAgain { get; init; }

        /// <summary>
        /// True when the editor should show the call's signature straight after the insert, as after a flag
        /// (<c>rotated</c>) or a parameter's name, so the parameter just written stays highlighted.
        /// </summary>
        public bool ShowsSignature { get; init; }

        /// <summary>Edits made with the insert, such as the import a package's command needs.</summary>
        public IReadOnlyList<TextChange> AdditionalEdits { get; init; }

        /// <summary>True for the item whose name is exactly the word typed, so Enter picks it (and anything it brings, such as its import).</summary>
        public bool Preselect { get; init; }

        /// <summary>This item with <paramref name="edits"/> made too, after any it already makes.</summary>
        public CompletionItem AlsoEditing(IReadOnlyList<TextChange> edits) => new CompletionItem
        {
            Label = Label, Kind = Kind, Detail = Detail, Documentation = Documentation, InsertText = InsertText, IsSnippet = IsSnippet,
            ReplaceSpan = ReplaceSpan, SortText = SortText, FilterText = FilterText, Deprecated = Deprecated, SuggestAgain = SuggestAgain, ShowsSignature = ShowsSignature,
            AdditionalEdits = (AdditionalEdits ?? Array.Empty<TextChange>()).Concat(edits).ToList(), Preselect = Preselect,
        };

        public override string ToString() => $"{Kind} {Label}";
    }

    public sealed class HoverResult
    {
        public HoverResult(string markdown, TextSpan span)
        {
            Markdown = markdown;
            Span = span;
        }

        public string Markdown { get; }
        public TextSpan Span { get; }
    }

    public sealed class SignatureInfo
    {
        public string Label { get; init; }
        public string Documentation { get; init; }
        public IReadOnlyList<(string Label, string Documentation)> Parameters { get; init; }

        /// <summary>Per parameter: its name, the enum values it takes (or null), and whether it is a yes/no flag.</summary>
        internal IReadOnlyList<(string Name, IReadOnlyList<string> Values, bool Flag)> Details { get; init; }

        /// <summary>The parameters that are deprecated, by name.</summary>
        internal IReadOnlyCollection<string> DeprecatedParameters { get; init; } = Array.Empty<string>();

        internal IReadOnlyCollection<string> ModelParameters { get; init; } = Array.Empty<string>();

        /// <summary>The declared parameter types, including list depth and native type options.</summary>
        internal IReadOnlyList<string> ParameterTypes { get; init; }

        /// <summary>
        /// Per parameter, the text of <see cref="Label"/> to highlight while it is active, or null for its own label. Every
        /// member of a one-of group highlights the whole group (<c>add|remove: file</c>), so the group reads as one slot.
        /// </summary>
        public IReadOnlyList<string> Highlights { get; init; }

        /// <summary>Per parameter, its one-of group, or -1. Null when the call has no groups.</summary>
        internal IReadOnlyList<int> ParameterGroups { get; init; }
    }

    public sealed class SignatureHelpResult
    {
        public List<SignatureInfo> Signatures { get; } = new List<SignatureInfo>();
        public int ActiveSignature { get; set; }
        public int ActiveParameter { get; set; }
    }

    /// <summary>A place in a document: this one (when <see cref="Path"/> is null) or another file.</summary>
    public sealed class SourceLocation
    {
        public SourceLocation(string path, TextSpan span)
        {
            Path = path;
            Span = span;
        }

        public SourceLocation(string path, LinePosition start, LinePosition end)
        {
            Path = path;
            Start = start;
            End = end;
            HasLinePositions = true;
        }

        public string Path { get; }
        public TextSpan Span { get; }
        public bool HasLinePositions { get; }
        public LinePosition Start { get; }
        public LinePosition End { get; }
    }

    public enum OutlineKind
    {
        Function,
        Variable,
        Constant,
        Module,
        Element,
    }

    public sealed class OutlineItem
    {
        public string Name { get; init; }
        public string Detail { get; init; }
        public OutlineKind Kind { get; init; }
        public TextSpan Span { get; init; }
        public TextSpan SelectionSpan { get; init; }
        public List<OutlineItem> Children { get; } = new List<OutlineItem>();
    }

    public enum SemanticTokenType
    {
        Variable,
        Parameter,
        Function,
        Method,
        Property,
        Keyword,
        Operator,
        String,
        Number,
        Namespace,
        Type,
        Regexp,

        /// <summary>Dimmed, as a comment is: a mask layout's any cells, which aren't part of the shape.</summary>
        Comment,
    }

    [Flags]
    public enum SemanticTokenModifiers
    {
        None = 0,
        Declaration = 1,
        Readonly = 2,
        DefaultLibrary = 4,

        /// <summary>A part of a one-of group (<c>add|remove: file</c>), where it is declared and where a call names it.</summary>
        OneOf = 8,

        /// <summary>A part of a method signature, a <c>fn</c> line with no body (<c>fn label(): string;</c>). Editors show it in italics.</summary>
        Signature = 16,

        /// <summary>A key: a named argument or map key (<c>where(id: 1)</c>, <c>{ name: 'x' }</c>). Editors colour it like an element's named arguments, not like <c>.field</c> access.</summary>
        Key = 32,

        /// <summary>A value in a native type's literal form, quoted or bare (<c>/api/health</c>, <c>'application/octet-stream'</c>, <c>'1.4.2'</c>). Editors colour it apart from plain text.</summary>
        Native = 64,
    }

    public readonly struct SemanticToken
    {
        public SemanticToken(TextSpan span, SemanticTokenType type, SemanticTokenModifiers modifiers)
        {
            Span = span;
            Type = type;
            Modifiers = modifiers;
        }

        public TextSpan Span { get; }
        public SemanticTokenType Type { get; }
        public SemanticTokenModifiers Modifiers { get; }
        public override string ToString() => $"{Type} {Span}";
    }

    public sealed class RenameResult
    {
        public string Error { get; init; }

        /// <summary>The name everything is renamed to.</summary>
        public string NewName { get; init; }

        public List<TextChange> Changes { get; } = new List<TextChange>();

        /// <summary>Where the name is written in the other files of the project: each gets the same new name.</summary>
        public List<SourceLocation> OtherFiles { get; } = new List<SourceLocation>();

        /// <summary>Other edits in other files, by full path: import paths and a component's tags.</summary>
        public List<(string Path, TextChange Change)> OtherFileChanges { get; } = new List<(string, TextChange)>();

        /// <summary>The files renamed with the name: a type's file follows it (types/post.kscript for Post).</summary>
        public List<(string OldPath, string NewPath)> FileRenames { get; } = new List<(string, string)>();
    }
}

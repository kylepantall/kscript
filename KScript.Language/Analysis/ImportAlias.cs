using KScript.Syntax;

namespace KScript.Language.Analysis
{
    /// <summary>The alias a file is imported under (<c>import "../types/note-color.kscript" as colours</c>), so a name from it is written colours.NoteColor rather than imported again.</summary>
    internal static class ImportAlias
    {
        /// <summary>The import alias whose file is <paramref name="path"/>; null when the file isn't imported with an alias.</summary>
        internal static Symbol For(IEnumerable<Symbol> symbols, string path) =>
            path == null ? null : symbols.FirstOrDefault(s => s.Kind == SymbolKind.Import && s.Package == null && s.SourcePath != null
                && string.Equals(System.IO.Path.GetFullPath(s.SourcePath), System.IO.Path.GetFullPath(path), StringComparison.Ordinal));
    }
}

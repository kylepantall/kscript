using System.Text.Json.Nodes;

using KScript.Language.Analysis;
using KScript.Language.Features;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.LanguageServer
{
    /// <summary>
    /// Edits that reach other files: fixes that make a file (move a type to types/x.kscript), renames that move a
    /// type's file and a component's tags, and workspace/willRenameFiles, which keeps import paths pointing at files
    /// that are renamed or moved.
    /// </summary>
    public sealed partial class KScriptLanguageServer
    {
        /// <summary>True when the editor applies documentChanges with create and rename operations.</summary>
        private bool fileOperations;

        private void RememberClientCapabilities(JsonNode p)
        {
            JsonNode edit = p?["capabilities"]?["workspace"]?["workspaceEdit"];
            var operations = edit?["resourceOperations"]?.AsArray().Select(o => o?.GetValue<string>()).ToHashSet() ?? new HashSet<string>();
            fileOperations = edit?["documentChanges"]?.GetValue<bool>() == true && operations.Contains("create") && operations.Contains("rename");
            retriedWhenModified = (p?["capabilities"]?["general"]?["staleRequestSupport"]?["retryOnContentModified"] as JsonArray)?
                .Select(m => m?.GetValue<string>()).Where(m => m != null).ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);
        }

        /// <summary>The scripts and pages willRenameFiles hears about: files, and folders that hold them.</summary>
        private static JsonObject FileOperationFilters() => new JsonObject
        {
            ["willRename"] = new JsonObject
            {
                ["filters"] = new JsonArray(
                    new JsonObject { ["pattern"] = new JsonObject { ["glob"] = "**/*.{kscript,ks.xml,html,md}", ["matches"] = "file" } },
                    new JsonObject { ["pattern"] = new JsonObject { ["glob"] = "**", ["matches"] = "folder" } }),
            },
        };

        /// <summary>The text of a file another edit reaches: the open editor's, or the file on disk.</summary>
        private SourceText TextOf(string path) => workspace.ReadText(path) is string text ? new SourceText(text) : null;

        /// <summary>
        /// The workspace edit for a fix: its own document's changes, and any files it makes, changes or moves, as
        /// documentChanges. Null when the fix reaches other files and the editor can't apply that.
        /// </summary>
        private JsonObject WorkspaceEdit(OpenDocument doc, SourceText source, QuickFix fix)
        {
            if (fix.Files.Count == 0)
                return new JsonObject { ["changes"] = new JsonObject { [doc.Uri] = Edits(source, fix.Changes) } };
            if (!fileOperations) return null;
            var changes = new JsonArray();
            var renames = new JsonArray();
            foreach (FileChange file in fix.Files)
            {
                string uri = Workspace.PathToUri(file.Path);
                switch (file.Kind)
                {
                    case FileChangeKind.Create:
                        changes.Add((JsonNode)new JsonObject { ["kind"] = "create", ["uri"] = uri, ["options"] = new JsonObject { ["ignoreIfExists"] = true } });
                        changes.Add((JsonNode)DocumentEdit(uri, new JsonArray(new JsonObject
                        {
                            ["range"] = new JsonObject { ["start"] = Position(new LinePosition(0, 0)), ["end"] = Position(new LinePosition(0, 0)) },
                            ["newText"] = file.Contents,
                        })));
                        break;
                    case FileChangeKind.Edit:
                        if (TextOf(file.Path) is SourceText other) changes.Add((JsonNode)DocumentEdit(uri, Edits(other, file.Changes)));
                        break;
                    case FileChangeKind.Rename:
                        renames.Add((JsonNode)new JsonObject { ["kind"] = "rename", ["oldUri"] = uri, ["newUri"] = Workspace.PathToUri(file.NewPath) });
                        break;
                }
            }
            if (fix.Changes.Count > 0) changes.Add((JsonNode)DocumentEdit(doc.Uri, Edits(source, fix.Changes)));
            // Edits name each file as it is before it moves, so the moves come last.
            foreach (JsonNode rename in renames.ToList())
            {
                renames.Remove(rename);
                changes.Add(rename);
            }
            return new JsonObject { ["documentChanges"] = changes };
        }

        private static JsonObject DocumentEdit(string uri, JsonArray edits) => new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = null },
            ["edits"] = edits,
        };

        /// <summary>The edit for a rename: the name in every file, plus the import paths, tags and file it moves.</summary>
        private JsonObject RenameEdit(OpenDocument doc, DocumentAnalysis a, RenameResult result)
        {
            string newName = result.NewName;
            var byFile = new Dictionary<string, JsonArray>(StringComparer.Ordinal) { [doc.Uri] = Edits(a.Source, result.Changes) };
            JsonArray For(string path)
            {
                string uri = Workspace.PathToUri(path);
                if (!byFile.TryGetValue(uri, out JsonArray edits)) byFile[uri] = edits = new JsonArray();
                return edits;
            }
            foreach (SourceLocation at in result.OtherFiles)
                For(at.Path).Add((JsonNode)new JsonObject { ["range"] = new JsonObject { ["start"] = Position(at.Start), ["end"] = Position(at.End) }, ["newText"] = newName ?? string.Empty });
            foreach (IGrouping<string, (string Path, TextChange Change)> file in result.OtherFileChanges.GroupBy(c => c.Path))
            {
                if (TextOf(file.Key) is not SourceText text) continue;
                foreach (JsonNode edit in Edits(text, file.Select(c => c.Change))) For(file.Key).Add(edit.DeepClone());
            }

            if (result.FileRenames.Count == 0 || !fileOperations)
            {
                var changes = new JsonObject();
                foreach ((string uri, JsonArray edits) in byFile) changes[uri] = edits;
                return new JsonObject { ["changes"] = changes };
            }
            var documentChanges = new JsonArray();
            foreach ((string uri, JsonArray edits) in byFile) documentChanges.Add((JsonNode)DocumentEdit(uri, edits));
            foreach ((string oldPath, string newPath) in result.FileRenames)
                documentChanges.Add((JsonNode)new JsonObject { ["kind"] = "rename", ["oldUri"] = Workspace.PathToUri(oldPath), ["newUri"] = Workspace.PathToUri(newPath) });
            return new JsonObject { ["documentChanges"] = documentChanges };
        }

        /// <summary>workspace/willRenameFiles: the import paths that point at a renamed or moved file, or out of one.</summary>
        private JsonNode WillRenameFiles(JsonNode p)
        {
            var moves = new List<(string OldPath, string NewPath)>();
            foreach (JsonNode file in p?["files"]?.AsArray() ?? new JsonArray())
            {
                string from = Workspace.UriToPath(file?["oldUri"]?.GetValue<string>());
                string to = Workspace.UriToPath(file?["newUri"]?.GetValue<string>());
                if (from != null && to != null) moves.Add((from, to));
            }
            var changes = new JsonObject();
            foreach (IGrouping<string, (string Path, TextChange Change)> file in service.RenameFileEdits(moves).GroupBy(e => e.Path))
            {
                if (TextOf(file.Key) is SourceText text) changes[Workspace.PathToUri(file.Key)] = Edits(text, file.Select(e => e.Change));
            }
            return changes.Count == 0 ? null : new JsonObject { ["changes"] = changes };
        }
    }
}

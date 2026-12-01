using System.Text.Json.Nodes;

using KScript.Projects;
using KScript.Syntax;
using KScript.Syntax.Text;

namespace KScript.LanguageServer
{
    /// <summary>
    /// Problems for the whole workspace, not just the open files: every file <c>kscript check</c> covers in the
    /// projects the editor has open, found through the same <see cref="ProjectChecker"/>, so the Problems panel lists
    /// what the check reports. Closed files are checked one at a time while no message is waiting, reusing what
    /// each found last time (the check cache) unless something it read has changed.
    /// </summary>
    public sealed partial class KScriptLanguageServer
    {
        private readonly ProjectChecker checker;

        /// <summary>False when the editor asked for problems in open files only (initializationOptions.workspaceDiagnostics).</summary>
        private bool workspaceProblems = true;

        /// <summary>Closed files of the projects still to check in this pass.</summary>
        private readonly Queue<string> toCheck = new Queue<string>();

        /// <summary>What was last sent for each file the server has published problems for, so a file is re-sent only when they change.</summary>
        private readonly Dictionary<string, string> published = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>The most files one workspace check covers, so a folder of thousands of scripts doesn't hold the editor up.</summary>
        internal const int MaxWorkspaceFiles = 5000;

        /// <summary>
        /// Starts a pass over the projects in the editor's folders: closed files are queued to check, settings that
        /// stop a project are published on its kscript.json, and files no longer covered lose their problems.
        /// </summary>
        private void CheckWorkspace()
        {
            toCheck.Clear();
            checker.Refresh();
            var covered = new HashSet<string>(StringComparer.Ordinal);
            if (workspaceProblems)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string project in folders.OrderBy(f => f, StringComparer.Ordinal).SelectMany(f => ProjectChecker.ProjectsIn(f, workspace)).Distinct())
                {
                    ProjectConfig config = ProjectFor(Path.Combine(project, ProjectConfig.FileName));
                    if (config?.FilePath is string configFile)
                    {
                        string uri = Workspace.PathToUri(configFile);
                        covered.Add(uri);
                        PublishSettingsErrors(uri, config);
                    }
                    foreach (string file in ProjectChecker.FilesIn(project, dir => ProjectFor(Path.Combine(dir, ProjectConfig.FileName)), workspace)
                                 .OrderBy(f => f, StringComparer.Ordinal))
                    {
                        string full = Path.GetFullPath(file);
                        if (seen.Count >= MaxWorkspaceFiles || !seen.Add(full)) continue;
                        covered.Add(Workspace.PathToUri(full));
                        if (!workspace.IsOpen(full)) toCheck.Enqueue(full);
                    }
                }
            }

            // A file that was deleted, left the project or was closed outside it: its problems go.
            var open = new HashSet<string>(workspace.Documents.Select(d => d.Uri), StringComparer.Ordinal);
            foreach (string uri in published.Keys.ToList())
            {
                if (open.Contains(uri) || covered.Contains(uri)) continue;
                if (Workspace.UriToPath(uri) is string path && workspace.IsOpen(path)) continue;
                published.Remove(uri);
                connection.SendNotification("textDocument/publishDiagnostics", new JsonObject { ["uri"] = uri, ["diagnostics"] = new JsonArray() });
            }
            if (toCheck.Count == 0) checker.Save();
        }

        /// <summary>Checks the next closed file of the pass and publishes its problems.</summary>
        private void CheckNextFile()
        {
            string file = toCheck.Dequeue();
            try
            {
                if (workspace.IsOpen(file)) return;
                string text = workspace.ReadText(file);
                if (text == null) return;
                List<Diagnostic> found = checker.Problems(file, text, ProjectFor(file));
                Publish(Workspace.PathToUri(file), new SourceText(text), found, version: null);
            }
            finally
            {
                if (toCheck.Count == 0) checker.Save();
            }
        }

        /// <summary>Sends a file's problems. An open file's are always sent (with its version); a closed file's only when they changed.</summary>
        private void Publish(string uri, SourceText source, IEnumerable<Diagnostic> found, int? version)
        {
            JsonArray diagnostics = new JsonArray();
            foreach (Diagnostic d in found)
            {
                diagnostics.Add((JsonNode)DiagnosticJson(source, d));
            }
            string sent = diagnostics.ToJsonString();
            if (version == null && published.TryGetValue(uri, out string last) && last == sent) return;
            published[uri] = sent;
            JsonObject message = new JsonObject { ["uri"] = uri };
            if (version != null) message["version"] = version.Value;
            message["diagnostics"] = diagnostics;
            connection.SendNotification("textDocument/publishDiagnostics", message);
        }

        /// <summary>A setting that stops every script (a package that doesn't exist): kscript check counts it as an error of the project.</summary>
        private void PublishSettingsErrors(string uri, ProjectConfig config)
        {
            var diagnostics = new JsonArray();
            foreach (string problem in config.Errors)
            {
                diagnostics.Add((JsonNode)new JsonObject
                {
                    ["range"] = new JsonObject
                    {
                        ["start"] = new JsonObject { ["line"] = 0, ["character"] = 0 },
                        ["end"] = new JsonObject { ["line"] = 0, ["character"] = 0 },
                    },
                    ["severity"] = 1,
                    ["source"] = "kscript",
                    ["message"] = problem,
                });
            }
            string sent = diagnostics.ToJsonString();
            if ((published.TryGetValue(uri, out string last) ? last : "[]") == sent) return;
            published[uri] = sent;
            connection.SendNotification("textDocument/publishDiagnostics", new JsonObject { ["uri"] = uri, ["diagnostics"] = diagnostics });
        }
    }
}

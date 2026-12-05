using System.Text.Json.Nodes;

using KScript.Language.Analysis;
using KScript.Language.Features;

namespace KScript.LanguageServer
{
    /// <summary>
    /// Where the language server gets the docs it shows in the editor: kscript passes in its docs (KScript.Docs), which
    /// this project doesn't reference. Each returns JSON for the editor, or null when the docs say nothing.
    /// </summary>
    public sealed class EditorDocsSource
    {
        /// <summary>A name (@now, list->count, echo, Shape) or a site path, and a format: <c>{ name, title, kind, markdown, html, path }</c>.</summary>
        public Func<string, string, JsonObject> Entry { get; init; }

        /// <summary>A query and a limit: <c>[{ name, title, kind, section, summary }]</c>.</summary>
        public Func<string, int, JsonArray> Search { get; init; }

        /// <summary>Code, its format and its input: <c>{ output, error, exit_code, ms, truncated }</c>.</summary>
        public Func<string, string, string, JsonObject> Run { get; init; }

        /// <summary>Code and the format to convert it to: <c>{ code }</c> or <c>{ error }</c>.</summary>
        public Func<string, string, JsonObject> Convert { get; init; }

        /// <summary>The docs page's stylesheet and script: <c>{ css, js }</c>.</summary>
        public Func<JsonObject> Assets { get; init; }
    }

    public sealed partial class KScriptLanguageServer
    {
        /// <summary>The docs the editor shows, or null when kscript gave none (as in tests of the protocol alone).</summary>
        private readonly EditorDocsSource docs;

        /// <summary>
        /// The command a Cmd-click on a built-in runs (the VS Code extension's <c>kscript.docs.popup</c>), or null when
        /// the editor has none: then built-ins get no links, and Cmd-click does what it always did.
        /// </summary>
        private string docsPopupCommand;

        /// <summary>
        /// The built-in names in a document that have docs, as links whose target runs the editor's popup command with
        /// the name and where it is: <c>[name, uri, line, character]</c>.
        /// </summary>
        private IEnumerable<JsonNode> DocsLinks(DocumentAnalysis a, string uri)
        {
            if (docs == null || docsPopupCommand == null) yield break;
            foreach (DocsTarget target in service.GetDocsTargets(a))
            {
                JsonObject range = Range(a.Source, target.Span);
                var args = new JsonArray(JsonValue.Create(target.Name), JsonValue.Create(uri), range["start"]["line"].DeepClone(), range["start"]["character"].DeepClone());
                yield return new JsonObject
                {
                    ["range"] = range,
                    ["target"] = "command:" + docsPopupCommand + "?" + Uri.EscapeDataString(args.ToJsonString()),
                    ["tooltip"] = "Show the KScript docs for " + target.Name,
                };
            }
        }

        /// <summary>kscript/docsAt: the built-in at a position that has docs, <c>{ name, range }</c>, or null.</summary>
        private JsonNode DocsAt(JsonNode p)
        {
            DocumentAnalysis a = Analysis(p, out _);
            if (a == null || docs == null) return null;
            DocsTarget target = service.GetDocsTarget(a, Offset(a.Source, p["position"]));
            return target == null ? null : new JsonObject { ["name"] = target.Name, ["range"] = Range(a.Source, target.Span) };
        }

        private static string Text(JsonNode p, string name) => p?[name] is JsonValue v && v.TryGetValue(out string s) ? s : null;

        /// <summary>kscript/docs: what the docs say about a name or page, or null.</summary>
        private JsonNode DocsEntry(JsonNode p) => docs?.Entry?.Invoke(Text(p, "name"), Text(p, "format"));

        /// <summary>kscript/searchDocs: the KScript Docs pane's results for a query.</summary>
        private JsonNode SearchDocs(JsonNode p) =>
            docs?.Search?.Invoke(Text(p, "query"), p?["limit"] is JsonValue l && l.TryGetValue(out int n) ? n : 30) ?? new JsonArray();

        /// <summary>kscript/runExample: runs a docs page's example in the docs sandbox.</summary>
        private JsonNode RunExample(JsonNode p) =>
            docs?.Run?.Invoke(Text(p, "code"), Text(p, "format"), Text(p, "input")) ?? new JsonObject { ["error"] = "This kscript can't run examples in the editor." };

        /// <summary>kscript/convertExample: an example in the other format, for the page's format tabs.</summary>
        private JsonNode ConvertExample(JsonNode p) =>
            docs?.Convert?.Invoke(Text(p, "code"), Text(p, "to")) ?? new JsonObject { ["error"] = "This kscript can't convert examples in the editor." };

        /// <summary>kscript/docsAssets: the docs page's stylesheet and script.</summary>
        private JsonNode DocsAssets(JsonNode p) => docs?.Assets?.Invoke();
    }
}

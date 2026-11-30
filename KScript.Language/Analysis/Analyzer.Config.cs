using System.Text.Json;
using KScript.Projects;
using KScript.Runtime;
using KScript.Syntax;
using KScript.Syntax.Markup;
using KScript.Syntax.Text;

namespace KScript.Language.Analysis
{
    /// <summary>
    /// $config typed from the project's settings: kscript.json's "config" section, every kscript.&lt;env&gt;.json and
    /// the map configure(environment) returns in config.kscript. Its keys are offered after <c>$config.</c>, and a key
    /// none of them sets is an error, when every source could be read. In config.kscript, database.default offers
    /// the connection names database.connections declares.
    /// </summary>
    public sealed partial class Analyzer
    {
        /// <summary>A setting: a map of settings (<see cref="Keys"/>), or a value of <see cref="Type"/>.</summary>
        private sealed class ConfigKey
        {
            public Dictionary<string, ConfigKey> Keys;
            public string Type;

            /// <summary>True when what it holds is worked out at run time, so its keys aren't all known.</summary>
            public bool Open;
        }

        /// <summary>The $config shape whose missing keys are errors: set when every source of settings was read.</summary>
        private TypeShape closedConfig;

        /// <summary>Gives $config the project's keys.</summary>
        private void TypeConfig(Symbol config)
        {
            if (result.Path == null || config?.Shape == null) return;
            ProjectConfig project = ProjectFor(out string projectDir);
            if (projectDir == null) return;
            ConfigOptions options = project?.ConfigOptions();
            // The person's own settings and a <config> in this file can set any key.
            bool complete = project != null && options.UserFolder == null
                && !result.Markup.RootElements.SelectMany(Descendants).Any(e => e.Name == "config");
            var root = new ConfigKey { Keys = new Dictionary<string, ConfigKey>(StringComparer.Ordinal) };
            string manifest = System.IO.Path.Combine(projectDir, ProjectConfig.FileName);
            var manifests = files.ListFiles(projectDir, "kscript.*.json").Where(f => f != manifest).OrderBy(f => f, StringComparer.Ordinal).Prepend(manifest);
            foreach (string file in manifests)
                complete &= ReadManifest(file, root);
            string script = ConfigLoader.ScriptNames.Select(n => System.IO.Path.Combine(projectDir, n)).FirstOrDefault(files.FileExists);
            if (script != null && !SamePath(script, result.Path))
                complete &= ReadConfigScript(script, root);
            foreach (var key in root.Keys)
                config.Shape.Fields[key.Key] = new FieldInfo(key.Key, ConfigShape("$config." + key.Key, key.Value, complete), null, "A setting from the project's config.");
            if (complete) closedConfig = config.Shape;
        }

        private static IEnumerable<MarkupElement> Descendants(MarkupElement e) => e.ChildElements.SelectMany(Descendants).Prepend(e);

        private static bool SamePath(string a, string b) =>
            string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        private static TypeShape ConfigShape(string path, ConfigKey key, bool complete)
        {
            if (key.Keys == null) return key.Type == null ? TypeShape.Unknown : TypeInference.ShapeOfTypeName(key.Type);
            var shape = new TypeShape(KType.Map) { Name = path, Closed = complete && !key.Open };
            foreach (var child in key.Keys)
                shape.Fields[child.Key] = new FieldInfo(child.Key, ConfigShape(path + "." + child.Key, child.Value, complete), null, "A setting from the project's config.");
            return shape;
        }

        /// <summary>Lays a later source's setting over an earlier one: maps merge, anything else replaces.</summary>
        private static void Lay(Dictionary<string, ConfigKey> into, string name, ConfigKey key)
        {
            if (key.Keys != null && into.TryGetValue(name, out ConfigKey had) && had.Keys != null)
            {
                had.Open |= key.Open;
                foreach (var child in key.Keys) Lay(had.Keys, child.Key, child.Value);
                return;
            }
            // A key one source sets to a value and another to a map holds either: its keys aren't certain.
            if (into.TryGetValue(name, out had) && (had.Keys == null) != (key.Keys == null)) key.Open = true;
            into[name] = key;
        }

        /// <summary>kscript.json's (or kscript.&lt;env&gt;.json's) "config" section; false when the file can't be read.</summary>
        private bool ReadManifest(string file, ConfigKey root)
        {
            if (!files.FileExists(file)) return true;
            string text = files.ReadText(file);
            if (text == null) return false;
            try
            {
                using JsonDocument json = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (json.RootElement.ValueKind != JsonValueKind.Object) return false;
                if (!json.RootElement.TryGetProperty("config", out JsonElement section)) return true;
                if (section.ValueKind != JsonValueKind.Object) return section.ValueKind == JsonValueKind.Null;
                foreach (JsonProperty p in section.EnumerateObject()) Lay(root.Keys, p.Name, FromJson(p.Value));
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static ConfigKey FromJson(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Object => new ConfigKey { Keys = value.EnumerateObject().ToDictionary(p => p.Name, p => FromJson(p.Value), StringComparer.Ordinal) },
            JsonValueKind.Array => new ConfigKey { Type = "list" },
            JsonValueKind.String => new ConfigKey { Type = "string" },
            JsonValueKind.Number => new ConfigKey { Type = "number" },
            JsonValueKind.True or JsonValueKind.False => new ConfigKey { Type = "bool" },
            _ => new ConfigKey(),
        };

        /// <summary>The map configure(environment) returns; false when it isn't one map written out.</summary>
        private bool ReadConfigScript(string file, ConfigKey root)
        {
            string text = files.ReadText(file);
            if (text == null) return false;
            MapNode map = ConfigureReturn(MarkupParser.Parse(new SourceText(text), DocumentKind.Script, file), out _);
            if (map == null) return false;
            foreach (MapEntryNode entry in map.Entries) Lay(root.Keys, entry.Key, FromExpression(entry.Value));
            return true;
        }

        private static ConfigKey FromExpression(ExprNode value) => value switch
        {
            MapNode map => new ConfigKey { Keys = map.Entries.Where(e => e.Key != null).GroupBy(e => e.Key).ToDictionary(g => g.Key, g => FromExpression(g.Last().Value), StringComparer.Ordinal) },
            ListNode => new ConfigKey { Type = "list" },
            LiteralNode { Kind: LiteralKind.String } => new ConfigKey { Type = "string" },
            LiteralNode { Kind: LiteralKind.Number } => new ConfigKey { Type = "number" },
            LiteralNode { Kind: LiteralKind.Bool } => new ConfigKey { Type = "bool" },
            // A ternary of two maps, a call: its keys are worked out when it runs.
            _ => new ConfigKey { Open = true },
        };

        /// <summary>The one map configure(environment) returns, with the attribute that holds it; null when it returns anything else.</summary>
        private static MapNode ConfigureReturn(MarkupDocument markup, out MarkupAttribute holder)
        {
            holder = null;
            MarkupElement configure = markup.RootElements.SelectMany(r => r.Name == "fn" ? new[] { r } : r.ChildElements)
                .FirstOrDefault(e => e.Name == "fn" && e.GetAttributeValue("name")?.Trim() == "configure");
            if (configure == null) return null;
            var returns = Descendants(configure).Where(e => e.Name == "return").ToList();
            if (returns.Count != 1 || returns[0].GetAttribute("value") is not { Value: not null } value) return null;
            ParseResult parsed = ExpressionParser.ParseExpression(value.ValueText);
            holder = value;
            return parsed.Success ? parsed.Root as MapNode : null;
        }

        /// <summary>
        /// In the project's config.kscript: database.default names one of database.connections, offered in its quotes
        /// and checked.
        /// </summary>
        private void CheckConfigScript()
        {
            if (result.Path == null || !ConfigLoader.ScriptNames.Contains(System.IO.Path.GetFileName(result.Path), StringComparer.OrdinalIgnoreCase)) return;
            ProjectFor(out string projectDir);
            if (projectDir == null || !SamePath(System.IO.Path.GetDirectoryName(result.Path), projectDir)) return;
            if (ConfigureReturn(result.Markup, out MarkupAttribute holder) is not MapNode map) return;
            if (map.Entries.LastOrDefault(e => e.Key == "database")?.Value is not MapNode database) return;
            if (database.Entries.LastOrDefault(e => e.Key == "connections")?.Value is not MapNode connections) return;
            if (database.Entries.LastOrDefault(e => e.Key == "default")?.Value is not LiteralNode { Kind: LiteralKind.String, Template: null } chosen) return;
            List<string> names = connections.Entries.Select(e => e.Key).Where(k => k != null).Distinct().ToList();
            TextSpan span = holder.Value.ToSource(chosen.Span);
            result.ExpectedTypes.Add(new ExpectedType(span, "connection", names));
            if (names.Count == 0 || names.Contains(chosen.Value, StringComparer.Ordinal) || chosen.Value.Length == 0) return;
            string close = Suggestions.Closest(chosen.Value, names);
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch,
                $"database.connections has no connection '{chosen.Value}'. " + (close != null ? $"Did you mean {close}?" : $"Its connections are: {string.Join(", ", names)}."),
                close == null ? null : new[] { new QuickFix($"Change to {close}", new TextChange(span, $"'{close}'")) });
        }

        /// <summary>$config.nmae: a key no source of settings sets.</summary>
        private bool CheckConfigKey(TypeShape target, MemberNode member, ExpressionRegion region)
        {
            if (closedConfig == null || target != closedConfig || member.Name.Length == 0 || target.Fields.ContainsKey(member.Name)) return false;
            TextSpan span = region.Source.ToSource(member.NameSpan);
            string close = Suggestions.Closest(member.Name, target.Fields.Keys);
            Report(span, DiagnosticSeverity.Error, DiagnosticCodes.UnknownField,
                $"No setting '{member.Name}' in the project's config." + (close != null ? $" Did you mean {close}?" : $" Its settings are: {string.Join(", ", target.Fields.Keys)}."),
                SuggestFix(span, member.Name, target.Fields.Keys, n => n));
            return true;
        }
    }
}

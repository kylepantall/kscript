using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;

using TextMateSharp.Grammars;
using TextMateSharp.Internal.Grammars.Reader;
using TextMateSharp.Internal.Types;
using TextMateSharp.Registry;
using TextMateSharp.Themes;

namespace KScript.Markdown.Highlighting
{
    /// <summary>
    /// Code as highlighted HTML, read with the same TextMate grammars VS Code uses (the engine Shiki is built on), so
    /// code on a page is coloured exactly as in the editor. KScript's own grammars come from the VS Code extension
    /// (editors/vscode/syntaxes, built in); other languages come with TextMateSharp. Each token is a
    /// <c>&lt;span class="hl-kw"&gt;</c> and so on (see <see cref="Classes"/>), for a stylesheet to colour.
    /// </summary>
    public static class CodeHighlighter
    {
        /// <summary>The classes tokens get, with what each is: a stylesheet colours them.</summary>
        public static readonly IReadOnlyList<(string Class, string What)> Classes = new[]
        {
            ("hl-com", "a comment"),
            ("hl-str", "text in quotes"),
            ("hl-re", "a regex"),
            ("hl-num", "a number, true, false or null"),
            ("hl-kw", "a keyword: fn, if, return, import"),
            ("hl-op", "an operator: =, +, =>, ->"),
            ("hl-fn", "a function or command: @read_json, ->map, echo"),
            ("hl-type", "a type: string, int, Note"),
            ("hl-var", "a variable: $name"),
            ("hl-tag", "an HTML or XML tag"),
            ("hl-attr", "an attribute name"),
            ("hl-expr", "the braces around a { value } in text or a page"),
        };

        // Scope prefixes and the class each gets. The innermost scope with a match decides.
        private static readonly (string Scope, string Class)[] Rules =
        {
            ("comment", "com"),
            ("punctuation.definition.comment", "com"),
            ("punctuation.section.interpolation", "expr"),
            ("punctuation.section.embedded", "expr"),
            ("punctuation.definition.template-expression", "expr"),
            ("string.regexp", "re"),
            ("string", "str"),
            ("punctuation.definition.string", "str"),
            ("constant.numeric", "num"),
            ("constant.language", "num"),
            ("constant.character", "str"),
            ("keyword.operator", "op"),
            ("storage.type.function.arrow", "op"),
            ("keyword", "kw"),
            ("storage.modifier", "kw"),
            ("storage.type.function", "kw"),
            ("entity.name.function", "fn"),
            ("support.function", "fn"),
            ("entity.name.type", "type"),
            ("entity.name.class", "type"),
            ("entity.other.inherited-class", "type"),
            ("support.type.property-name", "var"),
            ("support.type", "type"),
            ("support.class", "type"),
            ("storage.type", "kw"),
            ("entity.name.tag", "tag"),
            ("punctuation.definition.tag", "tag"),
            ("entity.other.attribute-name", "attr"),
            ("variable", "var"),
        };

        // Our names for KScript's own formats, and the grammar each is.
        private static readonly Dictionary<string, string> KScriptLanguages = new(StringComparer.OrdinalIgnoreCase)
        {
            ["kscript"] = "source.kscript-code",
            ["ks.xml"] = "source.kscript",
            ["ks.css"] = "source.kscript-css",
            ["ks.scss"] = "source.kscript-scss",
            ["html"] = "text.html.basic",
        };

        private static readonly object Gate = new object();
        private static Registry registry;
        private static Options options;
        private static readonly ConcurrentDictionary<string, IGrammar> Grammars = new(StringComparer.Ordinal);

        /// <summary>
        /// <paramref name="code"/> as HTML for a <c>&lt;pre&gt;</c>: escaped, with each token in a span of its class.
        /// <paramref name="language"/> is kscript (the .kscript format), ks.xml, html (a page, with its { values }),
        /// ks.css, text (no colour), or any language VS Code ships with: css, js, ts, json, sql, sh, yaml and so on.
        /// </summary>
        public static string ToHtml(string code, string language = "kscript")
        {
            code = (code ?? string.Empty).Replace("\r\n", "\n");
            language = (language ?? "kscript").Trim();
            if (language.Equals("text", StringComparison.OrdinalIgnoreCase) || language.Length == 0) return WebUtility.HtmlEncode(code);
            // The same code in the same language always gives the same HTML, and a page highlights the same examples
            // on every request: the answer is kept, so only the first request reads it with the grammar.
            var key = (language.ToLowerInvariant(), code);
            if (Highlighted.TryGetValue(key, out string kept)) return kept;
            string made = Highlight(code, language);
            if (Highlighted.TryAdd(key, made) && Interlocked.Add(ref highlightedSize, code.Length + made.Length) > KeptLimit)
            {
                Highlighted.Clear();
                Interlocked.Exchange(ref highlightedSize, 0);
            }
            return made;
        }

        /// <summary>The most text (code and its HTML, in characters) <see cref="ToHtml"/> keeps; past it the kept answers start again.</summary>
        public static long KeptLimit { get; set; } = 16 * 1024 * 1024;

        private static readonly ConcurrentDictionary<(string Language, string Code), string> Highlighted = new();
        private static long highlightedSize;

        /// <summary>How many answers <see cref="ToHtml"/> is keeping.</summary>
        public static int Kept => Highlighted.Count;

        private static string Highlight(string code, string language)
        {
            IGrammar grammar = GrammarFor(language)
                ?? throw new KScript.Runtime.KScriptException($"There is no highlighting for '{language}'. Use kscript, ks.xml, html, ks.css, text, or a language VS Code knows, such as css, js, json, sql or sh.");

            var html = new StringBuilder(code.Length * 2);
            string[] lines = code.Split('\n');
            lock (Gate)
            {
                IStateStack state = null;
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    ITokenizeLineResult result = grammar.TokenizeLine(line, state, TimeSpan.FromSeconds(2));
                    state = result.RuleStack;
                    string open = null;
                    var text = new StringBuilder();
                    foreach (IToken token in result.Tokens)
                    {
                        int start = Math.Min(token.StartIndex, line.Length), end = Math.Min(token.EndIndex, line.Length);
                        if (end <= start) continue;
                        string cls = ClassOf(token.Scopes);
                        if (cls != open)
                        {
                            Flush(html, open, text);
                            open = cls;
                        }
                        text.Append(line, start, end - start);
                    }
                    Flush(html, open, text);
                    if (i < lines.Length - 1) html.Append('\n');
                }
            }
            return html.ToString();
        }

        /// <summary>The class a token with these scopes (outermost first) gets, or null for plain text.</summary>
        internal static string ClassOf(IList<string> scopes)
        {
            for (int i = scopes.Count - 1; i >= 0; i--)
            {
                string scope = scopes[i];
                foreach ((string prefix, string cls) in Rules)
                {
                    if (scope == prefix || scope.StartsWith(prefix + ".", StringComparison.Ordinal)) return cls;
                }
            }
            return null;
        }

        private static void Flush(StringBuilder html, string cls, StringBuilder text)
        {
            if (text.Length == 0) return;
            string escaped = WebUtility.HtmlEncode(text.ToString());
            if (cls == null) html.Append(escaped);
            else html.Append("<span class=\"hl-").Append(cls).Append("\">").Append(escaped).Append("</span>");
            text.Clear();
        }

        private static IGrammar GrammarFor(string language)
        {
            lock (Gate)
            {
                options ??= new Options();
                registry ??= new Registry(options);
                string scope = KScriptLanguages.TryGetValue(language, out string own) ? own : options.ScopeOf(language);
                if (scope == null) return null;
                return Grammars.GetOrAdd(scope, s => registry.LoadGrammar(s));
            }
        }

        /// <summary>KScript's grammars (built in from the VS Code extension), then TextMateSharp's for the rest.</summary>
        private sealed class Options : IRegistryOptions
        {
            private readonly RegistryOptions builtIn = new RegistryOptions(ThemeName.DarkPlus);
            private readonly Dictionary<string, string> files = new(StringComparer.Ordinal);
            private readonly Dictionary<string, List<string>> injections = new(StringComparer.Ordinal);

            public Options()
            {
                JsonNode package = JsonNode.Parse(Read("package.json"));
                foreach (JsonNode g in package["contributes"]["grammars"].AsArray())
                {
                    string scope = (string)g["scopeName"];
                    files[scope] = Path.GetFileName((string)g["path"]);
                    if (g["injectTo"] is JsonArray targets)
                    {
                        foreach (JsonNode target in targets)
                        {
                            string to = (string)target;
                            if (!injections.TryGetValue(to, out List<string> list)) injections[to] = list = new List<string>();
                            list.Add(scope);
                        }
                    }
                }
            }

            public string ScopeOf(string language)
            {
                string id = language.ToLowerInvariant() switch
                {
                    "js" => "javascript",
                    "ts" => "typescript",
                    "sh" or "bash" or "zsh" or "shell" => "shellscript",
                    "ps1" or "pwsh" => "powershell",
                    "yml" => "yaml",
                    "md" => "markdown",
                    "cs" or "c#" => "csharp",
                    "py" => "python",
                    "htm" => "html",
                    string other => other,
                };
                return builtIn.GetScopeByLanguageId(id) ?? builtIn.GetScopeByExtension("." + language.ToLowerInvariant());
            }

            public IRawGrammar GetGrammar(string scopeName)
            {
                if (files.TryGetValue(scopeName, out string file))
                {
                    using var reader = new StreamReader(Open("syntaxes." + file));
                    return GrammarReader.ReadGrammarSync(reader);
                }
                return builtIn.GetGrammar(scopeName);
            }

            public ICollection<string> GetInjections(string scopeName) => injections.TryGetValue(scopeName, out List<string> list) ? list : null;

            public IRawTheme GetTheme(string scopeName) => builtIn.GetTheme(scopeName);

            public IRawTheme GetDefaultTheme() => builtIn.GetDefaultTheme();

            private static Stream Open(string name) =>
                typeof(CodeHighlighter).Assembly.GetManifestResourceStream("KScript.Markdown.Grammars." + name)
                    ?? throw new InvalidOperationException("The built-in grammar " + name + " is missing.");

            private static string Read(string name)
            {
                using var reader = new StreamReader(Open(name));
                return reader.ReadToEnd();
            }
        }
    }
}

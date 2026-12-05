using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KScript.Docs.Translation
{
    /// <summary>
    /// <c>kscript docs --translate</c>: an exported copy of the docs (<c>--export-to</c>) in other languages, from
    /// translations kept in files. Every language gets a full copy of the folder in <c>&lt;folder&gt;/&lt;lang&gt;/</c>,
    /// with the words translated and everything else (code, links, ids, scripts) left as it was. Text is translated a
    /// piece at a time (a paragraph, a heading, a table cell), keyed by its language and English, so a new version of
    /// the docs only needs what changed.
    ///
    /// The translations are laid out as a KScript site's own translations are: <c>&lt;locales&gt;/&lt;lang&gt;/&lt;group&gt;.json</c>,
    /// a group being a page's first two path parts (guide/errors.html and guide/errors/*.html share guide-errors.json).
    /// Text on pages of more than one group is in shared.json, and the search index's own text in search.json.
    ///
    /// Nothing here calls a model. Whoever changes the English translates the new pieces: <c>--missing</c> writes
    /// them to a file, <c>--import</c> takes the translations back, and <c>--check</c> fails while any is missing.
    /// </summary>
    public sealed class DocsTranslator
    {
        public string Folder;
        public string Locales;
        public List<string> Languages = new List<string>();
        public string Product = "KScript";
        public List<string> Keep = new List<string>();
        public TextWriter Output = TextWriter.Null;

        /// <summary>The search index the docs write, and the fields of each entry that are words.</summary>
        private const string SearchScript = "assets/search.js";
        private static readonly string[] SearchFields = { "t", "s", "d" };

        // ---- Finding the words ----------------------------------------------------------------------------------

        // Never translated, and never looked into.
        private static readonly HashSet<string> Opaque = new HashSet<string> { "script", "style", "pre", "code", "kbd", "samp", "var", "svg", "math", "template", "textarea", "noscript" };
        // May sit inside a block of words that is translated as one piece.
        private static readonly HashSet<string> Inline = new HashSet<string> { "a", "abbr", "b", "bdi", "bdo", "br", "cite", "code", "data", "del", "dfn", "em", "i", "img", "ins", "kbd", "mark", "q", "s", "samp", "small", "span", "strong", "sub", "sup", "time", "u", "var", "wbr" };
        private static readonly string[] Attributes = { "title", "alt", "aria-label", "placeholder" };
        private static readonly HashSet<string> Meta = new HashSet<string> { "description", "og:title", "og:description", "twitter:title", "twitter:description" };

        private static readonly Regex CodeSpan = new Regex(@"<(code|kbd|samp|var)\b[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex AnyTag = new Regex(@"<[^>]+>", RegexOptions.CultureInvariant);
        private static readonly Regex Entity = new Regex(@"&[a-z]+;|&#\d+;", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Letters = new Regex(@"\p{L}{2,}", RegexOptions.CultureInvariant);

        private static bool HasWords(string html) => Letters.IsMatch(Entity.Replace(AnyTag.Replace(CodeSpan.Replace(html, " "), " "), " "));

        private static bool IsInline(HtmlNode n) =>
            n is HtmlText || (n is HtmlElement e && Inline.Contains(e.LowerName) && e.Children.All(IsInline));

        private sealed class Unit
        {
            public string Kind;
            public string Source;
            public Action<string> Set;
        }

        /// <summary>Each place in a page that holds words, with a way to put the translation back.</summary>
        private static List<Unit> Units(HtmlElement root)
        {
            var found = new List<Unit>();
            Visit(root, found);
            return found;
        }

        private static void Visit(HtmlElement el, List<Unit> found)
        {
            string name = el.LowerName;
            if (Opaque.Contains(name) || (el.Name != null && el.HasClass("lang-menu"))) return;
            if (el.Name != null)
            {
                foreach (string attr in Attributes)
                {
                    string v = el.GetAttribute(attr);
                    if (!string.IsNullOrEmpty(v) && HasWords(v)) found.Add(new Unit { Kind = "text", Source = v, Set = t => el.SetAttribute(attr, t) });
                }
                if (name == "meta")
                {
                    string key = el.GetAttribute("name") ?? el.GetAttribute("property");
                    string v = el.GetAttribute("content");
                    if (!string.IsNullOrEmpty(key) && Meta.Contains(key) && !string.IsNullOrEmpty(v) && HasWords(v))
                        found.Add(new Unit { Kind = "text", Source = v, Set = t => el.SetAttribute("content", t) });
                }
                if (name == "title")
                {
                    string v = el.Text;
                    if (HasWords(v)) found.Add(new Unit { Kind = "text", Source = v, Set = t => el.SetContent(EscapeText(t)) });
                    return;
                }
            }
            // Runs of text and inline elements are translated as one piece; anything else is visited.
            var run = new List<HtmlNode>();
            void Flush()
            {
                if (run.Count > 0)
                {
                    List<HtmlNode> nodes = run.ToList();
                    string html = string.Concat(nodes.Select(n => n.ToString()));
                    string lead = Regex.Match(html, @"^\s*").Value;
                    string tail = Regex.Match(html, @"\s*$").Value;
                    string core = lead.Length + tail.Length >= html.Length ? string.Empty : html.Substring(lead.Length, html.Length - tail.Length - lead.Length);
                    if (core.Length > 0 && HasWords(core))
                    {
                        found.Add(new Unit
                        {
                            Kind = "html",
                            Source = core,
                            Set = t =>
                            {
                                List<HtmlNode> replacement = HtmlTree.Parse(lead + t + tail, false, false).Children.ToList();
                                HtmlElement parent = nodes[0].Parent;
                                int at = parent.Children.IndexOf(nodes[0]);
                                parent.Children.RemoveRange(at, nodes.Count);
                                parent.Children.InsertRange(at, replacement);
                                foreach (HtmlNode r in replacement) r.Parent = parent;
                            },
                        });
                    }
                }
                run.Clear();
            }
            foreach (HtmlNode k in el.Children.ToList())
            {
                if (IsInline(k)) run.Add(k);
                else
                {
                    Flush();
                    if (k is HtmlElement child) Visit(child, found);
                }
            }
            Flush();
        }

        private static string EscapeText(string t) => t.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

        // ---- Masking --------------------------------------------------------------------------------------------
        // The translator never sees markup or code: each tag becomes a numbered placeholder (<1>…</1>, <2/>), and
        // code, with its tag, becomes <c3/>. A translation is put back only if it has every placeholder exactly once,
        // so links, ids and code can't change.

        private static readonly HashSet<string> VoidTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "br", "wbr", "img", "hr", "input", "meta", "link", "source" };
        private static readonly Regex Tag = new Regex(@"<(/?)([a-z][a-z0-9-]*)\b[^>]*?(/?)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Placeholder = new Regex(@"</?c?\d+/?>", RegexOptions.CultureInvariant);

        internal static (string Masked, List<string> Saved) Mask(string html)
        {
            var saved = new List<string>();
            string output = CodeSpan.Replace(html, m => { saved.Add(m.Value); return $"<c{saved.Count}/>"; });
            var stack = new Stack<int>();
            output = Tag.Replace(output, m =>
            {
                string name = m.Groups[2].Value;
                if (Regex.IsMatch(name, @"^c\d+$")) return m.Value;
                if (m.Groups[1].Value.Length > 0) return stack.Count == 0 ? m.Value : $"</{stack.Pop()}>";
                saved.Add(m.Value);
                int n = saved.Count;
                if (m.Groups[3].Value.Length > 0 || VoidTags.Contains(name)) return $"<{n}/>";
                stack.Push(n);
                return $"<{n}>";
            });
            return (output, saved);
        }

        private static string Placeholders(string s) =>
            string.Join(",", Placeholder.Matches(s).Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal));

        internal static string Unmask(string translation, string source)
        {
            var (masked, saved) = Mask(source);
            if (Placeholders(masked) != Placeholders(translation)) return null;
            if (Regex.IsMatch(Regex.Replace(translation, @"<[^>]*$", string.Empty), @"<(?!/?c?\d+/?>)")) return null;
            // Each numbered tag closes with the tag it opened.
            string Saved(string i) => int.TryParse(i, out int n) && n >= 1 && n <= saved.Count ? saved[n - 1] : "undefined";
            string NameOf(string i)
            {
                string tag = Saved(i);
                Match m = Regex.Match(tag, @"^<([a-z][a-z0-9-]*)", RegexOptions.IgnoreCase);
                return m.Success ? m.Groups[1].Value : "undefined";
            }
            string result = Regex.Replace(translation, @"<c(\d+)/>", m => Saved(m.Groups[1].Value));
            result = Regex.Replace(result, @"<(\d+)/>", m => Saved(m.Groups[1].Value));
            result = Regex.Replace(result, @"<(\d+)>", m => Saved(m.Groups[1].Value));
            return Regex.Replace(result, @"</(\d+)>", m => $"</{NameOf(m.Groups[1].Value)}>");
        }

        private static string Accept(Piece p, string t)
        {
            if (string.IsNullOrWhiteSpace(t)) return null;
            if (p.Kind == "text") return Regex.IsMatch(t, "[<>]") && !Regex.IsMatch(p.Source, "[<>]") ? null : t;
            return Unmask(t, p.Source);
        }

        // ---- The translations -----------------------------------------------------------------------------------

        /// <summary>A piece's key: its language, kind and English, hashed.</summary>
        internal static string Key(string lang, string kind, string source)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{lang}\0{kind}\0{source}"));
            return Convert.ToBase64String(hash).Replace('+', '-').Replace('/', '_').TrimEnd('=').Substring(0, 22);
        }

        private readonly Dictionary<string, string> cache = new Dictionary<string, string>(StringComparer.Ordinal);
        // The file each key was read from (<lang>/<group>), so text the docs no longer show stays where it was.
        private readonly Dictionary<string, string> from = new Dictionary<string, string>(StringComparer.Ordinal);
        // key -> <lang>/<group>, for the pieces these docs show.
        private readonly Dictionary<string, string> owner = new Dictionary<string, string>(StringComparer.Ordinal);

        private void LoadCache()
        {
            if (!Directory.Exists(Locales)) return;
            foreach (string dir in Directory.GetDirectories(Locales).OrderBy(d => d, StringComparer.Ordinal))
            {
                string lang = Path.GetFileName(dir);
                foreach (string file in Directory.GetFiles(dir, "*.json", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
                {
                    string rel = Path.GetRelativePath(dir, file).Replace('\\', '/');
                    if (JsJson.Parse(File.ReadAllText(file)) is not JsonObject map) throw new FormatException($"{file} isn't a JSON object of translations.");
                    foreach (var pair in map)
                    {
                        cache[pair.Key] = pair.Value?.GetValue<System.Text.Json.JsonElement>().GetString();
                        from[pair.Key] = $"{lang}/{rel.Substring(0, rel.Length - 5)}";
                    }
                }
            }
        }

        private static void WriteMap(string file, IDictionary<string, string> entries)
        {
            IEnumerable<string> lines = entries.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(k => $"{JsJson.Quote(k)}:{JsJson.Quote(entries[k])}");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, "{\n" + string.Join(",\n", lines) + "\n}\n");
        }

        private int SaveCache(Dictionary<string, string> entries)
        {
            var files = new Dictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal);
            int lost = 0;
            foreach (var pair in entries)
            {
                string where = owner.TryGetValue(pair.Key, out string o) ? o : from.TryGetValue(pair.Key, out string f) ? f : null;
                if (where == null) { lost++; continue; }
                if (!files.TryGetValue(where, out var map)) files[where] = map = new SortedDictionary<string, string>(StringComparer.Ordinal);
                map[pair.Key] = pair.Value;
            }
            if (lost > 0) Output.WriteLine($"Warning: {lost} translations aren't on any page of these docs and had no file yet, so they were left out");
            // Files that are left empty go, so a group the docs no longer have doesn't linger.
            foreach (string old in from.Values.Distinct())
                if (!files.ContainsKey(old)) File.Delete(Path.Combine(Locales, old + ".json"));
            foreach (var pair in files) WriteMap(Path.Combine(Locales, pair.Key + ".json"), pair.Value);
            return entries.Count - lost;
        }

        // ---- For the translator ---------------------------------------------------------------------------------

        // How each language is named to the translator, and how it addresses the reader.
        private static readonly Dictionary<string, string> Language = new Dictionary<string, string>
        {
            ["es"] = "Spanish (Spain), addressing the reader as tú",
            ["fr"] = "French (France), addressing the reader as vous",
            ["de"] = "German, addressing the reader as du",
            ["pt-BR"] = "Brazilian Portuguese, addressing the reader as você",
            ["pt"] = "Brazilian Portuguese, addressing the reader as você",
            ["it"] = "Italian, addressing the reader as tu",
            ["ru"] = "Russian, addressing the reader as вы",
            ["ja"] = "Japanese, in polite です/ます form",
            ["zh-CN"] = "Simplified Chinese",
            ["zh"] = "Simplified Chinese",
            ["ko"] = "Korean, in polite 해요체",
        };

        private string Notes(string lang) =>
            $"Translate KScript's docs ({Product}, by Orimovo) from British English into {Language[lang]}. Fill in \"t\" for every piece.\n"
            + "- \"html\" pieces: keep every placeholder (<1>…</1>, <2/>, <c3/>) exactly once; move one only where the grammar needs the words in another order. Translate only the words.\n"
            + $"- Never translate code, file names, paths, URLs, command line flags, settings names or keyboard keys. Keep these names in English: {string.Join(", ", new[] { Product, "Orimovo" }.Concat(Keep))}.\n"
            + "- \"text\" pieces are plain text: answer in plain text.\n"
            + "- Write as a native technical writer would: short, plain sentences, the same tone as the English, the words a developer in that language actually uses. Don't add or leave out anything.\n"
            + "- A piece with nothing to translate (a name, a number, code) stays as it is.";

        private static string Shown(Piece p) => p.Kind == "html" ? Mask(p.Source).Masked : p.Source;

        // ---- The pages ------------------------------------------------------------------------------------------

        private sealed class Piece
        {
            public string Kind;
            public string Source;
            public readonly SortedSet<string> Groups = new SortedSet<string>(StringComparer.Ordinal);
        }

        private List<string> files;
        private List<string> pages;
        private readonly Dictionary<string, Piece> pieces = new Dictionary<string, Piece>(StringComparer.Ordinal);
        private readonly List<Piece> all = new List<Piece>();

        private List<string> Walk(string rel)
        {
            var found = new List<string>();
            foreach (string entry in Directory.GetFileSystemEntries(Path.Combine(Folder, rel)).OrderBy(e => Path.GetFileName(e), StringComparer.Ordinal))
            {
                string name = Path.GetFileName(entry);
                string r = rel.Length == 0 ? name : rel + "/" + name;
                bool dir = Directory.Exists(entry);
                if (rel.Length == 0 && dir && Languages.Contains(name)) continue;
                if (dir) found.AddRange(Walk(r));
                else found.Add(r);
            }
            return found;
        }

        private HtmlElement Read(string file) => HtmlTree.Parse(File.ReadAllText(Path.Combine(Folder, file)), true, true);

        private static string GroupOf(string file) => string.Join("-", Regex.Replace(file, @"\.html$", string.Empty).Split('/').Take(2));

        private void Note(string kind, string source, string group)
        {
            string id = kind + "\0" + source;
            if (!pieces.TryGetValue(id, out Piece p))
            {
                pieces[id] = p = new Piece { Kind = kind, Source = source };
                all.Add(p);
            }
            if (group != null) p.Groups.Add(group);
        }

        private sealed record SearchIndex(string Head, JsonArray Data, string Tail);

        private SearchIndex ReadSearch()
        {
            string path = Path.Combine(Folder, SearchScript);
            if (!File.Exists(path)) return null;
            Match m = Regex.Match(File.ReadAllText(path), @"^([\s\S]*?=\s*)(\[[\s\S]*\])(\s*;?\s*)$");
            return m.Success && JsJson.Parse(m.Groups[2].Value) is JsonArray data ? new SearchIndex(m.Groups[1].Value, data, m.Groups[3].Value) : null;
        }

        private static IEnumerable<(JsonObject Entry, string Field, string Value)> SearchTexts(SearchIndex index)
        {
            foreach (JsonNode node in index.Data)
            {
                if (node is not JsonObject entry) continue;
                foreach (string field in SearchFields)
                    if (entry[field] is JsonValue v && v.GetValue<System.Text.Json.JsonElement>() is { ValueKind: System.Text.Json.JsonValueKind.String } s)
                        yield return (entry, field, s.GetString());
            }
        }

        private void FindPieces()
        {
            files = Walk(string.Empty);
            pages = files.Where(f => f.EndsWith(".html", StringComparison.Ordinal)).ToList();
            foreach (string f in pages) foreach (Unit u in Units(Read(f))) Note(u.Kind, u.Source, GroupOf(f));
            if (ReadSearch() is SearchIndex index)
                foreach (var (_, _, value) in SearchTexts(index)) if (HasWords(value)) Note("text", value, null);
            foreach (string lang in Languages)
                foreach (Piece p in all)
                    owner[Key(lang, p.Kind, p.Source)] = $"{lang}/{(p.Groups.Count == 0 ? "search" : p.Groups.Count > 1 ? "shared" : p.Groups.Min)}";
        }

        private List<Piece> MissingFor(string lang) => all.Where(p => !cache.ContainsKey(Key(lang, p.Kind, p.Source))).ToList();

        private void Prepare()
        {
            if (string.IsNullOrEmpty(Folder) || !Directory.Exists(Folder)) throw new ArgumentException($"There's no folder of docs at {Folder}. Write one with kscript docs --export-to first.");
            if (Languages.Count == 0 && Directory.Exists(Locales))
                Languages = Directory.GetDirectories(Locales).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
            if (Languages.Count == 0) throw new ArgumentException($"No languages to translate into: {Locales} has no language folders, and --langs names none.");
            foreach (string lang in Languages)
                if (!Language.ContainsKey(lang)) throw new ArgumentException($"KScript can't describe {lang} to a translator yet. The languages it knows: {string.Join(", ", Language.Keys)}.");
            LoadCache();
            FindPieces();
        }

        /// <summary>Writes the pieces with no translation yet, by language, to <paramref name="todo"/>.</summary>
        public int WriteMissing(string todo)
        {
            Prepare();
            var output = new JsonObject();
            int total = 0;
            foreach (string lang in Languages)
            {
                List<Piece> gaps = MissingFor(lang);
                total += gaps.Count;
                if (gaps.Count == 0) continue;
                var list = new JsonArray();
                foreach (Piece p in gaps) list.Add((JsonNode)new JsonObject { ["id"] = Key(lang, p.Kind, p.Source), [p.Kind] = Shown(p), ["t"] = string.Empty });
                output[lang] = new JsonObject { ["notes"] = Notes(lang), ["pieces"] = list };
            }
            File.WriteAllText(todo, JsJson.Write(Reparse(output), 1) + "\n");
            foreach (string lang in Languages) Output.WriteLine($"{lang}: {MissingFor(lang).Count} of {all.Count} pieces to translate");
            Output.WriteLine(total > 0 ? $"Wrote {total} pieces to {todo}: fill in each \"t\", then import them." : "Every piece is translated.");
            return 0;
        }

        // Nodes made in code hold .NET values; written through JSON once, they hold JSON values JsJson can write.
        private static JsonNode Reparse(JsonNode node) => JsJson.Parse(node.ToJsonString());

        /// <summary>Checks the translations in <paramref name="todo"/> and adds the good ones. 1 if any was refused.</summary>
        public int Import(string todo, bool prune)
        {
            Prepare();
            var byId = new Dictionary<string, Piece>(StringComparer.Ordinal);
            foreach (string lang in Languages) foreach (Piece p in all) byId[Key(lang, p.Kind, p.Source)] = p;
            if (JsJson.Parse(File.ReadAllText(todo)) is not JsonObject given) throw new FormatException($"{todo} isn't the file --missing writes.");
            int added = 0;
            var rejected = new List<string>();
            foreach (var language in given)
            {
                if (language.Value is not JsonObject block || block["pieces"] is not JsonArray list) continue;
                foreach (JsonNode item in list)
                {
                    if (item is not JsonObject entry) continue;
                    string t = StringOf(entry["t"]);
                    if (string.IsNullOrEmpty(t)) continue;
                    string id = StringOf(entry["id"]);
                    if (id == null || !byId.TryGetValue(id, out Piece p))
                    {
                        rejected.Add($"{language.Key} {id}: no such piece in these docs (were they exported again since --missing?)");
                        continue;
                    }
                    string accepted = Accept(p, t);
                    if (accepted == null)
                    {
                        string shown = Shown(p);
                        rejected.Add($"{language.Key} {id}: the placeholders don't match the English: {Clip(shown, 80)}");
                        continue;
                    }
                    cache[id] = accepted;
                    added++;
                }
            }
            Dictionary<string, string> kept = cache;
            if (prune)
            {
                var live = new HashSet<string>(Languages.SelectMany(lang => all.Select(p => Key(lang, p.Kind, p.Source))), StringComparer.Ordinal);
                kept = cache.Where(e => live.Contains(e.Key)).ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
            }
            SaveCache(kept);
            foreach (string r in rejected) Output.WriteLine($"Refused: {r}");
            int left = Languages.Sum(lang => MissingFor(lang).Count);
            Output.WriteLine($"Added {added} translations to {Locales}; {rejected.Count} rejected; {left} pieces still to translate.");
            return rejected.Count > 0 ? 1 : 0;
        }

        private static string Clip(string s, int length) => s.Length > length ? s.Substring(0, length) : s;

        private static string StringOf(JsonNode node) =>
            node is JsonValue v && v.GetValue<System.Text.Json.JsonElement>() is { ValueKind: System.Text.Json.JsonValueKind.String } s ? s.GetString() : null;

        /// <summary>1 if any piece has no translation, with a few of them listed.</summary>
        public int Check(string howToFix)
        {
            Prepare();
            int total = 0;
            foreach (string lang in Languages)
            {
                int gaps = MissingFor(lang).Count;
                total += gaps;
                Output.WriteLine($"{lang}: {(gaps > 0 ? $"{gaps} of {all.Count} pieces have no translation" : "every piece is translated")}");
            }
            if (total == 0) return 0;
            foreach (string line in Languages.SelectMany(lang => MissingFor(lang).Take(3).Select(p => $"{lang}: {Clip(Shown(p), 100)}")).Take(15))
                Output.WriteLine($"  {line}");
            Output.WriteLine($"{total} pieces of the docs have no translation. {howToFix}");
            return 1;
        }

        /// <summary>Writes every language's copy of the docs, and adds the language menu to every page.</summary>
        public int Publish()
        {
            Prepare();
            foreach (string lang in Languages)
            {
                int gaps = MissingFor(lang).Count;
                if (gaps > 0) Output.WriteLine($"Warning: {lang}: {gaps} pieces have no translation, so they stay in English");
            }
            foreach (string lang in Languages)
            {
                string target = Path.Combine(Folder, lang);
                foreach (string f in files)
                {
                    string to = Path.Combine(target, f);
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    if (!pages.Contains(f)) File.Copy(Path.Combine(Folder, f), to, true);
                }
                foreach (string f in pages)
                {
                    HtmlElement root = Read(f);
                    foreach (Unit u in Units(root))
                        if (cache.TryGetValue(Key(lang, u.Kind, u.Source), out string t) && t != null) u.Set(t);
                    root.Find("html")?.SetAttribute("lang", lang);
                    AddMenu(root, f, lang);
                    File.WriteAllText(Path.Combine(target, f), root.ToString());
                }
                if (ReadSearch() is SearchIndex index)
                {
                    foreach (var (entry, field, value) in SearchTexts(index).ToList())
                        if (cache.TryGetValue(Key(lang, "text", value), out string t)) entry[field] = JsonValue.Create(System.Text.Json.JsonDocument.Parse(JsJson.Quote(t)).RootElement.Clone());
                    File.WriteAllText(Path.Combine(target, SearchScript), index.Head + JsJson.Write(index.Data) + index.Tail);
                }
            }
            // The English pages get the menu too.
            foreach (string f in pages)
            {
                HtmlElement root = Read(f);
                AddMenu(root, f, "en");
                File.WriteAllText(Path.Combine(Folder, f), root.ToString());
            }
            return 0;
        }

        // ---- The language menu ----------------------------------------------------------------------------------
        // The header's language switcher, as Orimovo's sites draw it (a <details class="lang-menu"> whose .lang-panel
        // lists this page in every language), added to the end of each page's <header>.

        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>
        {
            ["en"] = "English", ["es"] = "Español", ["fr"] = "Français", ["de"] = "Deutsch", ["pt-BR"] = "Português (Brasil)", ["pt"] = "Português",
            ["it"] = "Italiano", ["ru"] = "Русский", ["ja"] = "日本語", ["zh-CN"] = "简体中文", ["zh"] = "中文", ["ko"] = "한국어",
        };

        private static readonly Dictionary<string, string> LanguageLabel = new Dictionary<string, string>
        {
            ["en"] = "Language", ["es"] = "Idioma", ["fr"] = "Langue", ["de"] = "Sprache", ["pt-BR"] = "Idioma", ["pt"] = "Idioma",
            ["it"] = "Lingua", ["ru"] = "Язык", ["ja"] = "言語", ["zh-CN"] = "语言", ["zh"] = "语言", ["ko"] = "언어",
        };

        private static readonly Dictionary<string, string> Machine = new Dictionary<string, string>
        {
            ["en"] = "Other languages are translated automatically from English.",
            ["es"] = "Traducido automáticamente del inglés, que es la versión original.",
            ["fr"] = "Traduit automatiquement de l’anglais, qui fait foi.",
            ["de"] = "Automatisch aus dem Englischen übersetzt; das englische Original ist maßgeblich.",
            ["pt-BR"] = "Traduzido automaticamente do inglês, que é a versão original.",
            ["pt"] = "Traduzido automaticamente do inglês, que é a versão original.",
            ["it"] = "Tradotto automaticamente dall’inglese, che è la versione originale.",
            ["ru"] = "Переведено автоматически с английского; оригинал на английском.",
            ["ja"] = "英語から自動翻訳されています。原文は英語です。",
            ["zh-CN"] = "由英文自动翻译，以英文原文为准。",
            ["zh"] = "由英文自动翻译，以英文原文为准。",
            ["ko"] = "영어에서 자동 번역되었습니다. 원문은 영어입니다.",
        };

        private static string Repeat(string s, int n) => string.Concat(Enumerable.Repeat(s, Math.Max(0, n)));

        private string LanguageMenu(string file, string current)
        {
            int depth = file.Split('/').Length - 1;
            string up = Repeat("../", depth + (current == "en" ? 0 : 1));
            string items = string.Concat(new[] { "en" }.Concat(Languages).Select(l =>
            {
                string href = up + (l == "en" ? string.Empty : l + "/") + file;
                string cur = l == current ? " aria-current=\"true\"" : string.Empty;
                return $"<li><a href=\"{href}\" hreflang=\"{l}\" lang=\"{l}\" data-lang=\"{l}\"{cur}>{(Names.TryGetValue(l, out string n) ? n : l)}</a></li>";
            }));
            string label = LanguageLabel.TryGetValue(current, out string lb) ? lb : "Language";
            string name = Names.TryGetValue(current, out string nm) ? nm : current;
            return $"<details class=\"lang-menu\"><summary aria-label=\"{label}: {name}\">"
                + "<svg class=\"lang-globe\" viewBox=\"0 0 24 24\" aria-hidden=\"true\"><circle cx=\"12\" cy=\"12\" r=\"9\"/><path d=\"M3 12h18M12 3c2.5 2.6 3.8 5.6 3.8 9s-1.3 6.4-3.8 9c-2.5-2.6-3.8-5.6-3.8-9S9.5 5.6 12 3Z\"/></svg>"
                + $"<span class=\"lang-code\">{current.Split('-')[0].ToUpperInvariant()}</span>"
                + "<svg class=\"lang-chevron\" viewBox=\"0 0 16 16\" aria-hidden=\"true\"><path d=\"m4 6 4 4 4-4\"/></svg></summary>"
                + $"<div class=\"lang-panel\"><p class=\"lang-head\">{label}</p><ul>{items}</ul><p class=\"lang-note\">{(Machine.TryGetValue(current, out string mc) ? mc : Machine["en"])}</p></div></details>";
        }

        // On an English page: a visitor who chose another language on an Orimovo site (the orimovo_lang cookie, or
        // ?lang= in the address) is taken to this page in that language. Picking English from the menu remembers
        // English, so they can stay. A web server shows 404.html at the address of whatever page is missing, where
        // "fr/404.html" would be one more missing page (and so on, a folder deeper each time), so the not-found
        // page only moves when it is read at its own address.
        private string LanguageScript(string file)
        {
            int depth = file.Split('/').Length - 1;
            string codes = "{" + string.Join(",", Languages.Select(l => $"{JsJson.Quote(l.Split('-')[0].ToLowerInvariant())}:{JsJson.Quote(l)}")) + "}";
            string here = file == NotFoundFile ? "if(!/\\/404(\\.html)?$/.test(location.pathname))return;" : string.Empty;
            return $"<script>(function(){{{here}var c={codes},q=new URLSearchParams(location.search).get('lang'),m=document.cookie.match(/(?:^|; )orimovo_lang=([^;]*)/),w=(q||(m&&decodeURIComponent(m[1]))||'').split('-')[0].toLowerCase(),l=c[w];if(l)location.replace('{Repeat("../", depth)}'+l+'/{file}'+location.hash);}})();</script>";
        }

        private const string NotFoundFile = "404.html";

        // The version picker (docs.js) reads the page's place in the docs from data-root, which in a language's
        // copy is that language's folder: from /docs/0.60.0/fr/guide/web it would go to /docs/0.60.0/fr/0.59.0/guide/web.
        // The copies are written with whichever docs.js their release had, so this script takes the picker over on
        // every page instead: the same page in the chosen version and this language, or else that version's home in
        // this language, the page in English, or the version's home. It asks the server which of them exists first.
        private static string VersionScript(string file, string lang)
        {
            int depth = file.Split('/').Length - 1;
            string top = Repeat("../", depth + (lang == "en" ? 0 : 1));
            string folder = lang == "en" ? string.Empty : lang + "/";
            return "<script>document.addEventListener('change',function(e){var p=e.target;if(!p||p.id!=='version-picker')return;e.stopImmediatePropagation();"
                + $"var top=new URL({JsJson.Quote(top == string.Empty ? "./" : top)},location.href),lang={JsJson.Quote(folder)},"
                + "name=top.pathname.split('/').slice(-2)[0],all=/^(latest|[0-9][0-9A-Za-z.-]*)$/.test(name)?new URL('../',top):top,"
                + "at=location.href.split(/[?#]/)[0],here=top.href+lang,page=at.indexOf(here)===0?at.slice(here.length):'',"
                + "to=new URL(encodeURIComponent(p.value)+'/',all).href,tries=[to+lang+page,to+lang,to+page,to].filter(function(u,i,a){return a.indexOf(u)===i;});"
                + "(function next(i){if(i>=tries.length-1||!window.fetch){location.href=tries[Math.min(i,tries.length-1)];return;}"
                + "fetch(tries[i],{method:'HEAD'}).then(function(r){if(r.ok)location.href=tries[i]+(i?'':location.hash);else next(i+1);},function(){location.href=tries[i];});})(0);"
                + "},true);</script>";
        }

        private const string Remember = "<script>document.addEventListener('click',function(e){var m=document.querySelector('.lang-menu');if(m&&m.open&&!m.contains(e.target))m.open=false;var a=e.target.closest&&e.target.closest('.lang-menu a[data-lang]');if(!a)return;var s=/(^|\\.)orimovo\\.co\\.uk$/.test(location.hostname)?'; domain=orimovo.co.uk':'';document.cookie='orimovo_lang='+a.dataset.lang.split('-')[0].toLowerCase()+'; path=/; max-age=31536000; SameSite=Lax'+s+(location.protocol==='https:'?'; Secure':'');});</script>";

        private void AddMenu(HtmlElement root, string file, string lang)
        {
            if (root.Find(".lang-menu") != null) return;
            root.Find("header")?.Insert(false, LanguageMenu(file, lang));
            if (lang == "en") root.Find("head")?.Insert(true, LanguageScript(file));
            root.Find("body")?.Insert(false, Remember + VersionScript(file, lang));
        }
    }
}

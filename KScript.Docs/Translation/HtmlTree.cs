using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace KScript.Docs.Translation
{
    /// <summary>
    /// A forgiving HTML tree for translating exported docs. It reads and writes a page the way node-html-parser 7
    /// does, which the docs' translations were keyed with: a piece's English is the exact text this tree gives for it,
    /// so it has to come out the same, character for character, or a translated piece would be looked up under a
    /// different key and stay in English.
    /// </summary>
    internal abstract class HtmlNode
    {
        public HtmlElement Parent;

        /// <summary>The node as HTML, as it would be written back.</summary>
        public abstract override string ToString();

        /// <summary>The node's text before entities are decoded.</summary>
        public abstract string RawText { get; }
    }

    internal sealed class HtmlText : HtmlNode
    {
        public HtmlText(string raw) => Raw = raw;

        public string Raw;

        public override string RawText => Raw;

        public override string ToString() => Raw;
    }

    internal sealed class HtmlComment : HtmlNode
    {
        public HtmlComment(string text) => Text = text;

        public readonly string Text;

        public override string RawText => Text;

        public override string ToString() => $"<!--{Text}-->";
    }

    internal sealed class HtmlElement : HtmlNode
    {
        private static readonly HashSet<string> Void = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr" };

        // Attribute names and values as written, in order (a value is null for a bare attribute).
        private static readonly Regex RawAttribute = new Regex(
            @"([a-zA-Z()[\]#@$.?:][a-zA-Z0-9-._:()[\]#]*)(?:\s*=\s*((?:'[^']*')|(?:""[^""]*"")|\S+))?", RegexOptions.CultureInvariant);

        public HtmlElement(string name, string rawAttributes, bool forComments)
        {
            Name = name;
            RawAttributes = rawAttributes ?? string.Empty;
            KeepsComments = forComments;
        }

        /// <summary>The tag's name as written; null for the root.</summary>
        public readonly string Name;

        /// <summary>Everything after the tag's name, as written.</summary>
        public string RawAttributes;

        /// <summary>Whether HTML parsed into this element keeps its comments, as the page it came from did.</summary>
        public readonly bool KeepsComments;

        public readonly List<HtmlNode> Children = new List<HtmlNode>();

        public string LowerName => (Name ?? string.Empty).ToLowerInvariant();

        public bool IsVoid => Name != null && Void.Contains(Name);

        public override string RawText => Name != null && Name.Equals("br", StringComparison.OrdinalIgnoreCase)
            ? "\n"
            : string.Concat(Children.Select(c => c.RawText));

        /// <summary>The element's text with entities decoded.</summary>
        public string Text => HtmlTree.Decode(RawText);

        public string InnerHtml => string.Concat(Children.Select(c => c.ToString()));

        public override string ToString()
        {
            if (Name == null) return InnerHtml;
            string attributes = RawAttributes.Length > 0 ? " " + RawAttributes : string.Empty;
            return IsVoid ? $"<{Name}{attributes}>" : $"<{Name}{attributes}>{InnerHtml}</{Name}>";
        }

        private List<KeyValuePair<string, string>> rawPairs;

        private List<KeyValuePair<string, string>> RawPairs()
        {
            if (rawPairs != null) return rawPairs;
            rawPairs = new List<KeyValuePair<string, string>>();
            foreach (Match m in RawAttribute.Matches(RawAttributes))
            {
                string key = m.Groups[1].Value;
                string value = m.Groups[2].Success ? m.Groups[2].Value : null;
                if (value != null && value.Length > 0 && (value[0] == '\'' || value[0] == '"')) value = value.Substring(1, value.Length - 2);
                int at = rawPairs.FindIndex(p => p.Key == key);
                if (at < 0) rawPairs.Add(new KeyValuePair<string, string>(key, value));
                else if (string.IsNullOrEmpty(rawPairs[at].Value)) rawPairs[at] = new KeyValuePair<string, string>(key, value);
            }
            return rawPairs;
        }

        /// <summary>An attribute's value, entities decoded; null when it isn't there.</summary>
        public string GetAttribute(string name)
        {
            // The last spelling of a name in any case wins, as the attribute map lowercases its keys.
            string found = null;
            bool any = false;
            foreach (var pair in RawPairs())
            {
                if (!pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                found = pair.Value;
                any = true;
            }
            return any ? HtmlTree.Decode(found ?? string.Empty) : null;
        }

        /// <summary>Sets an attribute, and writes every attribute out again the way node-html-parser does.</summary>
        public void SetAttribute(string name, string value)
        {
            List<KeyValuePair<string, string>> pairs = RawPairs();
            int at = pairs.FindIndex(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (at >= 0) pairs[at] = new KeyValuePair<string, string>(pairs[at].Key, value);
            else pairs.Add(new KeyValuePair<string, string>(name, value));
            RawAttributes = string.Join(" ", pairs.Select(p =>
            {
                string quoted = p.Value == null ? "null" : Quote(p.Value);
                return quoted == "null" || quoted == "\"\"" ? p.Key : $"{p.Key}={quoted}";
            }));
        }

        // JSON.stringify of the value with its quotes made &quot;, its \t, \n and \r turned back into the characters, and
        // then every backslash taken out (so a backslash and an n in the text become a line break).
        private static string Quote(string value) =>
            JsJson.Quote(value.Replace("\"", "&quot;")).Replace("\\t", "\t").Replace("\\n", "\n").Replace("\\r", "\r").Replace("\\", string.Empty);

        public bool HasClass(string name)
        {
            string classes = GetClassAttribute();
            return classes != null && classes.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Contains(name);
        }

        // The class attribute as the parser saw it when the tag was read (id and class are read separately there).
        private string GetClassAttribute()
        {
            Match m = Regex.Match(RawAttributes, @"(?:^|\s)(class)\s*=\s*((?:'[^']*')|(?:""[^""]*"")|\S+)", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            string v = m.Groups[2].Value;
            return v.Length > 0 && (v[0] == '\'' || v[0] == '"') ? v.Substring(1, v.Length - 2) : v;
        }

        /// <summary>The first element, in document order, named <paramref name="name"/> (or with that class, for ".name").</summary>
        public HtmlElement Find(string selector)
        {
            foreach (HtmlNode child in Children)
            {
                if (child is not HtmlElement e) continue;
                bool hit = selector.StartsWith('.') ? e.HasClass(selector.Substring(1)) : e.LowerName == selector;
                if (hit) return e;
                if (e.Find(selector) is HtmlElement deeper) return deeper;
            }
            return null;
        }

        /// <summary>Replaces the children with <paramref name="html"/>, parsed as this element's page was.</summary>
        public void SetContent(string html)
        {
            HtmlElement parsed = HtmlTree.Parse(html, KeepsComments, KeepsComments);
            List<HtmlNode> nodes = parsed.Children.Count > 0 ? parsed.Children : new List<HtmlNode> { new HtmlText(parsed.InnerHtml) };
            Children.Clear();
            foreach (HtmlNode n in nodes) { n.Parent = this; Children.Add(n); }
        }

        /// <summary>Adds parsed HTML at the start (afterbegin) or the end (beforeend) of the element.</summary>
        public void Insert(bool atStart, string html)
        {
            List<HtmlNode> nodes = HtmlTree.Parse(html, KeepsComments, KeepsComments).Children.ToList();
            foreach (HtmlNode n in nodes) n.Parent = this;
            if (atStart) Children.InsertRange(0, nodes);
            else Children.AddRange(nodes);
        }
    }

    internal static class HtmlTree
    {
        private const string Frame = "documentfragmentcontainer";

        // As node-html-parser writes it, \x37F is "7" then "F": the range F-\u1FFF lets a name hold most punctuation.
        private static readonly Regex Markup = new Regex(
            @"<!--[\s\S]*?-->|<(\/?)([a-zA-Z][-.:0-9_a-zA-Z@·À-ÖØ-öø-ΡΣ-ϙϛ-ϯϷ-ϿЀ-ӿԀ-ԯᴀ-ᴫᵫ-ᵷᵹ-ᶚḀ-ẛἀ-ἕἘ-Ἕἠ-ὅὈ-Ὅὐ-ὗὙὛὝὟ-ώᾀ-ᾴᾶ-ᾼιῂ-ῄῆ-ῌῐ-ΐῖ-Ίῠ-Ῥῲ-ῴῶ-ῼΩK-ÅℲⅎⅠ-ↈⱠ-ⱿꜢ-ꞇꞋ-ꞎꞐ-ꞭꞰ-ꞷꟷ-ꟿꬰ-ꭚꭜ-ꭟꭤ-ꭥﬀ-ﬆﬓ-ﬗＡ-Ｚａ-ｚ7F-῿‌-‍‿-⁀⁰-↏Ⰰ-⿯、-퟿豈-﷏ﷰ-�]*)((?:\s+[^>]*?(?:(?:'[^']*')|(?:""[^""]*""))?)*)\s*(\/?)>",
            RegexOptions.CultureInvariant);

        // A parent closed when one of these opens inside it (<li> after <li>), or when one of these closes.
        private static readonly Dictionary<string, string[]> ClosedByOpening = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["li"] = new[] { "li" }, ["p"] = new[] { "p", "div" }, ["b"] = new[] { "div" }, ["td"] = new[] { "td", "th" }, ["th"] = new[] { "td", "th" },
            ["h1"] = new[] { "h1" }, ["h2"] = new[] { "h2" }, ["h3"] = new[] { "h3" }, ["h4"] = new[] { "h4" }, ["h5"] = new[] { "h5" }, ["h6"] = new[] { "h6" },
        };

        private static readonly Dictionary<string, string[]> ClosedByClosing = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["li"] = new[] { "ul", "ol" }, ["a"] = new[] { "div" }, ["b"] = new[] { "div" }, ["i"] = new[] { "div" }, ["p"] = new[] { "div" },
            ["td"] = new[] { "tr", "table" }, ["th"] = new[] { "tr", "table" },
        };

        private static readonly string[] PExceptions = { "a", "audio", "del", "ins", "map", "noscript", "video" };

        // The tables match a name written all in lower or all in upper case, as node-html-parser's do.
        private static bool In(Dictionary<string, string[]> table, string parent, string child) =>
            parent != null && (parent == parent.ToLowerInvariant() || parent == parent.ToUpperInvariant())
            && table.TryGetValue(parent, out string[] names)
            && (child == child.ToLowerInvariant() || child == child.ToUpperInvariant())
            && names.Contains(child, StringComparer.OrdinalIgnoreCase);

        public static string Decode(string text) => WebUtility.HtmlDecode(text);

        /// <summary>
        /// Parses a page or a fragment. <paramref name="page"/> reads it as the translator reads a page (comments kept,
        /// textarea read as text); otherwise as a fragment put into a page (node-html-parser's defaults).
        /// </summary>
        public static HtmlElement Parse(string html, bool comments, bool page)
        {
            string[] blockText = page ? new[] { "script", "style", "pre", "noscript", "textarea" } : new[] { "script", "noscript", "style", "pre" };
            var root = new HtmlElement(null, string.Empty, comments);
            HtmlElement current = root;
            var stack = new List<HtmlElement> { root };
            int lastText = -1;
            string data = $"<{Frame}>{html}</{Frame}>";
            int dataEnd = data.Length - (Frame.Length + 2);
            Match m = Markup.Match(data);
            while (m.Success)
            {
                string matchText = m.Value;
                bool leadingSlash = m.Groups[1].Value.Length > 0;
                string tagName = m.Groups[2].Value;
                string attributes = m.Groups[3].Value;
                bool closingSlash = m.Groups[4].Value.Length > 0;
                int tagStart = m.Index;
                int tagEnd = m.Index + m.Length;
                int next = tagEnd;
                if (lastText > -1 && lastText + matchText.Length < tagEnd)
                    Append(current, new HtmlText(data.Substring(lastText, tagStart - lastText)));
                lastText = tagEnd;
                if (tagName == Frame) { m = Markup.Match(data, next); continue; }
                if (matchText[1] == '!')
                {
                    if (comments) Append(current, new HtmlComment(data.Substring(tagStart + 4, tagEnd - 3 - (tagStart + 4))));
                    m = Markup.Match(data, next);
                    continue;
                }
                if (!leadingSlash)
                {
                    if (!closingSlash && In(ClosedByOpening, current.Name, tagName))
                    {
                        stack.RemoveAt(stack.Count - 1);
                        current = stack[^1];
                    }
                    var element = new HtmlElement(tagName, attributes.Length > 0 ? attributes.Substring(1) : string.Empty, comments);
                    Append(current, element);
                    current = element;
                    stack.Add(current);
                    if (blockText.Contains(tagName, StringComparer.OrdinalIgnoreCase))
                    {
                        string close = $"</{tagName}>";
                        int closeIndex = data.IndexOf(close, tagEnd, StringComparison.Ordinal);
                        int textEnd = closeIndex == -1 ? dataEnd : closeIndex;
                        string text = data.Substring(tagEnd, textEnd - tagEnd);
                        if (text.Length > 0 && Regex.IsMatch(text, @"\S")) Append(current, new HtmlText(text));
                        if (closeIndex == -1) { lastText = data.Length + 1; next = data.Length; }
                        else
                        {
                            lastText = next = closeIndex + close.Length;
                            leadingSlash = true;
                        }
                    }
                }
                if (leadingSlash || closingSlash || (tagName.Length > 0 && new HtmlElement(tagName, null, false).IsVoid))
                {
                    while (true)
                    {
                        if (current.Name == tagName)
                        {
                            stack.RemoveAt(stack.Count - 1);
                            current = stack[^1];
                            break;
                        }
                        if (current.Name != null && In(ClosedByClosing, current.Name, tagName))
                        {
                            stack.RemoveAt(stack.Count - 1);
                            current = stack[^1];
                            continue;
                        }
                        if (current.LowerName == "p" && stack.Count > 1)
                        {
                            HtmlElement container = stack[^2];
                            if (container.Name != null && container.LowerName == tagName.ToLowerInvariant() && !PExceptions.Contains(tagName.ToLowerInvariant()))
                            {
                                stack.RemoveAt(stack.Count - 1);
                                current = stack[^1];
                                continue;
                            }
                        }
                        break;
                    }
                }
                m = next >= data.Length ? Match.Empty : Markup.Match(data, next);
            }
            // Elements left open: an element directly inside one of the same name gives its children to the
            // grandparent; any other gives them to its parent.
            while (stack.Count > 1)
            {
                HtmlElement last = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                HtmlElement before = stack[^1];
                if (last.Parent == null || last.Parent.Parent == null) continue;
                if (last.Parent == before && last.Name?.ToUpperInvariant() == before.Name?.ToUpperInvariant())
                {
                    before.Children.Remove(last);
                    foreach (HtmlNode c in last.Children.ToList()) Append(before.Parent, c);
                    stack.RemoveAt(stack.Count - 1);
                }
                else
                {
                    before.Children.Remove(last);
                    foreach (HtmlNode c in last.Children.ToList()) Append(before, c);
                }
            }
            return root;
        }

        private static void Append(HtmlElement parent, HtmlNode node)
        {
            node.Parent?.Children.Remove(node);
            node.Parent = parent;
            parent.Children.Add(node);
        }
    }
}

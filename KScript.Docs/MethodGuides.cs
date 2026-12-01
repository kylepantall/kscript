using System.Text.RegularExpressions;

namespace KScript.Docs
{
    /// <summary>
    /// One type's method guide, docs/methods/&lt;type&gt;.md: an introduction, then a <c>## -&gt;name()</c> section for each
    /// built-in method that explains it with worked examples. The reference shows each section with its method, and
    /// the docs tests check that every built-in method of the type has one and that its examples give what they say.
    /// </summary>
    public sealed class MethodGuide
    {
        private static readonly Regex MethodHeading = new Regex(@"^## ->([a-z_][a-z0-9_]*)\(\)[ \t]*$", RegexOptions.Multiline | RegexOptions.Compiled);
        private static readonly Regex AnyHeading = new Regex(@"^##[ \t]", RegexOptions.Multiline | RegexOptions.Compiled);

        public string Type { get; private init; }

        /// <summary>The # title.</summary>
        public string Title { get; private init; }

        /// <summary>The markdown between the title and the first method.</summary>
        public string Intro { get; private init; }

        /// <summary>Each method's section, without its heading, in the order written.</summary>
        public IReadOnlyDictionary<string, string> Sections { get; private init; }

        /// <summary>Headings at level 2 that don't name a method as ## ->name().</summary>
        public IReadOnlyList<string> OtherHeadings { get; private init; }

        public static MethodGuide Parse(string type, string markdown)
        {
            markdown = markdown.Replace("\r\n", "\n");
            string title = Regex.Match(markdown, @"^# (.+)$", RegexOptions.Multiline).Groups[1].Value.Trim();
            int bodyStart = markdown.IndexOf('\n', Math.Max(0, markdown.IndexOf("# ", StringComparison.Ordinal))) + 1;
            var headings = AnyHeading.Matches(markdown).Cast<Match>().Where(m => !InFence(markdown, m.Index)).ToList();
            var sections = new Dictionary<string, string>(StringComparer.Ordinal);
            var other = new List<string>();
            for (int i = 0; i < headings.Count; i++)
            {
                int lineEnd = markdown.IndexOf('\n', headings[i].Index);
                if (lineEnd < 0) lineEnd = markdown.Length;
                string line = markdown[headings[i].Index..lineEnd];
                int end = i + 1 < headings.Count ? headings[i + 1].Index : markdown.Length;
                Match method = MethodHeading.Match(line);
                if (!method.Success || sections.ContainsKey(method.Groups[1].Value))
                {
                    other.Add(line);
                    continue;
                }
                sections[method.Groups[1].Value] = markdown[Math.Min(lineEnd + 1, end)..end].Trim('\n') + "\n";
            }
            string intro = markdown[bodyStart..(headings.Count > 0 ? headings[0].Index : markdown.Length)].Trim('\n');
            return new MethodGuide { Type = type, Title = title, Intro = intro, Sections = sections, OtherHeadings = other };
        }

        /// <summary>True when the position is inside a fenced code block, where a ## line is code, not a heading.</summary>
        private static bool InFence(string markdown, int index)
        {
            int open = 0;
            foreach (string line in markdown[..index].Split('\n'))
            {
                int ticks = 0;
                while (ticks < line.Length && line[ticks] == '`') ticks++;
                if (ticks < 3) continue;
                if (open == 0) open = ticks;
                else if (ticks >= open && line.Trim().Length == ticks) open = 0;
            }
            return open > 0;
        }

        private static readonly Dictionary<string, MethodGuide> Loaded = new Dictionary<string, MethodGuide>(StringComparer.Ordinal);

        /// <summary>The types with a guide built into kscript.</summary>
        public static IEnumerable<string> Types =>
            typeof(MethodGuide).Assembly.GetManifestResourceNames()
                .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal) && n.EndsWith(".md", StringComparison.Ordinal))
                .Select(n => n[ResourcePrefix.Length..^3]);

        private const string ResourcePrefix = "KScript.Docs.Methods.";

        /// <summary>The guide built into kscript for a type, or null.</summary>
        public static MethodGuide For(string type)
        {
            lock (Loaded)
            {
                if (Loaded.TryGetValue(type, out MethodGuide guide)) return guide;
                using Stream stream = typeof(MethodGuide).Assembly.GetManifestResourceStream(ResourcePrefix + type + ".md");
                if (stream != null)
                {
                    using var reader = new StreamReader(stream);
                    guide = Parse(type, reader.ReadToEnd());
                }
                return Loaded[type] = guide;
            }
        }
    }
}

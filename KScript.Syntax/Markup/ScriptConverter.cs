using KScript.Metadata;
using System.Text;

using KScript.Syntax.Text;
using KScript.Syntax.Grammar;

namespace KScript.Syntax.Markup
{
    /// <summary>The converted text, and anything that couldn't be carried over exactly.</summary>
    public sealed class ConversionResult
    {
        public string Text { get; internal set; }
        public List<string> Warnings { get; } = new List<string>();
    }

    /// <summary>
    /// Converts scripts between XML (<c>.ks.xml</c>) and the brace-and-newline format (<c>.kscript</c>). Both parse to
    /// the same element tree, so conversion prints that tree in the other syntax. Expressions are copied as written;
    /// comments and doc comments are kept. Where one meaning has two spellings (<c>&lt;let&gt;x = 3&lt;/let&gt;</c> and
    /// <c>&lt;let name="x" value="3"/&gt;</c>) the printer picks one, so converting back gives tidy, stable text.
    /// </summary>
    public static partial class ScriptConverter
    {
        /// <summary>Converts a file's text to the other format, chosen by its path (.kscript becomes XML, anything else .kscript).</summary>
        public static ConversionResult Convert(string text, string path, Func<string, string> importPath = null, Func<string, string, bool> nameList = null, Func<string, ElementInfo> elements = null)
        {
            if (MarkupParser.IsCodePath(path))
            {
                return ToXml(CodeParser.Parse(text), importPath, nameList, elements);
            }
            return ToCode(MarkupParser.Parse(text, DocumentKind.Script), importPath, nameList, elements);
        }

        /// <summary>The path a converted file gets: x.ks.xml becomes x.kscript, and x.kscript becomes x.ks.xml.</summary>
        public static string ConvertedPath(string path)
        {
            if (MarkupParser.IsCodePath(path))
            {
                return path.Substring(0, path.Length - ".kscript".Length) + ".ks.xml";
            }
            if (ScriptFiles.IsXml(path))
            {
                return path.Substring(0, path.Length - ScriptFiles.Xml.Length) + ScriptFiles.Code;
            }
            return path + ScriptFiles.Code;
        }

        /// <param name="importPath">
        /// Rewrites the <c>path</c> of each &lt;import&gt; (given as written, trimmed); null or a function that returns
        /// its input keeps every import as it is. <c>kscript convert</c> uses it to point imports at converted files.
        /// </param>
        /// <param name="nameList">
        /// True for an element's attribute that holds a list of names (<c>&lt;Middleware use&gt;</c>), such as
        /// LanguageCatalog.IsNameList. Such lists are written <c>[a, b]</c> in
        /// .kscript and <c>"a, b"</c> in XML. Null leaves every value as written.
        /// </param>
        public static ConversionResult ToCode(MarkupDocument document, Func<string, string> importPath = null, Func<string, string, bool> nameList = null, Func<string, ElementInfo> elements = null)
        {
            elements ??= Elements;
            var writer = new CodeWriter { ImportPath = importPath ?? (s => s), NameList = nameList ?? NameListFrom(elements), Elements = elements };
            writer.WriteDocument(document);
            return writer.Result;
        }

        public static ConversionResult ToXml(MarkupDocument document, Func<string, string> importPath = null, Func<string, string, bool> nameList = null, Func<string, ElementInfo> elements = null)
        {
            elements ??= Elements;
            // What each argument means depends on the element, so read them by the one rule before printing.
            if (elements != null) CodeArguments.Normalise(document, elements);
            var writer = new XmlWriter { ImportPath = importPath ?? (s => s), NameList = nameList ?? NameListFrom(elements), Elements = elements };
            writer.WriteDocument(document);
            return writer.Result;
        }

        private static Func<string, ElementInfo> elementsHook;
        private static bool elementsLooked;
        private static readonly object elementsLock = new();

        /// <summary>
        /// Describes each element by name (the language catalog), so values are written the way each argument is
        /// read: text in quotes, values and names bare, lists as arrays, handlers in braces. KScript.Language sets it;
        /// when it hasn't been set, the catalog is looked up the first time it is needed. The lookup is done under a
        /// lock, so a conversion on another thread waits for it rather than seeing no catalog and copying values as
        /// written.
        /// </summary>
        public static Func<string, ElementInfo> Elements
        {
            get
            {
                if (elementsHook != null || Volatile.Read(ref elementsLooked)) return elementsHook;
                lock (elementsLock)
                {
                    if (elementsHook == null && !elementsLooked)
                    {
                        try
                        {
                            Type catalog = Type.GetType("KScript.Language.Catalog.LanguageCatalog, KScript.Language");
                            object instance = catalog?.GetProperty("Default")?.GetValue(null);
                            System.Reflection.MethodInfo get = catalog?.GetMethod("GetElement", new[] { typeof(string) });
                            if (instance != null && get != null) elementsHook = name => (ElementInfo)get.Invoke(instance, new object[] { name });
                        }
                        catch (Exception)
                        {
                            // No catalog here (the syntax library on its own): values are copied as written.
                        }
                        Volatile.Write(ref elementsLooked, true);
                    }
                }
                return elementsHook;
            }
            set => elementsHook = value;
        }

        private static Func<string, string, bool> NameListFrom(Func<string, ElementInfo> elements) =>
            elements == null ? (_, _) => false : (element, attribute) => elements(ElementInfo.BareName(element))?.GetAttribute(attribute)?.IsNameList == true;

        #region Shared

        /// <summary>Elements the short form writes as statements of their own: the Lexicon's flow and value statements, fn, import, and assignments, calls and match arms.</summary>
        private static readonly HashSet<string> BlockStatements = Lexicon.Statements
            .Where(s => s.Kind != StatementKind.Declaration || s.Word is "fn" or "import").Select(s => s.Word)
            .Concat(new[] { "kscript", "let", "set", "do", "call", "case", "default" }).ToHashSet(StringComparer.Ordinal);

        internal static bool IsYes(string value) => FlagText.IsYes(value);

        /// <summary>Text content of an element when it holds only text (comments ignored), else null.</summary>
        internal static string TextOf(MarkupElement e)
        {
            if (e.ChildElements.Any())
            {
                return null;
            }
            List<MarkupText> texts = e.Children.OfType<MarkupText>().ToList();
            if (texts.Count == 0)
            {
                return null;
            }
            return string.Concat(texts.Select(t => t.Value));
        }

        /// <summary>Drops layout whitespace (that holds a new line) from both ends of element text.</summary>
        internal static string TrimLayout(string text)
        {
            if (text == null)
            {
                return null;
            }
            int start = 0;
            int end = text.Length;
            int firstNonSpace = 0;
            while (firstNonSpace < text.Length && char.IsWhiteSpace(text[firstNonSpace]))
            {
                firstNonSpace++;
            }
            if (text.Substring(0, firstNonSpace).Contains('\n'))
            {
                start = firstNonSpace;
            }
            int lastNonSpace = text.Length;
            while (lastNonSpace > start && char.IsWhiteSpace(text[lastNonSpace - 1]))
            {
                lastNonSpace--;
            }
            if (text.Substring(lastNonSpace).Contains('\n'))
            {
                end = lastNonSpace;
            }
            return text.Substring(start, Math.Max(0, end - start));
        }

        /// <summary>Removes the common indentation of a multi-line value's later lines and indents them to <paramref name="indent"/>.</summary>
        internal static string Reindent(string value, string indent)
        {
            string[] lines = value.Replace("\r\n", "\n").Split('\n');
            if (lines.Length == 1)
            {
                return value;
            }
            // A line that starts inside a quoted string is part of the string's value, so it is left as written.
            bool[] inString = StartsInsideString(string.Join("\n", lines), lines.Length);
            int common = lines.Select((l, n) => (l, n)).Skip(1).Where(x => !inString[x.n] && x.l.Trim().Length > 0).Select(x => x.l.Length - x.l.TrimStart().Length).DefaultIfEmpty(0).Min();
            // A continuation (|> map(...)) is indented one more step; the inside of an open bracket already is.
            string first = lines[0].TrimEnd();
            if (first.Length > 0 && !"[{(".Contains(first[first.Length - 1]))
            {
                indent += "  ";
            }
            return string.Join("\n", new[] { lines[0] }.Concat(lines.Skip(1).Select((l, n) =>
                inString[n + 1] ? l : l.Trim().Length == 0 ? string.Empty : indent + (l.Length >= common ? l.Substring(common) : l.TrimStart()))));
        }

        /// <summary>For each line of <paramref name="value"/>, whether it starts inside a 'quoted' or "quoted" string.</summary>
        private static bool[] StartsInsideString(string value, int lineCount)
        {
            var inside = new bool[lineCount];
            int line = 0;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '\n')
                {
                    line++;
                }
                else if (c == '`' && StringBlock.Read(value, i, value.Length) is StringBlock block && block.End > i)
                {
                    // A fenced block measures its own indentation from its closing fence, so it moves as a whole.
                    line += value.AsSpan(i, block.End - i).Count('\n');
                    i = block.End - 1;
                }
                else if (c is '"' or '\'' && Quotes.Close(value, i, value.Length) is int close && close > i)
                {
                    for (int j = i + 1; j <= close; j++)
                    {
                        if (value[j] == '\n') inside[++line] = true;
                    }
                    i = close;
                }
            }
            return inside;
        }

        /// <summary>Drops blank first and last lines and the indentation all lines share.</summary>
        internal static List<string> DedentAll(string text)
        {
            List<string> lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).ToList();
            while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
            while (lines.Count > 0 && lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);
            int common = lines.Where(l => l.Length > 0).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
            return lines.Select(l => l.Length >= common ? l.Substring(common) : l).ToList();
        }

        /// <summary>The names a params attribute declares: "who, greeting = 'Hi', count: int" gives who, greeting, count.</summary>
        internal static IEnumerable<string> ParameterNames(string parameters)
        {
            if (string.IsNullOrWhiteSpace(parameters))
            {
                yield break;
            }
            // Every member of a one-of group (add|remove: file) is a parameter of its own.
            foreach (ParameterEntry entry in ParameterList.Read(parameters))
            {
                string name = entry.Name.Trim().TrimStart('$');
                int cut = name.IndexOf(' ');
                yield return (cut < 0 ? name : name.Substring(0, cut)).Trim().TrimStart('.');
            }
        }

        internal static List<string> SplitTopLevel(string text) => TopLevel.Split(text, ',');

        /// <summary>Lexical scopes of variable names, to tell a first assignment (a declaration) from a change.</summary>
        private static readonly System.Text.RegularExpressions.Regex FieldPart =
            new System.Text.RegularExpressions.Regex(@"^[A-Za-z_]\w*\??(\s*:\s*[A-Za-z_][\w.]*(\[\])?\??)?(\s*=\s*\S.*)?$", System.Text.RegularExpressions.RegexOptions.Singleline);

        /// <summary>
        /// The parts of a one-line <c>fields</c> attribute as field lines (<c>login: string</c>, <c>tags: string[] = []</c>),
        /// or null when there is nothing to split or a part isn't a plain field.
        /// </summary>
        internal static List<string> FieldsAsLines(string fields)
        {
            if (string.IsNullOrWhiteSpace(fields))
            {
                return null;
            }
            var parts = new List<string>();
            int depth = 0, start = 0;
            char quote = '\0';
            for (int i = 0; i < fields.Length; i++)
            {
                char c = fields[i];
                if (quote != '\0')
                {
                    if (Quotes.IsEscape(fields, i, fields.Length, quote)) i++;
                    else if (c == quote) quote = '\0';
                    continue;
                }
                if (c is '\'' or '"') quote = c;
                else if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}') depth--;
                else if (c == ',' && depth == 0)
                {
                    parts.Add(fields.Substring(start, i - start).Trim());
                    start = i + 1;
                }
            }
            parts.Add(fields.Substring(start).Trim());
            return quote == '\0' && depth == 0 && parts.All(p => p.Length > 0 && !p.Contains('\n') && FieldPart.IsMatch(p)) ? parts : null;
        }

        private sealed class Scopes
        {
            private readonly List<HashSet<string>> stack = new List<HashSet<string>> { new HashSet<string>(StringComparer.Ordinal) };

            public void Push() => stack.Add(new HashSet<string>(StringComparer.Ordinal));

            public void Pop() => stack.RemoveAt(stack.Count - 1);

            public void Declare(string name)
            {
                if (!string.IsNullOrEmpty(name))
                {
                    stack[stack.Count - 1].Add(name.Trim().TrimStart('$'));
                }
            }

            public bool IsVisible(string name) => stack.Any(s => s.Contains(name.Trim().TrimStart('$')));

            public bool IsInOuterScope(string name) => stack.Take(stack.Count - 1).Any(s => s.Contains(name.Trim().TrimStart('$')));
        }

        #endregion

    }
}

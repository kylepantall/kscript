using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

using KScript.Runtime;
using KScript.Syntax;
using KScript.Syntax.Markup;

namespace KScript.Pages
{
    /// <summary>
    /// The parsed expressions of one page, layout or component file, shared by every request of a server. A request
    /// has its own interpreter and modules, but <c>{ $post.title }</c> parses to the same thing each time, so it is
    /// parsed on the first request that renders it and found here after that, as a script's are in
    /// <see cref="KScript.Runtime.Dependencies.ScriptCache"/>. Kept by the text itself: an edited page's new
    /// expressions are parsed when they are first rendered, and nothing needs to be told that the file changed.
    /// </summary>
    internal sealed class PageParses
    {
        /// <summary>The most files kept; past it they start again.</summary>
        internal const int FileLimit = 4000;

        /// <summary>The most pieces of text kept for one file; past it the file starts again (a page edited many times while kscript serve runs).</summary>
        internal const int TextLimit = 5000;

        private static readonly ConcurrentDictionary<string, PageParses> Files = new(StringComparer.Ordinal);

        private readonly ConcurrentDictionary<(int Mode, string Value), DecodedText> texts = new();

        // The interpreter's own caches (see Interpreter.GetParse and GetTemplate), which lock the dictionary they use.
        internal readonly Dictionary<object, ParseResult> Parsed = new(ReferenceEqualityComparer.Instance);
        internal readonly Dictionary<object, Template> Templates = new(ReferenceEqualityComparer.Instance);
        internal readonly Dictionary<object, OldSpelling> Spellings = new(ReferenceEqualityComparer.Instance);

        /// <summary>The parses of the file at <paramref name="path"/>.</summary>
        public static PageParses For(string path)
        {
            if (Files.TryGetValue(path, out PageParses known) && known.texts.Count < TextLimit) return known;
            if (Files.Count >= FileLimit) Files.Clear();
            var made = new PageParses();
            Files[path] = made;
            return made;
        }

        /// <summary>Gives <paramref name="module"/> (a request's module for the file) the shared parses.</summary>
        public void Share(Module module)
        {
            module.ParseCache = Parsed;
            module.TemplateCache = Templates;
            module.OldSpellingCache = Spellings;
        }

        /// <summary>The same text object for the same source in every request, which is what the parses are kept by.</summary>
        public DecodedText Text(int mode, string value) => texts.GetOrAdd((mode, value), key => DecodedText.Plain(key.Value, 0));

        /// <summary>Forgets every file: for tests.</summary>
        internal static void Clear() => Files.Clear();

        /// <summary>How many pieces of text are kept for the file at <paramref name="path"/>: for tests.</summary>
        internal static int Count(string path) => Files.TryGetValue(path, out PageParses known) ? known.texts.Count : 0;
    }
}

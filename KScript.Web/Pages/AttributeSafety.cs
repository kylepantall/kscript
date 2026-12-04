using System;
using System.Collections.Generic;
using System.Linq;

namespace KScript.Pages
{
    /// <summary>
    /// The attribute rules that keep a page's { } values from becoming code. HTML escaping stops a value leaving its
    /// attribute, but the browser still reads a URL attribute's address and runs an onclick's text as JavaScript, so
    /// a value there needs more: an address that starts with a value can't be a javascript: link, and a value can't
    /// go into an event handler or an iframe's srcdoc at all.
    /// </summary>
    internal static class AttributeSafety
    {
        /// <summary>What an address a value made unsafe is replaced with, so the link still renders but goes nowhere.</summary>
        public const string BlockedUrl = "about:blank#blocked";

        /// <summary>Attributes whose value the browser follows as an address.</summary>
        private static readonly HashSet<string> UrlAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "href", "src", "action", "formaction", "poster", "cite", "background", "ping", "xlink:href", "codebase", "data", "manifest",
        };

        public static bool IsUrlAttribute(string name) => UrlAttributes.Contains(name);

        /// <summary>
        /// True for an attribute the browser runs or renders as code: an event handler (onclick, onload...) or an
        /// iframe's srcdoc. KScript's own on-click handlers have a dash and are not these.
        /// </summary>
        public static bool IsCodeAttribute(string name)
        {
            if (string.Equals(name, "srcdoc", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.Length < 3 || !name.StartsWith("on", StringComparison.OrdinalIgnoreCase)) return false;
            for (int i = 2; i < name.Length; i++)
                if (!char.IsAsciiLetter(name[i])) return false;
            return true;
        }

        /// <summary>The error for a { } value in an attribute the browser runs as code.</summary>
        public static PageException CodeAttributeError(string name) => string.Equals(name, "srcdoc", StringComparison.OrdinalIgnoreCase)
            ? new PageException("srcdoc can't hold { } values: the browser reads it as a whole HTML page, so a value could add a script to it. Give the iframe a src instead.")
            : new PageException($"{name} can't hold {{ }} values: the browser runs it as JavaScript, so a value could break out of its quotes. Put the value in a data- attribute (data-id=\"{{ $id }}\") for the script to read, or use a live handler (on-{name.Substring(2).ToLowerInvariant()}).");

        /// <summary>
        /// True when the written attribute leaves its address's start to a value: nothing before its first { fixes a
        /// scheme or a path, so the value could start with javascript:.
        /// </summary>
        public static bool ValueStartsUrl(string written)
        {
            int open = written.IndexOf('{');
            if (open < 0) return false;
            string before = written.Substring(0, open).TrimStart();
            if (before.Length == 0) return true;
            return before.IndexOfAny(new[] { ':', '/', '?', '#' }) < 0;
        }

        /// <summary>The address, or <see cref="BlockedUrl"/> when it would run code (javascript:, vbscript:).</summary>
        public static string SafeUrl(string url) => RunsCode(url) ? BlockedUrl : url;

        /// <summary>True for an address whose scheme runs code (<see cref="KScript.Runtime.UrlSafety.RunsCode"/>).</summary>
        public static bool RunsCode(string url) => KScript.Runtime.UrlSafety.RunsCode(url);

        /// <summary>CSS that loads or runs something: a value holding one of these could fetch from another site or, in old browsers, run script.</summary>
        private static readonly string[] CssLoaders = { "url(", "image-set(", "expression(", "javascript:", "vbscript:", "@import", "behavior", "-moz-binding", "src(" };

        /// <summary>
        /// True when a value may go into a style attribute between the page's own CSS: no character that ends the
        /// declaration or starts another (; { } quotes, a comment, an escape) and nothing that loads or runs anything.
        /// </summary>
        public static bool IsSafeCssValue(string value) =>
            value.IndexOfAny(new[] { ';', '{', '}', '\\', '"', '\'', '<', '>', '\n', '\r' }) < 0 && !value.Contains("/*", StringComparison.Ordinal) && !LoadsSomething(value);

        /// <summary>
        /// True when a whole style the page worked out (style="{ $css }") loads or runs something. Escapes count too,
        /// since CSS reads u\72l( as url(.
        /// </summary>
        public static bool LoadsSomething(string css)
        {
            if (css.IndexOf('\\') >= 0 || css.IndexOf('<') >= 0) return true;
            string squeezed = new string(css.Where(c => !char.IsWhiteSpace(c)).ToArray()).Replace("/**/", string.Empty);
            return CssLoaders.Any(loader => squeezed.Contains(loader, StringComparison.OrdinalIgnoreCase));
        }
    }
}

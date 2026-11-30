using System;
using System.Collections.Generic;
using System.Linq;

namespace KScript.Pages
{
    /// <summary>
    /// Element names that are never looked up in _components/: standard HTML and SVG elements, and KScript's own page elements.
    /// Any other name (hero, person-card, …) is a component when a matching file exists.
    /// </summary>
    public static class PageElementNames
    {
        /// <summary>Packages loaded by the renderer for every page.</summary>
        public static readonly IReadOnlyList<string> DefaultPackages = Array.AsReadOnly(new[] { "KScript.IO", "KScript.Markdown", "KScript.Web" });

        /// <summary>
        /// KScript's own page elements, each with how the page template treats it. This is the one list: the template,
        /// the renderer and the editor all read it.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, PageControl> Control = new Dictionary<string, PageControl>(StringComparer.OrdinalIgnoreCase)
        {
            ["let"] = PageControl.Statement | PageControl.OwnLine,
            ["set"] = PageControl.Statement | PageControl.OwnLine,
            ["do"] = PageControl.Statement | PageControl.OwnLine,
            ["if"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent,
            ["elif"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent,
            ["else"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent,
            ["for"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent,
            ["while"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent,
            ["match"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent,
            ["case"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent,
            ["default"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent,
            ["layout"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent,
            ["prop"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent,
            ["markdown"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent,
            ["respond"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent,
            ["include"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent,
            ["state"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent,
            ["slot"] = PageControl.Statement,
            ["live"] = PageControl.Statement,
            ["import"] = PageControl.None,
            ["placeholder"] = PageControl.None,
            // Removed: <respond redirect="..."> replaced it. It is still read as KScript, so it says so instead of becoming HTML.
            ["redirect"] = PageControl.Statement | PageControl.OwnLine | PageControl.Dedent | PageControl.Retired,
        };

        /// <summary>KScript's page elements that work today: never HTML, never a component.</summary>
        public static readonly IReadOnlySet<string> KScript = new HashSet<string>(
            Control.Where(c => !c.Value.HasFlag(PageControl.Retired)).Select(c => c.Key), StringComparer.OrdinalIgnoreCase);

        /// <summary>True for any of KScript's page elements, a retired one included.</summary>
        public static bool IsKScript(string name) => Control.ContainsKey(name);

        /// <summary>True when the element has every one of these traits.</summary>
        public static bool Has(string name, PageControl traits) =>
            name != null && Control.TryGetValue(name, out PageControl own) && (own & traits) == traits;

        public static readonly IReadOnlySet<string> Html = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "a", "abbr", "address", "area", "article", "aside", "audio", "b", "base", "bdi", "bdo", "blockquote", "body", "br",
            "button", "canvas", "caption", "cite", "code", "col", "colgroup", "data", "datalist", "dd", "del", "details", "dfn",
            "dialog", "div", "dl", "dt", "em", "embed", "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3",
            "h4", "h5", "h6", "head", "header", "hgroup", "hr", "html", "i", "iframe", "img", "input", "ins", "kbd", "label",
            "legend", "li", "link", "main", "map", "mark", "menu", "meta", "meter", "nav", "noscript", "object", "ol",
            "optgroup", "option", "output", "p", "param", "picture", "pre", "progress", "q", "rp", "rt", "ruby", "s", "samp",
            "script", "search", "section", "select", "small", "source", "span", "strong", "style", "sub", "summary", "sup",
            "table", "tbody", "td", "template", "textarea", "tfoot", "th", "thead", "time", "title", "tr", "track", "u", "ul",
            "var", "video", "wbr",
            // SVG and MathML roots, and the SVG children people write inline most often
            "svg", "math", "path", "g", "circle", "rect", "line", "polyline", "polygon", "ellipse", "text", "tspan", "defs",
            "use", "symbol", "clippath", "mask", "pattern", "lineargradient", "radialgradient", "stop", "filter", "image",
            "foreignobject", "marker", "view",
            // obsolete but still parsed by browsers
            "center", "font", "marquee", "frame", "frameset", "noframes", "big", "tt", "strike", "acronym", "applet",
        };

        /// <summary>True when &lt;name&gt; may be a component from _components/.</summary>
        public static bool CanBeComponent(string name) =>
            name.Contains('-') || (!Html.Contains(name) && !KScript.Contains(name));
    }

    /// <summary>How the page template treats one of KScript's page elements (<see cref="PageElementNames.Control"/>).</summary>
    [Flags]
    public enum PageControl
    {
        /// <summary>A KScript element the template parses like HTML: <c>import</c>, <c>placeholder</c>.</summary>
        None = 0,

        /// <summary>The template reads it as KScript (never a void HTML element) and it outputs nothing of its own tag.</summary>
        Statement = 1,

        /// <summary>Written on its own line, it leaves no blank line behind.</summary>
        OwnLine = 2,

        /// <summary>Its body, written on its own lines, is dedented to line up with the HTML around it.</summary>
        Dedent = 4,

        /// <summary>Removed: it gives an error saying what replaced it, and the editor doesn't offer it.</summary>
        Retired = 8,
    }
}

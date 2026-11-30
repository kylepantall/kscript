using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

using KScript.Syntax.Text;

namespace KScript.Scaffolding
{
    /// <summary>Case conversions for names given to <c>kscript make</c>: HeroBanner, hero-banner, hero_banner, …</summary>
    public static class StubNames
    {
        /// <summary>Splits a name into words, as <see cref="NameCase.Words"/> does.</summary>
        public static List<string> Words(string name) => NameCase.Words(name);

        /// <summary>Route segments like [id] are kept exactly as written.</summary>
        private static bool IsRouteParam(string s) => s.Length > 2 && s[0] == '[' && s[^1] == ']';

        public static string Kebab(string s) => IsRouteParam(s) ? s : NameCase.Kebab(s);

        public static string Snake(string s) => IsRouteParam(s) ? s : NameCase.Snake(s);

        public static string Pascal(string s) => IsRouteParam(s) ? s : NameCase.Pascal(s);

        public static string Camel(string s) => IsRouteParam(s) ? s : NameCase.Camel(s);

        /// <summary>"heroBanner" becomes "Hero Banner"; acronyms such as "FAQ" stay upper case.</summary>
        public static string Title(string s) => IsRouteParam(s) ? s : NameCase.Title(s);

        /// <summary>The KScript variable an attribute becomes inside a component: sub-title is $sub_title.</summary>
        public static string Var(string s) => s.Trim().Replace('-', '_');

    }
}

using System.Text;

namespace KScript.Runtime
{
    /// <summary>Whether an address would run code when a browser follows it: page attributes and Markdown links both ask.</summary>
    public static class UrlSafety
    {
        /// <summary>Schemes that run code in the page when followed.</summary>
        private static readonly string[] ScriptSchemes = { "javascript", "vbscript" };

        /// <summary>
        /// True for an address whose scheme runs code (javascript:, vbscript:). Read as a browser reads it: leading
        /// spaces and control characters are skipped, tabs and line breaks anywhere are dropped, HTML entities are
        /// decoded, and case is ignored.
        /// </summary>
        public static bool RunsCode(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            string decoded = url.IndexOf('&') >= 0 ? System.Net.WebUtility.HtmlDecode(url) : url;
            var scheme = new StringBuilder();
            bool started = false;
            foreach (char c in decoded)
            {
                if (c is '\t' or '\n' or '\r') continue;
                if (!started && (c <= ' ' || char.IsControl(c))) continue;
                started = true;
                if (c == ':') return Array.IndexOf(ScriptSchemes, scheme.ToString()) >= 0;
                if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.')) return false;
                scheme.Append(char.ToLowerInvariant(c));
                if (scheme.Length > 16) return false;
            }
            return false;
        }
    }
}

using System;

namespace KScript.Syntax.Text
{
    /// <summary>
    /// The one way a hover, suggestion or doc page wraps code in a Markdown fence. The fence is one backtick longer than
    /// the longest run of backticks in the code, so an example that holds a ```csv text block stays one code block
    /// instead of closing the fence early and showing the rest as prose.
    /// </summary>
    public static class MarkdownFence
    {
        /// <summary><paramref name="code"/> in a fence tagged <paramref name="language"/>: ```kscript-code ... ```, or ```` when the code holds ```.</summary>
        public static string Wrap(string language, string code)
        {
            string fence = new string('`', Math.Max(3, LongestRun(code ?? string.Empty) + 1));
            return fence + language + "\n" + code + "\n" + fence;
        }

        private static int LongestRun(string text)
        {
            int longest = 0, run = 0;
            foreach (char c in text)
            {
                run = c == '`' ? run + 1 : 0;
                longest = Math.Max(longest, run);
            }
            return longest;
        }
    }
}

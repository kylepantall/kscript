namespace KScript.Syntax.Text
{
    /// <summary>
    /// A yes/no written as text: an attribute such as <c>const="yes"</c>, an environment variable or an option value.
    /// yes, y, true, 1 and on are true; no, n, false, 0, off and nothing at all are false. The one reader, which the
    /// runtime, the converter, the analyzer and the docs share, so they agree on <c>const="on"</c>.
    /// </summary>
    public static class FlagText
    {
        /// <summary>True or false, or null when <paramref name="text"/> is neither.</summary>
        public static bool? Read(string text) => (text ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "yes" or "y" or "true" or "1" or "on" => true,
            "no" or "n" or "false" or "0" or "off" or "" => false,
            _ => null,
        };

        /// <summary>True when the text says yes.</summary>
        public static bool IsYes(string text) => Read(text) == true;

        /// <summary>True when the text is written and says no: nothing at all doesn't count.</summary>
        public static bool IsNo(string text) => !string.IsNullOrWhiteSpace(text) && Read(text) == false;
    }
}

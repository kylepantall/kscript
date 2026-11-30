using System.Text.RegularExpressions;

namespace KScript.Language.Features
{
    /// <summary>
    /// Text in a native type's literal form, the way the editor colours it: a slash path, a MIME type, a URL, an email,
    /// a UUID, a version, an IP or CIDR, an ISO date, a hex colour or a duration. A quoted value of this shape
    /// (<c>'application/octet-stream'</c>, <c>'/docs'</c>) is coloured like a bare native (<c>/api/health</c>), not like text.
    /// The .kscript grammar's <c>nativeString</c> rule holds the same pattern (EditorConventionTests compares them).
    /// </summary>
    public static class NativeLiterals
    {
        /// <summary>The shapes, as one alternation. Anchored by <see cref="IsNative"/>.</summary>
        public const string Pattern = @"(?:(?:application|audio|font|image|message|model|multipart|text|video)/[A-Za-z0-9][\w.+-]*(?:\s*;\s*[\w-]+=[\w.-]+)*|/(?:[\w.~%-]+|\{[A-Za-z_]\w*[?*]?\})(?:/(?:[\w.~%-]+|\{[A-Za-z_]\w*[?*]?\}))*/?|/|(?i:https?|wss?|ftp)://[^\s'""]+|[A-Za-z0-9._%+-]+@[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?)+|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|v?\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?|\d{1,3}(?:\.\d{1,3}){3}(?:/\d{1,2})?|\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}:?\d{2})?)?|#(?:[0-9a-fA-F]{3,4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})|(?:\d+(?:\.\d+)?(?:ms|min|mo|y|w|d|h|m|s))+)";

        private static readonly Regex Whole = new Regex("^" + Pattern + "$", RegexOptions.CultureInvariant);

        /// <summary>Whether the text inside a string's quotes is a native type's literal form.</summary>
        public static bool IsNative(string text) => !string.IsNullOrEmpty(text) && Whole.IsMatch(text);
    }
}

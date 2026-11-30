using System.Globalization;

using KScript.Runtime;

namespace KScript.Http
{
    /// <summary>
    /// Links only this app could have made: @signed_url() adds an expires time (when given) and a signature, an HMAC
    /// of the path and query under a key made from KSCRIPT_SECRET. $request.has_valid_signature and the signed
    /// middleware check them, so an unsubscribe or download link can't be changed or used after it runs out.
    /// </summary>
    internal static class SignedUrls
    {
        private const string Purpose = "signed_url";

        /// <summary>The URL with ?expires= (seconds since 1970, when <paramref name="expires"/> is set) and &amp;signature= added.</summary>
        public static string Sign(string url, DateTime? expires)
        {
            if (url.Contains('#')) url = url.Substring(0, url.IndexOf('#'));
            if (expires != null)
                url += (url.Contains('?') ? "&" : "?") + "expires=" + ((long)(expires.Value - DateTime.UnixEpoch).TotalSeconds).ToString(CultureInfo.InvariantCulture);
            return url + (url.Contains('?') ? "&" : "?") + "signature=" + AppSecret.Sign(Purpose, Canonical(url));
        }

        /// <summary>The path unescaped (servers hand it on decoded) with the query as sent, so both sides sign the same text.</summary>
        private static string Canonical(string url)
        {
            int question = url.IndexOf('?');
            string path = question < 0 ? url : url.Substring(0, question);
            return Uri.UnescapeDataString(path) + (question < 0 ? string.Empty : url.Substring(question));
        }

        /// <summary>
        /// Whether a path with its query (as the request sent it) carries a signature this app made for exactly that
        /// path and query, and hasn't run out. The signature must come last, as @signed_url() puts it.
        /// </summary>
        public static bool IsValid(string url, DateTime now)
        {
            if (string.IsNullOrEmpty(url)) return false;
            int at = url.LastIndexOf("signature=", StringComparison.Ordinal);
            if (at <= 0 || (url[at - 1] != '?' && url[at - 1] != '&')) return false;
            string signature = url.Substring(at + "signature=".Length);
            string signed = url.Substring(0, at - 1);
            if (!AppSecret.Verify(Purpose, Canonical(signed), signature)) return false;
            int question = signed.IndexOf('?');
            if (question < 0) return true;
            foreach (string pair in signed.Substring(question + 1).Split('&'))
            {
                if (!pair.StartsWith("expires=", StringComparison.Ordinal)) continue;
                return long.TryParse(pair.Substring(8), NumberStyles.None, CultureInfo.InvariantCulture, out long seconds)
                    && DateTime.UnixEpoch.AddSeconds(seconds) > now;
            }
            return true;
        }

        /// <summary>$request.has_valid_signature, worked out once per request.</summary>
        public static bool IsValid(Dictionary<string, object> request, DateTime now) =>
            IsValid(Values.ToStr(request.GetValueOrDefault(KScript.Pages.RequestFields.Url.Name)), now);
    }
}

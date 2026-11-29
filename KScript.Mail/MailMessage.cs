using System.Text.RegularExpressions;

using KScript.Runtime;

namespace KScript.Mail
{
    /// <summary>One email, ready to send: who it goes to, its subject, its HTML and text bodies and its attachments.</summary>
    internal sealed class MailMessage
    {
        public List<string> To { get; set; } = new List<string>();
        public List<string> Cc { get; set; } = new List<string>();
        public List<string> Bcc { get; set; } = new List<string>();
        public string From { get; set; }
        public string ReplyTo { get; set; }
        public string Subject { get; set; }
        public string Html { get; set; }
        public string Text { get; set; }

        /// <summary>The view the HTML came from, such as mail/welcome, or null.</summary>
        public string View { get; set; }

        /// <summary>Full paths of the files to attach.</summary>
        public List<string> Attachments { get; set; } = new List<string>();

        /// <summary>What a script sees: the message as a map, and is_queued when it went on a queue.</summary>
        public Dictionary<string, object> ToMap(bool queued) => new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["to"] = To.Cast<object>().ToList(),
            ["cc"] = Cc.Cast<object>().ToList(),
            ["bcc"] = Bcc.Cast<object>().ToList(),
            ["from"] = From,
            ["reply_to"] = ReplyTo,
            ["subject"] = Subject,
            ["html"] = Html,
            ["text"] = Text,
            ["view"] = View,
            ["attachments"] = Attachments.Select(a => (object)Path.GetFileName(a)).ToList(),
            ["is_queued"] = queued,
        };

        /// <summary>The fields a queued send keeps, to send it again in the worker.</summary>
        public Dictionary<string, object> ToFields()
        {
            Dictionary<string, object> map = ToMap(queued: true);
            map["attachments"] = Attachments.Cast<object>().ToList();
            map.Remove("is_queued");
            return map;
        }

        public static MailMessage FromFields(Dictionary<string, object> fields)
        {
            static List<string> Strings(object value) => value is List<object> list ? list.Select(Values.ToStr).ToList() : new List<string>();
            static string Text(object value) => value == null ? null : Values.ToStr(value);
            return new MailMessage
            {
                To = Strings(fields.GetValueOrDefault("to")),
                Cc = Strings(fields.GetValueOrDefault("cc")),
                Bcc = Strings(fields.GetValueOrDefault("bcc")),
                From = Text(fields.GetValueOrDefault("from")),
                ReplyTo = Text(fields.GetValueOrDefault("reply_to")),
                Subject = Text(fields.GetValueOrDefault("subject")),
                Html = Text(fields.GetValueOrDefault("html")),
                Text = Text(fields.GetValueOrDefault("text")),
                View = Text(fields.GetValueOrDefault("view")),
                Attachments = Strings(fields.GetValueOrDefault("attachments")),
            };
        }

        private static readonly Regex Tags = new Regex(@"<(script|style|head)\b.*?</\1>|<[^>]+>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Blocks = new Regex(@"</?(p|div|br|h[1-6]|li|tr|table|ul|ol)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Links = new Regex(@"<a\b[^>]*\bhref\s*=\s*[""']([^""']*)[""'][^>]*>(.*?)</a>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex BlankLines = new Regex(@"\n\s*\n\s*(\n\s*)+", RegexOptions.Compiled);

        /// <summary>A plain-text copy of an HTML body, for mail readers that don't show HTML.</summary>
        public static string PlainText(string html)
        {
            if (string.IsNullOrEmpty(html)) return html;
            // A link keeps its address, so the text copy (and the log driver) can still be followed: "Sign in (https://...)".
            string text = Links.Replace(html, m => m.Groups[2].Value.Trim() + " (" + m.Groups[1].Value + ")");
            text = Blocks.Replace(text, "\n");
            text = Tags.Replace(text, string.Empty);
            text = System.Net.WebUtility.HtmlDecode(text);
            text = string.Join("\n", text.Replace("\r", string.Empty).Split('\n').Select(l => l.Trim()));
            return BlankLines.Replace(text, "\n\n").Trim();
        }
    }
}

using KScript.Runtime;

using Message = KScript.Mail.MailMessage;

namespace KScript.Mail
{
    /// <summary>
    /// @fake_mail(): from then on in the run, mail is kept here instead of sent, queued or not, so a test can check
    /// what went out: <c>$mail->sent('joan@example.com')</c>, <c>$mail->has_sent('joan@example.com')</c>.
    /// </summary>
    public sealed class FakeMailer : IKObject
    {
        internal const string Key = "KScript.Mail.fake";

        private readonly List<Dictionary<string, object>> messages = new List<Dictionary<string, object>>();

        public string TypeName => KScript.Metadata.KType.FakeMail;

        public string ToText() => $"fake mailer ({messages.Count} sent)";

        /// <summary>The run's fake mailer, or null when there is none (and <paramref name="create"/> is false).</summary>
        internal static FakeMailer Of(KScriptHost host, bool create = false)
        {
            lock (host.Items)
            {
                if (host.Items.TryGetValue(Key, out object f) && f is FakeMailer fake) return fake;
                if (!create) return null;
                fake = new FakeMailer();
                host.Items[Key] = fake;
                return fake;
            }
        }

        internal static FakeMailer Start(KScriptHost host)
        {
            var fake = new FakeMailer();
            lock (host.Items) host.Items[Key] = fake;
            return fake;
        }

        internal Dictionary<string, object> Record(Message message, bool queued)
        {
            Dictionary<string, object> map = message.ToMap(queued);
            lock (messages) messages.Add(map);
            return map;
        }

        public bool TryGetMember(string name, out object value)
        {
            value = null;
            return false;
        }

        public bool TryCallMethod(CallContext call, string name, out object result)
        {
            switch (name)
            {
                case "sent":
                    result = Matching(call).Select(Copy).ToList();
                    return true;
                case "queued":
                    result = Matching(call).Where(m => m["is_queued"] is true).Select(Copy).ToList();
                    return true;
                case "has_sent":
                    result = Matching(call).Any();
                    return true;
                case "count":
                    if (call.Count > 0) throw new KScriptException("->count() takes no arguments. To count the mail to one address, use ->count_of('joan@example.com').", ErrorTypes.Argument);
                    lock (messages) result = (double)messages.Count;
                    return true;
                case "count_of":
                    result = (double)Matching(call).Count();
                    return true;
                case "clear":
                    lock (messages)
                    {
                        result = (double)messages.Count;
                        messages.Clear();
                    }
                    return true;
                default:
                    result = null;
                    return false;
            }
        }

        private static object Copy(Dictionary<string, object> m) => new Dictionary<string, object>(m, StringComparer.Ordinal);

        /// <summary>The messages, or only those sent to (or copied to) the address given as the first argument.</summary>
        private List<Dictionary<string, object>> Matching(CallContext call)
        {
            List<Dictionary<string, object>> all;
            lock (messages) all = messages.ToList();
            if (!call.Has(0) || call.Arg(0) == null) return all;
            List<string> wanted = Addresses.Of(call.Arg(0), "to").Select(Addresses.Bare).ToList();
            return all.Where(m => new[] { "to", "cc", "bcc" }
                .SelectMany(k => m[k] as List<object> ?? new List<object>())
                .Any(a => wanted.Contains(Addresses.Bare(Values.ToStr(a)), StringComparer.OrdinalIgnoreCase))).ToList();
        }

        internal static readonly (string Name, string Params, string Description, string Returns)[] Methods =
        {
            ("sent", "to?", "The mail sent so far, queued or not, or only the mail to one address (or user): each a map of to, cc, bcc, from, reply_to, subject, html, text, view, attachments and is_queued.", KScript.Metadata.KType.List),
            ("queued", "to?", "The mail that was sent with queue, or only the mail to one address.", KScript.Metadata.KType.List),
            ("has_sent", "to", "True when mail went to the address (or user), as to, cc or bcc.", KScript.Metadata.KType.Bool),
            ("count", "", "How many messages were sent.", KScript.Metadata.KType.Number),
            ("count_of", "to", "How many messages went to one address (or user).", KScript.Metadata.KType.Number),
            ("clear", "", "Forgets the mail sent so far, and returns how many there were.", KScript.Metadata.KType.Number),
        };
    }

    /// <summary>Email addresses from what a script passes: text, an email, a user (a map or record with an email), or a list of them.</summary>
    internal static class Addresses
    {
        public static List<string> Of(object value, string field)
        {
            var found = new List<string>();
            Add(Values.Unwrap(value), field, found);
            return found;
        }

        private static void Add(object value, string field, List<string> found)
        {
            switch (value)
            {
                case null:
                    return;
                case string text:
                    foreach (string part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) found.Add(part);
                    return;
                case ISemanticText semantic:
                    found.Add(semantic.Text);
                    return;
                case List<object> list:
                    foreach (object item in list) Add(Values.Unwrap(item), field, found);
                    return;
                case Dictionary<string, object> map when map.TryGetValue("email", out object email) && email != null:
                    Add(Values.Unwrap(email), field, found);
                    return;
                case IKObject obj when obj.TryGetMember("email", out object email) && email != null:
                    Add(Values.Unwrap(email), field, found);
                    return;
                default:
                    throw new KScriptException($"{field}: needs an email address, a user with an email, or a list of them, not {Values.Describe(value)}.", ErrorTypes.Argument);
            }
        }

        /// <summary>joan@example.com from "Joan Clarke &lt;joan@example.com&gt;".</summary>
        public static string Bare(string address)
        {
            if (address == null) return null;
            int open = address.LastIndexOf('<');
            int close = address.LastIndexOf('>');
            return (open >= 0 && close > open ? address.Substring(open + 1, close - open - 1) : address).Trim();
        }
    }
}

using KScript.Runtime;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;

namespace KScript.Auth.Provider
{
    // Asking apps which subscriptions someone has with them, before their account is deleted. The question is a JWT
    // signed with the ID token key, naming the account and lasting a minute, POSTed to the app's subscriptions_uri:
    // the app checks it with the JWKS it already trusts and answers only for the account named. An app that can't be
    // asked, or answers with something unusable, is reported as not checked, never as having nothing.
    public sealed partial class OidcProvider
    {
        public const string SubscriptionsQueryType = "subscriptions-query+jwt";
        private const int MaxSubscriptions = 20, MaxAnswerBytes = 64 * 1024;

        /// <summary>Tests replace it: posts a question and gives the status code and body, or throws.</summary>
        internal static Func<string, string, (int Status, string Body)> AskApp = Ask;

        /// <summary>The signed question for one app about one account.</summary>
        public string SignSubscriptionsQuery(string clientId, string subject)
        {
            double now = Math.Floor(Now());
            var claims = new Dictionary<string, object>
            {
                ["iss"] = Issuer, ["aud"] = clientId, ["iat"] = now, ["exp"] = now + 60, ["jti"] = NewId(16),
                ["sub_id"] = new Dictionary<string, object> { ["format"] = "iss_sub", ["iss"] = Issuer, ["sub"] = subject },
            };
            return Jose.Sign(keys[0], new Dictionary<string, object> { ["typ"] = SubscriptionsQueryType }, claims);
        }

        /// <summary>
        /// Asks every app with a subscriptions_uri at once (only those with block_deletion_with_subscriptions when
        /// blockingOnly). One map per app: client_id, client_name, blocking, checked, subscriptions (each name, store,
        /// renews, ends_at and manage_url) and blocks: true when it is blocking and one of them still renews.
        /// </summary>
        public List<object> Subscriptions(string subject, bool blockingOnly = false, Action<string> log = null)
        {
            var apps = clients.Values.Where(c => c.SubscriptionsUri != null && (!blockingOnly || c.BlockDeletionWithSubscriptions)).ToList();
            var answers = Task.WhenAll(apps.Select(app => Task.Run(() =>
            {
                try
                {
                    var (status, body) = AskApp(app.SubscriptionsUri, SignSubscriptionsQuery(app.Id, subject));
                    if (status is >= 200 and < 300 && ParseSubscriptions(body) is { } found) return found;
                    log?.Invoke($"subscriptions answer from {app.Id} unusable (HTTP {status})");
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
                {
                    log?.Invoke($"subscriptions not reachable at {app.Id}: {(ex is TaskCanceledException ? "timed out" : ex.Message)}");
                }
                return null;
            }))).GetAwaiter().GetResult();
            return apps.Select((app, i) =>
            {
                var found = answers[i];
                return (object)new Dictionary<string, object>
                {
                    ["client_id"] = app.Id, ["client_name"] = app.Name, ["blocking"] = app.BlockDeletionWithSubscriptions,
                    ["checked"] = found != null, ["subscriptions"] = found ?? new List<object>(),
                    ["blocks"] = app.BlockDeletionWithSubscriptions && found != null && found.Any(s => ((Dictionary<string, object>)s)["renews"] is true),
                };
            }).ToList();
        }

        /// <summary>An app's answer, {"subscriptions": [...]}; anything malformed in it is dropped, not trusted. Null when it isn't that shape.</summary>
        internal static List<object> ParseSubscriptions(string body)
        {
            object parsed;
            try { parsed = Values.ParseJson(body ?? string.Empty); }
            catch (KScriptException) { return null; }
            if ((parsed as Dictionary<string, object>)?.GetValueOrDefault("subscriptions") is not List<object> list) return null;
            var result = new List<object>();
            foreach (object item in list.Take(MaxSubscriptions))
            {
                if (item is not Dictionary<string, object> s || Text(s, "name", 80) is not string name) continue;
                string ends = Text(s, "ends_at", 40);
                result.Add(new Dictionary<string, object>
                {
                    ["name"] = name,
                    ["store"] = Text(s, "store", 30),
                    ["renews"] = s.GetValueOrDefault("renews") is true,
                    ["ends_at"] = ends != null && DateTimeOffset.TryParse(ends, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                        ? at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) : null,
                    ["manage_url"] = s.GetValueOrDefault("manage_url") is string url && Uri.TryCreate(url, UriKind.Absolute, out Uri uri) && uri.Scheme == Uri.UriSchemeHttps
                        ? uri.ToString() : null,
                });
            }
            return result;
        }

        private static string Text(Dictionary<string, object> map, string field, int max) =>
            map.GetValueOrDefault(field) is string s && s.Trim() is { Length: > 0 } t ? (t.Length > max ? t[..max] : t) : null;

        private static (int, string) Ask(string uri, string query)
        {
            using var content = new StringContent(query, Encoding.ASCII);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/jwt");
            using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };
            request.Headers.Accept.ParseAdd("application/json");
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var response = Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token).GetAwaiter().GetResult();
            using var stream = response.Content.ReadAsStream(cancel.Token);
            var buffer = new byte[MaxAnswerBytes + 1];
            int read = 0, n;
            while (read < buffer.Length && (n = stream.ReadAsync(buffer.AsMemory(read), cancel.Token).AsTask().GetAwaiter().GetResult()) > 0) read += n;
            return ((int)response.StatusCode, read > MaxAnswerBytes ? null : Encoding.UTF8.GetString(buffer, 0, read));
        }
    }
}

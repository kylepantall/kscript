using KScript.Runtime;
using System.Net.Http.Headers;
using System.Text;

namespace KScript.Auth.Provider
{
    // Telling apps an account was deleted: a Security Event Token (RFC 8417) per app, pushed over HTTPS (RFC 8935)
    // and signed with the ID token key, so the app checks it with the JWKS it already trusts. A notice is retried
    // until the app answers 2xx, then forgotten.
    public sealed partial class OidcProvider
    {
        public const string AccountPurged = "https://schemas.openid.net/secevent/risc/event-type/account-purged";
        public const string Verification = "https://schemas.openid.net/secevent/ssf/event-type/verification";

        /// <summary>Seconds to wait after the n-th failed attempt; the last repeats.</summary>
        internal static readonly double[] RetrySeconds = { 60, 5 * 60, 30 * 60, 2 * 3600, 6 * 3600, 24 * 3600 };

        /// <summary>Tests replace it: posts a notice and gives the status code, or throws.</summary>
        internal static Func<string, string, int> PostNotice = Post;

        private int delivering;

        /// <summary>A signed account-purged (or verification) event for one app.</summary>
        public string SignEvent(string clientId, string subject, string verificationState = null)
        {
            var events = new Dictionary<string, object>();
            var claims = new Dictionary<string, object>
            {
                ["iss"] = Issuer, ["aud"] = clientId, ["iat"] = Math.Floor(Now()), ["jti"] = NewId(16), ["events"] = events,
            };
            if (verificationState != null) events[Verification] = new Dictionary<string, object> { ["state"] = verificationState };
            else
            {
                events[AccountPurged] = new Dictionary<string, object>();
                claims["sub_id"] = new Dictionary<string, object> { ["format"] = "iss_sub", ["iss"] = Issuer, ["sub"] = subject };
            }
            return Jose.Sign(keys[0], new Dictionary<string, object> { ["typ"] = "secevent+jwt" }, claims);
        }

        /// <summary>Sends every notice that is due, and says how many apps confirmed. One run at a time.</summary>
        public int DeliverNotices(Action<string> log = null)
        {
            if (Interlocked.Exchange(ref delivering, 1) == 1) return 0;
            int delivered = 0;
            try
            {
                double now = Now();
                foreach (var (key, notice) in Notices.All().Where(kv => kv.Value.GetValueOrDefault("due") is double due && due <= now).Take(50).ToList())
                {
                    string clientId = AuthApp.Text(notice.GetValueOrDefault("client_id")), subject = AuthApp.Text(notice.GetValueOrDefault("subject"));
                    if (!clients.TryGetValue(clientId ?? string.Empty, out ProviderClient client) || client.AccountDeletionUri == null)
                    {
                        Notices.Delete(key);
                        continue;
                    }
                    string error;
                    try
                    {
                        int status = PostNotice(client.AccountDeletionUri, SignEvent(client.Id, subject));
                        error = status is >= 200 and < 300 ? null : "HTTP " + status;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
                    {
                        error = ex is TaskCanceledException ? "timed out" : ex.Message;
                    }
                    int attempts = (int)(notice.GetValueOrDefault("attempts") as double? ?? 0);
                    if (error == null)
                    {
                        Notices.Delete(key);
                        log?.Invoke($"account deletion delivered to {client.Id} after {attempts + 1} attempt(s)");
                        delivered++;
                        continue;
                    }
                    double wait = RetrySeconds[Math.Min(attempts, RetrySeconds.Length - 1)];
                    notice["attempts"] = (double)(attempts + 1);
                    notice["due"] = now + wait;
                    notice["last_error"] = error.Length > 200 ? error[..200] : error;
                    Notices.Put(key, notice);
                    log?.Invoke($"account deletion not delivered to {client.Id} yet ({error}); trying again in {wait}s");
                }
            }
            finally
            {
                Volatile.Write(ref delivering, 0);
            }
            return delivered;
        }

        /// <summary>The notices still waiting: client_id, subject, attempts and last_error.</summary>
        public List<object> PendingNotices() => Notices.All().Select(kv => (object)kv.Value).ToList();

        private static int Post(string uri, string set)
        {
            using var content = new StringContent(set, Encoding.ASCII);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/secevent+jwt");
            using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };
            request.Headers.Accept.ParseAdd("application/json");
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var response = Http.SendAsync(request, cancel.Token).GetAwaiter().GetResult();
            return (int)response.StatusCode;
        }
    }
}

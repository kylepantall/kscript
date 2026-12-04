using KScript.Runtime;
using System.Net.Http.Headers;
using System.Text;

namespace KScript.Auth.Provider
{
    // Asking apps for a copy of someone's data, so the account can hand it over in one file. The question is a JWT
    // signed with the ID token key, naming the account and lasting a minute, POSTed to the app's data_export_uri: the
    // app checks it with the JWKS it already trusts and answers with what it holds about that account, as JSON. An app
    // that can't be asked, or answers with something that isn't a JSON object, is reported as not included.
    public sealed partial class OidcProvider
    {
        public const string DataExportQueryType = "data-export-query+jwt";
        private const int MaxExportBytes = 25 * 1024 * 1024;
        private static readonly TimeSpan ExportTimeout = TimeSpan.FromSeconds(30);

        /// <summary>Tests replace it: posts a question and gives the status code and body, or throws.</summary>
        internal static Func<string, string, (int Status, string Body)> AskAppForData = (uri, query) =>
            Post(uri, query, ExportTimeout, MaxExportBytes);

        /// <summary>The signed question for one app about one account.</summary>
        public string SignDataExportQuery(string clientId, string subject) => SignQuery(DataExportQueryType, clientId, subject);

        /// <summary>
        /// Asks every app with a data_export_uri at once. One map per app: client_id, client_name, included (false when
        /// it couldn't be asked or answered with something unusable) and data, the JSON object it answered with.
        /// </summary>
        public List<object> DataExports(string subject, Action<string> log = null)
        {
            var apps = clients.Values.Where(c => c.DataExportUri != null).ToList();
            var answers = Task.WhenAll(apps.Select(app => Task.Run(() =>
            {
                try
                {
                    var (status, body) = AskAppForData(app.DataExportUri, SignDataExportQuery(app.Id, subject));
                    if (status is >= 200 and < 300 && ParseDataExport(body) is { } data) return data;
                    log?.Invoke($"data export from {app.Id} unusable (HTTP {status})");
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
                {
                    log?.Invoke($"data export not reachable at {app.Id}: {(ex is TaskCanceledException ? "timed out" : ex.Message)}");
                }
                return null;
            }))).GetAwaiter().GetResult();
            return apps.Select((app, i) => (object)new Dictionary<string, object>
            {
                ["client_id"] = app.Id, ["client_name"] = app.Name, ["included"] = answers[i] != null, ["data"] = answers[i],
            }).ToList();
        }

        /// <summary>An app's answer: any JSON object. Null when it isn't one.</summary>
        internal static Dictionary<string, object> ParseDataExport(string body)
        {
            try { return Values.ParseJson(body ?? string.Empty) as Dictionary<string, object>; }
            catch (KScriptException) { return null; }
        }

        private string SignQuery(string type, string clientId, string subject)
        {
            double now = Math.Floor(Now());
            var claims = new Dictionary<string, object>
            {
                ["iss"] = Issuer, ["aud"] = clientId, ["iat"] = now, ["exp"] = now + 60, ["jti"] = NewId(16),
                ["sub_id"] = new Dictionary<string, object> { ["format"] = "iss_sub", ["iss"] = Issuer, ["sub"] = subject },
            };
            return Jose.Sign(keys[0], new Dictionary<string, object> { ["typ"] = type }, claims);
        }

        /// <summary>POSTs a signed question as application/jwt; a body longer than max comes back as null.</summary>
        private static (int, string) Post(string uri, string query, TimeSpan timeout, int max)
        {
            using var content = new StringContent(query, Encoding.ASCII);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/jwt");
            using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };
            request.Headers.Accept.ParseAdd("application/json");
            using var cancel = new CancellationTokenSource(timeout);
            using var response = Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token).GetAwaiter().GetResult();
            using var stream = response.Content.ReadAsStream(cancel.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int n;
            while ((n = stream.ReadAsync(chunk, cancel.Token).AsTask().GetAwaiter().GetResult()) > 0)
            {
                buffer.Write(chunk, 0, n);
                if (buffer.Length > max) return ((int)response.StatusCode, null);
            }
            return ((int)response.StatusCode, Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
        }
    }
}

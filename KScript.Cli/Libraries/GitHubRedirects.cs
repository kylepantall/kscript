using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace KScript.Cli
{
    /// <summary>
    /// Follows the redirects GitHub answers with after a repository is renamed or moved to another owner, and no
    /// others: a redirect that leaves GitHub's own hosts, or is not HTTPS, is handed back to the caller unfollowed.
    /// </summary>
    internal sealed class GitHubRedirects : DelegatingHandler
    {
        private const int MaxHops = 3;

        internal GitHubRedirects(HttpMessageHandler inner) : base(inner) { }

        internal static bool IsGitHubHost(Uri uri) =>
            uri.Scheme == Uri.UriSchemeHttps && uri.Host is "github.com" or "api.github.com" or "codeload.github.com" or "raw.githubusercontent.com";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
            for (int hop = 0; hop < MaxHops; hop++)
            {
                if (request.Method != HttpMethod.Get || !IsRedirect(response.StatusCode) || response.Headers.Location == null) break;
                Uri target = new Uri(request.RequestUri, response.Headers.Location);
                if (!IsGitHubHost(target)) break;
                var next = new HttpRequestMessage(HttpMethod.Get, target);
                foreach (var header in request.Headers) next.Headers.TryAddWithoutValidation(header.Key, header.Value);
                response.Dispose();
                request = next;
                response = await base.SendAsync(request, cancellationToken);
            }
            return response;
        }

        private static bool IsRedirect(HttpStatusCode status) =>
            status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
    }
}

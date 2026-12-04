using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;

namespace KScript.Updates
{
    /// <summary>A problem reading kscript's releases from GitHub, said in words a user can act on.</summary>
    internal sealed class ReleaseException : Exception
    {
        public ReleaseException(string message) : base(message) { }
    }

    /// <summary>One published release: its tag (v0.50.0) and its files by name.</summary>
    internal sealed record Release(string Tag, IReadOnlyDictionary<string, string> Assets)
    {
        /// <summary>The release's version without the v: 0.50.0.</summary>
        public string Version => Tag.TrimStart('v', 'V');

        public string Url(string asset) => Assets.TryGetValue(asset, out string url) ? url : null;
    }

    /// <summary>
    /// kscript's releases on GitHub: the latest one, one by tag, or the whole list, and their files, each checked
    /// against the release's SHA256SUMS. kscript update and kscript version both read releases through this.
    /// </summary>
    internal sealed class Releases : IDisposable
    {
        private readonly HttpClient http;
        private readonly string repository;

        public Releases(UpdateEnvironment env)
        {
            repository = env.Repository;
            http = new HttpClient(env.Handler, disposeHandler: false) { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("kscript-updater", env.CurrentVersion));
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            if (!string.IsNullOrEmpty(env.Token)) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", env.Token);
        }

        public void Dispose() => http.Dispose();

        /// <summary>The newest release.</summary>
        public async Task<Release> LatestAsync()
        {
            using JsonDocument json = await GetJsonAsync($"https://api.github.com/repos/{repository}/releases/latest",
                $"{repository} has no published releases yet.");
            return Read(json.RootElement);
        }

        /// <summary>The release with this tag, such as v0.50.0.</summary>
        public async Task<Release> TaggedAsync(string tag)
        {
            using JsonDocument json = await GetJsonAsync($"https://api.github.com/repos/{repository}/releases/tags/{Uri.EscapeDataString(tag)}",
                $"Release {tag} was not found in {repository}. kscript version list --available shows the releases there are.");
            return Read(json.RootElement);
        }

        /// <summary>Every published release, newest first (drafts and pre-releases left out).</summary>
        public async Task<List<Release>> AllAsync()
        {
            var all = new List<Release>();
            for (int page = 1; page <= 20; page++)
            {
                using JsonDocument json = await GetJsonAsync($"https://api.github.com/repos/{repository}/releases?per_page=100&page={page}",
                    $"{repository} has no published releases yet.");
                int count = 0;
                foreach (JsonElement release in json.RootElement.EnumerateArray())
                {
                    count++;
                    if (Flag(release, "draft") || Flag(release, "prerelease")) continue;
                    all.Add(Read(release));
                }
                if (count < 100) break;
            }
            return all
                .Where(r => SelfUpdater.TryParseVersion(r.Tag, out _))
                .OrderByDescending(r => { SelfUpdater.TryParseVersion(r.Tag, out Version v); return v; })
                .ToList();
        }

        /// <summary>
        /// Downloads a release's file and checks it against the release's SHA256SUMS. A release from 0.26.0 on that
        /// has no list, or a file whose checksum is wrong, is refused. <paramref name="say"/> hears about a release
        /// published before checksums were listed.
        /// </summary>
        public async Task<byte[]> DownloadAsync(Release release, string asset, Action<string> say)
        {
            string url = release.Url(asset) ?? throw new ReleaseException($"Release {release.Tag} has no {asset} download.");
            string sums = release.Url(Checksums.FileName);
            if (sums == null && Checksums.Required(release.Tag)) throw new ReleaseException(Checksums.Missing(release.Tag));

            byte[] data = await http.GetByteArrayAsync(url);
            if (sums == null)
            {
                say(Checksums.Unchecked(release.Tag));
                return data;
            }
            try
            {
                Checksums.Verify(data, asset, await http.GetStringAsync(sums));
            }
            catch (ChecksumException ex)
            {
                throw new ReleaseException(ex.Message);
            }
            return data;
        }

        private async Task<JsonDocument> GetJsonAsync(string url, string notFound)
        {
            using HttpResponseMessage response = await http.GetAsync(url);
            if (response.StatusCode == HttpStatusCode.NotFound) throw new ReleaseException(notFound);
            if ((int)response.StatusCode is 403 or 429) throw new ReleaseException("GitHub refused the request (rate limit). Try again later, or set GITHUB_TOKEN.");
            response.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        }

        private static bool Flag(JsonElement release, string name) =>
            release.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

        private static Release Read(JsonElement release)
        {
            var assets = new Dictionary<string, string>(StringComparer.Ordinal);
            if (release.TryGetProperty("assets", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in list.EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString();
                    if (name != null) assets.TryAdd(name, asset.GetProperty("browser_download_url").GetString());
                }
            }
            return new Release(release.GetProperty("tag_name").GetString(), assets);
        }
    }
}

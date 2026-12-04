using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace KScript.Updates
{
    /// <summary>
    /// The versions of KScript kept side by side on this computer, for <c>kscript version</c>: each in a folder of
    /// its own under <c>versions</c> beside the installed kscript (<c>~/.kscript/versions/0.50.0/kscript</c>), with
    /// the computer's default version, if one was chosen, in <c>versions/default</c>.
    /// </summary>
    internal sealed class VersionStore
    {
        public const string DefaultFile = "default";

        public VersionStore(string folder, bool windows)
        {
            Folder = folder;
            Windows = windows;
        }

        /// <summary>The versions folder: <c>~/.kscript/versions</c>.</summary>
        public string Folder { get; }

        public bool Windows { get; }

        /// <summary>
        /// The versions folder for the kscript installed at <paramref name="binary"/>: beside its bin folder
        /// (<c>~/.kscript/bin/kscript</c> keeps them in <c>~/.kscript/versions</c>), else beside the binary. A kscript
        /// that is itself one of the kept versions uses the folder it is in.
        /// </summary>
        public static string FolderFor(string binary)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(binary));
            string parent = Path.GetDirectoryName(dir);
            if (parent != null && Path.GetFileName(parent) == "versions") return parent;
            if (parent != null && Path.GetFileName(dir) == "bin") return Path.Combine(parent, "versions");
            return Path.Combine(dir, "versions");
        }

        /// <summary>The folder one version is kept in.</summary>
        public string FolderOf(string version) => Path.Combine(Folder, version);

        /// <summary>The kscript binary of one kept version.</summary>
        public string Binary(string version) => Path.Combine(FolderOf(version), Windows ? "kscript.exe" : "kscript");

        public bool Has(string version) => File.Exists(Binary(version));

        /// <summary>The versions kept here, newest first.</summary>
        public List<string> Installed()
        {
            if (!Directory.Exists(Folder)) return new List<string>();
            return Directory.EnumerateDirectories(Folder)
                .Select(Path.GetFileName)
                .Where(name => KScriptVersions.IsExact(name) && Has(name))
                .OrderByDescending(KScriptVersions.Order)
                .ToList();
        }

        /// <summary>The version <c>kscript version use</c> chose for this computer, or null when it runs the installed kscript.</summary>
        public string Default
        {
            get
            {
                string file = Path.Combine(Folder, DefaultFile);
                if (!File.Exists(file)) return null;
                string text = KScriptVersions.Normalize(File.ReadAllText(file));
                return KScriptVersions.IsExact(text) ? text : null;
            }
            set
            {
                string file = Path.Combine(Folder, DefaultFile);
                if (value == null)
                {
                    if (File.Exists(file)) File.Delete(file);
                    return;
                }
                Directory.CreateDirectory(Folder);
                File.WriteAllText(file, value + "\n");
            }
        }

        /// <summary>
        /// Downloads a release for <paramref name="rid"/>, checks it against the release's SHA256SUMS and keeps it in its
        /// own folder. The files are unpacked into a folder beside it first and moved into place only once the binary
        /// starts, so a failed install leaves nothing behind. Returns the kept binary.
        /// </summary>
        public async Task<string> InstallAsync(Releases releases, Release release, string rid, Func<string, string> runVersion, Action<string> say)
        {
            string version = release.Version;
            if (Has(version)) return Binary(version);

            string asset = SelfUpdater.AssetName(rid);
            byte[] archive = await releases.DownloadAsync(release, asset, say);

            Directory.CreateDirectory(Folder);
            string staging = Path.Combine(Folder, $".install-{Guid.NewGuid():N}");
            Directory.CreateDirectory(staging);
            try
            {
                string binary = Path.Combine(staging, Windows ? "kscript.exe" : "kscript");
                using (var stream = new MemoryStream(archive)) SelfUpdater.ExtractBinary(stream, asset, binary);
                if (!Windows && !OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
                using (var stream = new MemoryStream(archive)) SelfUpdater.ExtractCompanions(stream, asset, staging);

                if (runVersion(binary) == null)
                    throw new ReleaseException($"KScript {version} was downloaded, but it didn't start on this computer, so it wasn't kept.");

                string target = FolderOf(version);
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                Directory.Move(staging, target);
                return Binary(version);
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            }
        }

        /// <summary>Deletes a kept version's folder.</summary>
        public void Remove(string version) => Directory.Delete(FolderOf(version), recursive: true);
    }

    /// <summary>
    /// Version numbers as kscript version and kscript.json's <c>"kscript"</c> setting write them: an exact release
    /// (<c>0.50.0</c>), a series (<c>0.50</c> for the newest 0.50.x, <c>1</c> for the newest 1.x) or <c>latest</c>.
    /// A leading v is allowed (<c>v0.50.0</c>).
    /// </summary>
    internal static class KScriptVersions
    {
        public const string Latest = "latest";

        /// <summary>The version without spaces or a leading v, "latest", or null when it isn't a version.</summary>
        public static string Normalize(string text)
        {
            string s = text?.Trim();
            if (string.IsNullOrEmpty(s)) return null;
            if (string.Equals(s, Latest, StringComparison.OrdinalIgnoreCase)) return Latest;
            if (!KScript.Projects.ProjectConfig.KScriptVersionPattern.IsMatch(s)) return null;
            return s.TrimStart('v', 'V');
        }

        /// <summary>True for one release, such as 0.50.0 or 1.0.0-beta.1: three numbers.</summary>
        public static bool IsExact(string version) =>
            version != null && version != Latest && KScript.Projects.ProjectConfig.KScriptVersionPattern.IsMatch(version)
            && Numbers(version).Length == 3;

        /// <summary>Whether <paramref name="version"/> (an exact release) is one <paramref name="wanted"/> asks for.</summary>
        public static bool Matches(string wanted, string version)
        {
            if (wanted == null || version == null || wanted == Latest) return false;
            if (wanted.Contains('-') || version.Contains('-')) return string.Equals(wanted, version, StringComparison.OrdinalIgnoreCase);
            string[] want = Numbers(wanted), have = Numbers(version);
            if (want.Length > have.Length) return false;
            for (int i = 0; i < want.Length; i++)
                if (!int.TryParse(want[i], out int a) || !int.TryParse(have[i], out int b) || a != b) return false;
            return true;
        }

        /// <summary>The newest of <paramref name="versions"/> that <paramref name="wanted"/> asks for, or null.</summary>
        public static string Newest(string wanted, IEnumerable<string> versions) =>
            versions.Where(v => Matches(wanted, v)).OrderByDescending(Order).FirstOrDefault();

        /// <summary>Sorts versions: 0.10.0 after 0.9.0.</summary>
        public static Version Order(string version) => SelfUpdater.TryParseVersion(version, out Version v) ? v : new Version(0, 0, 0);

        private static string[] Numbers(string version)
        {
            int cut = version.IndexOf('-');
            return (cut >= 0 ? version.Substring(0, cut) : version).Split('.');
        }
    }
}

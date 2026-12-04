namespace KScript.Runtime
{
    /// <summary>
    /// Where a path really leads once symbolic links are followed. A folder's own rules (the site folder, a script's
    /// file root) are about where files really are: a link inside the site folder that points at /etc, or at the
    /// project's private files, must not reach them because its name looks inside.
    /// </summary>
    public static class RealPaths
    {
        private const int MaxLinks = 40;

        private static StringComparison Comparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>
        /// The full path with every link along it followed, including a link whose target doesn't exist yet. Parts
        /// after the first that doesn't exist are kept as written.
        /// </summary>
        public static string Of(string path) => Of(Path.GetFullPath(path), 0);

        private static string Of(string full, int links)
        {
            string root = Path.GetPathRoot(full) ?? string.Empty;
            string current = root;
            string[] parts = full.Substring(root.Length).Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string next = Path.Combine(current, parts[i]);
                string target = LinkTarget(next);
                if (target != null)
                {
                    if (++links > MaxLinks) throw new KScriptException($"'{full}' goes through more than {MaxLinks} links.", ErrorTypes.Permission);
                    next = Of(Path.GetFullPath(Path.Combine(current, target)), links);
                }
                else if (!File.Exists(next) && !Directory.Exists(next))
                {
                    return Path.Combine(new[] { next }.Concat(parts.Skip(i + 1)).ToArray());
                }
                current = next;
            }
            return current;
        }

        /// <summary>The link's target as written, or null when the path isn't a link.</summary>
        private static string LinkTarget(string path)
        {
            try
            {
                return new FileInfo(path).LinkTarget;
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>True when the path, links followed, is the folder or inside it (links in the folder's own path followed too).</summary>
        public static bool IsInside(string path, string folder)
        {
            string real = Of(path);
            string realFolder = Path.TrimEndingDirectorySeparator(Of(folder));
            return string.Equals(real, realFolder, Comparison) || real.StartsWith(realFolder + Path.DirectorySeparatorChar, Comparison);
        }

        /// <summary>The path relative to the folder once links are followed, with / between parts, or null when it isn't inside.</summary>
        public static string RelativeInside(string path, string folder) =>
            IsInside(path, folder) ? Path.GetRelativePath(Of(folder), Of(path)).Replace('\\', '/') : null;
    }
}

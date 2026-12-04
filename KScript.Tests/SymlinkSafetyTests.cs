using KScript.Pages;
using KScript.Runtime;

namespace KScript.Tests;

/// <summary>
/// A symbolic link inside a site folder can't reach what is outside it, or the site's own private parts: kscript
/// serve doesn't serve through it, and scripts with a file root can't read or write through it.
/// </summary>
public sealed class SymlinkSafetyTests : IDisposable
{
    private readonly TempSite site = new TempSite(("index.html", "<p>home</p>"), ("_private/secret.txt", "inside secret"), ("docs/a.txt", "a"));
    private readonly string outside = Path.Combine(Path.GetTempPath(), "kscript-outside-" + Guid.NewGuid().ToString("N"));

    public SymlinkSafetyTests()
    {
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "passwd"), "root:x:0:0");
    }

    public void Dispose()
    {
        site.Dispose();
        try { Directory.Delete(outside, recursive: true); } catch (IOException) { }
    }

    /// <summary>Makes a link, or false where this machine doesn't let tests make them (Windows without developer mode).</summary>
    private static bool Link(string path, string target, bool folder)
    {
        try
        {
            if (folder) Directory.CreateSymbolicLink(path, target);
            else File.CreateSymbolicLink(path, target);
            return true;
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [Fact]
    public void Links_out_of_the_site_are_not_served()
    {
        if (!Link(Path.Combine(site.Root, "etc"), outside, folder: true)) return;
        if (!Link(Path.Combine(site.Root, "passwd.txt"), Path.Combine(outside, "passwd"), folder: false)) return;
        var pages = new PageSite(site.Root);
        Assert.Equal(PageRoute.RouteKind.NotFound, pages.Resolve("/etc/passwd").Kind);
        Assert.Equal(PageRoute.RouteKind.NotFound, pages.Resolve("/passwd.txt").Kind);
        Assert.Equal(PageRoute.RouteKind.Static, pages.Resolve("/docs/a.txt").Kind);
    }

    [Fact]
    public void Links_to_the_sites_private_parts_are_not_served()
    {
        if (!Link(Path.Combine(site.Root, "open"), Path.Combine(site.Root, "_private"), folder: true)) return;
        Assert.Equal(PageRoute.RouteKind.NotFound, new PageSite(site.Root).Resolve("/open/secret.txt").Kind);
    }

    [Fact]
    public void Links_inside_the_site_still_work()
    {
        if (!Link(Path.Combine(site.Root, "guides"), Path.Combine(site.Root, "docs"), folder: true)) return;
        Assert.Equal(PageRoute.RouteKind.Static, new PageSite(site.Root).Resolve("/guides/a.txt").Kind);
    }

    [Fact]
    public void Scripts_with_a_file_root_cannot_read_or_write_through_a_link_out()
    {
        if (!Link(Path.Combine(site.Root, "etc"), outside, folder: true)) return;
        // A link whose target doesn't exist yet: writing through it would make a file outside.
        if (!Link(Path.Combine(site.Root, "later.txt"), Path.Combine(outside, "later.txt"), folder: false)) return;
        var host = new KScriptHost(TextWriter.Null) { FileRoot = site.Root };
        var read = Assert.Throws<KScriptException>(() => host.ResolvePath("etc/passwd", site.Root));
        Assert.Equal("Permission", read.Type);
        Assert.Contains("is a link to somewhere outside", read.Message);
        Assert.Throws<KScriptException>(() => host.ResolvePath("later.txt", site.Root));
        Assert.EndsWith("a.txt", host.ResolvePath("docs/a.txt", site.Root));
    }

    [Fact]
    public void Real_paths_follow_every_link()
    {
        if (!Link(Path.Combine(site.Root, "etc"), outside, folder: true)) return;
        Assert.False(RealPaths.IsInside(Path.Combine(site.Root, "etc", "passwd"), site.Root));
        Assert.False(RealPaths.IsInside(Path.Combine(site.Root, "etc", "new", "file.txt"), site.Root));
        Assert.True(RealPaths.IsInside(Path.Combine(site.Root, "docs", "missing.txt"), site.Root));
    }
}

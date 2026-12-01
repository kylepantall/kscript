using KScript.Syntax.Markup;

namespace KScript.Projects;

/// <summary>
/// The script a project or folder starts from when no script is named. Every command that needs one asks here, so
/// <c>kscript run</c>, <c>kscript compile</c>, <c>kscript lib add</c> and the editor's Run command agree:
/// <list type="number">
/// <item>the script named on the command line;</item>
/// <item><c>app.main</c> in kscript.json (for a library, <c>library.entry</c>);</item>
/// <item>main.kscript, main.ks.xml, index.kscript or index.ks.xml beside kscript.json (or in the folder, without one).</item>
/// </list>
/// </summary>
public static class EntryScript
{
    /// <summary>The file names a folder's entry script may have, in the order they are tried.</summary>
    public static readonly IReadOnlyList<string> DefaultNames = new[]
    {
        "main" + ScriptFiles.Code, "main" + ScriptFiles.Xml, "index" + ScriptFiles.Code, "index" + ScriptFiles.Xml,
    };

    /// <summary>The default names as a sentence, for messages: "main.kscript, main.ks.xml, index.kscript or index.ks.xml".</summary>
    public static string NamesText => string.Join(", ", DefaultNames.Take(DefaultNames.Count - 1)) + " or " + DefaultNames[^1];

    /// <summary>
    /// The entry script of <paramref name="folder"/>: the project's <c>app.main</c> when the nearest kscript.json sets it,
    /// otherwise the first default name beside kscript.json (or in <paramref name="folder"/> when there is no project).
    /// Returns null when there is none. A named <c>app.main</c> that doesn't exist is an error, not a fall back.
    /// </summary>
    public static string Find(string folder, ProjectConfig project)
    {
        string root = project?.Directory ?? Path.GetFullPath(folder);
        if (project?.App.Main != null)
        {
            string main = Path.GetFullPath(Path.Combine(project.Directory, project.App.Main));
            return File.Exists(main) ? main : throw new EntryScriptException($"app.main in kscript.json names {project.App.Main}, but there is no script at '{main}'.");
        }
        return Default(root);
    }

    /// <summary>The first file in <paramref name="folder"/> with a default entry name (any letter case), or null.</summary>
    public static string Default(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        string[] files = Directory.GetFiles(folder);
        string name = Pick(files.Select(Path.GetFileName));
        return name == null ? null : files.First(f => Path.GetFileName(f) == name);
    }

    /// <summary>
    /// The default entry among relative paths, such as a library archive's scripts: only names at the top level count.
    /// Returns the path as it was given, or null.
    /// </summary>
    public static string Pick(IEnumerable<string> paths)
    {
        List<string> top = paths.Where(p => p != null && p.IndexOfAny(new[] { '/', '\\' }) < 0).ToList();
        foreach (string name in DefaultNames)
        {
            // An exact match first, so a folder holding both Main.kscript and main.kscript picks the one asked for.
            string found = top.FirstOrDefault(p => p == name) ?? top.FirstOrDefault(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>What to say when a folder has no entry script: what was looked for, and the ways to name one.</summary>
    public static string Missing(string folder, string command = "run") =>
        $"There is no script to {command} in {folder}. kscript looked for app.main in kscript.json, then {NamesText}."
        + $"\nName one (kscript {command} hello.kscript), add main.kscript, or set \"app\": {{ \"main\": \"app.kscript\" }} in kscript.json.";
}

/// <summary>A project's entry script is named but missing.</summary>
public sealed class EntryScriptException(string message) : Exception(message);

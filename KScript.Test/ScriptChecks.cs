using KScript.Runtime;

namespace KScript.Testing
{
    /// <summary>
    /// <c>@check_script(path)</c>: what <c>kscript check</c> says about another script, so a test can say which mistakes
    /// the editor and the check catch (<c>least: { }</c> for a flag, <c>fn(a,)</c>) next to what the run says about them.
    /// The checker lives with the language server, which builds on this package, so the kscript command hands it over
    /// through <see cref="Checker"/> when it starts.
    /// </summary>
    public static class ScriptChecks
    {
        /// <summary>The problems kscript check finds in a file (a full path): each one's line, column, end, severity, code, message and the titles of its fixes.</summary>
        public static Func<string, IReadOnlyList<Dictionary<string, object>>> Checker { get; set; }

        internal static object Check(CallContext c)
        {
            string path = c.Str(0);
            string full = Path.GetFullPath(Path.Combine(c.Module?.Directory ?? c.Host.WorkingDirectory, path));
            if (!File.Exists(full))
                throw new KScriptException($"@check_script() can't find {path} (looked for {full}).", ErrorTypes.FileNotFound);
            if (Checker == null)
                throw new KScriptException("@check_script() needs the kscript command, which brings the checker: run the test with kscript test.", ErrorTypes.Import);
            return Checker(full).Select(p => (object)new Dictionary<string, object>(p)).ToList();
        }
    }
}

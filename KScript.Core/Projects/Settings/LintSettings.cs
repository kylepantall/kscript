using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KScript.Projects
{
    /// <summary>The <c>lint</c> section: used by <c>kscript check</c> and by the language server.</summary>
    public sealed class LintSettings
    {
        /// <summary>Files <c>kscript check</c> looks at when given the project folder. Globs relative to kscript.json.</summary>
        public List<string> Include { get; set; } = new List<string>(DefaultInclude);

        /// <summary>Files and folders that are never checked, by <c>kscript check</c> or the editor.</summary>
        public List<string> Exclude { get; set; } = new List<string>(DefaultExclude);

        /// <summary>Severity per diagnostic code (KS3003) or code prefix (KS3*): off, hint, info, warning or error.</summary>
        public Dictionary<string, string> Rules { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public bool WarningsAsErrors { get; set; }

        public static readonly string[] DefaultInclude = { "**/*.kscript", "**/*.ks.xml", "**/*.html", "**/*.md" };
        public static readonly string[] DefaultExclude = { "_templates", "node_modules", ".git" };
    }
}

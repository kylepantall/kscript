using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KScript.Projects
{
    /// <summary>
    /// The "format" section: how <c>kscript fmt</c> and the editor's Format Document lay files out. Unset values
    /// fall back to the formatter's defaults (or, in an editor, its tab settings).
    /// </summary>
    public sealed class FormatSettings
    {
        /// <summary>Spaces per indent level, from "indent": 2; null when not set.</summary>
        public int? IndentSize { get; set; }

        /// <summary>True for "indent": "tab"; null when not set.</summary>
        public bool? UseTabs { get; set; }

        public int? PrintWidth { get; set; }

        /// <summary>"auto", "lf" or "crlf".</summary>
        public string EndOfLine { get; set; } = "auto";

        public int? MaxBlankLines { get; set; }

        /// <summary>Elements whose content is kept exactly as written.</summary>
        public List<string> Preserve { get; set; } = new List<string>();

        /// <summary>Files <c>kscript fmt</c> formats in a project folder. Markdown pages are never reformatted.</summary>
        public List<string> Include { get; set; } = new List<string>(DefaultInclude);

        public List<string> Exclude { get; set; } = new List<string>(DefaultExclude);

        public static readonly string[] DefaultInclude = { "**/*.kscript", "**/*.ks.xml", "**/*.html" };
        public static readonly string[] DefaultExclude = { "_templates", "node_modules", ".git" };

        /// <summary>False turns formatting off for the whole project (kscript fmt skips it, the editor makes no changes).</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Rules turned on or off by name, from "rules": { "statement_per_line": false }. Unlisted rules are on.</summary>
        public Dictionary<string, bool> Rules { get; } = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The formatter's rules, each of which can be turned off in format.rules.</summary>
        public static readonly string[] RuleNames = KScript.Runtime.Conventions.Settings("format.rules",
            "indent", "statement_per_line", "tidy_tags", "wrap_attributes", "trim_trailing_whitespace", "collapse_blank_lines", "final_newline",
            "spacing", "brace_style", "wrap_strings", "wrap_chains", "wrap_bodies", "wrap_comments");
    }
}

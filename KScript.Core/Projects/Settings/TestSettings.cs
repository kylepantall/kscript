using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KScript.Projects
{
    /// <summary>The <c>test</c> section: used by <c>kscript test</c>.</summary>
    public sealed class TestSettings
    {
        /// <summary>The test files <c>kscript test</c> runs when given a folder. Globs relative to kscript.json.</summary>
        public List<string> Include { get; set; } = new List<string>(DefaultInclude);

        /// <summary>Files and folders that are never run as tests.</summary>
        public List<string> Exclude { get; set; } = new List<string>(DefaultExclude);

        /// <summary>How long one test may run, in seconds, before it fails. 0 means no limit.</summary>
        public double Timeout { get; set; } = DefaultTimeout;

        /// <summary>Packages imported by every test file, on top of the project's packages.</summary>
        public List<string> Packages { get; set; } = new List<string>();

        /// <summary>
        /// The environment tests run in (KSCRIPT_ENV), such as test, so kscript.test.json can point the database
        /// at memory. Null leaves the environment as it is. kscript --env and a KSCRIPT_ENV that is already set win.
        /// </summary>
        public string Env { get; set; }

        /// <summary>
        /// The database KScript.Data gives a test file: memory (a new SQLite database in memory for each file, made
        /// from the migrations, or from the models when there are none) or config (the one the config names). Either
        /// way each test's changes are undone when it ends.
        /// </summary>
        public string Database { get; set; } = "memory";

        public static readonly string[] DatabaseChoices = { "memory", "config" };

        public const double DefaultTimeout = 10;
        public static readonly string[] DefaultInclude = { "**/*.test.kscript", "**/*.test.ks.xml" };
        public static readonly string[] DefaultExclude = { "_templates", "node_modules", ".git" };

        /// <summary>True for a file named like a test: <c>name.test.kscript</c> or <c>name.test.ks.xml</c>.</summary>
        public static bool IsTestFileName(string path) => KScript.Syntax.Markup.ScriptFiles.IsTest(path);
    }
}

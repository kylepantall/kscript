using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KScript.Projects
{
    public sealed class AppSettings
    {
        /// <summary>The script the app runs, relative to kscript.json (usually one whose root is &lt;KScript.Window&gt;).</summary>
        public string Main { get; set; }

        /// <summary>
        /// The function an entry script runs once its top-level code has run (<c>app.main_function</c>). Null means
        /// <see cref="EntryScript.DefaultFunction"/>: <c>main</c>.
        /// </summary>
        public string MainFunction { get; set; }

        /// <summary>The app's name, as shown in the Dock, Start menu or launcher. Defaults to the project's name.</summary>
        public string Name { get; set; }

        /// <summary>A reverse-DNS id such as com.example.lifelab (macOS bundle id). Made from the name when missing.</summary>
        public string Id { get; set; }

        /// <summary>The app's version, such as 1.0.0.</summary>
        public string Version { get; set; }

        /// <summary>An icon file relative to kscript.json: .icns for macOS, .ico for Windows, .png for Linux.</summary>
        public string Icon { get; set; }

        /// <summary>True lays the person's own config.json, in the app's config folder (KScript.Storage), over $config.</summary>
        public bool UserConfig { get; set; }
    }
}

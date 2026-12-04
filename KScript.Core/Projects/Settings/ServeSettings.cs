using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KScript.Projects
{
    /// <summary>The <c>serve</c> section: what <c>kscript serve</c> uses when no options are given.</summary>
    public sealed class ServeSettings
    {
        /// <summary>The site folder, relative to kscript.json.</summary>
        public string Root { get; set; } = ".";

        /// <summary>A folder, relative to kscript.json, whose files are served from the site's root as they are; null for none.</summary>
        public string Public { get; set; }
        public int Port { get; set; } = 8080;
        public string Host { get; set; } = "localhost";

        /// <summary>True to serve the docs, with a page about this project, next to the site (as <c>--with-docs</c> does).</summary>
        public bool Docs { get; set; }

        /// <summary>The port the docs are served on; null picks 4180, or a free port if that is in use.</summary>
        public int? DocsPort { get; set; }
        public DockerServeSettings Docker { get; } = new DockerServeSettings();
    }

    /// <summary>How kscript serve launches the project's Docker Compose service.</summary>
    public sealed class DockerServeSettings
    {
        /// <summary>Null means detect a Compose file for local serving.</summary>
        public bool? Enabled { get; set; }
        public string ComposeFile { get; set; }
        public string Service { get; set; } = "app";
        public bool Build { get; set; } = true;

        /// <summary>Container directory for the read-only project mount. Null uses the image's files.</summary>
        public string Mount { get; set; } = "/app";
    }
}

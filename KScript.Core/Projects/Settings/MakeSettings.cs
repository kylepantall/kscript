using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KScript.Projects
{
    /// <summary>The <c>app</c> section: what <c>kscript compile</c> builds and how the program is named.</summary>
    /// <summary>The "make" section: settings for <c>kscript make</c>.</summary>
    public sealed class MakeSettings
    {
        public const string KScriptFormat = "kscript";
        public const string XmlFormat = "xml";

        /// <summary>The format new scripts, tests and routes are written in: "kscript" (.kscript) or "xml" (.ks.xml). Null when unset.</summary>
        public string Format { get; set; }
    }
}

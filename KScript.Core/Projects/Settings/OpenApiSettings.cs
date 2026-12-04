using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KScript.Projects
{
    /// <summary>
    /// The OpenAPI document <c>kscript serve</c> makes from the routes (at /_openapi.json, /_openapi.yaml and the
    /// /_api page) and <c>kscript openapi</c> writes. The served copies are on, except in production, where they list
    /// every route to anyone: there a site turns them on with <c>"openapi": true</c>. <c>"openapi": false</c> turns them off everywhere.
    /// </summary>
    public sealed class OpenApiSettings
    {
        /// <summary>
        /// Whether kscript serve answers /_openapi.json, /_openapi.yaml and /_api. Null (not set) means on, except in
        /// production; see <see cref="ServedIn"/>.
        /// </summary>
        public bool? Enabled { get; set; }

        /// <summary>
        /// Whether kscript serve answers the document and its page: as set, else everywhere but production, where
        /// the routes would be listed to anyone unless the site asks for that.
        /// </summary>
        public bool ServedIn(bool production) => Enabled ?? !production;

        /// <summary>info.title. Defaults to the project's name.</summary>
        public string Title { get; set; }

        /// <summary>info.version. Defaults to app.version, then 1.0.0.</summary>
        public string Version { get; set; }

        /// <summary>info.description.</summary>
        public string Description { get; set; }

        /// <summary>Which routes: "api" (from api.* files), "all", or "auto" (the API routes if there are any, otherwise all).</summary>
        public string Routes { get; set; } = "auto";

        /// <summary>
        /// A file, relative to kscript.json, to keep the document in: kscript watch, kscript serve and the editor (on save)
        /// rewrite it as the routes change. A .yaml or .yml name means YAML, anything else JSON. Null writes no file.
        /// </summary>
        public string File { get; set; }

        public static readonly string[] RouteChoices = { "auto", "api", "all" };
    }
}

using System;
using System.Collections.Generic;
using System.Net;

namespace KScript;

/// <summary>What kscript serve warns about before it starts, for a server other people can reach.</summary>
internal static class ServeWarnings
{
    /// <summary>
    /// A server other computers can reach that still shows every error's file and line (not production), and a
    /// production server without KSCRIPT_SECRET, whose sessions, signed links and live pages stop working when it
    /// restarts. A development container listens on every network by design, so it isn't warned about.
    /// </summary>
    public static IEnumerable<string> For(string host, string environment, bool inDocker, Func<string, string> env)
    {
        bool production = string.Equals(environment, "production", StringComparison.OrdinalIgnoreCase);
        bool reachable = host != null && host != "localhost" && !(IPAddress.TryParse(host, out IPAddress address) && IPAddress.IsLoopback(address));
        if (reachable && !production && !inDocker)
            yield return $"Warning: serving on {host}, which other computers can reach, outside production: visitors see each error's message, file and line. Use --env production on a public server.";
        if (production && string.IsNullOrEmpty(env(KScript.Runtime.EnvironmentVariables.Secret)))
            yield return $"Warning: {KScript.Runtime.EnvironmentVariables.Secret} isn't set, so a new key is made each time the server starts: sessions, signed links and live pages stop working after a restart, and two servers can't share them. Set it to a long random value.";
    }
}

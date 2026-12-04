using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KScript.Projects
{
    /// <summary>
    /// How KScript.Auth signs people in: http.auth in kscript.json. Every setting has a safe default, so an app only
    /// sets what it wants to change.
    /// </summary>
    public sealed class AuthSettings
    {
        /// <summary>Where the auth middleware sends people who aren't signed in.</summary>
        public string Login { get; set; } = "/login";

        /// <summary>Where the guest middleware sends people who are already signed in, and where @intended() goes by default.</summary>
        public string Home { get; set; } = "/";

        /// <summary>
        /// Where sessions, API tokens, password reset tokens and passkey challenges are kept: file (the app's state
        /// folder, so they last across restarts), memory, or database (the kscript_sessions table, shared by every server).
        /// </summary>
        public string Sessions { get; set; } = "file";

        /// <summary>The sessions table of sessions: database.</summary>
        public const string SessionsTable = "kscript_sessions";

        /// <summary>With sessions: database, false leaves making the table to the project's migrations (kscript publish sessions sets it).</summary>
        public bool AutoCreate { get; set; } = true;

        /// <summary>A folder for users, sessions and tokens, relative to the site folder. Null means the app's own data and state folders.</summary>
        public string Folder { get; set; }

        /// <summary>
        /// A KScript.Data model (in the models folder) that holds the users, such as "User". Null keeps them as JSON
        /// files in the app's data folder.
        /// </summary>
        public string Users { get; set; }

        /// <summary>Seconds a session lasts without a request before it ends.</summary>
        public double Lifetime { get; set; } = 2 * 60 * 60;

        /// <summary>Seconds a "remember me" sign-in lasts.</summary>
        public double Remember { get; set; } = 30 * 24 * 60 * 60;

        /// <summary>The session cookie's name.</summary>
        public string Cookie { get; set; } = "ks_session";

        /// <summary>True or false forces the cookie's Secure flag; null sets it for https requests.</summary>
        public bool? Secure { get; set; }

        /// <summary>The cookie's SameSite: Lax (the default), Strict or None.</summary>
        public string SameSite { get; set; } = "Lax";

        /// <summary>False turns off the CSRF check that web routes get when their file imports KScript.Auth.</summary>
        public bool Csrf { get; set; } = true;

        /// <summary>Failed sign-ins allowed per email and address before @attempt() waits.</summary>
        public int Attempts { get; set; } = 5;

        /// <summary>Seconds the failed sign-ins are counted over, and how long @attempt() then waits.</summary>
        public double Lockout { get; set; } = 60;

        /// <summary>Seconds a password reset token works for.</summary>
        public double ResetLifetime { get; set; } = 60 * 60;

        /// <summary>The public origin allowed to register and use passkeys. Null disables passkeys.</summary>
        public string PasskeyOrigin { get; set; }

        /// <summary>Enables creation of new accounts using a passkey as their first credential.</summary>
        public bool PasskeySignup { get; set; }

        /// <summary>The relying party domain. Null uses the origin's host.</summary>
        public string PasskeyRpId { get; set; }

        /// <summary>The app as an OpenID provider that other apps sign people in with. Null when it isn't one.</summary>
        public ProviderSettings Provider { get; set; }

        /// <summary>Signing people in with another site's account (OpenID Connect). Null when the app doesn't.</summary>
        public SignInWithSettings SignInWith { get; set; }

        /// <summary>True makes a passkey sign-in last for http.auth.remember after the browser closes, as remember does for @login().</summary>
        public bool PasskeyRemember { get; set; }

        /// <summary>Where passkeys are kept: file (a SQLite file in the app's data folder) or database (tables of the project's database).</summary>
        public string Passkeys { get; set; } = "file";

        /// <summary>
        /// Seconds after a sign-in or a passkey check that adding or removing a passkey is allowed. Null allows it
        /// whenever someone is signed in.
        /// </summary>
        public double? ConfirmWithin { get; set; }

        /// <summary>Seconds a browser keeps its @guest() id (a year by default).</summary>
        public double GuestLifetime { get; set; } = 365 * 24 * 60 * 60;

        /// <summary>The guest id cookie's name.</summary>
        public string GuestCookie { get; set; } = "ks_guest";

        /// <summary>True moves a guest's rows of Ownable models to their account when they sign in.</summary>
        public bool AdoptGuest { get; set; }

        public static readonly string[] SameSiteValues = { "Lax", "Strict", "None" };

    }
}

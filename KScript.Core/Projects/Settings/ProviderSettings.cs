using System.Collections.Generic;

namespace KScript.Projects
{
    /// <summary>
    /// The app as an OpenID provider: http.auth.provider in kscript.json. Other apps send people here to sign in
    /// (OpenID Connect, the authorization code flow with PKCE), and get back who they are.
    /// </summary>
    public sealed class ProviderSettings
    {
        /// <summary>The provider's public origin, which apps know it by. Null uses http.auth.passkey_origin.</summary>
        public string Issuer { get; set; }

        /// <summary>The environment variable holding the signing keys: a JWKS of private EC P-256 keys.</summary>
        public string KeysEnv { get; set; } = "OIDC_KEYS";

        /// <summary>The JSON file listing the apps (clients) that may sign people in here, relative to the site folder.</summary>
        public string Clients { get; set; } = "clients.json";

        /// <summary>Where the app's sign-in and consent pages are: the provider sends the browser to {interaction}/{uid}.</summary>
        public string Interaction { get; set; } = "/interaction";

        /// <summary>The page that asks whether to sign out when an app asks (a file of the site, rendered by the provider).</summary>
        public string LogoutPage { get; set; } = "_logout.html";

        /// <summary>The page shown once someone has signed out and their app gave nowhere to go.</summary>
        public string LoggedOutPage { get; set; } = "_logged-out.html";

        /// <summary>The page for a request the provider can't send back to its app (an unknown app or address).</summary>
        public string ErrorPage { get; set; } = "_error.html";

        /// <summary>The user field apps know a person by, the ID token's sub. It must never change or be reused.</summary>
        public string Subject { get; set; } = "id";

        /// <summary>The scopes apps may ask for beyond openid, and the user fields each one gives (profile: name).</summary>
        public Dictionary<string, List<string>> Scopes { get; set; } = new Dictionary<string, List<string>> { ["profile"] = new List<string> { "name" } };

        /// <summary>The languages the sign-in pages are drawn in, for discovery's ui_locales_supported.</summary>
        public List<string> UiLocales { get; set; } = new List<string>();

        /// <summary>How many requests a minute one address may make to /auth, the address apps send people to. 0 turns the limit off.</summary>
        public int AuthLimit { get; set; } = 60;

        public double CodeLifetime { get; set; } = 60;
        public double AccessTokenLifetime { get; set; } = 10 * 60;
        public double IdTokenLifetime { get; set; } = 60 * 60;
        public double InteractionLifetime { get; set; } = 10 * 60;
        public double GrantLifetime { get; set; } = 365 * 24 * 60 * 60;
    }
}

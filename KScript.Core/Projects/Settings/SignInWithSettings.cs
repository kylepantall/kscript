using System.Collections.Generic;

namespace KScript.Projects
{
    /// <summary>
    /// Signing people in with another site's account: http.auth.sign_in_with in kscript.json. The app is an OpenID
    /// Connect client of that provider (the authorization code flow with PKCE), and can read the signed notices it sends.
    /// </summary>
    public sealed class SignInWithSettings
    {
        /// <summary>The provider's issuer, an https origin (http only for localhost). Its discovery document says the rest.</summary>
        public string Issuer { get; set; }

        /// <summary>The id the provider knows this app by.</summary>
        public string ClientId { get; set; }

        /// <summary>The environment variable holding the app's client secret.</summary>
        public string SecretEnv { get; set; } = "OIDC_CLIENT_SECRET";

        /// <summary>This app's callback address, exactly as the provider has it: where people come back with a code.</summary>
        public string RedirectUri { get; set; }

        /// <summary>Where the provider sends people after signing out there. Null leaves it to the provider.</summary>
        public string LogoutRedirectUri { get; set; }

        /// <summary>The scopes asked for beyond openid.</summary>
        public List<string> Scopes { get; set; } = new List<string> { "profile" };

        /// <summary>How long someone has to finish signing in at the provider, in seconds.</summary>
        public double Lifetime { get; set; } = 10 * 60;
    }
}

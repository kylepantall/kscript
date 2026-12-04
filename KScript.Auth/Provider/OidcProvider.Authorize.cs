using KScript.Runtime;
using System.Text;
using System.Text.RegularExpressions;

namespace KScript.Auth.Provider
{
    public sealed partial class OidcProvider
    {
        private static readonly Regex ChallengePattern = new("^[A-Za-z0-9._~-]{43,128}$");
        private static readonly string[] Prompts = { "none", "login", "consent" };

        /// <summary>The parameters of an authorization request that are kept while someone signs in.</summary>
        private static readonly string[] Kept = { "client_id", "redirect_uri", "scope", "state", "nonce", "code_challenge", "prompt", "max_age", "ui_locales", "login_hint" };

        #region The authorization endpoint

        private ProviderAnswer Authorization(AuthRequest auth, Dictionary<string, object> input)
        {
            // Until the app and the address are known good, nothing goes back to the address: a page says what's wrong.
            string clientId = Text(input, "client_id");
            if (clientId == null || !clients.TryGetValue(clientId, out ProviderClient client)) return ErrorPage("invalid_client");
            string redirect = Text(input, "redirect_uri");
            if (redirect == null || !client.RedirectUris.Contains(redirect, StringComparer.Ordinal)) return ErrorPage("invalid_redirect_uri");

            string state = Text(input, "state");
            ProviderAnswer Back(string error, string description) => ErrorRedirect(redirect, error, description, state);

            if (input.ContainsKey("request")) return Back("request_not_supported", "request parameter provided but not supported");
            if (input.ContainsKey("request_uri")) return Back("request_uri_not_supported", "request_uri parameter provided but not supported");
            string responseType = Text(input, "response_type");
            if (responseType == null) return Back("invalid_request", "missing required parameter 'response_type'");
            if (responseType != "code") return Back("unsupported_response_type", "unsupported response_type requested");
            string mode = Text(input, "response_mode");
            if (mode != null && mode != "query") return Back("invalid_request", "response_mode not allowed for this response_type");
            var scopes = (Text(input, "scope") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!scopes.Contains("openid")) return Back("invalid_request", "openid scope must be requested");
            string challenge = Text(input, "code_challenge"), method = Text(input, "code_challenge_method");
            if (challenge == null) return Back("invalid_request", "Authorization Server policy requires PKCE to be used for this request");
            if (method != "S256") return Back("invalid_request", "not supported value of code_challenge_method");
            if (!ChallengePattern.IsMatch(challenge)) return Back("invalid_request", "code_challenge must be a string with a minimum length of 43 characters");
            var prompts = (Text(input, "prompt") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (prompts.Any(p => !Prompts.Contains(p))) return Back("invalid_request", "unsupported prompt value requested");
            if (prompts.Contains("none") && prompts.Length > 1) return Back("invalid_request", "prompt none must only be used alone");
            string maxAge = Text(input, "max_age");
            if (maxAge != null && (!long.TryParse(maxAge, out long age) || age < 0)) return Back("invalid_request", "invalid max_age parameter value");

            // Scopes nobody offers are dropped, as OpenID Connect asks; openid comes first.
            var known = new List<string> { "openid" };
            known.AddRange(scopes.Where(s => s != "openid" && settings.Scopes.ContainsKey(s)).Distinct());
            var request = new Dictionary<string, object>();
            foreach (string name in Kept)
            {
                if (Text(input, name) is string value) request[name] = value;
            }
            request["scope"] = string.Join(' ', known);
            return Decide(auth, client, request, interaction: null);
        }

        /// <summary>The way back to the app with an error, as the authorization response (RFC 6749 4.1.2.1, RFC 9207's iss).</summary>
        private ProviderAnswer ErrorRedirect(string redirect, string error, string description, string state)
        {
            var values = new List<KeyValuePair<string, string>> { new("error", error) };
            if (description != null) values.Add(new("error_description", description));
            if (state != null) values.Add(new("state", state));
            values.Add(new("iss", Issuer));
            return Redirect(WithQuery(redirect, values));
        }

        private static ProviderAnswer Redirect(string location)
        {
            var answer = new ProviderAnswer { Status = 303, Location = location };
            answer.Headers["Cache-Control"] = "no-store";
            return answer;
        }

        private static string WithQuery(string uri, IEnumerable<KeyValuePair<string, string>> values)
        {
            var text = new StringBuilder(uri);
            char separator = uri.Contains('?') ? '&' : '?';
            foreach (var (key, value) in values)
            {
                text.Append(separator).Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value));
                separator = '&';
            }
            return text.ToString();
        }

        /// <summary>
        /// Where a valid request goes next: the sign-in page, the consent page, or straight back to the app with a
        /// code. <paramref name="interaction"/> is the step just finished, if any.
        /// </summary>
        private ProviderAnswer Decide(AuthRequest auth, ProviderClient client, Dictionary<string, object> request, Dictionary<string, object> interaction)
        {
            string redirect = AuthApp.Text(request["redirect_uri"]), state = AuthApp.Text(request.GetValueOrDefault("state"));
            var prompts = (AuthApp.Text(request.GetValueOrDefault("prompt")) ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool none = prompts.Contains("none");
            Dictionary<string, object> user = auth.SessionUser;
            double? signedIn = auth.SignedInAt;
            string step = AuthApp.Text(interaction?.GetValueOrDefault("prompt"));
            double started = interaction?.GetValueOrDefault("created") is double t ? t : double.MaxValue;

            // A sign-in asked for (prompt=login, max_age) must happen after the request, not before it.
            bool freshLogin = user != null && signedIn is double at && at >= started;
            bool needLogin = user == null || signedIn == null;
            if (!needLogin && prompts.Contains("login") && !freshLogin) needLogin = true;
            if (!needLogin && long.TryParse(AuthApp.Text(request.GetValueOrDefault("max_age")), out long maxAge) && Now() - signedIn.Value > maxAge && !freshLogin)
                needLogin = true;
            if (needLogin)
            {
                if (none) return ErrorRedirect(redirect, "login_required", "End-User authentication is required", state);
                return StartInteraction(client, request, "login", null);
            }

            string subject = SubjectOf(user);
            if (subject == null) return ErrorPage("server_error", 500);
            // The person consenting is the one signed in: a consent step finished as someone else counts for nothing.
            bool consented = step == "consent" && interaction.GetValueOrDefault("result") as string == "consent" &&
                AuthApp.Text(interaction.GetValueOrDefault("subject")) == subject;
            var scopes = AuthApp.Text(request["scope"]).Split(' ');
            if (!consented && (prompts.Contains("consent") || !Granted(subject, client.Id, scopes)))
            {
                if (none) return ErrorRedirect(redirect, "consent_required", "End-User consent is required", state);
                return StartInteraction(client, request, "consent", subject);
            }

            string code = NewId();
            var record = new Dictionary<string, object>
            {
                ["client_id"] = client.Id,
                ["subject"] = subject,
                ["user"] = AuthApp.Text(user.GetValueOrDefault("id")),
                ["redirect_uri"] = redirect,
                ["scope"] = request["scope"],
                ["code_challenge"] = request["code_challenge"],
                ["auth_time"] = signedIn.Value,
                ["amr"] = auth.SignInMethods.Cast<object>().ToList(),
                ["created"] = Now(),
                ["expires"] = Now() + settings.CodeLifetime,
            };
            if (request.GetValueOrDefault("nonce") is string nonce) record["nonce"] = nonce;
            if (request.ContainsKey("max_age")) record["max_age"] = true;
            Codes.Put(AuthApp.KeyOf(code), record);
            Touch(subject, client.Id);
            var values = new List<KeyValuePair<string, string>> { new("code", code) };
            if (state != null) values.Add(new("state", state));
            values.Add(new("iss", Issuer));
            return Redirect(WithQuery(redirect, values));
        }

        /// <summary>The value apps know the user by, or null when the user has none.</summary>
        internal string SubjectOf(Dictionary<string, object> user)
        {
            string subject = AuthApp.Text(user?.GetValueOrDefault(settings.Subject));
            return string.IsNullOrEmpty(subject) ? null : subject;
        }

        private ProviderAnswer StartInteraction(ProviderClient client, Dictionary<string, object> request, string prompt, string subject)
        {
            string uid = NewId(16);
            var record = new Dictionary<string, object>
            {
                ["uid"] = uid,
                ["client_id"] = client.Id,
                ["prompt"] = prompt,
                ["request"] = request,
                ["created"] = Now(),
                ["expires"] = Now() + settings.InteractionLifetime,
            };
            if (subject != null) record["subject"] = subject;
            Interactions.Put(AuthApp.KeyOf(uid), record);
            var answer = Redirect(settings.Interaction + "/" + uid);
            answer.Cookies.Add(BindingCookie(uid, settings.InteractionLifetime));
            return answer;
        }

        /// <summary>
        /// /auth/{uid}: the browser comes back once a step is done (signed in, consented, cancelled). Only the browser
        /// that started the step can, and only once.
        /// </summary>
        private ProviderAnswer Resume(AuthRequest auth, string uid)
        {
            if (!Holds(auth, uid)) return ErrorPage("session_not_found");
            Dictionary<string, object> interaction = Interactions.Take(AuthApp.KeyOf(uid));
            if (interaction == null || Expired(interaction)) return ErrorPage("session_not_found");
            ProviderAnswer answer = Continue(auth, interaction);
            answer.Cookies.Insert(0, BindingCookie(uid, 0));
            return answer;
        }

        private ProviderAnswer Continue(AuthRequest auth, Dictionary<string, object> interaction)
        {
            if (!clients.TryGetValue(AuthApp.Text(interaction["client_id"]), out ProviderClient client)) return ErrorPage("invalid_client");
            var request = (Dictionary<string, object>)interaction["request"];
            if (interaction.GetValueOrDefault("error") is string error)
                return ErrorRedirect(AuthApp.Text(request["redirect_uri"]), error, AuthApp.Text(interaction.GetValueOrDefault("error_description")), AuthApp.Text(request.GetValueOrDefault("state")));
            return Decide(auth, client, request, interaction);
        }

        #endregion

        #region What the app's interaction pages use

        /// <summary>
        /// The sign-in step with this uid, as the app's pages show it: null unless this browser started it, it hasn't
        /// run out, and (for consent) the person it asks is the one signed in.
        /// </summary>
        public Dictionary<string, object> Interaction(AuthRequest auth, string uid)
        {
            if (!Holds(auth, uid)) return null;
            Dictionary<string, object> interaction = Interactions.Get(AuthApp.KeyOf(uid));
            if (interaction == null || Expired(interaction) || interaction.ContainsKey("result") || interaction.ContainsKey("error")) return null;
            if (!clients.TryGetValue(AuthApp.Text(interaction["client_id"]), out ProviderClient client)) return null;
            string prompt = AuthApp.Text(interaction["prompt"]);
            if (prompt == "consent" && AuthApp.Text(interaction.GetValueOrDefault("subject")) != SubjectOf(auth.SessionUser)) return null;
            var request = (Dictionary<string, object>)interaction["request"];
            string redirect = AuthApp.Text(request["redirect_uri"]);
            return new Dictionary<string, object>
            {
                ["uid"] = uid,
                ["prompt"] = prompt,
                ["client_id"] = client.Id,
                ["client_name"] = client.Name,
                ["return_host"] = new Uri(redirect).Authority,
                ["scopes"] = AuthApp.Text(request["scope"]).Split(' ').Cast<object>().ToList(),
                ["ui_locales"] = AuthApp.Text(request.GetValueOrDefault("ui_locales")),
                ["login_hint"] = AuthApp.Text(request.GetValueOrDefault("login_hint")),
                ["resume"] = Authorize + "/" + uid,
            };
        }

        /// <summary>Records the answer to a consent step and gives the address that carries on; null when the step isn't this browser's.</summary>
        public string Consent(AuthRequest auth, string uid, bool allow)
        {
            var shown = Interaction(auth, uid);
            if (shown == null || shown["prompt"] as string != "consent") return null;
            string key = AuthApp.KeyOf(uid);
            Dictionary<string, object> interaction = Interactions.Get(key);
            if (interaction == null) return null;
            if (allow)
            {
                string subject = AuthApp.Text(interaction["subject"]);
                var scopes = AuthApp.Text(((Dictionary<string, object>)interaction["request"])["scope"]).Split(' ');
                Grant(subject, AuthApp.Text(interaction["client_id"]), scopes);
                interaction["result"] = "consent";
            }
            else
            {
                interaction["error"] = "access_denied";
                interaction["error_description"] = "End-User denied the request";
            }
            Interactions.Put(key, interaction);
            return Authorize + "/" + uid;
        }

        /// <summary>Ends a step without signing in or agreeing; the app is told access_denied. Null when the step isn't this browser's.</summary>
        public string Abort(AuthRequest auth, string uid)
        {
            if (Interaction(auth, uid) == null) return null;
            string key = AuthApp.KeyOf(uid);
            Dictionary<string, object> interaction = Interactions.Get(key);
            if (interaction == null) return null;
            interaction["error"] = "access_denied";
            interaction["error_description"] = "End-User aborted interaction";
            Interactions.Put(key, interaction);
            return Authorize + "/" + uid;
        }

        #endregion
    }
}

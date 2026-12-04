using KScript.Runtime;
using System.Security.Cryptography;
using System.Text;

namespace KScript.Auth.Provider
{
    public sealed partial class OidcProvider
    {
        private const string AssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

        #region Client authentication

        private static ProviderAnswer InvalidClient(bool basic)
        {
            var answer = BadRequest("invalid_client", "client authentication failed", 401);
            if (basic) answer.Headers["WWW-Authenticate"] = "Basic realm=\"token\"";
            return answer;
        }

        /// <summary>
        /// The app calling the token or revocation endpoint, proved the one way its entry allows: its secret (in a
        /// Basic header or the form) or a fresh assertion signed by one of its keys. Throws invalid_client otherwise.
        /// </summary>
        private ProviderClient Authenticate(AuthRequest auth, Dictionary<string, object> form)
        {
            string header = auth.Header("authorization");
            bool basic = header != null && header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase);
            string id = null, secret = null;
            if (basic)
            {
                try
                {
                    string pair = Encoding.UTF8.GetString(Convert.FromBase64String(header[6..].Trim()));
                    int colon = pair.IndexOf(':');
                    if (colon < 0) throw new OidcError(InvalidClient(true));
                    // RFC 6749 2.3.1: both halves are form-encoded before they are joined.
                    id = Uri.UnescapeDataString(pair[..colon].Replace('+', ' '));
                    secret = Uri.UnescapeDataString(pair[(colon + 1)..].Replace('+', ' '));
                }
                catch (FormatException) { throw new OidcError(InvalidClient(true)); }
                if (Text(form, "client_id") is string named && named != id) throw new OidcError(InvalidClient(true));
            }
            else
            {
                id = Text(form, "client_id");
            }

            string assertion = Text(form, "client_assertion");
            if (assertion != null && id == null && Jose.Read(assertion) is { } read) id = AuthApp.Text(read.Claims.GetValueOrDefault("sub"));
            if (id == null || !clients.TryGetValue(id, out ProviderClient client)) throw new OidcError(InvalidClient(basic));

            bool ok = client.AuthMethod switch
            {
                "client_secret_basic" => basic && assertion == null && AuthApp.SameSecret(secret, client.Secret),
                "client_secret_post" => !basic && assertion == null && AuthApp.SameSecret(Text(form, "client_secret"), client.Secret),
                "private_key_jwt" => !basic && form.GetValueOrDefault("client_secret") == null && Text(form, "client_assertion_type") == AssertionType &&
                    assertion != null && AssertionValid(client, assertion),
                _ => false,
            };
            if (!ok) throw new OidcError(InvalidClient(basic));
            return client;
        }

        /// <summary>
        /// A client assertion (RFC 7523): ES256, signed by one of the app's keys, issued by and about the app, meant for
        /// this provider, unexpired, and never seen before.
        /// </summary>
        private bool AssertionValid(ProviderClient client, string assertion)
        {
            if (Jose.Read(assertion) is not { } read) return false;
            var claims = read.Claims;
            if (AuthApp.Text(claims.GetValueOrDefault("iss")) != client.Id || AuthApp.Text(claims.GetValueOrDefault("sub")) != client.Id) return false;
            var audiences = claims.GetValueOrDefault("aud") switch
            {
                string one => new List<string> { one },
                List<object> many => many.Select(AuthApp.Text).ToList(),
                _ => new List<string>(),
            };
            if (!audiences.Any(a => a == Issuer || a == Issuer + Token)) return false;
            double now = Now();
            if (claims.GetValueOrDefault("exp") is not double exp || exp + ClockSkew < now) return false;
            if (claims.GetValueOrDefault("iat") is double iat && (iat - ClockSkew > now || exp - iat > MaxAssertionLifetime)) return false;
            if (claims.GetValueOrDefault("nbf") is double nbf && nbf - ClockSkew > now) return false;
            if (exp - now > MaxAssertionLifetime) return false;
            if (AuthApp.Text(claims.GetValueOrDefault("jti")) is not string jti || jti.Length == 0 || jti.Length > 256) return false;

            string kid = AuthApp.Text(read.Header.GetValueOrDefault("kid"));
            if (!ClientKeys(client, kid).Any(key => Jose.Verify(assertion, key))) return false;

            // Seen once is enough: a copied assertion is refused until it would have run out anyway.
            string seen = AuthApp.KeyOf("jti\n" + client.Id + "\n" + jti);
            lock (Assertions)
            {
                if (Assertions.Get(seen) is { } earlier && !Expired(earlier)) return false;
                Assertions.Put(seen, new Dictionary<string, object> { ["expires"] = exp + ClockSkew });
            }
            return true;
        }

        #endregion

        #region The token endpoint

        private ProviderAnswer TokenEndpoint(AuthRequest auth, Dictionary<string, object> form)
        {
            ProviderClient client = Authenticate(auth, form);
            string grantType = Text(form, "grant_type");
            if (grantType == null) return BadRequest("invalid_request", "missing required parameter 'grant_type'");
            if (grantType != "authorization_code") return BadRequest("unsupported_grant_type", "unsupported grant_type requested");
            string code = Text(form, "code"), redirect = Text(form, "redirect_uri"), verifier = Text(form, "code_verifier");
            if (code == null) return BadRequest("invalid_request", "missing required parameter 'code'");
            ProviderAnswer Invalid(string why) => BadRequest("invalid_grant", "grant request is invalid");

            string key = AuthApp.KeyOf(code);
            Dictionary<string, object> record = Codes.Take(key);
            if (record == null || Expired(record)) return Invalid("not found");
            if (record.ContainsKey("used"))
            {
                // A code used twice was stolen or leaked: whatever it already bought is taken back (RFC 6749 4.1.2).
                if (AuthApp.Text(record.GetValueOrDefault("client_id")) == client.Id) Disconnect(AuthApp.Text(record["subject"]), client.Id);
                Codes.Put(key, record);
                return Invalid("replayed");
            }
            Codes.Put(key, new Dictionary<string, object>
            {
                ["used"] = true, ["client_id"] = record["client_id"], ["subject"] = record["subject"], ["expires"] = Now() + settings.CodeLifetime * 10,
            });
            if (AuthApp.Text(record["client_id"]) != client.Id) return Invalid("another client");
            if (redirect != AuthApp.Text(record["redirect_uri"])) return Invalid("redirect_uri");
            if (verifier == null || !ChallengePattern.IsMatch(verifier) ||
                !CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(Jose.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))),
                    Encoding.ASCII.GetBytes(AuthApp.Text(record["code_challenge"]))))
                return Invalid("PKCE");

            string subject = AuthApp.Text(record["subject"]);
            var scopes = AuthApp.Text(record["scope"]).Split(' ');
            if (!Granted(subject, client.Id, scopes)) return Invalid("no grant");
            Dictionary<string, object> user = FindUser(subject);
            if (user == null) return Invalid("no account");

            double now = Now();
            string accessToken = NewId();
            Tokens.Put(AuthApp.KeyOf(accessToken), new Dictionary<string, object>
            {
                ["client_id"] = client.Id, ["subject"] = subject, ["scope"] = record["scope"], ["issued"] = now, ["expires"] = now + settings.AccessTokenLifetime,
            });

            var claims = new Dictionary<string, object>
            {
                ["iss"] = Issuer,
                ["sub"] = subject,
                ["aud"] = client.Id,
                ["iat"] = Math.Floor(now),
                ["exp"] = Math.Floor(now) + settings.IdTokenLifetime,
                ["at_hash"] = Jose.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(accessToken))[..16]),
            };
            if (record.GetValueOrDefault("nonce") is string nonce) claims["nonce"] = nonce;
            if (record.ContainsKey("max_age") && record.GetValueOrDefault("auth_time") is double at) claims["auth_time"] = Math.Floor(at);
            if (record.GetValueOrDefault("amr") is List<object> amr && amr.Count > 0) claims["amr"] = amr;
            foreach (var (claim, value) in ClaimsFor(user, scopes)) claims[claim] = value;

            return Json(new Dictionary<string, object>
            {
                ["access_token"] = accessToken,
                ["token_type"] = "Bearer",
                ["expires_in"] = settings.AccessTokenLifetime,
                ["id_token"] = Jose.Sign(keys[0], new Dictionary<string, object> { ["typ"] = "JWT" }, claims),
                ["scope"] = record["scope"],
            });
        }

        /// <summary>The user apps know by this subject, or null.</summary>
        private Dictionary<string, object> FindUser(string subject) =>
            settings.Subject == "id" ? new UserStore(app).Record(subject)
            : app.Users.FindBy(settings.Subject, subject) is { } user && AuthApp.Text(user.GetValueOrDefault(settings.Subject)) == subject ? user : null;

        /// <summary>The user fields each granted scope gives, by claim name; empty ones are left out.</summary>
        private IEnumerable<KeyValuePair<string, object>> ClaimsFor(Dictionary<string, object> user, IEnumerable<string> scopes)
        {
            foreach (string scope in scopes)
            {
                if (!settings.Scopes.TryGetValue(scope, out List<string> fields)) continue;
                foreach (string field in fields)
                {
                    if (user.GetValueOrDefault(field) is { } value && !(value is string s && s.Length == 0))
                        yield return new KeyValuePair<string, object>(field, value);
                }
            }
        }

        #endregion

        #region Userinfo and revocation

        private ProviderAnswer UserInfoEndpoint(AuthRequest auth, Dictionary<string, object> input)
        {
            string token = auth.BearerToken ?? (Text(input, "access_token") is string given && auth.Header("authorization") == null ? given : null);
            Dictionary<string, object> record = token == null ? null : Tokens.Get(AuthApp.KeyOf(token));
            Dictionary<string, object> user = null;
            if (record != null && !Expired(record))
            {
                string subject = AuthApp.Text(record["subject"]), clientId = AuthApp.Text(record["client_id"]);
                // A token is good only while the grant it came from stands, and only if it came after that grant.
                if (GrantFor(subject, clientId) is { } grant && grant.GetValueOrDefault("granted_at") is double granted &&
                    record.GetValueOrDefault("issued") is double issued && issued >= granted)
                    user = FindUser(subject);
            }
            if (user == null)
            {
                var refused = BadRequest("invalid_token", "invalid token provided", 401);
                refused.Headers["WWW-Authenticate"] = "Bearer realm=\"userinfo\", error=\"invalid_token\"";
                return refused;
            }
            var claims = new Dictionary<string, object> { ["sub"] = record["subject"] };
            foreach (var (claim, value) in ClaimsFor(user, AuthApp.Text(record["scope"]).Split(' '))) claims[claim] = value;
            return Json(claims);
        }

        private ProviderAnswer RevocationEndpoint(AuthRequest auth, Dictionary<string, object> form)
        {
            ProviderClient client = Authenticate(auth, form);
            string token = Text(form, "token");
            if (token == null) return BadRequest("invalid_request", "missing required parameter 'token'");
            string key = AuthApp.KeyOf(token);
            // Only the app's own tokens; anything else is answered the same way, so nothing is learnt (RFC 7009 2.2).
            if (Tokens.Get(key) is { } record && AuthApp.Text(record.GetValueOrDefault("client_id")) == client.Id) Tokens.Delete(key);
            return new ProviderAnswer { Status = 200, Text = string.Empty, Headers = { ["Cache-Control"] = "no-store" } };
        }

        #endregion
    }
}

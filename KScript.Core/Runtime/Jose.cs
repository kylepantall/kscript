using System.Security.Cryptography;
using System.Text;

namespace KScript.Runtime
{
    /// <summary>An EC P-256 key as a JWK (RFC 7517): the public half always, the private half when it has <c>d</c>.</summary>
    public sealed class EcKey : IDisposable
    {
        private EcKey(string kid, ECDsa key, bool isPrivate)
        {
            Kid = kid;
            Key = key;
            IsPrivate = isPrivate;
        }

        public string Kid { get; }
        public ECDsa Key { get; }
        public bool IsPrivate { get; }

        public void Dispose() => Key.Dispose();

        /// <summary>Reads a JWK map. Throws for anything but an EC P-256 key with x and y (and d, when <paramref name="needPrivate"/>).</summary>
        public static EcKey FromJwk(Dictionary<string, object> jwk, bool needPrivate)
        {
            string Field(string name) => jwk.GetValueOrDefault(name) as string;
            if (Field("kty") != "EC" || Field("crv") != "P-256" || Field("x") is not string x || Field("y") is not string y)
                throw new FormatException("A key must be EC P-256 with x and y.");
            string d = Field("d");
            if (needPrivate && d == null) throw new FormatException("A signing key needs its private part (d).");
            var parameters = new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = Jose.Decode(x), Y = Jose.Decode(y) },
                D = d == null ? null : Jose.Decode(d),
            };
            parameters.Validate();
            var key = ECDsa.Create(parameters);
            return new EcKey(Field("kid"), key, d != null);
        }

        /// <summary>The public JWK, as published at the JWKS endpoint.</summary>
        public Dictionary<string, object> PublicJwk()
        {
            ECParameters p = Key.ExportParameters(false);
            return new Dictionary<string, object>
            {
                ["kty"] = "EC", ["crv"] = "P-256", ["x"] = Jose.Encode(p.Q.X), ["y"] = Jose.Encode(p.Q.Y),
                ["kid"] = Kid, ["alg"] = "ES256", ["use"] = "sig",
            };
        }

        /// <summary>The key's RFC 7638 thumbprint, a stable kid.</summary>
        public string Thumbprint()
        {
            ECParameters p = Key.ExportParameters(false);
            string canonical = $"{{\"crv\":\"P-256\",\"kty\":\"EC\",\"x\":\"{Jose.Encode(p.Q.X)}\",\"y\":\"{Jose.Encode(p.Q.Y)}\"}}";
            return Jose.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        }
    }

    /// <summary>Compact JWS with ES256 (RFC 7515, 7518): what ID tokens, client assertions and security events are.</summary>
    public static class Jose
    {
        public static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        public static byte[] Decode(string text)
        {
            if (text == null || text.Length > 16 * 1024) throw new FormatException("Not base64url.");
            string s = text.Replace('-', '+').Replace('_', '/');
            s += (s.Length % 4) switch { 2 => "==", 3 => "=", 0 => string.Empty, _ => throw new FormatException("Not base64url.") };
            return Convert.FromBase64String(s);
        }

        /// <summary>Signs claims as a compact JWS with ES256 (signature in the 64-byte r||s form JWS uses).</summary>
        public static string Sign(EcKey key, Dictionary<string, object> header, Dictionary<string, object> claims)
        {
            header["alg"] = "ES256";
            if (key.Kid != null) header["kid"] = key.Kid;
            string input = Encode(Encoding.UTF8.GetBytes(Values.ToJson(header))) + "." + Encode(Encoding.UTF8.GetBytes(Values.ToJson(claims)));
            byte[] signature = key.Key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return input + "." + Encode(signature);
        }

        /// <summary>A JWS's header and claims, unchecked. Null when it isn't one.</summary>
        public static (Dictionary<string, object> Header, Dictionary<string, object> Claims)? Read(string jws)
        {
            string[] parts = jws?.Split('.');
            if (parts == null || parts.Length != 3 || jws.Length > 16 * 1024) return null;
            try
            {
                var header = Values.ParseJson(Encoding.UTF8.GetString(Decode(parts[0]))) as Dictionary<string, object>;
                var claims = Values.ParseJson(Encoding.UTF8.GetString(Decode(parts[1]))) as Dictionary<string, object>;
                return header == null || claims == null ? null : (header, claims);
            }
            catch (Exception ex) when (ex is FormatException or KScriptException or ArgumentException or DecoderFallbackException)
            {
                return null;
            }
        }

        /// <summary>True when the JWS is ES256 and signed by the key.</summary>
        public static bool Verify(string jws, EcKey key)
        {
            string[] parts = jws.Split('.');
            if (parts.Length != 3 || Read(jws) is not { } read || read.Header.GetValueOrDefault("alg") as string != "ES256") return false;
            try
            {
                byte[] signature = Decode(parts[2]);
                return signature.Length == 64 &&
                    key.Key.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }
            catch (FormatException)
            {
                return false;
            }
        }

        /// <summary>
        /// The private signing keys from a JWKS's text (an environment variable). The first signs; all are published.
        /// A value wrapped in single quotes (as docker --env-file keeps it) is read without them.
        /// </summary>
        public static List<EcKey> PrivateKeys(string text, string where)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new KScriptException($"{where} is empty: it must hold the provider's signing keys, a JWKS of private EC P-256 keys. Make one with kscript make provider-keys.", ErrorTypes.Config);
            text = text.Trim();
            if (text.Length > 1 && text[0] == '\'' && text[^1] == '\'') text = text[1..^1];
            object parsed;
            try { parsed = Values.ParseJson(text); }
            catch (KScriptException) { throw new KScriptException($"{where} is not valid JSON.", ErrorTypes.Config); }
            if (parsed is not Dictionary<string, object> set || set.GetValueOrDefault("keys") is not List<object> list || list.Count == 0)
                throw new KScriptException($"{where} must be a JWKS with at least one key: {{\"keys\": [...]}}.", ErrorTypes.Config);
            var keys = new List<EcKey>();
            foreach (object item in list)
            {
                try
                {
                    var key = EcKey.FromJwk(item as Dictionary<string, object> ?? new Dictionary<string, object>(), needPrivate: true);
                    if (key.Kid == null) throw new FormatException("A signing key needs a kid.");
                    keys.Add(key);
                }
                catch (Exception ex) when (ex is FormatException or CryptographicException)
                {
                    throw new KScriptException($"{where}: every key must be a private EC P-256 key with a kid. {ex.Message}", ErrorTypes.Config);
                }
            }
            return keys;
        }

        /// <summary>A new private signing key as a JWKS, its kid the key's thumbprint.</summary>
        public static string NewKeySet()
        {
            using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            ECParameters p = ec.ExportParameters(true);
            var jwk = new Dictionary<string, object> { ["kty"] = "EC", ["crv"] = "P-256", ["x"] = Encode(p.Q.X), ["y"] = Encode(p.Q.Y), ["d"] = Encode(p.D) };
            using var key = EcKey.FromJwk(jwk, needPrivate: true);
            jwk["kid"] = key.Thumbprint();
            jwk["alg"] = "ES256";
            jwk["use"] = "sig";
            return Values.ToJson(new Dictionary<string, object> { ["keys"] = new List<object> { jwk } });
        }
    }
}

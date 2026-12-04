using System.Security.Cryptography;
using System.Text;

namespace KScript.Runtime
{
    /// <summary>
    /// The app's secret: the SHA-256 of KSCRIPT_SECRET, or, when it isn't set, a random key made when the process
    /// starts. Live pages sign their state with it, and @signed_url, @encrypt and @decrypt each use a key made
    /// from it for their own purpose, so one never stands in for another. Without KSCRIPT_SECRET nothing signed or
    /// encrypted outlasts a restart, or is understood by another server.
    /// </summary>
    public static class AppSecret
    {
        private static readonly Lazy<byte[]> Root = new Lazy<byte[]>(() =>
        {
            string secret = System.Environment.GetEnvironmentVariable(EnvironmentVariables.Secret);
            return string.IsNullOrEmpty(secret) ? RandomNumberGenerator.GetBytes(32) : SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        });

        /// <summary>The root key. Each use takes a key of its own from it with <see cref="For"/>.</summary>
        public static byte[] Key => Root.Value;

        /// <summary>A key for one purpose, such as "signed_url" or "encrypt", made from the app's secret.</summary>
        public static byte[] For(string purpose) => HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes("kscript:" + purpose));

        /// <summary>The lowercase hex HMAC-SHA256 of text under a purpose's key.</summary>
        public static string Sign(string purpose, string text) =>
            Convert.ToHexString(HMACSHA256.HashData(For(purpose), Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

        /// <summary>Whether a signature made by <see cref="Sign"/> matches the text, compared in constant time.</summary>
        public static bool Verify(string purpose, string text, string signature)
        {
            if (string.IsNullOrEmpty(signature)) return false;
            byte[] expected = Encoding.ASCII.GetBytes(Sign(purpose, text));
            byte[] given = Encoding.ASCII.GetBytes(signature.ToLowerInvariant());
            return CryptographicOperations.FixedTimeEquals(expected, given);
        }

        private const byte Version = 1;

        /// <summary>
        /// A value encrypted with AES-256-GCM under the encrypt key: the value as JSON, so @decrypt gives back the same
        /// map, list, text or number. URL-safe base64 of a version byte, the nonce, the tag and the ciphertext.
        /// </summary>
        public static string Encrypt(object value)
        {
            byte[] plain = Encoding.UTF8.GetBytes(Values.ToJson(value));
            byte[] nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
            byte[] tag = new byte[AesGcm.TagByteSizes.MaxSize];
            byte[] cipher = new byte[plain.Length];
            using (var aes = new AesGcm(For("encrypt"), tag.Length)) aes.Encrypt(nonce, plain, cipher, tag);
            byte[] all = new byte[1 + nonce.Length + tag.Length + cipher.Length];
            all[0] = Version;
            nonce.CopyTo(all, 1);
            tag.CopyTo(all, 1 + nonce.Length);
            cipher.CopyTo(all, 1 + nonce.Length + tag.Length);
            return Convert.ToBase64String(all).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>The value <see cref="Encrypt"/> was given. Throws Format for text that was changed, or encrypted with another secret.</summary>
        public static object Decrypt(string text)
        {
            const string Message = "This text can't be decrypted: it was changed, cut short, or encrypted with another KSCRIPT_SECRET.";
            byte[] all;
            try
            {
                string b64 = (text ?? string.Empty).Trim().Replace('-', '+').Replace('_', '/');
                all = Convert.FromBase64String(b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '='));
            }
            catch (FormatException)
            {
                throw new KScriptException(Message, ErrorTypes.Format);
            }
            int nonceSize = AesGcm.NonceByteSizes.MaxSize, tagSize = AesGcm.TagByteSizes.MaxSize;
            if (all.Length < 1 + nonceSize + tagSize || all[0] != Version) throw new KScriptException(Message, ErrorTypes.Format);
            byte[] plain = new byte[all.Length - 1 - nonceSize - tagSize];
            try
            {
                using var aes = new AesGcm(For("encrypt"), tagSize);
                aes.Decrypt(all.AsSpan(1, nonceSize), all.AsSpan(1 + nonceSize + tagSize), all.AsSpan(1 + nonceSize, tagSize), plain);
            }
            catch (CryptographicException)
            {
                throw new KScriptException(Message, ErrorTypes.Format);
            }
            return Values.ParseJson(Encoding.UTF8.GetString(plain));
        }
    }
}

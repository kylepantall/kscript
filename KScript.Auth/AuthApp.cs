using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

using KScript.Data;
using KScript.Projects;
using KScript.Runtime;

namespace KScript.Auth
{
    /// <summary>
    /// Records kept by key, such as sessions by the hash of their id. Values are maps that go through JSON, so what
    /// comes out is a copy of what went in.
    /// </summary>
    public abstract class RecordStore
    {
        private static readonly Regex SafeKey = new Regex("^[a-z0-9][a-z0-9-]{0,127}$", RegexOptions.CultureInvariant);

        public abstract Dictionary<string, object> Get(string key);

        public abstract void Put(string key, Dictionary<string, object> record);

        public abstract bool Delete(string key);

        /// <summary>Every record, by key.</summary>
        public abstract IEnumerable<KeyValuePair<string, Dictionary<string, object>>> All();

        /// <summary>Adds a record under a new key (a random uuid), sets its id to the key, and returns the key.</summary>
        public virtual string Add(Dictionary<string, object> record)
        {
            string key = UuidValue.New(4).Text;
            record["id"] = key;
            Put(key, record);
            return key;
        }

        /// <summary>The first record whose <paramref name="field"/> is this text (case doesn't matter), or null.</summary>
        public virtual Dictionary<string, object> FindBy(string field, string value) =>
            All().Select(kv => kv.Value)
                .FirstOrDefault(r => string.Equals(AuthApp.Text(r.GetValueOrDefault(field)), value, StringComparison.OrdinalIgnoreCase));

        /// <summary>How many records there are.</summary>
        public virtual int Count() => All().Count();

        /// <summary>Gets a record and removes it in one step, so only one caller ever gets it: a passkey challenge.</summary>
        public virtual Dictionary<string, object> Take(string key)
        {
            Dictionary<string, object> record = Get(key);
            return record != null && Delete(key) ? record : null;
        }

        /// <summary>A record as scripts see it: <paramref name="shown"/>, the record without its private fields, by default.</summary>
        public virtual Dictionary<string, object> Present(Dictionary<string, object> record, Dictionary<string, object> shown) => shown;

        /// <summary>Keys are made by KScript.Auth (ids and hashes), never by a request, but are checked all the same.</summary>
        protected static string Check(string key)
        {
            if (key == null || !SafeKey.IsMatch(key)) throw new KScriptException($"'{key}' isn't a record key.", ErrorTypes.Argument);
            return key;
        }
    }

    /// <summary>Records in memory: they end when kscript does.</summary>
    public sealed class MemoryRecordStore : RecordStore
    {
        private readonly ConcurrentDictionary<string, string> records = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        public override Dictionary<string, object> Get(string key) =>
            records.TryGetValue(Check(key), out string json) ? (Dictionary<string, object>)Values.ParseJson(json) : null;

        public override void Put(string key, Dictionary<string, object> record) => records[Check(key)] = Values.ToJson(record);

        public override bool Delete(string key) => records.TryRemove(Check(key), out _);

        public override Dictionary<string, object> Take(string key) =>
            records.TryRemove(Check(key), out string json) ? (Dictionary<string, object>)Values.ParseJson(json) : null;

        public override IEnumerable<KeyValuePair<string, Dictionary<string, object>>> All() =>
            records.ToArray().Select(kv => new KeyValuePair<string, Dictionary<string, object>>(kv.Key, (Dictionary<string, object>)Values.ParseJson(kv.Value)));
    }

    /// <summary>Records as JSON files in a folder, one per key, written safely (a temporary file, then a move).</summary>
    public sealed class FileRecordStore : RecordStore
    {
        public FileRecordStore(string folder) => Folder = folder;

        public string Folder { get; }

        private string PathOf(string key) => Path.Combine(Folder, Check(key) + ".json");

        public override Dictionary<string, object> Get(string key)
        {
            string path = PathOf(key);
            return File.Exists(path) ? Read(path) : null;
        }

        private static Dictionary<string, object> Read(string path)
        {
            try
            {
                return Values.ParseJson(File.ReadAllText(path)) as Dictionary<string, object>;
            }
            catch (Exception ex) when (ex is IOException || ex is KScriptException)
            {
                // A file being replaced, or a broken one, counts as missing.
                return null;
            }
        }

        public override void Put(string key, Dictionary<string, object> record)
        {
            string path = PathOf(key);
            Directory.CreateDirectory(Folder);
            string temp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            File.WriteAllText(temp, Values.ToJson(record, indented: true), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }

        public override bool Delete(string key)
        {
            string path = PathOf(key);
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }

        public override Dictionary<string, object> Take(string key)
        {
            // Moving the file is the one step: a second caller finds it gone.
            string path = PathOf(key), taken = path + ".taken-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                File.Move(path, taken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
            try
            {
                return Read(taken);
            }
            finally
            {
                File.Delete(taken);
            }
        }

        public override IEnumerable<KeyValuePair<string, Dictionary<string, object>>> All()
        {
            if (!Directory.Exists(Folder)) yield break;
            foreach (string file in Directory.GetFiles(Folder, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                Dictionary<string, object> record = Read(file);
                if (record != null) yield return new KeyValuePair<string, Dictionary<string, object>>(Path.GetFileNameWithoutExtension(file), record);
            }
        }
    }

    /// <summary>
    /// Records in a database table (kscript_sessions), through KScript.Data, so every server of an app shares them:
    /// sessions: database. Each kind of record (sessions, tokens, resets, passkey challenges) is a scope of the table.
    /// </summary>
    public sealed class DatabaseRecordStore : RecordStore
    {
        private readonly KeyValueTable table;
        private readonly string scope;

        public DatabaseRecordStore(KeyValueTable table, string scope)
        {
            this.table = table;
            this.scope = scope;
        }

        private static long Now => (long)(AuthApp.Now() * 1000);

        public override Dictionary<string, object> Get(string key) =>
            table.Get(scope, Check(key), Now) is { } entry ? Values.ParseJson(entry.Value) as Dictionary<string, object> : null;

        public override void Put(string key, Dictionary<string, object> record) => table.Put(scope, Check(key), Values.ToJson(record), null);

        public override bool Delete(string key) => table.Delete(scope, Check(key));

        public override Dictionary<string, object> Take(string key) =>
            table.Take(scope, Check(key), Now) is string json ? Values.ParseJson(json) as Dictionary<string, object> : null;

        public override IEnumerable<KeyValuePair<string, Dictionary<string, object>>> All() =>
            table.All(scope, Now).Select(e => new KeyValuePair<string, Dictionary<string, object>>(e.Key, Values.ParseJson(e.Value) as Dictionary<string, object>)).Where(kv => kv.Value != null).ToList();

        public override int Count() => table.All(scope, Now).Count;
    }

    /// <summary>
    /// One app's sign-in state: its settings, users, sessions, API tokens, password reset tokens and the count of
    /// failed sign-ins. There is one per site folder, shared by every request.
    /// </summary>
    public sealed class AuthApp
    {
        private static readonly ConcurrentDictionary<string, AuthApp> Apps = new ConcurrentDictionary<string, AuthApp>(StringComparer.Ordinal);

        /// <summary>The time now. Tests replace it.</summary>
        internal static Func<DateTime> Clock = () => DateTime.UtcNow;

        private const string TestAppsKey = "KScript.Auth.TestApps";

        private readonly Dictionary<string, (DateTime Start, int Count)> failures = new Dictionary<string, (DateTime, int)>(StringComparer.Ordinal);

        private DateTime lastAttemptCleanup;

        private AuthApp(string root, string name, AuthSettings settings)
        {
            Root = root;
            Name = name;
            Settings = settings;
            var (data, state) = StorageFolders(root, name, settings);
            Users = settings.Users != null
                ? new ModelRecordStore(ModelStore.Load(AppFolders.TestHost ?? KScriptHost.ForText(new StringWriter()), root, settings.Users, "http.auth.users"), settings.PasskeySignup)
                : new FileRecordStore(Path.Combine(data, "users"));
            stateFolder = state;
            if (settings.Sessions == "database")
            {
                var table = sessionTable = new KeyValueTable(root, AuthSettings.SessionsTable, settings.AutoCreate);
                Sessions = new DatabaseRecordStore(table, "sessions");
                Tokens = new DatabaseRecordStore(table, "tokens");
                Resets = new DatabaseRecordStore(table, "resets");
                Challenges = new DatabaseRecordStore(table, "passkey_challenges");
            }
            else
            {
                bool memory = settings.Sessions == "memory";
                Sessions = memory ? new MemoryRecordStore() : new FileRecordStore(Path.Combine(state, "sessions"));
                Tokens = new FileRecordStore(Path.Combine(state, "tokens"));
                Resets = new FileRecordStore(Path.Combine(state, "resets"));
                Challenges = memory ? new MemoryRecordStore() : new FileRecordStore(Path.Combine(state, "passkey-challenges"));
            }
            PasskeyStore = settings.Passkeys == "database"
                ? new PasskeyStore(Database.For(AppFolders.TestHost ?? new KScriptHost(null) { WorkingDirectory = root }, root, null), settings.AutoCreate)
                : new PasskeyStore(Path.Combine(data, "_passkeys", "passkeys.sqlite"));
        }

        /// <summary>The actual locations of the application's auth data and session state.</summary>
        public static (string Data, string State) StorageFolders(string root, string name, AuthSettings settings)
        {
            string own = AppFolders.TestHost == null && settings.Folder != null ? AppFolders.ProjectDataPath(root, settings.Folder) : null;
            return (own ?? Path.Combine(AppFolders.Folder(name, "data"), "auth"),
                own ?? Path.Combine(AppFolders.Folder(name, "state"), "auth"));
        }

        /// <summary>The site (or script) folder.</summary>
        public string Root { get; }

        /// <summary>The app's name, which its folders are named after.</summary>
        public string Name { get; }

        public AuthSettings Settings { get; }

        public RecordStore Users { get; }
        public RecordStore Sessions { get; }
        public RecordStore Tokens { get; }
        public RecordStore Resets { get; }

        /// <summary>Passkey ceremonies waiting for the browser's answer, kept with the sessions so any server can finish one.</summary>
        public RecordStore Challenges { get; }
        internal PasskeyStore PasskeyStore { get; }

        private readonly string stateFolder;
        private readonly KeyValueTable sessionTable;
        private readonly ConcurrentDictionary<string, RecordStore> stores = new ConcurrentDictionary<string, RecordStore>(StringComparer.Ordinal);

        /// <summary>
        /// Another kind of short-lived record kept where the sessions are (a scope of kscript_sessions, a folder, or
        /// memory), such as the sign-in provider's codes and tokens. Records with an <c>expires</c> time are swept
        /// with the sessions.
        /// </summary>
        public RecordStore Store(string kind) => stores.GetOrAdd(kind, k =>
            sessionTable != null ? new DatabaseRecordStore(sessionTable, k)
            : Settings.Sessions == "memory" ? new MemoryRecordStore()
            : new FileRecordStore(Path.Combine(stateFolder, k.Replace('_', '-'))));

        /// <summary>How many sessions and reset tokens are written between two sweeps of the ones that have run out.</summary>
        internal const int SweepEvery = 200;

        private int written;

        /// <summary>
        /// Notes that a session or reset token was written. Now and then the ones that have run out are removed, so
        /// sessions nobody came back to (a visitor who only loaded a form) don't pile up.
        /// </summary>
        internal void Wrote()
        {
            if (Interlocked.Increment(ref written) % SweepEvery == 0) Sweep();
        }

        /// <summary>Removes the sessions and reset tokens that have run out, and says how many there were.</summary>
        internal int Sweep()
        {
            double now = Now();
            int removed = 0;
            foreach (RecordStore store in new[] { Sessions, Resets, Challenges }.Concat(stores.Values))
            {
                foreach (string key in store.All().Where(kv => kv.Value.GetValueOrDefault("expires") is double ends && ends <= now).Select(kv => kv.Key).ToList())
                {
                    if (store.Delete(key)) removed++;
                }
            }
            return removed;
        }

        /// <summary>The app for a site folder, with the settings the server read from kscript.json.</summary>
        public static AuthApp For(string root, AuthSettings settings)
        {
            string full = Path.GetFullPath(root);
            string key = full + "\n" + Values.ToJson(Describe(settings));
            AuthApp Create() => new AuthApp(full, AppFolders.CleanName(AppFolders.AppNameFor(full, null)), settings);
            if (AppFolders.TestHost is not KScriptHost host) return Apps.GetOrAdd(key, _ => Create());

            // The file's commands and local requests must use the same stores, without retaining them in Apps.
            lock (host.Items)
            {
                if (!host.Items.TryGetValue(TestAppsKey, out object cached))
                {
                    cached = new Dictionary<string, AuthApp>(StringComparer.Ordinal);
                    host.Items[TestAppsKey] = cached;
                }
                var apps = (Dictionary<string, AuthApp>)cached;
                if (!apps.TryGetValue(key, out AuthApp app)) apps[key] = app = Create();
                return app;
            }
        }

        /// <summary>The app for a folder, with the settings in the nearest kscript.json (or the defaults).</summary>
        public static AuthApp ForFolder(string folder)
        {
            ProjectConfig project;
            try
            {
                project = ProjectConfig.FindAndLoad(folder);
            }
            catch (ProjectConfigException)
            {
                project = null;
            }
            string root = project?.FilePath != null ? Path.GetDirectoryName(project.FilePath) : folder;
            return For(root, project?.Http.Auth ?? new AuthSettings());
        }

        private static Dictionary<string, object> Describe(AuthSettings s) => new Dictionary<string, object>
        {
            ["folder"] = s.Folder,
            ["users"] = s.Users,
            ["sessions"] = s.Sessions,
            ["auto_create"] = s.AutoCreate,
            ["login"] = s.Login,
            ["home"] = s.Home,
            ["lifetime"] = s.Lifetime,
            ["remember"] = s.Remember,
            ["cookie"] = s.Cookie,
            ["secure"] = s.Secure,
            ["same_site"] = s.SameSite,
            ["csrf"] = s.Csrf,
            ["attempts"] = (double)s.Attempts,
            ["lockout"] = s.Lockout,
            ["reset_lifetime"] = s.ResetLifetime,
            ["passkey_origin"] = s.PasskeyOrigin,
            ["passkey_signup"] = s.PasskeySignup,
            ["passkey_rp_id"] = s.PasskeyRpId,
            ["passkeys"] = s.Passkeys,
            ["confirm_within"] = s.ConfirmWithin,
            ["passkey_remember"] = s.PasskeyRemember,
            ["provider"] = s.Provider == null ? null : new Dictionary<string, object>
            {
                ["issuer"] = s.Provider.Issuer, ["keys_env"] = s.Provider.KeysEnv, ["clients"] = s.Provider.Clients,
                ["interaction"] = s.Provider.Interaction, ["subject"] = s.Provider.Subject,
            },
            ["sign_in_with"] = s.SignInWith == null ? null : new Dictionary<string, object>
            {
                ["issuer"] = s.SignInWith.Issuer, ["client_id"] = s.SignInWith.ClientId, ["secret_env"] = s.SignInWith.SecretEnv,
                ["redirect_uri"] = s.SignInWith.RedirectUri, ["logout_redirect_uri"] = s.SignInWith.LogoutRedirectUri,
            },
            ["guest_lifetime"] = s.GuestLifetime,
            ["guest_cookie"] = s.GuestCookie,
            ["adopt_guest"] = s.AdoptGuest,
        };

        #region Secrets

        /// <summary>A new random secret, as URL-safe text: 32 bytes, 43 characters.</summary>
        public static string NewSecret() => Base64Url(RandomNumberGenerator.GetBytes(32));

        /// <summary>
        /// A new session id: a random secret, a dot, and its signature under the app's secret. The signature lets a
        /// session that holds nothing live in its cookie alone: an id this app made is taken as an empty session,
        /// and one it didn't make is not.
        /// </summary>
        public static string NewSessionId()
        {
            string secret = NewSecret();
            return secret + "." + SessionSignature(secret);
        }

        /// <summary>True for an id <see cref="NewSessionId"/> made under this app's secret.</summary>
        public static bool IsSessionId(string id)
        {
            int dot = id?.IndexOf('.') ?? -1;
            return dot == 43 && SameSecret(id.Substring(dot + 1), SessionSignature(id.Substring(0, dot)));
        }

        private static string SessionSignature(string secret) =>
            Base64Url(HMACSHA256.HashData(AppSecret.For("session"), Encoding.UTF8.GetBytes(secret)));

        /// <summary>The CSRF token of a session that holds nothing yet, made from its id, so it needs no record.</summary>
        public static string CsrfFor(string sessionId) =>
            Base64Url(HMACSHA256.HashData(AppSecret.For("session_csrf"), Encoding.UTF8.GetBytes(sessionId)));

        /// <summary>The key a secret is kept under: its SHA-256, so a copy of the files can't be used to sign in.</summary>
        public static string KeyOf(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret ?? string.Empty))).ToLowerInvariant();

        internal static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// <summary>True when the two texts are the same, taking the same time whatever they hold.</summary>
        public static bool SameSecret(string a, string b) =>
            a != null && b != null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

        /// <summary>A value as text, keeping null as null (Values.ToStr makes it empty), so a missing id is never "".</summary>
        internal static string Text(object value) => value == null ? null : Values.ToStr(value);

        internal static double Now() => (Clock() - DateTime.UnixEpoch).TotalSeconds;

        internal static string Stamp() => Clock().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

        #endregion

        #region Failed sign-ins

        /// <summary>
        /// Stops a sign-in when there have been too many failures for this email and address lately: throws a
        /// TooManyRequests error that says how long to wait.
        /// </summary>
        internal void CheckAttempts(string key)
        {
            lock (failures)
            {
                if (!failures.TryGetValue(key, out var entry)) return;
                double age = (Clock() - entry.Start).TotalSeconds;
                if (age >= Settings.Lockout)
                {
                    failures.Remove(key);
                    return;
                }
                if (entry.Count < Settings.Attempts) return;
                int wait = (int)Math.Ceiling(Settings.Lockout - age);
                var error = new KScriptException($"Too many sign-in attempts. Try again in {wait} second{(wait == 1 ? string.Empty : "s")}.", ErrorTypes.TooManyRequests);
                error.Fields["retry_after"] = (double)wait;
                throw error;
            }
        }

        /// <summary>Reserves one attempt before an anonymous request can create persistent session state.</summary>
        internal void ReserveAttempt(string key)
        {
            lock (failures)
            {
                CheckAttempts(key);
                Failed(key);
            }
        }

        internal void Failed(string key)
        {
            lock (failures)
            {
                DateTime now = Clock();
                if ((now - lastAttemptCleanup).TotalSeconds >= Settings.Lockout)
                {
                    foreach (string expired in failures.Where(f => (now - f.Value.Start).TotalSeconds >= Settings.Lockout).Select(f => f.Key).ToArray())
                        failures.Remove(expired);
                    lastAttemptCleanup = now;
                }
                if (!failures.TryGetValue(key, out var entry) || (now - entry.Start).TotalSeconds >= Settings.Lockout) entry = (now, 0);
                failures[key] = (entry.Start, entry.Count + 1);
            }
        }

        internal void Succeeded(string key)
        {
            lock (failures) failures.Remove(key);
        }

        #endregion
    }
}

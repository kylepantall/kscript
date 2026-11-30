using KScript.Data;
using KScript.Runtime;

namespace KScript.Caching
{
    /// <summary>
    /// A cache in a database table (kscript_cache), through KScript.Data: every server of an app that uses the same
    /// database shares it, so its counts, locks and rate limits hold across all of them. <c>@cache(database)</c>.
    /// </summary>
    public sealed class DatabaseCacheStore : CacheStore
    {
        /// <summary>The table the values are kept in.</summary>
        public const string TableName = "kscript_cache";

        private readonly KeyValueTable table;
        private readonly string scope;

        public DatabaseCacheStore(string name, KeyValueTable table, string scope) : base(name)
        {
            this.table = table;
            this.scope = scope;
        }

        /// <summary>The store for an app: its project's default database, keys kept apart by app and name.</summary>
        public static DatabaseCacheStore For(string folder, string app, string name, KScriptHost host = null) =>
            new DatabaseCacheStore(name, new KeyValueTable(folder, TableName, host: host), app + "/" + name);

        public override string Kind => "database";

        private static long Ms(DateTime time) => (long)(time.ToUniversalTime() - DateTime.UnixEpoch).TotalMilliseconds;

        private static long? Ms(DateTime? time) => time is DateTime t ? Ms(t) : null;

        private static DateTime? Time(long? ms) => ms is long m ? DateTime.UnixEpoch.AddMilliseconds(m) : null;

        private static long Now => Ms(Clock());

        private static object Read(string json) => Values.ParseJson(json);

        public override CacheStore Group(string name) => new DatabaseCacheStore(name, table, scope + "\ngroup\n" + name);

        public override bool TryGet(string key, out object value, out DateTime? expires)
        {
            var entry = table.Get(scope, key, Now);
            value = entry is { } e ? Read(e.Value) : null;
            expires = entry is { } f ? Time(f.Expires) : null;
            return entry != null;
        }

        public override void Put(string key, object value, DateTime? expires) => table.Put(scope, key, Values.ToJson(value), Ms(expires));

        public override bool PutIfAbsent(string key, object value, DateTime? expires) => table.PutIfAbsent(scope, key, Values.ToJson(value), Ms(expires), Now);

        public override double Add(string key, double by, DateTime? expires)
        {
            var saved = table.Update(scope, key, Now, current => current is { } c
                ? (Values.ToJson(Number(key, Read(c.Value)) + by), Ms(expires) ?? c.Expires)
                : (Values.ToJson(by), Ms(expires)));
            return Values.ToNumber(Read(saved.Value), key);
        }

        public override (double Count, DateTime? Expires) Hit(string key, DateTime expiresIfNew)
        {
            var saved = table.Update(scope, key, Now, current => current is { } c
                ? (Values.ToJson(Number(key, Read(c.Value)) + 1), c.Expires)
                : (Values.ToJson(1d), Ms(expiresIfNew)));
            return (Values.ToNumber(Read(saved.Value), key), Time(saved.Expires));
        }

        public override bool ForgetIf(string key, object expected) => table.DeleteIf(scope, key, Values.ToJson(expected));

        public override bool Pull(string key, out object value)
        {
            string json = table.Take(scope, key, Now);
            value = json != null ? Read(json) : null;
            return json != null;
        }

        public override bool Forget(string key) => table.Delete(scope, key);

        public override int Flush() => table.Clear(scope, Now);

        public override IEnumerable<string> Keys() => table.All(scope, Now).Select(e => e.Key).ToList();
    }
}

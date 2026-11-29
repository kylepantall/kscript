using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;

using KScript.Runtime;

namespace KScript.Data
{
    /// <summary>
    /// Text values by scope and key in one database table, each with an optional time it runs out: what the database
    /// session store (KScript.Auth) and the database cache store (KScript.Cache) keep their entries in, so several
    /// servers share them. A row's id is a hash of its scope and key; the table is made when first needed unless
    /// the project's migrations make it.
    /// </summary>
    public sealed class KeyValueTable
    {
        private static readonly ConcurrentDictionary<(Database, string), bool> Ready = new ConcurrentDictionary<(Database, string), bool>();

        private readonly Database db;
        private readonly bool autoCreate;

        /// <summary>The table in a project folder's database: its default connection, or the one named.</summary>
        public KeyValueTable(string folder, string table, bool autoCreate = true, string connection = null, KScriptHost host = null)
        {
            host ??= AppFolders.TestHost ?? new KScriptHost(null) { WorkingDirectory = folder };
            db = Database.For(host, folder, connection);
            Table = table;
            this.autoCreate = autoCreate;
        }

        public string Table { get; }

        /// <summary>Where the values are, for messages: the database connection.</summary>
        public string Where => db.ToText();

        /// <summary>The migration text's columns, so kscript publish writes the same table the store makes.</summary>
        public const string MigrationFields = """
                Field(name: 'id', type: string, key)
                Field(name: 'scope', type: string)
                Field(name: 'key', type: string)
                Field(name: 'value', type: string)
                Field(name: 'expires', type: int, optional)
                Index(columns: [scope])
            """;

        private string Q(string name) => db.Dialect.Quote(name);

        private static string Id(string scope, string key) => Hash(scope + "\n" + key);

        private void Ensure()
        {
            if (Ready.ContainsKey((db, Table))) return;
            if (!autoCreate)
            {
                if (!db.Tables(null).Contains(Table))
                    throw new KScriptException($"The table {Table} isn't in the database yet. Run kscript db migrate.", ErrorTypes.Config);
                Ready[(db, Table)] = true;
                return;
            }
            Dialect d = db.Dialect;
            foreach (string sql in d.CreateTable(Table,
                new[] { $"{Q("id")} {d.KeyText} PRIMARY KEY", $"{Q("scope")} {d.KeyText} NOT NULL", $"{Q("key")} {d.LongText} NOT NULL", $"{Q("value")} {d.LongText} NOT NULL", $"{Q("expires")} {d.BigInteger}" },
                new[] { new TableIndex("ix_" + Table + "_scope", new[] { "scope" }, false) }, ifMissing: true))
            {
                db.Execute(null, new SqlStatement(sql, Array.Empty<object>()));
            }
            Ready[(db, Table)] = true;
        }

        /// <summary>Forgets which databases have their tables, for tests that delete database files.</summary>
        public static void ForgetTables() => Ready.Clear();

        private int Execute(string sql, params object[] parameters)
        {
            Ensure();
            return db.Execute(null, new SqlStatement(sql, parameters));
        }

        private List<Dictionary<string, object>> Rows(string sql, params object[] parameters)
        {
            Ensure();
            return db.Rows(null, new SqlStatement(sql, parameters));
        }

        private static long? Ms(object value) => value == null ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);

        private static bool Live(long? expires, long now) => expires == null || expires > now;

        /// <summary>The value and when it runs out (ms since 1970, null: never), unless it isn't there or has run out at <paramref name="now"/>.</summary>
        public (string Value, long? Expires)? Get(string scope, string key, long now)
        {
            Dictionary<string, object> row = Rows($"SELECT {Q("value")}, {Q("expires")} FROM {Q(Table)} WHERE {Q("id")} = @p1", Id(scope, key)).FirstOrDefault();
            if (row == null || !Live(Ms(row["expires"]), now)) return null;
            return (Values.ToStr(row["value"]), Ms(row["expires"]));
        }

        private string PutSql => db.Dialect.Upsert(
            $"INSERT INTO {Q(Table)} ({Q("id")}, {Q("scope")}, {Q("key")}, {Q("value")}, {Q("expires")}) VALUES (@p1, @p2, @p3, @p4, @p5)",
            "id", new[] { "value", "expires" });

        public void Put(string scope, string key, string value, long? expires) =>
            Execute(PutSql, Id(scope, key), scope, key, value, expires);

        /// <summary>Saves the value only when the key isn't there (or has run out), in one step. True when it was saved.</summary>
        public bool PutIfAbsent(string scope, string key, string value, long? expires, long now) => Transaction(tx =>
        {
            string id = Id(scope, key);
            tx.Execute($"DELETE FROM {Q(Table)} WHERE {Q("id")} = @p1 AND {Q("expires")} IS NOT NULL AND {Q("expires")} <= @p2", id, now);
            return tx.Execute(db.Dialect.InsertOrIgnore($"INSERT INTO {Q(Table)} ({Q("id")}, {Q("scope")}, {Q("key")}, {Q("value")}, {Q("expires")}) VALUES (@p1, @p2, @p3, @p4, @p5)", "id"), id, scope, key, value, expires) > 0;
        });

        /// <summary>
        /// Reads the entry, works out its new value and saves it in one transaction, so two callers at once both count:
        /// <paramref name="change"/> gets the live entry or null, and returns the entry to save.
        /// </summary>
        public (string Value, long? Expires) Update(string scope, string key, long now, Func<(string Value, long? Expires)?, (string Value, long? Expires)> change) => Transaction(tx =>
        {
            string id = Id(scope, key);
            Dictionary<string, object> row = tx.Rows($"SELECT {Q("value")}, {Q("expires")} FROM {Q(Table)} WHERE {Q("id")} = @p1{db.Dialect.Lock("update", false)}", id).FirstOrDefault();
            (string, long?)? current = row != null && Live(Ms(row["expires"]), now) ? (Values.ToStr(row["value"]), Ms(row["expires"])) : null;
            var next = change(current);
            tx.Execute(PutSql, id, scope, key, next.Value, next.Expires);
            return next;
        });

        public bool Delete(string scope, string key) => Execute($"DELETE FROM {Q(Table)} WHERE {Q("id")} = @p1", Id(scope, key)) > 0;

        /// <summary>Removes the entry only while it still holds <paramref name="value"/>. True when it did.</summary>
        public bool DeleteIf(string scope, string key, string value) =>
            Execute($"DELETE FROM {Q(Table)} WHERE {Q("id")} = @p1 AND {Q("value")} = @p2", Id(scope, key), value) > 0;

        /// <summary>Gets the entry's value and removes it in one step: only one caller ever gets it.</summary>
        public string Take(string scope, string key, long now) => Transaction(tx =>
        {
            string id = Id(scope, key);
            Dictionary<string, object> row = tx.Rows($"SELECT {Q("value")}, {Q("expires")} FROM {Q(Table)} WHERE {Q("id")} = @p1{db.Dialect.Lock("update", false)}", id).FirstOrDefault();
            if (row == null) return null;
            if (tx.Execute($"DELETE FROM {Q(Table)} WHERE {Q("id")} = @p1", id) == 0) return null;
            return Live(Ms(row["expires"]), now) ? Values.ToStr(row["value"]) : null;
        });

        /// <summary>Every live entry of a scope, by key.</summary>
        public List<(string Key, string Value, long? Expires)> All(string scope, long now) =>
            Rows($"SELECT {Q("key")}, {Q("value")}, {Q("expires")} FROM {Q(Table)} WHERE {Q("scope")} = @p1 AND ({Q("expires")} IS NULL OR {Q("expires")} > @p2) ORDER BY {Q("key")}", scope, now)
                .Select(r => (Values.ToStr(r["key"]), Values.ToStr(r["value"]), Ms(r["expires"]))).ToList();

        /// <summary>Removes every entry of a scope, and its entries that had run out; returns how many live ones there were.</summary>
        public int Clear(string scope, long now)
        {
            int live = All(scope, now).Count;
            Execute($"DELETE FROM {Q(Table)} WHERE {Q("scope")} = @p1", scope);
            return live;
        }

        /// <summary>Removes the entries of every scope that ran out before <paramref name="now"/>.</summary>
        public int Prune(long now) => Execute($"DELETE FROM {Q(Table)} WHERE {Q("expires")} IS NOT NULL AND {Q("expires")} <= @p1", now);

        private T Transaction<T>(Func<Tx, T> work)
        {
            Ensure();
            return db.With(null, null, (connection, open) =>
            {
                if (open != null) return work(new Tx(connection, open));
                using DbTransaction transaction = connection.BeginTransaction();
                T result = work(new Tx(connection, transaction));
                transaction.Commit();
                return result;
            });
        }

        private readonly struct Tx
        {
            private readonly DbConnection connection;
            private readonly DbTransaction transaction;

            public Tx(DbConnection connection, DbTransaction transaction)
            {
                this.connection = connection;
                this.transaction = transaction;
            }

            private DbCommand Command(string sql, object[] parameters)
            {
                DbCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = sql;
                for (int i = 0; i < parameters.Length; i++)
                {
                    DbParameter p = command.CreateParameter();
                    p.ParameterName = "@p" + (i + 1).ToString(CultureInfo.InvariantCulture);
                    p.Value = parameters[i] ?? DBNull.Value;
                    command.Parameters.Add(p);
                }
                return command;
            }

            public int Execute(string sql, params object[] parameters)
            {
                using DbCommand command = Command(sql, parameters);
                return command.ExecuteNonQuery();
            }

            public List<Dictionary<string, object>> Rows(string sql, params object[] parameters)
            {
                using DbCommand command = Command(sql, parameters);
                using DbDataReader reader = command.ExecuteReader();
                return Database.ReadAll(reader);
            }
        }

        /// <summary>The SHA-256 of a text, as hex: ids that fit any key column, whatever the key holds.</summary>
        private static string Hash(string text) =>
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }
}

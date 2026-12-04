using System.Data.Common;
using System.Security.Cryptography;

using KScript.Data;
using KScript.Runtime;

using Microsoft.Data.Sqlite;

namespace KScript.Auth
{
    /// <summary>
    /// Durable passkeys: in a SQLite file in the app's data folder (the default), or in tables of the project's
    /// database (passkeys: database), so every server of the app shares them. The one-use ceremonies wait in the
    /// session store (AuthApp.Challenges), so any server of the app can finish one.
    /// </summary>
    internal sealed class PasskeyStore
    {
        internal sealed record Credential(string User, byte[] Handle, byte[] Key, uint Counter, bool BackupEligible);

        internal sealed record Listed(string Id, string Created, string LastUsed, bool BackupEligible);

        private const string UserPrefix = "ks-passkey:";

        /// <summary>The tables of passkeys: database.</summary>
        public const string AccountsTable = "kscript_passkey_accounts", CredentialsTable = "kscript_passkeys", UsersTable = "kscript_passkey_users";

        internal static bool IsUserId(string id) => id?.StartsWith(UserPrefix, StringComparison.Ordinal) == true;
        internal static string NewUserId() => UserPrefix + Guid.NewGuid().ToString("N");

        private readonly string path;
        private readonly Database database;
        private readonly bool autoCreate;
        private readonly object schemaLock = new();
        private bool initialized;

        // The file keeps the names it always had; the database's are prefixed, and `user` is a reserved word there.
        private readonly string accounts, credentials, users, user;

        /// <summary>Passkeys in a SQLite file.</summary>
        public PasskeyStore(string path)
        {
            this.path = path;
            (accounts, credentials, users, user) = ("accounts", "credentials", "passkey_users", "user");
        }

        /// <summary>Passkeys in the project's database.</summary>
        public PasskeyStore(Database database, bool autoCreate)
        {
            this.database = database;
            this.autoCreate = autoCreate;
            (accounts, credentials, users, user) = (Q(AccountsTable), Q(CredentialsTable), Q(UsersTable), Q("user_id"));
        }

        private string Q(string name) => database.Dialect.Quote(name);

        /// <summary>The database's columns hold bytes as base64 text, which every database keeps the same way.</summary>
        private object Bytes(byte[] value) => database == null ? value : Convert.ToBase64String(value);

        private static byte[] ReadBytes(object value) => value is byte[] bytes ? bytes : Convert.FromBase64String(Values.ToStr(value));

        private bool Missing => database == null && !File.Exists(path);

        #region Connections

        private T With<T>(Func<DbConnection, DbTransaction, T> work, bool transaction = false)
        {
            if (database != null)
            {
                Ensure();
                return database.With(null, CredentialsTable, (connection, open) =>
                {
                    if (!transaction || open != null) return work(connection, open);
                    using DbTransaction tx = connection.BeginTransaction();
                    return work(connection, tx);
                });
            }
            using var db = OpenFile();
            if (!transaction) return work(db, null);
            using var t = db.BeginTransaction();
            return work(db, t);
        }

        private SqliteConnection OpenFile()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var db = new SqliteConnection("Data Source=\"" + path.Replace("\"", "\"\"") + "\";Foreign Keys=True;Pooling=False");
            try
            {
                db.Open();
                lock (schemaLock)
                {
                    if (!initialized)
                    {
                        using var schema = Command(db, null, """
                            CREATE TABLE IF NOT EXISTS accounts (
                                rp TEXT NOT NULL, user TEXT NOT NULL, handle BLOB NOT NULL UNIQUE,
                                PRIMARY KEY (rp, user)
                            );
                            CREATE TABLE IF NOT EXISTS passkey_users (
                                id TEXT PRIMARY KEY, rp TEXT NOT NULL, profile TEXT NOT NULL,
                                FOREIGN KEY (rp, id) REFERENCES accounts(rp, user) ON DELETE CASCADE
                            );
                            CREATE TABLE IF NOT EXISTS credentials (
                                rp TEXT NOT NULL, id TEXT NOT NULL, user TEXT NOT NULL, public_key BLOB NOT NULL,
                                counter INTEGER NOT NULL, backup_eligible INTEGER NOT NULL, created_at TEXT NOT NULL,
                                PRIMARY KEY (rp, id), FOREIGN KEY (rp, user) REFERENCES accounts ON DELETE CASCADE
                            );
                            CREATE INDEX IF NOT EXISTS credentials_owner ON credentials(rp, user);
                            """);
                        schema.ExecuteNonQuery();
                        // Files made before passkeys kept when they were last used gain the column.
                        using var columns = Command(db, null, "SELECT 1 FROM pragma_table_info('credentials') WHERE name = 'last_used_at'");
                        if (columns.ExecuteScalar() == null)
                        {
                            using var add = Command(db, null, "ALTER TABLE credentials ADD COLUMN last_used_at TEXT");
                            add.ExecuteNonQuery();
                        }
                        initialized = true;
                    }
                }
                return db;
            }
            catch
            {
                db.Dispose();
                throw;
            }
        }

        private void Ensure()
        {
            lock (schemaLock)
            {
                if (initialized) return;
                if (!autoCreate)
                {
                    var tables = database.Tables(null);
                    foreach (string table in new[] { AccountsTable, CredentialsTable, UsersTable })
                        if (!tables.Contains(table))
                            throw new KScriptException($"The table {table} isn't in the database yet. Run kscript db migrate.", ErrorTypes.Config);
                    initialized = true;
                    return;
                }
                Dialect d = database.Dialect;
                string key = d.KeyText, text = d.LongText;
                var statements = d.CreateTable(AccountsTable,
                        new[] { $"{Q("rp")} {key} NOT NULL", $"{Q("user_id")} {key} NOT NULL", $"{Q("handle")} {key} NOT NULL UNIQUE", $"PRIMARY KEY ({Q("rp")}, {Q("user_id")})" },
                        Array.Empty<TableIndex>(), ifMissing: true)
                    .Concat(d.CreateTable(UsersTable,
                        new[] { $"{Q("id")} {key} PRIMARY KEY", $"{Q("rp")} {key} NOT NULL", $"{Q("profile")} {text} NOT NULL",
                            $"FOREIGN KEY ({Q("rp")}, {Q("id")}) REFERENCES {Q(AccountsTable)} ({Q("rp")}, {Q("user_id")}) ON DELETE CASCADE" },
                        Array.Empty<TableIndex>(), ifMissing: true))
                    .Concat(d.CreateTable(CredentialsTable,
                        new[]
                        {
                            $"{Q("rp")} {key} NOT NULL", $"{Q("id")} {key} NOT NULL", $"{Q("user_id")} {key} NOT NULL", $"{Q("public_key")} {text} NOT NULL",
                            $"{Q("counter")} {d.BigInteger} NOT NULL", $"{Q("backup_eligible")} {d.BigInteger} NOT NULL",
                            $"{Q("created_at")} {key} NOT NULL", $"{Q("last_used_at")} {key}",
                            $"PRIMARY KEY ({Q("rp")}, {Q("id")})",
                            $"FOREIGN KEY ({Q("rp")}, {Q("user_id")}) REFERENCES {Q(AccountsTable)} ({Q("rp")}, {Q("user_id")}) ON DELETE CASCADE",
                        },
                        new[] { new TableIndex("ix_" + CredentialsTable + "_owner", new[] { "rp", "user_id" }, false) }, ifMissing: true));
                foreach (string sql in statements) database.Execute(null, new SqlStatement(sql, Array.Empty<object>()));
                initialized = true;
            }
        }

        private static DbCommand Command(DbConnection db, DbTransaction transaction, string sql, params object[] parameters)
        {
            var cmd = db.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = sql;
            for (int i = 0; i < parameters.Length; i++)
            {
                DbParameter p = cmd.CreateParameter();
                p.ParameterName = "@p" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                p.Value = parameters[i] ?? DBNull.Value;
                cmd.Parameters.Add(p);
            }
            return cmd;
        }

        private static List<object[]> Rows(DbConnection db, DbTransaction tx, string sql, params object[] parameters)
        {
            using var cmd = Command(db, tx, sql, parameters);
            using var reader = cmd.ExecuteReader();
            var rows = new List<object[]>();
            while (reader.Read())
            {
                var row = new object[reader.FieldCount];
                for (int i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                rows.Add(row);
            }
            return rows;
        }

        private static int Execute(DbConnection db, DbTransaction tx, string sql, params object[] parameters)
        {
            using var cmd = Command(db, tx, sql, parameters);
            return cmd.ExecuteNonQuery();
        }

        /// <summary>Runs an insert that a key already taken refuses: false instead of the database's error.</summary>
        private static bool Inserted(DbConnection db, DbTransaction tx, string sql, params object[] parameters)
        {
            try
            {
                return Execute(db, tx, sql, parameters) == 1;
            }
            catch (DbException)
            {
                return false;
            }
        }

        private static bool Truthy(object value) => value is bool b ? b : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture) != 0;

        #endregion

        public byte[] Handle(string rp, string id) => With((db, tx) =>
        {
            string select = $"SELECT handle FROM {accounts} WHERE rp = @p1 AND {user} = @p2";
            if (Rows(db, tx, select, rp, id).FirstOrDefault() is { } found) return ReadBytes(found[0]);
            // Two requests at once may both get here: the second insert fails, and both read the first's handle.
            Inserted(db, tx, $"INSERT INTO {accounts}(rp, {user}, handle) VALUES (@p1, @p2, @p3)", rp, id, Bytes(RandomNumberGenerator.GetBytes(32)));
            return ReadBytes(Rows(db, tx, select, rp, id)[0][0]);
        });

        public List<Listed> ForUser(string rp, string id) => With((db, tx) =>
            Rows(db, tx, $"SELECT id, created_at, last_used_at, backup_eligible FROM {credentials} WHERE rp = @p1 AND {user} = @p2 ORDER BY created_at, id", rp, id)
                .Select(r => new Listed(Values.ToStr(r[0]), Values.ToStr(r[1]), r[2] == null ? null : Values.ToStr(r[2]), Truthy(r[3]))).ToList());

        public Credential Find(string rp, string id) => With((db, tx) =>
        {
            var row = Rows(db, tx, $"""
                SELECT c.{user}, a.handle, c.public_key, c.counter, c.backup_eligible FROM {credentials} c
                JOIN {accounts} a ON a.rp = c.rp AND a.{user} = c.{user} WHERE c.rp = @p1 AND c.id = @p2
                """, rp, id).FirstOrDefault();
            return row == null ? null : new Credential(Values.ToStr(row[0]), ReadBytes(row[1]), ReadBytes(row[2]),
                checked((uint)Convert.ToInt64(row[3], System.Globalization.CultureInfo.InvariantCulture)), Truthy(row[4]));
        });

        public bool Add(string rp, string id, string owner, byte[] handle, byte[] key, uint counter, bool eligible) =>
            With((db, tx) => AddTo(db, tx, rp, id, owner, handle, key, counter, eligible));

        private bool AddTo(DbConnection db, DbTransaction tx, string rp, string id, string owner, byte[] handle, byte[] key, uint counter, bool eligible) =>
            Inserted(db, tx, $"""
                INSERT INTO {credentials}(rp, id, {user}, public_key, counter, backup_eligible, created_at)
                SELECT rp, @p2, {user}, @p5, @p6, @p7, @p8 FROM {accounts} WHERE rp = @p1 AND {user} = @p3 AND handle = @p4
                """, rp, id, owner, Bytes(handle), Bytes(key), (long)counter, eligible ? 1L : 0L, AuthApp.Stamp());

        // Store the new identity, its WebAuthn user handle and its first credential together. If the
        // credential was concurrently registered or any write fails, the transaction rolls back all three.
        public bool CreateUser(string rp, Dictionary<string, object> profile, string id, byte[] handle, byte[] key, uint counter, bool eligible)
        {
            string owner = (string)profile["id"];
            return With((db, tx) =>
            {
                if (!Inserted(db, tx, $"INSERT INTO {accounts}(rp, {user}, handle) VALUES (@p1, @p2, @p3)", rp, owner, Bytes(handle)) ||
                    !Inserted(db, tx, $"INSERT INTO {users}(id, rp, profile) VALUES (@p1, @p2, @p3)", owner, rp, Values.ToJson(profile)) ||
                    !AddTo(db, tx, rp, id, owner, handle, key, counter, eligible))
                    return false;
                tx?.Commit();
                return true;
            }, transaction: true);
        }

        // A passkey account whose user is a record of the app's User model: the handle and the first credential go
        // in together, and the user record is the model's.
        public bool CreateAccount(string rp, string owner, byte[] handle, string id, byte[] key, uint counter, bool eligible) => With((db, tx) =>
        {
            if (!Inserted(db, tx, $"INSERT INTO {accounts}(rp, {user}, handle) VALUES (@p1, @p2, @p3)", rp, owner, Bytes(handle)) ||
                !AddTo(db, tx, rp, id, owner, handle, key, counter, eligible))
                return false;
            tx?.Commit();
            return true;
        }, transaction: true);

        /// <summary>True when the user has a passkey.</summary>
        public bool HasCredentials(string owner) =>
            !Missing && With((db, tx) => Rows(db, tx, $"SELECT 1 FROM {credentials} WHERE {user} = @p1", owner).Count > 0);

        // Other stores may use UUIDs, integers or app-defined keys. Only the identifier pattern generated
        // by signup warrants a lookup here, and existing sites need no passkey database to read their users.
        public Dictionary<string, object> User(string id)
        {
            if (!IsUserId(id) || Missing) return null;
            return With((db, tx) => Rows(db, tx, $"SELECT profile FROM {users} WHERE id = @p1", id).FirstOrDefault() is { } row
                ? (Dictionary<string, object>)Values.ParseJson(Values.ToStr(row[0])) : null);
        }

        public bool UpdateUser(string id, Dictionary<string, object> profile) =>
            With((db, tx) => Execute(db, tx, $"UPDATE {users} SET profile = @p1 WHERE id = @p2", Values.ToJson(profile), id) == 1);

        public IEnumerable<Dictionary<string, object>> Users() =>
            Missing ? Enumerable.Empty<Dictionary<string, object>>()
                : With((db, tx) => Rows(db, tx, $"SELECT profile FROM {users}").Select(r => (Dictionary<string, object>)Values.ParseJson(Values.ToStr(r[0]))).ToList());

        public int UserCount() =>
            Missing ? 0 : With((db, tx) => Convert.ToInt32(Rows(db, tx, $"SELECT count(*) FROM {users}")[0][0], System.Globalization.CultureInfo.InvariantCulture));

        public bool Advance(string rp, string id, Credential credential, uint counter) => With((db, tx) =>
            Execute(db, tx, $"""
                UPDATE {credentials} SET counter = @p1, last_used_at = @p2
                WHERE rp = @p3 AND id = @p4 AND counter = @p5 AND public_key = @p6 AND {user} = @p7
                """, (long)counter, AuthApp.Stamp(), rp, id, (long)credential.Counter, Bytes(credential.Key), credential.User) == 1);

        public bool Revoke(string rp, string owner, string id, bool keepLast) => With((db, tx) =>
            // An account created without a password must retain a usable credential. Check and delete
            // in the same statement so concurrent revocations cannot remove its final two keys.
            Execute(db, tx, $"""
                DELETE FROM {credentials} WHERE rp = @p1 AND {user} = @p2 AND id = @p3
                AND ((@p4 = 0 AND NOT EXISTS (SELECT 1 FROM {users} WHERE id = @p2))
                  OR EXISTS (SELECT 1 FROM (SELECT id FROM {credentials} WHERE rp = @p1 AND {user} = @p2 AND id <> @p3) others))
                """, rp, owner, id, keepLast ? 1L : 0L) == 1);

        public void ForgetUser(string owner)
        {
            if (Missing) return;
            With((db, tx) =>
            {
                // Not every database cascades, so the credentials and profile go first.
                Execute(db, tx, $"DELETE FROM {credentials} WHERE {user} = @p1", owner);
                Execute(db, tx, $"DELETE FROM {users} WHERE id = @p1", owner);
                Execute(db, tx, $"DELETE FROM {accounts} WHERE {user} = @p1", owner);
                tx?.Commit();
                return true;
            }, transaction: true);
        }
    }
}

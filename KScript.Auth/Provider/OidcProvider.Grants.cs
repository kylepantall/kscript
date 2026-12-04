using KScript.Runtime;
namespace KScript.Auth.Provider
{
    // What a person has let each app see. Grants belong to the person, not to one browser session: agreeing once is
    // enough on every device, and taking an app away (Connected apps) takes it away everywhere at once, along with
    // every access token it holds, because a token is good only while the grant it came from stands.
    public sealed partial class OidcProvider
    {
        private static string GrantKey(string subject) => AuthApp.KeyOf("grants\n" + subject);

        private Dictionary<string, object> GrantsOf(string subject) =>
            Grants.Get(GrantKey(subject))?.GetValueOrDefault("clients") as Dictionary<string, object> ?? new Dictionary<string, object>();

        private void SaveGrants(string subject, Dictionary<string, object> apps)
        {
            if (apps.Count == 0) Grants.Delete(GrantKey(subject));
            else Grants.Put(GrantKey(subject), new Dictionary<string, object> { ["subject"] = subject, ["clients"] = apps });
        }

        /// <summary>The app's grant, unless it has run out.</summary>
        private Dictionary<string, object> GrantFor(string subject, string clientId)
        {
            if (GrantsOf(subject).GetValueOrDefault(clientId) is not Dictionary<string, object> grant) return null;
            return grant.GetValueOrDefault("granted_at") is double at && at + settings.GrantLifetime > Now() ? grant : null;
        }

        private bool Granted(string subject, string clientId, IEnumerable<string> scopes) =>
            GrantFor(subject, clientId) is { } grant && scopes.All(StringList(grant.GetValueOrDefault("scopes")).Contains);

        /// <summary>Adds scopes to the app's grant (a new grant when it had none, or it ran out).</summary>
        private void Grant(string subject, string clientId, IEnumerable<string> scopes)
        {
            lock (Grants)
            {
                var apps = GrantsOf(subject);
                var existing = GrantFor(subject, clientId);
                var all = existing == null ? new List<string>() : StringList(existing.GetValueOrDefault("scopes"));
                all.AddRange(scopes.Where(s => !all.Contains(s)));
                apps[clientId] = new Dictionary<string, object>
                {
                    ["scopes"] = all.Cast<object>().ToList(),
                    ["granted_at"] = existing?.GetValueOrDefault("granted_at") ?? Now(),
                    ["last_used_at"] = Now(),
                };
                SaveGrants(subject, apps);
            }
        }

        /// <summary>Notes that the app signed the person in just now.</summary>
        private void Touch(string subject, string clientId)
        {
            lock (Grants)
            {
                var apps = GrantsOf(subject);
                if (apps.GetValueOrDefault(clientId) is not Dictionary<string, object> grant) return;
                grant["last_used_at"] = Now();
                SaveGrants(subject, apps);
            }
        }

        /// <summary>The apps a person has let in, newest first: client_id, client_name, scopes, granted_at and last_used_at (seconds).</summary>
        public List<object> Connections(string subject)
        {
            if (subject == null) return new List<object>();
            return GrantsOf(subject)
                .Where(kv => GrantFor(subject, kv.Key) != null)
                .Select(kv =>
                {
                    var grant = (Dictionary<string, object>)kv.Value;
                    return (object)new Dictionary<string, object>
                    {
                        ["client_id"] = kv.Key,
                        ["client_name"] = clients.TryGetValue(kv.Key, out var client) ? client.Name : kv.Key,
                        ["scopes"] = grant.GetValueOrDefault("scopes"),
                        ["granted_at"] = grant.GetValueOrDefault("granted_at"),
                        ["last_used_at"] = grant.GetValueOrDefault("last_used_at"),
                    };
                })
                .OrderByDescending(c => ((Dictionary<string, object>)c)["granted_at"] as double? ?? 0)
                .ToList();
        }

        /// <summary>Takes an app's access away: its grant and, with it, every token it holds. False when it had none.</summary>
        public bool Disconnect(string subject, string clientId)
        {
            if (subject == null || clientId == null) return false;
            lock (Grants)
            {
                var apps = GrantsOf(subject);
                if (!apps.Remove(clientId)) return false;
                SaveGrants(subject, apps);
                return true;
            }
        }

        /// <summary>
        /// Everything for a deleted account: its grants go, and each app that takes deletion notices is sent one
        /// (account-purged), retried until it answers. Call it as the account is deleted.
        /// </summary>
        public int AccountDeleted(string subject)
        {
            if (subject == null) return 0;
            lock (Grants) Grants.Delete(GrantKey(subject));
            int queued = 0;
            foreach (ProviderClient client in clients.Values.Where(c => c.AccountDeletionUri != null))
            {
                Notices.Put(AuthApp.KeyOf("notice\n" + subject + "\n" + client.Id), new Dictionary<string, object>
                {
                    ["subject"] = subject, ["client_id"] = client.Id, ["attempts"] = 0.0, ["due"] = Now(), ["queued_at"] = Now(),
                });
                queued++;
            }
            return queued;
        }
    }
}

using KScript.Metadata;
using KScript.Runtime;

namespace KScript.Caching
{
    /// <summary>
    /// A rate limit: at most <see cref="Limit"/> attempts per <see cref="Per"/> seconds under one key, counted in a
    /// cache store so every request (and, with a shared store, every server) counts together. Made by
    /// <c>@rate_limit('reset:' + $email, limit: 5, per: 1h)</c>.
    /// </summary>
    public sealed class RateLimitValue : IKObject
    {
        public RateLimitValue(CacheStore store, string key, double limit, double per)
        {
            Store = store;
            Key = "rate_limit:" + key;
            Limit = limit;
            Per = per;
        }

        public CacheStore Store { get; }
        public string Key { get; }
        public double Limit { get; }
        public double Per { get; }

        public string TypeName => KType.RateLimit;

        public string ToText() => $"rate limit {Key.Substring(11)} ({Limit} per {Duration.Of(Per)})";

        public override string ToString() => ToText();

        public bool TryGetMember(string name, out object value)
        {
            value = null;
            return false;
        }

        public bool TryCallMethod(CallContext call, string name, out object result)
        {
            result = null;
            return false;
        }

        private double Used => Store.TryGet(Key, out object count, out _) && count != null ? Values.ToNumber(count, "The attempts") : 0;

        /// <summary>Seconds until the attempts are counted from 0 again: 0 when there are none.</summary>
        private double Wait() => Store.TryGet(Key, out _, out DateTime? ends) && ends != null ? Math.Max(0, Math.Ceiling((ends.Value - CacheStore.Clock()).TotalSeconds)) : 0;

        private KScriptException TooMany()
        {
            double wait = Wait();
            var error = new KScriptException($"Too many attempts. Try again in {Duration.Of(wait)}.", ErrorTypes.TooManyRequests);
            error.Fields["retry_after"] = wait;
            return error;
        }

        internal object Invoke(CallContext call, string name)
        {
            switch (name)
            {
                case "attempt":
                {
                    ICallable work = call.Fn(0);
                    if (Used >= Limit) throw TooMany();
                    if (Store.Hit(Key, CacheStore.Clock().AddSeconds(Per)).Count > Limit) throw TooMany();
                    return call.Call(work);
                }
                case "hit":
                    return Math.Max(0, Limit - Store.Hit(Key, CacheStore.Clock().AddSeconds(Per)).Count);
                case "is_limited":
                    return Used >= Limit;
                case "remaining":
                    return Math.Max(0, Limit - Used);
                case "available_in":
                    return Duration.Of(Used >= Limit ? Wait() : 0);
                case "clear":
                    Store.Forget(Key);
                    return null;
                default:
                    return null;
            }
        }

        internal static readonly (string Name, string Params, string Description, string Returns)[] Methods =
        {
            ("attempt", "work: fn", "Counts an attempt and runs work, returning what it returns. When the limit is used up, work doesn't run: it is a TooManyRequests error with retry_after, which kscript serve answers with 429.", KType.Any),
            ("hit", "", "Counts an attempt without running anything, such as a failed sign-in, and returns how many are left.", KType.Number),
            ("is_limited", "", "True when the attempts are used up for now.", KType.Bool),
            ("remaining", "", "How many attempts are left in this window.", KType.Number),
            ("available_in", "", "How long until attempts are allowed again, as a duration: 0s when some are left.", "duration"),
            ("clear", "", "Forgets the attempts, such as after a successful sign-in.", KType.Null),
        };
    }
}

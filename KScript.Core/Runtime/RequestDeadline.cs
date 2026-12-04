namespace KScript.Runtime
{
    /// <summary>
    /// How long the request being answered may run (http.timeout): kscript serve starts one per request, and the
    /// interpreters that answer it (routes, controllers, pages, live blocks) stop when it runs out, whatever they are
    /// waiting on, so slow requests can't pile up and hold the server's threads. It flows to the threads scripts run
    /// on, as the request does.
    /// </summary>
    public sealed class RequestDeadline : IDisposable
    {
        private static readonly AsyncLocal<RequestDeadline> current = new AsyncLocal<RequestDeadline>();

        private readonly CancellationTokenSource source;

        private RequestDeadline(TimeSpan limit, CancellationToken aborted)
        {
            Limit = limit;
            source = CancellationTokenSource.CreateLinkedTokenSource(aborted);
            source.CancelAfter(limit);
        }

        /// <summary>How long the request may run.</summary>
        public TimeSpan Limit { get; }

        /// <summary>Cancelled when the time runs out or the visitor goes away.</summary>
        public CancellationToken Token => source.Token;

        /// <summary>True once the time has run out (not when the visitor went away first).</summary>
        public bool Expired { get; private set; }

        /// <summary>The deadline of the request this code is answering, or null outside one (or with no limit).</summary>
        public static RequestDeadline Current => current.Value;

        /// <summary>Starts the deadline for a request; null <paramref name="limit"/> means none. Dispose it when the request ends.</summary>
        public static RequestDeadline Start(TimeSpan? limit, CancellationToken aborted)
        {
            if (limit is not TimeSpan time || time <= TimeSpan.Zero) return null;
            var deadline = new RequestDeadline(time, aborted);
            deadline.source.Token.Register(() => deadline.Expired = !aborted.IsCancellationRequested);
            current.Value = deadline;
            return deadline;
        }

        /// <summary>
        /// The token an interpreter answering this request stops on: the deadline's (which includes the visitor going
        /// away), else <paramref name="fallback"/>.
        /// </summary>
        public static CancellationToken TokenOr(CancellationToken fallback) => current.Value?.Token ?? fallback;

        /// <summary>The message for a request that ran out of time.</summary>
        public string Message => $"The request took longer than {Limit.TotalSeconds:0.#} seconds (http.timeout), so it was stopped.";

        public void Dispose()
        {
            if (current.Value == this) current.Value = null;
            source.Dispose();
        }
    }
}

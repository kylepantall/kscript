using KScript.Metadata;
using KScript.Runtime;
using KScript.Syntax.Markup;

using A = KScript.Metadata.AttributeInfo;
using K = KScript.Metadata.AttributeKind;

namespace KScript.Queueing
{
    /// <summary>
    /// KScript.Queue: <c>job</c> declarations, <c>dispatch</c>, <c>@chain</c>, <c>@queue</c>, <c>@release_job</c>,
    /// <c>@fail_job</c> and <c>@fake_queue</c>. <c>kscript worker</c> runs the queued jobs (see <see cref="Worker"/>).
    /// </summary>
    public sealed class QueuePackage : KScriptPackage
    {
        public override string Name => "KScript.Queue";

        public override string Description => "Queued jobs: job declarations, dispatch, retries with backoff, failed jobs, the worker that runs them, and the schedule of tasks that run at set times.";

        protected override void Register(PackageBuilder p)
        {
            p.Element(new ElementInfo("job", "Declares a job: work to do later, on a queue, by `kscript worker`. Its fields are the data it needs, typed like a <type>'s; `fn handle()` does the work and sees the fields as variables. `SendWelcome(user_id: 7)->dispatch()` queues one. An error in handle is retried after its backoff until its tries run out; then `fn failed(err)` runs and the job is kept with the failed jobs (`kscript queue failed`). `fn middleware()` gives what runs around each attempt, such as `[@without_overlapping()]`.",
                ContentKind.Statements,
                new A("name", K.DeclareVariable, "The job's name, starting with a capital letter: SendWelcome, BuildReport.", true),
                new A("queue", K.Text, "The queue it goes on, unless the dispatch names one. Defaults to default."),
                new A("connection", K.Text, "The connection in kscript.json's queue.connections it goes to, unless the dispatch names one. Defaults to queue.default."),
                new A("tries", K.Text, "Attempts before it counts as failed. Defaults to 3."),
                new A("backoff", K.Expression, "How long to wait before each retry: one time (30s), a list ([10s, 1m, 5m], the last one repeats), or 'exponential' (2s, 4s, 8s, up to 10m; the default).") { Type = Duration.TypeName },
                new A("timeout", K.Expression, "The longest one attempt may run, such as 30s or 5m. Past it the attempt stops with a JobTimeout error. Defaults to 60s.") { Type = Duration.TypeName },
                new A("retry_until", K.Expression, "How long after it was dispatched it may still be retried, such as 1h.") { Type = Duration.TypeName },
                new A("unique_for", K.Expression, "While a job with the same fields is waiting or running, another dispatch of it is dropped, for this long at most, such as 10m.") { Type = Duration.TypeName },
                new A("unique_by", K.Text, "The fields that make two dispatches the same for unique_for: [user_id]. Defaults to all of them.") { NameList = true, Type = "Self.fields[]" },
                new A("retry_on", K.ErrorType, "Only errors of these types are retried: [Timeout, Network]. Others fail the job at once."),
                new A("fail_on", K.ErrorType, "Errors of these types fail the job at once, without more tries: [Validation, NotFound]."),
                new A("listens_to", K.Text, "An event the job listens to: each @dispatch_event() of it queues the job, with its fields filled from the event's.") { IsName = true },
                new A("fields", K.Fields, "The fields on one line, like fn params: `user_id: int, email: email`. Bigger jobs list them one per line."),
                new A("description", K.Text, "What the job does, shown on hover."))
            {
                Role = ElementRole.Job,
                Example = "<job name=\"SendWelcome\" queue=\"mail\" tries=\"5\" backoff=\"[10s, 1m]\">\n  <field name=\"email\" type=\"email\" />\n  <fn name=\"handle\">\n    <echo>Welcome, { $email }</echo>\n  </fn>\n</job>\n<do>SendWelcome(email: 'joan@example.com')->run()</do>",
                Agent = new AgentNotes(prefer: "Keep jobs small and idempotent: a retry runs handle again from the start."),
            }, run =>
            {
                JobType type = DeclareJob(run);
                run.Scope.Declare(type.Name, type, isConst: true);
                if (run.Raw("listens_to") is string listensTo) Events.AddJob(run, type, listensTo.Trim());
                return null;
            });

            ScheduleElements.Register(p);
            p.Element(new ElementInfo("event", "Declares an event: something that happened in the app, with the fields its listeners need, typed like a <type>'s. Keep events in the project's events folder. `@dispatch_event(OrderPlaced(order_id: $order.id))` tells every listener: each `listener for OrderPlaced { }` function, and each job declared with `listens_to: OrderPlaced`, which is queued.",
                ContentKind.Statements,
                new A("name", K.DeclareVariable, "The event's name, starting with a capital letter and saying what happened: OrderPlaced, UserSignedUp.", true),
                new A("fields", K.Fields, "The fields on one line, like fn params: `order_id: int, total: number`. Bigger events list them one per line."),
                new A("description", K.Text, "What happened, shown on hover."))
            {
                Role = ElementRole.Event,
                Context = ElementContext.Script,
                Example = "<event name=\"OrderPlaced\">\n  <field name=\"order_id\" type=\"int\" />\n</event>\n<echo>{ OrderPlaced(order_id: 7).order_id }</echo>",
            }, run =>
            {
                RecordType type = Events.Declare(run);
                run.Scope.Declare(type.Name, type, isConst: true);
                return null;
            });

            p.Element(new ElementInfo("listener", "Listens for an event. Each <fn> inside takes the event and runs, in order, when @dispatch_event() dispatches it: `listener for OrderPlaced { fn send_receipt(event: OrderPlaced) { } }`. An error in one stops the rest and reaches the dispatch. Keep listeners in the project's listeners folder, whose scripts run the first time an event is dispatched. Work that should happen later goes in a job with `listens_to: OrderPlaced` instead.",
                ContentKind.Statements,
                new A("for", K.Text, "The event it listens for.", true) { IsName = true },
                new A("description", K.Text, "What the listener does, shown on hover."))
            {
                Role = ElementRole.Listener,
                Context = ElementContext.Script,
                Example = "<event name=\"OrderPlaced\">\n  <field name=\"order_id\" type=\"int\" />\n</event>\n<listener for=\"OrderPlaced\">\n  <fn name=\"log_order\" params=\"event: OrderPlaced\">\n    <echo>Order { $event.order_id } placed</echo>\n  </fn>\n</listener>\n<do>@dispatch_event(OrderPlaced(order_id: 7))</do>",
            }, run =>
            {
                Events.DeclareListener(run);
                return null;
            });

            p.Command("dispatch_event", "event: record", "Tells every listener of an event: runs each `listener for` function with it, in order, then queues each job that `listens_to` it (after the transaction commits, inside one). Returns how many listeners it reached. Not @emit_event(), which sends an event to the browser.",
                KType.Number, Events.Dispatch,
                "<event name=\"OrderPlaced\">\n  <field name=\"order_id\" type=\"int\" />\n</event>\n<listener for=\"OrderPlaced\">\n  <fn name=\"log_order\" params=\"event: OrderPlaced\">\n    <echo>Order { $event.order_id } placed</echo>\n  </fn>\n</listener>\n<echo>{ @dispatch_event(OrderPlaced(order_id: 7)) } listener</echo>");

            p.Command("chain", "jobs: list", "Jobs that run one after another: each starts when the one before it succeeds, and a failure stops the rest. `@chain([ImportCsv(path: $f), RebuildIndex()])->dispatch()`.",
                KType.Chain, c =>
                {
                    List<JobValue> jobs = c.List(0).Select((j, i) => j as JobValue ?? throw c.Error($"Item {i + 1} of @chain() isn't a job, but {Values.Describe(j)}.", ErrorTypes.Type)).ToList();
                    if (jobs.Count == 0) throw c.Error("@chain() needs at least one job.", ErrorTypes.Argument);
                    return new ChainValue(jobs);
                });

            p.Command("batch", "jobs: list", "Jobs dispatched together, whose progress the queue keeps: `@batch($rows->map(fn(r) => ImportRow(id: $r.id)))->then(ImportDone())->catch(ImportFailed())->dispatch()`. then runs when every job succeeded, catch at the first failure, and finally when all have run. `->dispatch()` returns the batch; `@queue()->batch($batch.id).progress` reads how far it has got.",
                KType.Batch, c =>
                {
                    List<JobValue> jobs = c.List(0).Select((j, i) => j as JobValue ?? throw c.Error($"Item {i + 1} of @batch() isn't a job, but {Values.Describe(j)}.", ErrorTypes.Type)).ToList();
                    return new BatchValue(jobs);
                });

            p.Command("without_overlapping", "key?: string, release_after?: duration, expires?: duration", "Job middleware, for fn middleware(): only one job of this type with the same key runs at a time; another goes back on its queue for release_after (10s by default) without using up a try. expires frees the key if a worker stops while holding it (the job's timeout by default).",
                KType.JobMiddleware, c => new JobMiddleware("without_overlapping", c.Arg(0, "key") is object key ? Values.ToStr(key) : null)
                {
                    ReleaseAfter = c.Arg(1, "release_after") is object after ? Durations.Seconds(after, "release_after") : 10,
                    Expires = c.Arg(2, "expires") is object expires ? Durations.Seconds(expires, "expires") : null,
                });

            p.Command("rate_limited", "key: string, limit: number, per: duration", "Job middleware, for fn middleware(): at most limit jobs with this key start in each period, across every worker: `@rate_limited('mail', limit: 10, per: 1m)`. A job over the limit goes back on its queue until the next period, without using up a try.",
                KType.JobMiddleware, c =>
                {
                    double limit = c.Num(1, 0);
                    if (limit < 1 || limit != Math.Floor(limit) || limit > 10_000) throw c.Error("limit should be a whole number from 1 to 10000.", ErrorTypes.Argument);
                    double per = Durations.Seconds(c.Arg(2, "per") ?? throw c.Error("@rate_limited() needs per:, such as per: 1m.", ErrorTypes.Argument), "per");
                    if (per <= 0) throw c.Error("per should be more than 0 seconds.", ErrorTypes.Argument);
                    return new JobMiddleware("rate_limited", c.Str(0)) { Limit = (int)limit, Per = per };
                });

            p.Command("queue", "name?: string, connection?: string", "A queue, to look at or empty: `@queue('mail')->size()`. Defaults to the default queue of the default connection.",
                KType.Queue, c => new QueueHandle(QueueContext.For(c.Interpreter, c.Module), c.Has(0) && c.Arg(0) != null ? c.Str(0) : "default", c.Has(1) && c.Arg(1) != null ? c.Str(1) : null));

            p.Command("release_job", "after?: duration", "In a job's handle: puts the job back on its queue without using up a try, to run again after a while: `@release_job(after: 30s)`.",
                KType.Null, c => throw (JobType.InHandle
                    ? new JobReleaseSignal(c.Has(0) && c.Arg(0) != null ? Durations.Seconds(c.Arg(0), "after") : 0)
                    : OutsideAJob(c)));

            p.Command("fail_job", "error?", "In a job's handle: fails the job now, without more tries. Give an error (`@fail_job(Validation('Bad data'))`) or a message.",
                KType.Null, c => throw (JobType.InHandle
                    ? new JobFailSignal(c.Arg(0) switch
                    {
                        ErrorValue e => e.Exception,
                        null => new KScriptException("The job failed.", ErrorTypes.JobFailed),
                        object other => new KScriptException(Values.ToStr(other), ErrorTypes.JobFailed),
                    })
                    : OutsideAJob(c)));

            p.Command("fake_queue", "", "For tests: from now on in this run, dispatched jobs are kept instead of queued or run. `$q->pushed(SendWelcome)` lists them and `$q->run_all()` runs them.",
                KType.FakeQueue, c =>
                {
                    var fake = new FakeQueue();
                    c.Host.Items[QueueRuntime.FakeKey] = fake;
                    return fake;
                });

            Method(p, KType.Job, "dispatch", "(delay: duration | at: date)?, queue?: string(min: 1), connection?: string(min: 1), after_commit?: bool", "Queues the job and returns what was queued: { id, job, queue, connection, available_at }. delay (10m) or at (a date) make it wait; null when a unique job is already queued. Inside a transaction the job is queued when it commits, and dropped if it rolls back; not after_commit queues it at once.", KType.Map);
            Method(p, KType.Job, "run", "", "Runs the job's handle now, here, without a queue. Errors reach the caller.", KType.Any);
            Method(p, KType.Chain, "dispatch", "(delay: duration | at: date)?, queue?: string(min: 1), connection?: string(min: 1), after_commit?: bool", "Queues the first job of the chain; each of the others is queued when the one before it succeeds. Inside a transaction it waits for the commit, as a job does.", KType.Map);
            Method(p, KType.Chain, "run", "", "Runs the jobs now, here, one after another.", KType.Null);
            Method(p, KType.Chain, "count", "", "How many jobs are in the chain.", KType.Number);
            Method(p, KType.Batch, "then", "job: job", "The job to dispatch once every job of the batch has succeeded. Returns the batch, to chain.", KType.Batch);
            Method(p, KType.Batch, "catch", "job: job", "The job to dispatch when the first job of the batch fails. Returns the batch, to chain.", KType.Batch);
            Method(p, KType.Batch, "finally", "job: job", "The job to dispatch once every job of the batch has run, whether or not they succeeded. Returns the batch, to chain.", KType.Batch);
            Method(p, KType.Batch, "dispatch", "queue?: string(min: 1), connection?: string(min: 1), after_commit?: bool", "Queues the batch's jobs and returns the batch, with its id. Inside a transaction it waits for the commit, as a job does. On the sync connection the jobs run now.", KType.Batch);
            foreach ((string field, string type, string description) in BatchValue.Fields) p.Field(KType.Batch, field, type, description);
            p.Field(KType.JobMiddleware, "kind", KType.String, "without_overlapping or rate_limited.");
            p.Field(KType.JobMiddleware, "key", KType.String, "The key the middleware counts or locks by, or null.");
            p.Field(KType.Queue, "name", KType.String, "The queue's name.");
            p.Field(KType.Queue, "connection", KType.String, "The connection the queue is on.");
            Method(p, KType.Queue, "size", "", "How many jobs are waiting, including delayed ones.", KType.Number);
            Method(p, KType.Queue, "waiting", "", "The waiting jobs: id, job, queue, fields, attempts, available_at.", KType.List);
            Method(p, KType.Queue, "failed", "", "The jobs of this queue that failed: id, job, fields, attempts, failed_at and error.", KType.List);
            Method(p, KType.Queue, "clear", "failed?: bool", "Removes every waiting job and returns how many there were. With failed, deletes every failed job of this queue instead, as kscript queue delete --all does.", KType.Number);
            Method(p, KType.Queue, "retry", "id?: string, all?: bool", "Puts a failed job back on its queue, with its tries reset: true when there was one with that id. With all, puts back every failed job of this queue, as kscript queue retry --all does: true when there was one.", KType.Bool);
            Method(p, KType.Queue, "remove", "id: string", "Deletes a failed job of this queue for good, as kscript queue delete does. True when there was one with that id.", KType.Bool);
            Method(p, KType.Queue, "batch", "id: string", "A batch dispatched on this connection, as the queue has it now, or null: `@queue()->batch($id).progress`.", KType.Batch);
            Method(p, KType.FakeQueue, "pushed", "job?", "The jobs dispatched so far, or only those of one job type: pushed(SendWelcome).", KType.List);
            Method(p, KType.FakeQueue, "dispatches", "job?", "What each dispatch asked for: job, queue, connection, delay, available_at.", KType.List);
            Method(p, KType.FakeQueue, "count", "", "How many jobs were dispatched.", KType.Number);
            Method(p, KType.FakeQueue, "count_of", "match", "How many jobs of one job type were dispatched: count_of(SendWelcome).", KType.Number);
            Method(p, KType.FakeQueue, "run_all", "", "Runs the dispatched jobs in order (and any they dispatch), then forgets them. Returns how many ran.", KType.Number);
            Method(p, KType.FakeQueue, "clear", "", "Forgets the dispatched jobs.", KType.Number);

            p.Examples(
                ("@chain", "<job name=\"Step\" fields=\"n: int\">\n  <fn name=\"handle\"><echo>Step { $n }</echo></fn>\n</job>\n<do>@chain([Step(n: 1), Step(n: 2)])->run()</do>"),
                ("@queue", "<echo>{ @queue('mail', connection: 'memory')->size() } waiting</echo>"),
                ("@batch", "<job name=\"Step\" fields=\"n: int\">\n  <fn name=\"handle\"><echo>Step { $n }</echo></fn>\n</job>\n<job name=\"Done\">\n  <fn name=\"handle\"><echo>All done</echo></fn>\n</job>\n<let name=\"batch\" value=\"@batch([Step(n: 1), Step(n: 2)])->then(Done())->dispatch()\" />\n<echo>{ $batch.progress }%</echo>"),
                ("@without_overlapping", "<job name=\"Import\" fields=\"user_id: int\">\n  <fn name=\"middleware\" value=\"[@without_overlapping(&quot;import-{$user_id}&quot;)]\" />\n  <fn name=\"handle\"><echo>Importing for { $user_id }</echo></fn>\n</job>\n<do>Import(user_id: 7)->run()</do>"),
                ("@rate_limited", "<job name=\"Send\" fields=\"to: string\">\n  <fn name=\"middleware\" value=\"[@rate_limited('mail', limit: 10, per: 1m)]\" />\n  <fn name=\"handle\"><echo>Sending to { $to }</echo></fn>\n</job>\n<do>Send(to: 'joan@example.com')->run()</do>"),
                ("batch->then", "<job name=\"Step\" fields=\"n: int\">\n  <fn name=\"handle\"><echo>Step { $n }</echo></fn>\n</job>\n<job name=\"Done\">\n  <fn name=\"handle\"><echo>All done</echo></fn>\n</job>\n<do>@batch([Step(n: 1)])->then(Done())->dispatch()</do>"),
                ("batch->catch", "<job name=\"Step\" fields=\"n: int\">\n  <fn name=\"handle\"><if test=\"$n == 2\"><do>@fail_job('bad row')</do></if></fn>\n</job>\n<job name=\"Report\">\n  <fn name=\"handle\"><echo>A step failed</echo></fn>\n</job>\n<let name=\"batch\" value=\"@batch([Step(n: 1), Step(n: 2)])->catch(Report())->dispatch()\" />\n<echo>{ $batch.failed_count } failed</echo>"),
                ("batch->finally", "<job name=\"Step\" fields=\"n: int\">\n  <fn name=\"handle\"><echo>Step { $n }</echo></fn>\n</job>\n<job name=\"Tidy\">\n  <fn name=\"handle\"><echo>Tidied up</echo></fn>\n</job>\n<do>@batch([Step(n: 1)])->finally(Tidy())->dispatch()</do>"),
                ("batch->dispatch", "<job name=\"Step\" fields=\"n: int\">\n  <fn name=\"handle\"><echo>Step { $n }</echo></fn>\n</job>\n<let name=\"batch\" value=\"@batch([Step(n: 1), Step(n: 2)])->dispatch()\" />\n<echo>{ $batch.processed } of { $batch.total }</echo>"),
                                ("@release_job", "<job name=\"Poll\">\n  <fn name=\"handle\">\n    <do>@release_job(after: 30s)</do>\n  </fn>\n</job>\n<do>Poll()->run()</do>"),
                ("@fail_job", "<job name=\"Check\" fields=\"n: int\">\n  <fn name=\"handle\">\n    <if test=\"$n lt 0\"><do>@fail_job('n must not be negative')</do></if>\n  </fn>\n</job>\n<try>\n  <do>Check(n: -1)->run()</do>\n  <catch as=\"err\"><echo>{ $err.message }</echo></catch>\n</try>"),
                ("@fake_queue", "<job name=\"Hello\" fields=\"who: string\">\n  <fn name=\"handle\"><echo>Hello { $who }</echo></fn>\n</job>\n<let name=\"q\" value=\"@fake_queue()\" />\n<do>Hello(who: 'Joan')->dispatch()</do>\n<echo>{ $q->count() } queued</echo>\n<do>$q->run_all()</do>"),
                ("job->dispatch", "<job name=\"Hello\" fields=\"who: string\">\n  <fn name=\"handle\"><echo>Hello { $who }</echo></fn>\n</job>\n<do>@fake_queue()</do>\n<let name=\"queued\" value=\"Hello(who: 'Joan')->dispatch(delay: 10m, queue: 'high')\" />\n<echo>{ $queued.queue }</echo>"),
                ("job->run", "<job name=\"Hello\" fields=\"who: string\">\n  <fn name=\"handle\"><echo>Hello { $who }</echo></fn>\n</job>\n<do>Hello(who: 'Joan')->run()</do>"),
                ("chain->dispatch", "<job name=\"Step\" fields=\"n: int\">\n  <fn name=\"handle\"><echo>Step { $n }</echo></fn>\n</job>\n<do>@fake_queue()</do>\n<do>@chain([Step(n: 1), Step(n: 2)])->dispatch()</do>"),
                ("chain->count", "<job name=\"Step\" fields=\"n: int\">\n  <fn name=\"handle\"><echo>Step { $n }</echo></fn>\n</job>\n<echo>{ @chain([Step(n: 1), Step(n: 2)])->count() }</echo>"),
                ("chain->run", "<job name=\"Step\" fields=\"n: int\">\n  <fn name=\"handle\"><echo>Step { $n }</echo></fn>\n</job>\n<do>@chain([Step(n: 1), Step(n: 2)])->run()</do>"),
                ("queue->size", "<echo>{ @queue('default', connection: 'memory')->size() }</echo>"),
                ("queue->waiting", "<echo>{ @queue('default', connection: 'memory')->waiting()->count() }</echo>"),
                ("queue->failed", "<echo>{ @queue('default', connection: 'memory')->failed()->count() }</echo>"),
                ("queue->clear", "<echo>{ @queue('default', connection: 'memory')->clear() } removed, { @queue('default', connection: 'memory')->clear(failed) } failed deleted</echo>"),
                ("queue->retry", "<echo>{ @queue('default', connection: 'memory')->retry('no-such-id') } { @queue('default', connection: 'memory')->retry(all) }</echo>"),
                ("queue->remove", "<echo>{ @queue('default', connection: 'memory')->remove('no-such-id') }</echo>"),
                ("queue->batch", "<echo>{ @queue('default', connection: 'memory')->batch('no-such-id') ?? 'none' }</echo>"),
                ("fake_queue->pushed", "<job name=\"Hello\" fields=\"who: string\">\n  <fn name=\"handle\"><echo>Hello { $who }</echo></fn>\n</job>\n<let name=\"q\" value=\"@fake_queue()\" />\n<do>Hello(who: 'Joan')->dispatch()</do>\n<echo>{ $q->pushed(Hello)[0].who }</echo>"),
                ("fake_queue->dispatches", "<job name=\"Hello\" fields=\"who: string\">\n  <fn name=\"handle\"><echo>Hello { $who }</echo></fn>\n</job>\n<let name=\"q\" value=\"@fake_queue()\" />\n<do>Hello(who: 'Joan')->dispatch(delay: 60s)</do>\n<echo>{ $q->dispatches()[0].delay }</echo>"),
                ("fake_queue->count", "<let name=\"q\" value=\"@fake_queue()\" />\n<echo>{ $q->count() }</echo>"),
                ("fake_queue->count_of", "<job name=\"Hello\" fields=\"who: string\">\n  <fn name=\"handle\"><echo>Hello { $who }</echo></fn>\n</job>\n<let name=\"q\" value=\"@fake_queue()\" />\n<do>Hello(who: 'Joan')->dispatch()</do>\n<echo>{ $q->count_of(Hello) }</echo>"),
                ("fake_queue->run_all", "<job name=\"Hello\" fields=\"who: string\">\n  <fn name=\"handle\"><echo>Hello { $who }</echo></fn>\n</job>\n<let name=\"q\" value=\"@fake_queue()\" />\n<do>Hello(who: 'Joan')->dispatch()</do>\n<echo>{ $q->run_all() } ran</echo>"),
                ("fake_queue->clear", "<let name=\"q\" value=\"@fake_queue()\" />\n<echo>{ $q->clear() }</echo>"));
        }

        /// <summary>@release_job() and @fail_job() anywhere but a job's handle: an ordinary error, which a script can catch.</summary>
        private static Exception OutsideAJob(CallContext c) => c.Error($"{c.Display} only works inside a job's handle.", ErrorTypes.Context);

        /// <summary>A method whose work is done by the value's own TryCallMethod, registered so it is documented and its arguments are bound.</summary>
        private static void Method(PackageBuilder p, string receiver, string name, string parameters, string description, string returns) =>
            p.Method(receiver, name, parameters, description, returns, (target, call) =>
                target is IKObject obj && obj.TryCallMethod(call, name, out object result) ? result : throw call.Error($"->{name}() doesn't work on {Values.Describe(target)}.", ErrorTypes.Type));

        /// <summary>Builds the job type a job element declares.</summary>
        private static JobType DeclareJob(ElementRun run)
        {
            string name = run.VariableName("name");
            if (!char.IsUpper(name[0])) throw run.Error($"Job names start with a capital letter, like types: {char.ToUpperInvariant(name[0]) + name.Substring(1)}.", "name", ErrorTypes.Syntax);

            var options = new JobOptions();
            if (run.Raw("queue") is string queue) options.Queue = NonEmpty(run, "queue", Durations.Unquote(queue));
            if (run.Raw("connection") is string connection) options.Connection = NonEmpty(run, "connection", Durations.Unquote(connection));
            if (run.Raw("tries") is string tries)
            {
                if (!int.TryParse(Durations.Unquote(tries), out int n) || n < 1 || n > 1000) throw run.Error($"tries should be a whole number from 1 to 1000, not {tries.Trim()}.", "tries", ErrorTypes.Syntax);
                options.Tries = n;
            }
            if (run.Raw("backoff") is string backoff)
            {
                List<string> items = Durations.Items(backoff);
                if (items.Count == 1 && items[0] == "exponential") options.Backoff = null;
                else options.Backoff = items.Select(i => Seconds(run, "backoff", i)).ToList();
                if (options.Backoff != null && options.Backoff.Count == 0) throw run.Error("backoff needs a time, a list of times or exponential.", "backoff", ErrorTypes.Syntax);
            }
            if (run.Raw("timeout") is string timeout)
            {
                options.Timeout = Seconds(run, "timeout", Durations.Unquote(timeout));
                if (options.Timeout <= 0) throw run.Error("timeout should be more than 0 seconds.", "timeout", ErrorTypes.Syntax);
            }
            if (run.Raw("retry_until") is string until) options.RetryUntil = Seconds(run, "retry_until", Durations.Unquote(until));
            if (run.Raw("unique_for") is string unique) options.UniqueFor = Seconds(run, "unique_for", Durations.Unquote(unique));
            if (run.Raw("unique_by") is string by) options.UniqueBy = Durations.Items(by);
            if (run.Raw("retry_on") is string retryOn) options.RetryOn = ErrorNames(run, "retry_on", retryOn);
            if (run.Raw("fail_on") is string failOn) options.FailOn = ErrorNames(run, "fail_on", failOn);

            var fields = new RecordType(name, run.Raw("description"), ExtraKeys.Error, run.Scope, run.Module);
            Shapes.AddFields(run, fields, rulesAndMethods: true);
            foreach (FieldDefinition f in fields.Fields)
            {
                if (f.Type.Name == KType.Password)
                    throw run.Error($"The field '{f.Name}' is a password, and queued jobs are saved to disk. Pass something that finds it instead, such as the user's id.", "fields", ErrorTypes.Syntax);
            }
            foreach (string unknown in options.UniqueBy.Where(u => fields.Field(u) == null))
                throw run.Error($"unique_by names '{unknown}', which isn't a field of {name}.", "unique_by", ErrorTypes.Syntax);

            fields.OwnMethods.TryGetValue("handle", out MarkupElement handle);
            if (handle == null) throw run.Error($"<job name=\"{name}\"> needs a handle function that does its work: fn handle() {{ ... }}.", null, ErrorTypes.Syntax);
            fields.OwnMethods.TryGetValue("failed", out MarkupElement failed);
            fields.OwnMethods.TryGetValue("middleware", out MarkupElement middleware);
            string other = fields.OwnMethods.Keys.FirstOrDefault(k => !JobFunctions.Contains(k));
            if (other != null) throw run.Error(NotAJobFunction(other), null, ErrorTypes.Syntax);
            return new JobType(name, run.Raw("description"), fields, options, handle, failed, run.Scope, run.Module, middleware);
        }

        /// <summary>The functions a job may declare: handle does the work, failed runs when it gives up, middleware runs around each attempt.</summary>
        public static readonly IReadOnlyList<(string Name, string Snippet, string Description)> JobFunctionHelp = new[]
        {
            ("handle", "fn handle() {\n\t$0\n}", "Does the job's work, with its fields as variables. An error makes the queue try it again, up to its tries."),
            ("failed", "fn failed(err) {\n\t$0\n}", "Runs once, after the last try has failed, with a JobFailed error whose cause is what the last try threw."),
            ("middleware", "fn middleware() => [$0]", "Lists the middleware that runs around each attempt, such as @rate_limited('crm', limit: 10, per: 1m)."),
        };

        /// <summary>The names of <see cref="JobFunctionHelp"/>.</summary>
        public static readonly IReadOnlyList<string> JobFunctions = JobFunctionHelp.Select(f => f.Name).ToArray();

        /// <summary>The words for any other function inside a job.</summary>
        public static string NotAJobFunction(string name) => $"A job has three functions, handle, failed and middleware, not {name}. Put helpers outside the job.";

        private static string NonEmpty(ElementRun run, string attribute, string value) =>
            string.IsNullOrWhiteSpace(value) ? throw run.Error($"{attribute} can't be empty.", attribute, ErrorTypes.Syntax) : value.Trim();

        private static double Seconds(ElementRun run, string attribute, string text)
        {
            try
            {
                return Durations.Seconds(text, attribute);
            }
            catch (KScriptException ex)
            {
                throw run.Error(ex.Words, attribute, ErrorTypes.Syntax);
            }
        }

        private static List<string> ErrorNames(ElementRun run, string attribute, string text)
        {
            // Error types declared further down (or not at all) are matched by name when a job fails; the editor checks the names.
            List<string> names = Durations.Items(text);
            if (names.Count == 0) throw run.Error($"{attribute} needs error types, such as [Timeout, Network].", attribute, ErrorTypes.Syntax);
            return names;
        }
    }
}

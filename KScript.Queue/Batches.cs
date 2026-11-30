using System.Globalization;

using KScript.Runtime;

namespace KScript.Queueing
{
    /// <summary>
    /// A batch as a queue keeps it: how many jobs it has, how many have finished or failed, and the jobs to dispatch
    /// when it is done (then, when every job succeeded), at its first failure (catch) and when every job has run (finally).
    /// </summary>
    public sealed class BatchRecord
    {
        public string Id { get; set; }

        public string Connection { get; set; }

        public int Total { get; set; }

        /// <summary>Jobs that succeeded.</summary>
        public int Done { get; set; }

        /// <summary>Jobs that failed for good, after their tries.</summary>
        public int Failed { get; set; }

        public List<string> FailedIds { get; set; } = new List<string>();

        /// <summary>The then, catch and finally jobs, as a queue keeps a job; null for none.</summary>
        public Dictionary<string, object> Then { get; set; }
        public Dictionary<string, object> Catch { get; set; }
        public Dictionary<string, object> Finally { get; set; }

        public DateTime CreatedAt { get; set; }

        public DateTime? FinishedAt { get; set; }

        /// <summary>Jobs that have run to the end, one way or the other.</summary>
        public int Processed => Done + Failed;

        public BatchRecord Copy() => FromMap(ToMap());

        public Dictionary<string, object> ToMap() => new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["id"] = Id,
            ["connection"] = Connection,
            ["total"] = (double)Total,
            ["done"] = (double)Done,
            ["failed"] = (double)Failed,
            ["failed_ids"] = FailedIds.Cast<object>().ToList(),
            ["then"] = Then,
            ["catch"] = Catch,
            ["finally"] = Finally,
            ["created_at"] = Time(CreatedAt),
            ["finished_at"] = Time(FinishedAt),
        };

        public string ToJson() => Values.ToJson(ToMap());

        public static BatchRecord FromJson(string json) =>
            Values.ParseJson(json) is Dictionary<string, object> map ? FromMap(map) : throw new KScriptException("A batch file isn't a JSON object.", ErrorTypes.Json);

        public static BatchRecord FromMap(Dictionary<string, object> map)
        {
            object Get(string key) => map.TryGetValue(key, out object v) ? v : null;
            int Int(string key) => Get(key) is double d ? (int)d : 0;
            return new BatchRecord
            {
                Id = Get("id") is object id ? Values.ToStr(id) : null,
                Connection = Get("connection") is object c ? Values.ToStr(c) : null,
                Total = Int("total"),
                Done = Int("done"),
                Failed = Int("failed"),
                FailedIds = Get("failed_ids") is List<object> ids ? ids.Select(Values.ToStr).ToList() : new List<string>(),
                Then = Get("then") as Dictionary<string, object>,
                Catch = Get("catch") as Dictionary<string, object>,
                Finally = Get("finally") as Dictionary<string, object>,
                CreatedAt = ParseTime(Get("created_at")) ?? DateTime.UtcNow,
                FinishedAt = ParseTime(Get("finished_at")),
            };
        }

        private static object Time(DateTime? time) => time?.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        private static DateTime? ParseTime(object value) =>
            value is string s && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime parsed) ? parsed : null;
    }

    /// <summary>Where a driver keeps its batches. Each change is made in one step, so workers finishing jobs side by side all count.</summary>
    public interface IBatchStore
    {
        void SaveBatch(BatchRecord batch);

        BatchRecord FindBatch(string id);

        /// <summary>Changes a batch in one step and returns it as it is now; null when there is no batch with that id.</summary>
        BatchRecord UpdateBatch(string id, Action<BatchRecord> change);
    }

    public sealed partial class MemoryQueueDriver : IBatchStore
    {
        private readonly Dictionary<string, BatchRecord> batches = new Dictionary<string, BatchRecord>(StringComparer.Ordinal);

        public void SaveBatch(BatchRecord batch)
        {
            lock (gate) batches[batch.Id] = batch.Copy();
        }

        public BatchRecord FindBatch(string id)
        {
            lock (gate) return batches.TryGetValue(id, out BatchRecord b) ? b.Copy() : null;
        }

        public BatchRecord UpdateBatch(string id, Action<BatchRecord> change)
        {
            lock (gate)
            {
                if (!batches.TryGetValue(id, out BatchRecord b)) return null;
                change(b);
                return b.Copy();
            }
        }
    }

    public sealed partial class FileQueueDriver : IBatchStore
    {
        private string BatchesFolder => Path.Combine(Folder, "batches");

        private string BatchFile(string id) => Path.Combine(BatchesFolder, SafeName(id) + ".json");

        public void SaveBatch(BatchRecord batch)
        {
            Directory.CreateDirectory(BatchesFolder);
            WriteText(BatchFile(batch.Id), batch.ToJson());
        }

        public BatchRecord FindBatch(string id)
        {
            string text = File.Exists(BatchFile(id)) ? ReadText(BatchFile(id)) : null;
            return text == null ? null : BatchRecord.FromJson(text);
        }

        /// <summary>Changes a batch while holding its lock file, which only one worker can have open at a time.</summary>
        public BatchRecord UpdateBatch(string id, Action<BatchRecord> change)
        {
            string file = BatchFile(id);
            if (!File.Exists(file)) return null;
            for (int attempt = 0; ; attempt++)
            {
                FileStream held;
                try
                {
                    held = new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException) when (attempt < 500)
                {
                    Thread.Sleep(10);
                    continue;
                }
                using (held)
                {
                    BatchRecord batch = FindBatch(id);
                    if (batch == null) return null;
                    change(batch);
                    WriteText(file, batch.ToJson());
                    return batch;
                }
            }
        }

        private static void WriteText(string path, string text)
        {
            string temp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            File.WriteAllText(temp, text);
            Retrying(() => File.Move(temp, path, overwrite: true));
        }
    }

    public sealed partial class DatabaseQueueDriver : IBatchStore
    {
        /// <summary>The batches table, which a project whose migrations make the queue's tables (kscript publish queue) must have.</summary>
        private void NeedBatches()
        {
            EnsureTables();
            if (autoCreate || batchesReady) return;
            if (!db.Tables(null).Contains(batches))
                throw new KScriptException($"The {Name} queue keeps batches in {batches}, which isn't in the database yet. Run kscript publish queue --force, then kscript db migrate.", ErrorTypes.Config);
            batchesReady = true;
        }

        private bool batchesReady;

        public void SaveBatch(BatchRecord batch)
        {
            NeedBatches();
            Execute(db.Dialect.Upsert($"INSERT INTO {Q(batches)} ({Q("id")}, {Q("created_at")}, {Q("payload")}) VALUES (@p1, @p2, @p3)", "id", new[] { "payload" }),
                batch.Id, Ms(batch.CreatedAt), batch.ToJson());
        }

        public BatchRecord FindBatch(string id)
        {
            NeedBatches();
            Dictionary<string, object> row = Rows($"SELECT {Q("payload")} FROM {Q(batches)} WHERE {Q("id")} = @p1", id).FirstOrDefault();
            return row == null ? null : BatchRecord.FromJson(Values.ToStr(row["payload"]));
        }

        public BatchRecord UpdateBatch(string id, Action<BatchRecord> change)
        {
            NeedBatches();
            return Transaction(tx =>
            {
                Dictionary<string, object> row = tx.Rows($"SELECT {Q("payload")} FROM {Q(batches)} WHERE {Q("id")} = @p1{db.Dialect.Lock("update", false)}", id).FirstOrDefault();
                if (row == null) return null;
                BatchRecord batch = BatchRecord.FromJson(Values.ToStr(row["payload"]));
                change(batch);
                tx.Execute($"UPDATE {Q(batches)} SET {Q("payload")} = @p1 WHERE {Q("id")} = @p2", batch.ToJson(), id);
                return batch;
            });
        }
    }

    /// <summary>
    /// <c>@batch([ImportRow(n: 1), ImportRow(n: 2)])</c>: jobs dispatched together, whose progress the queue keeps.
    /// <c>->then(job)</c>, <c>->catch(job)</c> and <c>->finally(job)</c> name jobs to dispatch when it ends, and
    /// <c>->dispatch()</c> queues it. After a dispatch it says how far the batch had got then; <c>@queue()->batch(id)</c>
    /// reads it again.
    /// </summary>
    public sealed class BatchValue : IKObject
    {
        internal BatchValue(List<JobValue> jobs) => Jobs = jobs;

        internal BatchValue(BatchRecord record) => Record = record;

        internal List<JobValue> Jobs { get; } = new List<JobValue>();

        internal JobValue Then { get; private init; }
        internal JobValue Catch { get; private init; }
        internal JobValue Finally { get; private init; }

        /// <summary>The batch as the queue had it: null until it is dispatched.</summary>
        internal BatchRecord Record { get; private init; }

        public string TypeName => KScript.Metadata.KType.Batch;

        public string ToText() => Record != null ? $"batch {Record.Id} ({Record.Processed} of {Record.Total} done)" : $"batch of {Jobs.Count} jobs";

        public override string ToString() => ToText();

        /// <summary>The batch's fields: what it has done so far.</summary>
        internal static readonly (string Name, string Type, string Description)[] Fields =
        {
            ("id", KScript.Metadata.KType.String, "The batch's id, for @queue()->batch(id). Null until it is dispatched."),
            ("total", KScript.Metadata.KType.Number, "How many jobs the batch has."),
            ("pending", KScript.Metadata.KType.Number, "How many of its jobs haven't finished yet."),
            ("processed", KScript.Metadata.KType.Number, "How many of its jobs have finished, whether they succeeded or failed."),
            ("failed_count", KScript.Metadata.KType.Number, "How many of its jobs failed, after their tries."),
            ("failed_ids", KScript.Metadata.KType.List, "The ids of the jobs that failed, for @queue()->retry(id)."),
            ("progress", KScript.Metadata.KType.Number, "How much of the batch has finished, from 0 to 100."),
            ("is_finished", KScript.Metadata.KType.Bool, "True once every job has finished."),
            ("created_at", KScript.Metadata.KType.Date, "When it was dispatched."),
            ("finished_at", KScript.Metadata.KType.Date, "When its last job finished, or null."),
        };

        public bool TryGetMember(string name, out object value)
        {
            int total = Record?.Total ?? Jobs.Count;
            int processed = Record?.Processed ?? 0;
            value = name switch
            {
                "id" => Record?.Id,
                "total" => (double)total,
                "pending" => (double)(total - processed),
                "processed" => (double)processed,
                "failed_count" => (double)(Record?.Failed ?? 0),
                "failed_ids" => (Record?.FailedIds ?? new List<string>()).Cast<object>().ToList(),
                "progress" => total == 0 ? (Record != null ? 100.0 : 0.0) : Math.Round(processed * 100.0 / total, 2),
                "is_finished" => Record != null && processed >= total,
                "created_at" => Record?.CreatedAt,
                "finished_at" => Record?.FinishedAt,
                _ => null,
            };
            return Fields.Any(f => f.Name == name);
        }

        public bool TryCallMethod(CallContext call, string name, out object result)
        {
            switch (name)
            {
                case "then":
                case "catch":
                case "finally":
                {
                    if (Record != null) throw new KScriptException($"->{name}() goes before ->dispatch(): @batch(jobs)->{name}(Job())->dispatch().", ErrorTypes.Context);
                    JobValue job = call.Arg(0) as JobValue ?? throw new KScriptException($"->{name}() takes a job to dispatch, such as ->{name}(NotifyDone(report_id: 7)), not {Values.Describe(call.Arg(0))}.", ErrorTypes.Type);
                    result = new BatchValue(Jobs)
                    {
                        Then = name == "then" ? job : Then,
                        Catch = name == "catch" ? job : Catch,
                        Finally = name == "finally" ? job : Finally,
                    };
                    return true;
                }
                case "dispatch":
                    Dispatcher.NeedsImport(call, "->dispatch()");
                    if (Record != null) throw new KScriptException("This batch has been dispatched already.", ErrorTypes.Context);
                    result = Batches.Dispatch(call.Interpreter, call.Module, this, DispatchOptions.ForBatch(call));
                    return true;
                default:
                    result = null;
                    return false;
            }
        }
    }

    /// <summary>Dispatching batches and counting their jobs as they finish.</summary>
    internal static class Batches
    {
        public static object Dispatch(Interpreter interpreter, Module module, BatchValue batch, DispatchOptions options)
        {
            bool later = options.AfterCommit && KScript.Data.Database.InAnyTransaction(interpreter);
            DateTime now = QueueRuntime.Clock();
            if (interpreter.Host.Items.TryGetValue(QueueRuntime.FakeKey, out object f) && f is FakeQueue fake)
            {
                // A fake queue keeps the batch's jobs, to look at and run; its then, catch and finally jobs aren't run.
                var record = new BatchRecord { Id = "fake-batch-" + QueuedJob.NewId(), Connection = "fake", Total = batch.Jobs.Count, CreatedAt = now };
                List<FakeQueue.Entry> entries = fake.Entries(batch.Jobs, options);
                foreach (FakeQueue.Entry e in entries) e.Queued["batch_id"] = record.Id;
                Dispatcher.Then(interpreter, later, () => fake.Add(entries));
                return new BatchValue(record);
            }

            QueueContext context = QueueContext.For(interpreter, module);
            string connection = options.Connection ?? batch.Jobs.FirstOrDefault()?.Type.Options.Connection;
            IQueueDriver driver = context.Driver(connection);
            if (driver == null)
            {
                if (!later) return RunHere(interpreter, batch, now);
                KScript.Data.Database.AfterCommit(interpreter, () => RunHere(interpreter, batch, now));
                return new BatchValue(new BatchRecord { Total = batch.Jobs.Count, CreatedAt = now, Connection = "sync" });
            }
            if (driver is not IBatchStore store) throw new KScriptException($"The {driver.Name} queue can't keep batches.", ErrorTypes.Config);

            var saved = new BatchRecord { Id = QueuedJob.NewId(), Connection = driver.Name, Total = batch.Jobs.Count, CreatedAt = now };
            Dictionary<string, object> Callback(JobValue job)
            {
                if (job == null) return null;
                QueuedJob queued = Dispatcher.Build(context, job, options.Queue, driver.Name, now);
                queued.BatchId = saved.Id;
                queued.BatchCallback = true;
                return queued.ToMap();
            }
            saved.Then = Callback(batch.Then);
            saved.Catch = Callback(batch.Catch);
            saved.Finally = Callback(batch.Finally);
            List<QueuedJob> jobs = batch.Jobs.Select(job =>
            {
                QueuedJob queued = Dispatcher.Build(context, job, options.Queue, driver.Name, now);
                queued.BatchId = saved.Id;
                return queued;
            }).ToList();
            Dispatcher.Then(interpreter, later, () =>
            {
                if (saved.Total == 0) saved.FinishedAt = now;
                store.SaveBatch(saved);
                foreach (QueuedJob job in jobs) driver.Push(job);
                if (saved.Total == 0) Finished(driver, saved, firstFailure: false, done: true);
            });
            return new BatchValue(saved.Copy());
        }

        /// <summary>
        /// The sync connection runs a batch's jobs now, in order. A job that fails doesn't stop the rest: the catch
        /// job runs at the first failure, then the then job (when none failed) and the finally job. With no catch job
        /// the first error reaches the caller once the batch has run.
        /// </summary>
        private static BatchValue RunHere(Interpreter interpreter, BatchValue batch, DateTime now)
        {
            var record = new BatchRecord { Connection = "sync", Total = batch.Jobs.Count, CreatedAt = now };
            KScriptException first = null;
            foreach (JobValue job in batch.Jobs)
            {
                try
                {
                    Dispatcher.RunHere(interpreter, job);
                    record.Done++;
                }
                catch (KScriptException ex)
                {
                    record.Failed++;
                    first ??= ex;
                    if (record.Failed == 1 && batch.Catch != null) Dispatcher.RunHere(interpreter, batch.Catch);
                }
            }
            record.FinishedAt = QueueRuntime.Clock();
            if (record.Failed == 0 && batch.Then != null) Dispatcher.RunHere(interpreter, batch.Then);
            if (batch.Finally != null) Dispatcher.RunHere(interpreter, batch.Finally);
            if (first != null && batch.Catch == null) throw first;
            return new BatchValue(record);
        }

        /// <summary>A batch's job has run to the end: it counts, and the batch's catch, then and finally jobs are queued when they are due.</summary>
        public static void JobFinished(IQueueDriver driver, QueuedJob job, bool failed)
        {
            if (job.BatchId == null || job.BatchCallback || driver is not IBatchStore store) return;
            bool firstFailure = false, done = false;
            BatchRecord batch = store.UpdateBatch(job.BatchId, b =>
            {
                if (failed)
                {
                    firstFailure = b.Failed == 0;
                    b.Failed++;
                    b.FailedIds.Add(job.Id);
                }
                else
                {
                    b.Done++;
                }
                if (b.Processed >= b.Total && b.FinishedAt == null)
                {
                    b.FinishedAt = QueueRuntime.Clock();
                    done = true;
                }
            });
            if (batch != null) Finished(driver, batch, firstFailure, done);
        }

        private static void Finished(IQueueDriver driver, BatchRecord batch, bool firstFailure, bool done)
        {
            void Push(Dictionary<string, object> map)
            {
                if (map == null) return;
                QueuedJob next = QueuedJob.FromMap(map);
                next.Id = QueuedJob.NewId();
                next.DispatchedAt = QueueRuntime.Clock();
                next.AvailableAt = next.DispatchedAt;
                driver.Push(next);
            }
            if (firstFailure) Push(batch.Catch);
            if (!done) return;
            if (batch.Failed == 0) Push(batch.Then);
            Push(batch.Finally);
        }

        /// <summary><c>@queue()->batch(id)</c>: the batch as its connection has it now, or null.</summary>
        public static object Find(IQueueDriver driver, string id) =>
            driver is IBatchStore store && !string.IsNullOrEmpty(id) && store.FindBatch(id) is BatchRecord b ? new BatchValue(b) : null;
    }
}

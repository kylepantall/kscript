using KScript.Runtime;

namespace KScript.Data
{
    /// <summary>What KScript.Data keeps with a model record: whether it is in the database, and the values it was read with.</summary>
    internal sealed class RecordState
    {
        public bool Exists { get; set; }

        /// <summary>The stored values as last read or saved, by field. Fields a query didn't select are missing.</summary>
        public Dictionary<string, object> Original { get; set; } = new Dictionary<string, object>(StringComparer.Ordinal);

        /// <summary>The records read with this one (by one ->get()), so a relation read on one is loaded for all of them in one query.</summary>
        public List<Record> Batch { get; set; }
    }

    /// <summary>Reading, creating, saving and deleting model records.</summary>
    internal static class Records
    {
        public static RecordState State(Record record) => record.Tag as RecordState;

        /// <summary>A row as the query's record: a model record, or a map for a table with no model.</summary>
        public static object Load(Query query, Dictionary<string, object> row, CallContext call)
        {
            ModelInfo model = query.Model;
            if (model == null) return Rows.Map(row);
            // Its relations add fields (author_id), so they are worked out before the fields are read.
            IReadOnlyDictionary<string, Relation> relations = model.Relations;
            var record = new Record(model.Type);
            var state = new RecordState { Exists = true };
            foreach (FieldDefinition f in model.Type.Fields)
            {
                // A relation is left out until it is read (or loaded with ->with()), so JSON only has the ones loaded.
                if (f.Computed || relations.ContainsKey(f.Name)) continue;
                Column c = model.Column(f.Name);
                if (row.TryGetValue(f.Name, out object raw))
                {
                    object value = Rows.FromDb(raw, c, call.Interpreter);
                    if (c.Kind == ColumnKind.Json && value is Dictionary<string, object> or List<object>) value = Typed(call, model, f, value);
                    record[f.Name] = value;
                    state.Original[f.Name] = Kept(value);
                }
                else
                {
                    record[f.Name] = null;
                }
            }
            foreach (string count in query.Counts.Select(c => c.Name + "_count"))
            {
                if (row.TryGetValue(count, out object n)) record[count] = n == null ? 0.0 : System.Convert.ToDouble(n, System.Globalization.CultureInfo.InvariantCulture);
            }
            Compute(call, record);
            record.Tag = state;
            return record;
        }

        /// <summary>
        /// A stored map or list as its field's type (an Address record, a list of Tags). A value written by something
        /// else that doesn't fit is read as it is.
        /// </summary>
        private static object Typed(CallContext call, ModelInfo model, FieldDefinition f, object value)
        {
            try
            {
                return Shapes.Convert(call.Interpreter, value, f.Type.WithOptional(f.Optional), $"{model.Name}.{f.Name}", model.Type.Closure, model.Type.Module);
            }
            catch (KScriptException)
            {
                return value;
            }
        }

        /// <summary>Works out the computed fields (<c>label => $first + ' ' + $last</c>) from the stored ones.</summary>
        internal static void Compute(CallContext call, Record record)
        {
            foreach (FieldDefinition f in record.Type.Fields.Where(f => f.Computed))
            {
                Scope s = record.Type.Closure.Child();
                foreach (KeyValuePair<string, object> kv in record) s.Declare(kv.Key, kv.Value);
                record[f.Name] = call.Interpreter.EvaluateText(f.ValueText, s, record.Type.Module);
            }
        }

        public static KScriptException NotFound(ModelInfo model, string table, object id)
        {
            string what = model?.Name ?? $"row in {table}";
            var ex = new KScriptException(id != null ? $"There is no {what} with {model?.Key ?? "id"} {Values.ToStr(id)}." : $"No {what} matches.", ErrorTypes.ModelNotFound);
            ex.Fields["model"] = model?.Name ?? table;
            ex.Fields["id"] = id;
            return ex;
        }

        /// <summary>A value for a model's field, converted to its type (and checked by its rules).</summary>
        public static object Convert(CallContext call, ModelInfo model, string field, object value)
        {
            FieldDefinition f = model.Type.Field(field);
            if (value is BareWord word) value = word.Name;
            if (f == null || value == null) return value;
            if (value is PasswordHash) return value;
            return Shapes.Convert(call.Interpreter, value, f.Type.WithOptional(f.Optional), $"{model.Name}.{field}", model.Type.Closure, model.Type.Module);
        }

        /// <summary>A map without the fields a model guards, so a form can't set them.</summary>
        public static Dictionary<string, object> Fillable(ModelInfo model, Dictionary<string, object> values) =>
            model.Guarded.Count == 0 ? values : values.Where(kv => !model.Guarded.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

        /// <summary>
        /// Fills in whose a new record of an owned model is: the current owner (who is signed in, else the guest) sets
        /// its user or its guest, and naming another owner is refused. With no current owner, such as in a seeder or
        /// a job, one of user: and guest: must be given. A guest is stored the first time it owns something.
        /// </summary>
        private static void FillOwner(CallContext call, ModelInfo model, Dictionary<string, object> values, Dictionary<string, object> fill)
        {
            Relation user = model.OwnerRelation(ModelInfo.OwnerUser), guest = model.OwnerRelation(ModelInfo.OwnerGuest);
            object Given(Relation r)
            {
                object v = Values.Unwrap(values.GetValueOrDefault(r.Name) ?? values.GetValueOrDefault(r.ForeignKey));
                return v is Record target ? ModelInfo.KeyOfTarget(r, target) : v;
            }
            object givenUser = Given(user), givenGuest = Given(guest);
            Owner current = ModelInfo.CurrentOwner?.Invoke(call, model);
            Owner owner;
            if (current != null)
            {
                object mine = current.Relation == ModelInfo.OwnerUser ? givenUser : givenGuest, other = current.Relation == ModelInfo.OwnerUser ? givenGuest : givenUser;
                if (other != null || (mine != null && !SameKey(mine, current.Key)))
                    throw new KScriptException($"A {model.Name} gets its owner from who is making it, so it can't be made for someone else. Leave {user.Name} and {guest.Name} out.", ErrorTypes.Forbidden);
                owner = current;
            }
            else if (givenUser != null && givenGuest != null)
                throw new KScriptException($"A {model.Name} belongs to a user or a guest, not both. Give {user.Name}: or {guest.Name}:.", ErrorTypes.Argument);
            else if (givenUser != null || givenGuest != null)
                owner = new Owner(givenUser != null ? ModelInfo.OwnerUser : ModelInfo.OwnerGuest, givenUser ?? givenGuest);
            else
                throw new KScriptException(
                    $"A new {model.Name} needs an owner, and there is no one signed in and no guest here. Outside a request, name one: {model.Name}->create({user.Name}: $user, ...).", ErrorTypes.Unauthorized);
            foreach (Relation r in new[] { user, guest })
            {
                fill.Remove(r.Name);
                fill[r.ForeignKey] = r.Name == owner.Relation ? owner.Key : null;
            }
            if (owner.Relation == ModelInfo.OwnerGuest) StoreGuest(call, guest.Target, owner.Key);
        }

        /// <summary>Adds the guest's row the first time it owns something, so the record's guest points to it.</summary>
        private static void StoreGuest(CallContext call, ModelInfo guests, object key)
        {
            Query rows = new Query(Database.For(call, guests), guests.Table, guests);
            if (rows.And(rows.Equalities(new[] { new KeyValuePair<string, object>(guests.Key, key) }, "create")).Count(call) > 0) return;
            Insert(call, guests, Prepare(call, guests, new Dictionary<string, object>(StringComparer.Ordinal) { [guests.Key] = key }, fillable: false));
        }

        private static bool SameKey(object a, object b) => string.Equals(Values.ToStr(Values.Unwrap(a)), Values.ToStr(Values.Unwrap(b)), StringComparison.Ordinal);

        /// <summary>True when <paramref name="other"/> is the same row as <paramref name="record"/>: a record of its model with its key, or the key.</summary>
        internal static bool IsSame(Record record, object other)
        {
            ModelInfo model = ModelInfo.Of(record);
            object key = record.GetValueOrDefault(model.Key);
            other = Values.Unwrap(other);
            if (key == null || other == null) return false;
            if (other is Record r) return ModelInfo.Of(r)?.Table == model.Table && SameKey(r.GetValueOrDefault(model.Key), key);
            return SameKey(other, key);
        }

        /// <summary>True when an update would change whose an owned record is: its user or guest, or their columns.</summary>
        internal static bool ChangesOwner(ModelInfo model, string field) =>
            model.IsOwned && new[] { ModelInfo.OwnerUser, ModelInfo.OwnerGuest }.Any(n => field == n || model.Relation(n)?.ForeignKey == field);

        /// <summary>True when <paramref name="value"/> for an owner field is what the record already has.</summary>
        private static bool SameOwner(ModelInfo model, Record record, string field, object value)
        {
            Relation r = model.Relation(field) ?? model.Relations.Values.First(x => x.ForeignKey == field);
            value = Values.Unwrap(value);
            object key = value is Record target ? ModelInfo.KeyOfTarget(r, target) : value;
            object had = record.GetValueOrDefault(r.ForeignKey);
            return key == null ? had == null : had != null && SameKey(key, had);
        }

        /// <summary>The error for changing whose a record of an owned model is, once it has been made.</summary>
        internal static KScriptException OwnerIsFixed(ModelInfo model) =>
            new KScriptException($"Whose a {model.Name} is ({ModelInfo.OwnerUser} or {ModelInfo.OwnerGuest}) is set when the record is made and can't be changed.", ErrorTypes.Forbidden);

        /// <summary><c>User->create({...})</c>: checks the values against the model, saves them and returns the record.</summary>
        public static Record Create(CallContext call, ModelInfo model, Dictionary<string, object> values, bool fillable = true)
        {
            Record record = Prepare(call, model, values, fillable);
            return Save(call, record);
        }

        internal static Record Prepare(CallContext call, ModelInfo model, Dictionary<string, object> values, bool fillable = true)
        {
            Dictionary<string, object> fill = (fillable ? Fillable(model, values) : values).ToDictionary(kv => kv.Key, kv => kv.Value is BareWord w ? w.Name : kv.Value, StringComparer.Ordinal);
            if (model.IsOwned) FillOwner(call, model, values, fill);
            // A belongs-to record given (author: $user) is its key: the model it is may be one this model's file
            // doesn't import (it was loaded from the models folder), so its type can't be checked by name here.
            foreach (Relation r in model.Relations.Values.Where(r => r.Kind == RelationKind.BelongsTo))
            {
                if (fill.GetValueOrDefault(r.Name) is not Record target) continue;
                if (target.Type.Name != r.Target.Name)
                    throw new KScriptException($"{model.Name}.{r.Name} needs a {r.Target.Name}, but got a {target.Type.Name}.", ErrorTypes.Type);
                fill[r.ForeignKey] = ModelInfo.KeyOfTarget(r, target);
                fill.Remove(r.Name);
            }
            var record = (Record)Shapes.MapAs(call.Interpreter, fill, model.Type, $"The {model.Name}");
            Link(model, record);
            return record;
        }

        /// <summary>
        /// The relations of a record about to be made: a belongs-to record given (author: $user) sets its column, and
        /// the relations not given are left out, to be loaded when they are read.
        /// </summary>
        internal static void Link(ModelInfo model, Record record)
        {
            foreach (Relation r in model.Relations.Values)
            {
                object value = record.GetValueOrDefault(r.Name);
                if (r.Kind == RelationKind.BelongsTo && value is Record target)
                {
                    record[r.ForeignKey] = ModelInfo.KeyOfTarget(r, target);
                    continue;
                }
                if (value is Record or List<object> { Count: > 0 })
                    throw new KScriptException($"{r.Where} {r.Describe()}, so it isn't saved with the {model.Name}. Save the {model.Name}, then add to it with ->{r.Name}()->create(...)"
                        + (r.Kind == RelationKind.ManyToMany ? $" or ->{r.Name}()->attach(...)." : "."), ErrorTypes.Type);
                record.Remove(r.Name);
            }
        }

        /// <summary>A record made with <c>User()</c>, or a new one, as a row of the table.</summary>
        internal static void Insert(CallContext call, ModelInfo model, Record record)
        {
            List<(string Name, SqlExpr Value)> values = InsertValues(model, record);
            Database db = Database.For(call, model);
            Column key = model.KeyColumn;
            record[key.Name] = Rows.FromDb(db.Insert(call.Interpreter, model.Table, values, key), key, call.Interpreter);
            Remember(record);
        }

        internal static List<(string Name, SqlExpr Value)> InsertValues(ModelInfo model, Record record)
        {
            foreach (Relation r in model.Relations.Values.Where(r => r.Kind == RelationKind.BelongsTo && !r.Optional))
            {
                if (record.GetValueOrDefault(r.ForeignKey) == null)
                    throw new KScriptException($"A {model.Name} needs its {r.Name} (a {r.Target.Name}): give {r.Name}: ${ModelInfo.Snake(r.Target.Name)} or {r.ForeignKey}, or make it optional with {r.Name}?: {r.Target.Name}.", ErrorTypes.Shape);
            }
            DateTime now = Rows.Clock();
            if (model.Timestamps)
            {
                if (record.GetValueOrDefault(ModelInfo.CreatedAt) == null) record[ModelInfo.CreatedAt] = now;
                if (record.GetValueOrDefault(ModelInfo.UpdatedAt) == null) record[ModelInfo.UpdatedAt] = now;
            }
            HashPasswords(model, record);
            var values = new List<(string Name, SqlExpr Value)>();
            foreach (Column c in model.Columns)
            {
                object value = record.GetValueOrDefault(c.Name);
                if (c.AutoIncrement && value == null) continue;
                values.Add((c.Name, new SqlValue(value, c)));
            }
            return values;
        }

        /// <summary>Passwords are stored as hashes: a password set on the record becomes its hash before it is saved.</summary>
        private static void HashPasswords(ModelInfo model, Record record)
        {
            foreach (Column c in model.Columns.Where(c => c.Kind == ColumnKind.Password))
            {
                if (Values.Unwrap(record.GetValueOrDefault(c.Name)) is PasswordValue p) record[c.Name] = new PasswordHash(p.Hash(p.Algorithm));
            }
        }

        private static void Remember(Record record)
        {
            var state = State(record) ?? new RecordState();
            state.Exists = true;
            // Only columns are compared later; a loaded relation (which may lead back to this record) is kept as it is.
            ModelInfo model = ModelInfo.Of(record);
            state.Original = record.Where(kv => record.Type.Field(kv.Key) is FieldDefinition f && !f.Computed)
                .ToDictionary(kv => kv.Key, kv => model?.Column(kv.Key) != null ? Kept(kv.Value) : kv.Value, StringComparer.Ordinal);
            record.Tag = state;
        }

        /// <summary>
        /// A stored value as it is kept to compare with later: a copy of a list or map, so a change made inside the
        /// record's own (<c>post.meta.color = 'red'</c>) is seen as a change and saved.
        /// </summary>
        private static object Kept(object value) => value switch
        {
            List<object> list => list.Select(Kept).ToList(),
            Dictionary<string, object> map => map.ToDictionary(kv => kv.Key, kv => Kept(kv.Value), StringComparer.Ordinal),
            _ => value,
        };

        /// <summary>The fields whose values differ from the stored ones.</summary>
        public static List<string> Dirty(ModelInfo model, Record record)
        {
            RecordState state = State(record);
            var dirty = new List<string>();
            foreach (Column c in model.Columns)
            {
                object now = record.GetValueOrDefault(c.Name);
                if (state == null || !state.Exists)
                {
                    if (now != null) dirty.Add(c.Name);
                    continue;
                }
                if (!state.Original.TryGetValue(c.Name, out object was))
                {
                    if (now != null) dirty.Add(c.Name);
                    continue;
                }
                if (!Same(was, now)) dirty.Add(c.Name);
            }
            return dirty;
        }

        private static bool Same(object a, object b)
        {
            if (a is PasswordValue || b is PasswordValue) return false;
            if (a is PasswordHash || b is PasswordHash) return Equals(a, b);
            return Values.StrictEquals(a, b);
        }

        /// <summary>
        /// <c>$record->save()</c>: inserts a new record, or writes the fields that changed. The model's hooks run around
        /// the write: saving and creating before an insert, then created and saved; saving, then saved, for an update.
        /// A hook that throws stops the save, and what it wrote is undone.
        /// </summary>
        public static Record Save(CallContext call, Record record)
        {
            ModelInfo model = ModelInfo.Of(record);
            return Hooked(call, model, () =>
            {
                bool create = State(record)?.Exists != true;
                ModelHooks.Run(call, record, ModelHooks.Saving);
                if (create) ModelHooks.Run(call, record, ModelHooks.Creating);
                Write(call, model, record);
                if (create) ModelHooks.Run(call, record, ModelHooks.Created);
                ModelHooks.Run(call, record, ModelHooks.Saved);
                return record;
            });
        }

        /// <summary>
        /// Runs a write with the model's hooks: in a transaction of its own when a hook runs after the write, so a
        /// created, saved or deleted hook that throws undoes it too. A model without those hooks writes straight away.
        /// </summary>
        private static T Hooked<T>(CallContext call, ModelInfo model, Func<T> work) =>
            ModelHooks.HasAfterHooks(model.Type) ? Database.For(call, model).InTransaction(call.Interpreter, work) : work();

        /// <summary>The write of <see cref="Save"/>, without its hooks: an insert, or an update of the fields that changed.</summary>
        private static Record Write(CallContext call, ModelInfo model, Record record)
        {
            if (State(record)?.Exists != true)
            {
                Link(model, record);
                Insert(call, model, record);
                return record;
            }
            List<string> dirty = Dirty(model, record);
            if (dirty.Count == 0) return record;
            if (model.Timestamps && !dirty.Contains(ModelInfo.UpdatedAt))
            {
                record[ModelInfo.UpdatedAt] = Rows.Clock();
                dirty.Add(ModelInfo.UpdatedAt);
            }
            HashPasswords(model, record);
            Database db = Database.For(call, model);
            var w = new SqlWriter(db.Dialect).Append("UPDATE ").Name(model.Table).Append(" SET ");
            for (int i = 0; i < dirty.Count; i++)
            {
                if (i > 0) w.Append(", ");
                w.Name(dirty[i]).Append(" = ").Expr(new SqlValue(record.GetValueOrDefault(dirty[i]), model.Column(dirty[i])));
            }
            Column key = model.KeyColumn;
            w.Append(" WHERE ").Expr(new SqlBinary("=", new SqlColumn(key.Name, key), new SqlValue(State(record).Original.GetValueOrDefault(key.Name) ?? record[key.Name], key)));
            db.Execute(call.Interpreter, w.Build(), model.Table);
            Compute(call, record);
            Remember(record);
            return record;
        }

        /// <summary><c>$record->update(name: 'Joan')</c>: sets the fields (checked as they are set) and saves.</summary>
        public static Record Update(CallContext call, Record record, IEnumerable<KeyValuePair<string, object>> values)
        {
            ModelInfo model = ModelInfo.Of(record);
            foreach (KeyValuePair<string, object> v in values)
            {
                if (ChangesOwner(model, v.Key) && !SameOwner(model, record, v.Key, v.Value)) throw OwnerIsFixed(model);
                if (model.Guarded.Contains(v.Key)) continue;
                if (model.Type.Field(v.Key) is null) model.Need(v.Key, " for ->update()");
                record.Set(call.Interpreter, v.Key, v.Value is BareWord w ? w.Name : v.Value);
            }
            return Save(call, record);
        }

        private static Query ThisRow(CallContext call, ModelInfo model, Record record)
        {
            RecordState state = State(record);
            if (state?.Exists != true) throw new KScriptException($"This {model.Name} hasn't been saved, so it isn't in the database yet. Call ->save() first.", ErrorTypes.Value);
            Database db = Database.For(call, model);
            return new Query(db, model.Table, model).WithTrashed("with").ById(state.Original.GetValueOrDefault(model.Key) ?? record[model.Key]);
        }

        /// <summary>
        /// <c>$record->delete()</c>: soft-deleting models are marked deleted; others are removed. The deleting hook runs
        /// first (an error in it keeps the record), and deleted after.
        /// </summary>
        public static bool Delete(CallContext call, Record record, bool force)
        {
            ModelInfo model = ModelInfo.Of(record);
            Query row = ThisRow(call, model, record);
            return Hooked(call, model, () =>
            {
                ModelHooks.Run(call, record, ModelHooks.Deleting);
                bool deleted;
                if (model.SoftDeletes && !force)
                {
                    record[ModelInfo.DeletedAt] = Rows.Clock();
                    Write(call, model, record);
                    deleted = true;
                }
                else
                {
                    deleted = row.Delete(call, force: true) > 0;
                    State(record).Exists = false;
                }
                ModelHooks.Run(call, record, ModelHooks.Deleted);
                return deleted;
            });
        }

        public static Record Restore(CallContext call, Record record)
        {
            ModelInfo model = ModelInfo.Of(record);
            if (!model.SoftDeletes) throw new KScriptException($"->restore() is for models that extend SoftDeletes, and {model.Name} doesn't.", ErrorTypes.Argument);
            ThisRow(call, model, record);
            record[ModelInfo.DeletedAt] = null;
            return Save(call, record);
        }

        /// <summary>
        /// <c>$post->increment(views)</c>: adds to the column in the database in one statement, so two requests at once
        /// both count, then reads the new value (and updated_at) back into the record. Returns the record.
        /// </summary>
        public static Record Increment(CallContext call, Record record, string field, double by, string method)
        {
            ModelInfo model = ModelInfo.Of(record);
            Query row = ThisRow(call, model, record);
            row.Increment(call, field, by, method);
            if (row.First(call) is Record now)
            {
                foreach (string name in model.Timestamps ? new[] { field, ModelInfo.UpdatedAt } : new[] { field })
                {
                    record[name] = now.GetValueOrDefault(name);
                    State(record).Original[name] = Kept(record[name]);
                }
                Compute(call, record);
            }
            return record;
        }

        /// <summary><c>$record->touch()</c>: sets updated_at to now and saves.</summary>
        public static Record Touch(CallContext call, Record record)
        {
            ModelInfo model = ModelInfo.Of(record);
            if (!model.Timestamps) throw new KScriptException($"->touch() sets updated_at, and {model.Name} doesn't extend Timestamps.", ErrorTypes.Argument);
            ThisRow(call, model, record);
            record[ModelInfo.UpdatedAt] = Rows.Clock();
            return Save(call, record);
        }

        /// <summary>
        /// <c>$post->replicate(except: [slug])</c>: a new, unsaved record with the record's stored fields, leaving out
        /// its key, its timestamps and the fields named. Fields with defaults (a uuid key) get new ones.
        /// </summary>
        public static Record Replicate(CallContext call, Record record, IReadOnlyList<string> except)
        {
            ModelInfo model = ModelInfo.Of(record);
            foreach (string name in except) model.Need(name, " for ->replicate()");
            var skip = new HashSet<string>(StringComparer.Ordinal) { model.Key, ModelInfo.CreatedAt, ModelInfo.UpdatedAt, ModelInfo.DeletedAt };
            // A field left out gets its default; one with no default is empty, for the copy to be given a new value.
            var emptied = new List<string>();
            foreach (string name in except)
            {
                if (model.Type.Field(name) is { HasDefault: false }) emptied.Add(name);
                else skip.Add(name);
            }
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            var hashes = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (Column c in model.Columns.Where(c => !skip.Contains(c.Name)))
            {
                object value = Kept(record.GetValueOrDefault(c.Name));
                // A stored hash isn't a password the type can check, so it is copied as it is once the copy is made.
                if (value is PasswordHash) hashes[c.Name] = value;
                else values[c.Name] = value;
            }
            foreach (string name in hashes.Keys) values[name] = System.Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            Record copy = Prepare(call, model, values, fillable: false);
            foreach (KeyValuePair<string, object> kv in hashes) copy[kv.Key] = kv.Value;
            foreach (string name in emptied) copy[name] = null;
            return copy;
        }

        /// <summary><c>$record->fresh()</c>: the record as the database has it now, or null if it is gone.</summary>
        public static object Fresh(CallContext call, Record record)
        {
            ModelInfo model = ModelInfo.Of(record);
            return ThisRow(call, model, record).First(call);
        }
    }

    /// <summary>Whose a record of an owned model is: a user's or a guest's (the relation), and their key.</summary>
    internal sealed record Owner(string Relation, object Key);
}

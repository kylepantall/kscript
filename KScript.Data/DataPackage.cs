using System.Data;

using KScript.Metadata;
using KScript.Runtime;
using KScript.Syntax.Markup;

using A = KScript.Metadata.AttributeInfo;
using K = KScript.Metadata.AttributeKind;

namespace KScript.Data
{
    /// <summary>
    /// KScript.Data: <c>model</c> declarations, a query builder whose conditions are lambdas compiled to SQL,
    /// transactions, and raw SQL whose <c>{ }</c> values are always parameters. SQLite is the database.
    /// </summary>
    public sealed partial class DataPackage : KScriptPackage
    {
        /// <summary>The project-relative SQLite file used when no database connection is configured.</summary>
        public const string DefaultDatabaseFile = DatabaseSettings.DefaultFile;

        /// <summary>SQLite database files that the HTTP server must keep private, including named connections.</summary>
        public static IEnumerable<string> LocalDatabaseFiles(string folder) => DatabaseSettings.LocalFiles(folder);

        internal static IEnumerable<string> LocalDatabaseFiles(string folder, ConfigValue config) => DatabaseSettings.LocalFiles(folder, config);

        public override string Name => "KScript.Data";

        public override string Description => "Databases: models, a query builder, transactions and raw SQL, on SQLite, Postgres, MySQL and MariaDB.";

        /// <summary>A query method: its name, parameters, what it does, what it returns, and the work it does on a query.</summary>
        private sealed record QueryMethod(string Name, string Params, string Description, string Returns, Func<Query, CallContext, object> Run, bool Bare = false);

        /// <summary>A script KScript.Data ships, such as the Timestamps mixin.</summary>
        private static string Embedded(string name)
        {
            using Stream stream = typeof(DataPackage).Assembly.GetManifestResourceStream("KScript.Data.Sources." + name)
                ?? throw new InvalidOperationException($"KScript.Data is missing its script {name}.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        protected override void Register(PackageBuilder p)
        {
            TypeRules.DatabaseCheck = RequestRules.Check;
            RegisterModel(p);
            RegisterQueries(p);
            RegisterRecords(p);
            RegisterDatabase(p);
            Migrations.MigrationElements.Register(p);
            // Every KScript.Data method works on a model, a query, a record or a connection: the editor checks the
            // columns it names against the model's fields and sketches the SQL a query chain sends.
            foreach (CallableInfo method in p.Methods) method.Role = CallableRole.Records;
            RegisterExamples(p);
            foreach (string mixin in new[] { "timestamps.kscript", "soft-deletes.kscript" })
                p.Source(mixin, Embedded(mixin));
        }

        #region Models

        private static void RegisterModel(PackageBuilder p)
        {
            var attributes = new List<A>
            {
                new A("name", K.DeclareVariable, "The model's name, such as User: User->where(...) queries it, and its records have its fields.", true),
                new A("fields", K.Fields, "A short model's fields on one line: `name: string, email: email`. Bigger models list one <field> per line."),
                new A("with", K.TypeNames, "The record types, models and mixins this model extends, in order."),
                new A("mixin", K.Bool, "Declares reusable fields, methods and options for other models. A mixin has no table."),
                new A("auto_create", K.Bool, "Creates this model's table and indexes on first use if the table is missing."),
                new A("table", K.Text, "The table its records are kept in. Default: the plural of the name in snake case (User is users, BlogPost blog_posts)."),
                new A("connection", K.Text, "The database connection, from database.connections in your config. Default: the default connection (main)."),
                new A("key", K.Text, "The field that is the key. Default: id, an int the database numbers, added when the model doesn't declare it.") { Type = "Self.fields" },
                new A("timestamps", K.Bool, "Retired: extend the Timestamps mixin instead. Only KScript.Data's own script, which declares the mixin, sets it."),
                new A("soft_deletes", K.Bool, "Retired: extend the SoftDeletes mixin instead. Only KScript.Data's own script, which declares the mixin, sets it."),
                new A("unique", K.Text, "Fields no two records may share: `[email]`, or `[email, [team_id, slug]]` for a pair that is unique together. Saving a clash fails with UniqueViolation.") { Type = "(Self.fields|Self.fields[])[]" },
                new A("index", K.Text, "Fields to index, so queries on them are fast: `[team_id, [team_id, created_at]]`.") { Type = "(Self.fields|Self.fields[])[]" },
                new A("hidden", K.Text, "Fields left out of JSON (and so out of route responses): `[password]`.") { Type = "Self.fields[]" },
                new A("guarded", K.Text, "Fields ->create($form) and ->update($form) don't set, so a form can't change them: `[role]`. Set them on the record instead: `user.role = 'admin'`.") { Type = "Self.fields[]" },
                new A("extra", K.Enum, "Keys ->create() is given that the model doesn't have: drop them (the default), keep them, or make them an error.") { Type = "drop|keep|error" },
                new A("description", K.Text, "What the model is, shown on hover."),
            };
            // The parser, the converter and the editor know a model's settings from the Lexicon's table: each is an attribute here.
            foreach (var setting in KScript.Syntax.Grammar.Lexicon.ModelSettings)
            {
                A attribute = attributes.FirstOrDefault(x => x.Name == setting.Name)
                    ?? throw new ConventionException($"KScript.Data: the model setting '{setting.Name}' has no attribute on <model>.");
                if ((setting.Form == KScript.Syntax.Grammar.ModelSettingForm.Flag) != (attribute.Kind == K.Bool))
                    throw new ConventionException($"KScript.Data: the model setting '{setting.Name}' is a flag in one place and not the other.");
            }
            p.Element(new ElementInfo("model", "Declares a model: a <type> whose records are kept in a database table. `User->where(role: admin)->get()` reads them, `User->create({...})` adds one, and `$user->save()` writes changes. Its fields are checked by their types and rules on every save.",
                ContentKind.Statements, attributes.ToArray())
            {
                Role = ElementRole.Model,
                Example = "<model name=\"User\" with=\"Timestamps\" unique=\"email\">\n  <field name=\"name\" type=\"string(max: 120)\" />\n  <field name=\"email\" type=\"email\" />\n</model>",
            }, run =>
            {
                RecordType type = ModelInfo.Declare(run);
                run.Scope.Declare(type.Name, type, isConst: true);
                return null;
            }, hoisted: true);
        }

        #endregion

        #region Queries

        /// <summary>The query a method works on: the query itself, or (for User->...) one on the model with no conditions yet.</summary>
        private static Query QueryOf(object target, CallContext call)
        {
            if (target is Query q) return q;
            ModelInfo m = ModelInfo.Of(target);
            return new Query(Database.For(call, m), m.Table, m);
        }

        /// <summary>A word, text or column name argument: <c>name</c>, <c>'name'</c>.</summary>
        private static string Word(object value, string what)
        {
            if (value is BareWord w) return w.Name;
            if (Values.Unwrap(value) is string s && s.Trim().Length > 0) return s.Trim();
            throw new KScriptException($"{what} needs a column name, such as name or created_at, but got {Values.Describe(value)}.", ErrorTypes.Argument);
        }

        /// <summary>The conditions of ->where(): lambdas and maps given in order, then the named arguments as equalities.</summary>
        private static SqlExpr Conditions(Query q, CallContext c, string method)
        {
            SqlExpr all = null;
            void Add(SqlExpr e) => all = all == null ? e : new SqlBinary("AND", all, e);
            foreach (object a in c.Args)
            {
                switch (Values.Unwrap(a))
                {
                    case null:
                        continue;
                    case ICallable fn:
                        Add(LambdaSql.Compile(fn, q.Model, c.Interpreter, method));
                        break;
                    case Dictionary<string, object> map when map.Count > 0:
                        Add(q.Equalities(map, method));
                        break;
                    case Dictionary<string, object>:
                        break;
                    default:
                        throw new KScriptException($"->{method}() takes conditions as a lambda, fn(u) => $u.age >= 18, or as names and values, role: admin, not {Values.Describe(a)}.", ErrorTypes.Argument);
                }
            }
            if (c.Named.Count > 0) Add(q.Equalities(c.Named, method));
            if (all == null) throw new KScriptException($"->{method}() needs a condition: a lambda, fn(u) => $u.active, or names and values, role: admin.", ErrorTypes.Argument);
            return all;
        }

        /// <summary>The values of an update or create: a map, named arguments, or both (named win).</summary>
        private static Dictionary<string, object> ValuesOf(CallContext c, string method, bool allowEmpty = false)
        {
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (object a in c.Args)
            {
                if (a == null) continue;
                if (Values.Unwrap(a) is not Dictionary<string, object> map) throw new KScriptException($"->{method}() takes a map of values, or names and values (name: 'Joan'), not {Values.Describe(a)}.", ErrorTypes.Argument);
                foreach (KeyValuePair<string, object> kv in map) values[kv.Key] = kv.Value;
            }
            foreach (KeyValuePair<string, object> kv in c.Named) values[kv.Key] = kv.Value;
            if (values.Count == 0 && !allowEmpty) throw new KScriptException($"->{method}() needs values to set: a map, or names and values such as name: 'Joan'.", ErrorTypes.Argument);
            return values;
        }

        /// <summary>
        /// The key ->find() looks for. A model whose key is a whole number has no record for text that isn't a
        /// number, or for 1.5: those find nothing, rather than failing or finding record 1.
        /// </summary>
        private static bool KeyFor(Query q, object given, out object id)
        {
            id = Values.Unwrap(given);
            if (q.Model == null || q.Model.KeyColumn.Kind != ColumnKind.Integer || id == null) return true;
            if (id is string text)
            {
                if (!double.TryParse(text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsed)) return false;
                id = parsed;
            }
            return id is double n && n == Math.Floor(n) && !double.IsInfinity(n);
        }

        private static int Count(object value, string what)
        {
            double n = Values.ToNumber(value, what);
            if (n < 0 || n != Math.Floor(n)) throw new KScriptException($"{what} must be a whole number of 0 or more, not {Values.ToStr(value)}.", ErrorTypes.Argument);
            return (int)n;
        }

        private static readonly QueryMethod[] QueryMethods =
        {
            new("where", "conditions...: Self", "Keeps the rows that match: a lambda compiled to SQL, `fn(u) => $u.age >= 18 and $u.name->starts_with('J')`, or names and values, `role: admin, team_id: 3` (a list means any of them; null means none).", KType.Query,
                (q, c) => q.And(Conditions(q, c, "where")), Bare: true),
            new("or_where", "conditions...: Self", "Like ->where(), joined with or: rows that match the conditions so far, or these.", KType.Query,
                (q, c) => q.Or(Conditions(q, c, "or_where")), Bare: true),
            new("where_not", "conditions...: Self", "Leaves out the rows that match.", KType.Query,
                (q, c) => q.And(new SqlUnary("IS NOT TRUE", Conditions(q, c, "where_not"))), Bare: true),
            new("when", "test, then: fn, otherwise?: fn", "Changes the query only when the test is true: `->when($search != null, fn(q) => $q->where(fn(u) => $u.name->contains($search)))`.", KType.Query,
                (q, c) =>
                {
                    ICallable fn = Values.Truthy(c.Arg(0)) ? c.Fn(1) : c.Has(2) && c.Arg(2) != null ? c.Fn(2) : null;
                    if (fn == null) return q;
                    return c.Call(fn, q) as Query ?? throw new KScriptException("The function given to ->when() must return the query.", ErrorTypes.Type);
                }),
            new("select", "columns...: Self.fields", "Reads only these columns: `->select(id, name)`. Records get null for the others.", KType.Query,
                (q, c) => q.Selecting(Flatten(c.Args).Select(a => { string w = Word(a, "->select()"); q.ColumnNamed(w, " for ->select()"); return w; }).ToList()), Bare: true),
            new("distinct", "", "Leaves out rows that repeat an earlier one, in the columns selected.", KType.Query, (q, c) => q.Unique()),
            new("order_by", "columns...: Self.fields", "Sorts the rows: `->order_by(name)`, `->order_by(created_at: desc, name: asc)`.", KType.Query,
                (q, c) =>
                {
                    foreach (object a in Flatten(c.Args)) q = q.OrderBy(q.ColumnNamed(Word(a, "->order_by()"), " for ->order_by()"), false);
                    foreach (KeyValuePair<string, object> kv in c.Named)
                    {
                        string direction = Word(kv.Value, "->order_by()").ToLowerInvariant();
                        if (direction is not ("asc" or "desc")) throw new KScriptException($"->order_by() sorts asc or desc, not '{direction}': {kv.Key}: desc.", ErrorTypes.Argument);
                        q = q.OrderBy(q.ColumnNamed(kv.Key, " for ->order_by()"), direction == "desc");
                    }
                    if (c.Args.Count == 0 && c.Named.Count == 0) throw new KScriptException("->order_by() needs a column: ->order_by(name), or ->order_by(created_at: desc).", ErrorTypes.Argument);
                    return q;
                }, Bare: true),
            new("latest", "column?: Self.fields", "Sorts newest first by the supplied column. Defaults to created_at, or the primary key for a model that doesn't extend Timestamps.", KType.Query,
                (q, c) => q.OrderBy(q.ColumnNamed(c.Has(0) ? Word(c.Arg(0), "->latest()") : DefaultTimeColumn(q), " for ->latest()"), true), Bare: true),
            new("oldest", "column?: Self.fields", "Sorts oldest first by the supplied column. Defaults to created_at, or the primary key for a model that doesn't extend Timestamps.", KType.Query,
                (q, c) => q.OrderBy(q.ColumnNamed(c.Has(0) ? Word(c.Arg(0), "->oldest()") : DefaultTimeColumn(q), " for ->oldest()"), false), Bare: true),
            new("limit", "count: number", "Reads at most this many rows.", KType.Query, (q, c) => q.Taking(Count(c.Arg(0), "->limit()"))),
            new("offset", "count: number", "Skips this many rows first.", KType.Query, (q, c) => q.Skipping(Count(c.Arg(0), "->offset()"))),
            new("with_trashed", "", "For models that extend SoftDeletes: keeps the deleted records, which queries leave out by default.", KType.Query, (q, c) => q.WithTrashed("with")),
            new("only_trashed", "", "For models that extend SoftDeletes: reads only the deleted records.", KType.Query, (q, c) => q.WithTrashed("only")),
            new("lock_for_update", "", "Locks the rows read until the transaction ends, so nobody else changes them first. Use it inside a transaction. On SQLite, which locks the whole database for a transaction's writes instead, it changes nothing.", KType.Query, (q, c) => q.Locking("update", false)),
            new("in_random_order", "", "Reads the rows in a random order, a new one each time: `Quote->in_random_order()->first()`.", KType.Query, (q, c) => q.Shuffled()),
            new("group_by", "columns...: Self.fields", "Splits the rows into groups with the same values in these columns, for totals per group: `Order->group_by(status)->count()` gives { open: 3, paid: 5 }. With two columns each total is in a map in a map.", KType.GroupedQuery,
                (q, c) =>
                {
                    if (q.Withs.Count > 0 || q.Counts.Count > 0) throw new KScriptException("->group_by() gives totals per group, not records, so it can't follow ->with() or ->with_count().", ErrorTypes.Argument);
                    List<SqlColumn> columns = Flatten(c.Args).Select(a => q.ColumnNamed(Word(a, "->group_by()"), " for ->group_by()")).ToList();
                    if (columns.Count == 0) throw new KScriptException("->group_by() needs a column: ->group_by(status), or ->group_by(status, customer).", ErrorTypes.Argument);
                    return q.Grouping(columns);
                }, Bare: true),
            new("skip_locked", "", "With ->lock_for_update(): skips rows another transaction has locked, instead of waiting. Good for taking jobs from a queue. On SQLite, which has no row locks, it changes nothing.", KType.Query, (q, c) => q.Locking(null, true)),

            new("get", "", "Runs the query: a list of records (maps, for a table with no model).", "Self[]", (q, c) => q.Get(c)),
            new("first", "", "The first row, or null when none match.", "Self?", (q, c) => q.First(c)),
            new("first_or_fail", "", "The first row, or a ModelNotFound error (a 404 in a route) when none match.", "Self", (q, c) => q.FirstOrFail(c)),
            new("sole", "", "The one row that matches: a ModelNotFound error (a 404 in a route) when none do, and a MultipleRecordsFound error when more than one does.", "Self",
                (q, c) =>
                {
                    List<object> rows = (q.Limit == null ? q.Taking(2) : q).Get(c);
                    if (rows.Count == 0) throw Records.NotFound(q.Model, q.Table, null);
                    if (rows.Count > 1) throw new KScriptException($"More than one {q.Model?.Name ?? "row in " + q.Table} matches, and ->sole() expects exactly one.", ErrorTypes.MultipleRecordsFound);
                    return rows[0];
                }),
            new("find", "id", "The record with this key, or null.", "Self?", (q, c) => KeyFor(q, c.Arg(0), out object id) ? q.ById(id).First(c) : null),
            new("find_or_fail", "id", "The record with this key, or a ModelNotFound error (a 404 in a route).", "Self", (q, c) => KeyFor(q, c.Arg(0), out object id) ? q.ById(id).FirstOrFail(c, c.Arg(0)) : throw Records.NotFound(q.Model, q.Table, c.Arg(0))),
            new("exists", "", "True when any row matches.", KType.Bool, (q, c) => q.Exists(c)),
            new("count", "", "How many rows match.", KType.Number, (q, c) => q.Count(c)),
            new("sum", "column: Self.fields", "The total of a column over the rows that match (0 when none do).", KType.Number, (q, c) => q.Aggregate(c, "SUM", Word(c.Arg(0), "->sum()")), Bare: true),
            new("average", "column: Self.fields", "The average of a column, or null when no rows match.", KType.Number, (q, c) => q.Aggregate(c, "AVG", Word(c.Arg(0), "->average()")), Bare: true),
            new("min", "column: Self.fields", "The smallest value of a column, or null when no rows match.", "Self[column]", (q, c) => q.Aggregate(c, "MIN", Word(c.Arg(0), "->min()")), Bare: true),
            new("max", "column: Self.fields", "The largest value of a column, or null when no rows match.", "Self[column]", (q, c) => q.Aggregate(c, "MAX", Word(c.Arg(0), "->max()")), Bare: true),
            new("pluck", "column: Self.fields", "One column of every row that matches, as a list: `User->pluck(email)`.", "Self[column][]", (q, c) => q.Pluck(c, Word(c.Arg(0), "->pluck()")), Bare: true),
            new("value", "column: Self.fields", "One column of the first row, or null.", "Self[column]", (q, c) => q.Value(c, Word(c.Arg(0), "->value()")), Bare: true),
            new("paginate", "per_page?: number, page?", "One page of rows: { items, page, per_page, total, last_page, from, to, has_more }. per_page is 15 by default; page (1 by default) can be a number or text such as $query.page, and text that isn't a number is page 1.", KType.Map,
                (q, c) =>
                {
                    int perPage = c.Has(0) && c.Arg(0) != null ? Count(c.Arg(0), "per_page") : 15;
                    object pageArg = c.Arg(1);
                    double asked = pageArg == null || (pageArg is string s && !double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)) ? 1 : Values.ToNumber(pageArg, "page");
                    // A page too big to count to is still a page past the end, not the first one.
                    int page = double.IsNaN(asked) || asked < 1 ? 1 : asked >= int.MaxValue ? int.MaxValue : (int)asked;
                    return q.Paginate(c, perPage, page);
                }),
            new("cursor_paginate", "per_page?: number, after?, key?: string, descending?: bool", "Reads one page using a unique, non-null key (the model key by default). Returns { items, has_more, next }; pass next as after to continue.", KType.Map,
                (q, c) => q.CursorPaginate(c, c.Int(0, 15), c.Arg(1), c.Str(2, null), c.Bool(3))),
            new("chunk", "size: number, work: fn", "Reads the rows a batch at a time and calls work with each batch (and its number from 0): for going through more rows than fit in memory. Return false from work to stop.", KType.Null,
                (q, c) => { q.Chunk(c, Count(c.Arg(0), "->chunk() size"), c.Fn(1)); return null; }),
            new("update", "values...: Self", "Sets columns on every row that matches, without reading them: `->update(active: false)`. Returns how many rows changed.", KType.Number,
                (q, c) =>
                {
                    Dictionary<string, object> values = ValuesOf(c, "update");
                    if (q.Model != null && values.Keys.Any(k => Records.ChangesOwner(q.Model, k))) throw Records.OwnerIsFixed(q.Model);
                    return q.Update(c, q.Model != null ? Records.Fillable(q.Model, values) : values);
                }, Bare: true),
            new("increment", "column: Self.fields, by?: number", "Adds to a number column on every row that matches (1 by default). Returns how many rows changed.", KType.Number,
                (q, c) => q.Increment(c, Word(c.Arg(0), "->increment()"), c.Num(1, 1)), Bare: true),
            new("decrement", "column: Self.fields, by?: number", "Takes away from a number column on every row that matches (1 by default). Returns how many rows changed.", KType.Number,
                (q, c) => q.Increment(c, Word(c.Arg(0), "->decrement()"), -c.Num(1, 1), "decrement"), Bare: true),
            new("delete", "", "Deletes every row that matches: models that extend SoftDeletes only mark them deleted. Returns how many.", KType.Number, (q, c) => q.Delete(c, force: false)),
            new("force_delete", "", "Deletes every row that matches, even for models that extend SoftDeletes. Returns how many.", KType.Number, (q, c) => q.Delete(c, force: true)),
            new("restore", "", "For models that extend SoftDeletes: brings back the deleted records that match. Returns how many.", KType.Number, (q, c) => q.Restore(c)),
            new("insert", "rows", "Adds rows: a map, or a list of maps. On a model each one is checked like ->create(). Returns how many were added.", KType.Number, (q, c) => q.Insert(c, c.Arg(0))),
            new("upsert", "row: map, key?: string", "Atomically inserts a row or updates supplied fields on unique conflict. The key must name a unique column. The returned count is the provider’s affected-row count.", KType.Number,
                (q, c) => q.Upsert(c, c.Map(0), c.Str(1, null))),
            new("sql", "", "The SQL the query runs and its parameters, without running it: { sql, params }.", KType.Map, (q, c) => q.Describe()),
            new("with", "relations...: Self.fields(relations: only)", "Loads relations with the records, one query per relation rather than one per record: `->with(author, tags)`, `->with(posts.tags)`, or `->with(posts: fn(q) => $q->where(published: true))` to load only some.", KType.Query,
                (q, c) => Relations(c, "with").Aggregate(q, (acc, r) => acc.Loading(r.Path, r.Constrain)), Bare: true),
            new("with_count", "relations...: Self.fields(relations: only)", "Counts a list relation for each record, as a field named after it: `->with_count(posts)` gives each user posts_count. `->with_count(posts: fn(q) => $q->where(published: true))` counts only some.", KType.Query,
                (q, c) => Relations(c, "with_count").Aggregate(q, (acc, r) => acc.Counting(r.Path, r.Constrain)), Bare: true),
        };

        /// <summary>The relations given to ->with(), ->with_count() and ->load(): names, lists of names, and names with a function that changes their query.</summary>
        private static List<(string Path, ICallable Constrain)> Relations(CallContext c, string method)
        {
            var list = new List<(string, ICallable)>();
            foreach (object a in Flatten(c.Args)) list.Add((Word(a, $"->{method}()"), null));
            foreach (KeyValuePair<string, object> kv in c.Named)
            {
                ICallable fn = kv.Value as ICallable ?? (kv.Value == null ? null : throw new KScriptException($"->{method}({kv.Key}: ...) takes a function that changes the relation's query: {kv.Key}: fn(q) => $q->where(...).", ErrorTypes.Argument));
                list.Add((kv.Key, fn));
            }
            if (list.Count == 0) throw new KScriptException($"->{method}() needs a relation, such as ->{method}(author) or ->{method}(posts, tags).", ErrorTypes.Argument);
            return list;
        }

        /// <summary>The record and relation of <c>$user->posts()</c>, for the methods that add to a relation.</summary>
        private static Relation RelationOf(Query q, CallContext c)
        {
            if (q.Relation != null) return q.Relation;
            throw new KScriptException($"{c.Display} works on a relation of one record, such as $post->tags(){c.Display.Substring(0, c.Display.Length - 2)}(...), not on {(q.Model != null ? "a query of " + q.Model.Name : "the table " + q.Table)}.", ErrorTypes.Type);
        }

        private static readonly QueryMethod[] RelationMethods =
        {
            new("create", "values...: Self", "Adds a record to the relation: `$user->posts()->create(title: 'Hi')` sets the post's author to the user. For a many to many relation it saves the record and links it.", "Self",
                (q, c) =>
                {
                    Relation r = RelationOf(q, c);
                    Dictionary<string, object> values = ValuesOf(c, "create", allowEmpty: true);
                    switch (r.Kind)
                    {
                        case RelationKind.HasOne:
                        case RelationKind.HasMany:
                        {
                            object key = r.OwnerValue(q.Parent) ?? throw new KScriptException($"This {r.Owner.Name} hasn't been saved, so ->{r.Name}()->create() has nothing to link to. Save it first.", ErrorTypes.Value);
                            values[r.ForeignKey] = key;
                            if (r.Target.ForeignKeyOf(r.ForeignKey) is Relation back) values.Remove(back.Name);
                            Record made = Records.Create(c, r.Target, values, fillable: false);
                            q.Parent.Remove(r.Name);
                            return made;
                        }
                        case RelationKind.ManyToMany:
                        {
                            Record made = Records.Create(c, r.Target, values);
                            r.Attach(c, q.Parent, made);
                            return made;
                        }
                        default:
                            throw new KScriptException($"{r.Where} {r.Describe()}, so ->create() can't add to it. Create the {r.Target.Name} and set its fields instead.", ErrorTypes.Type);
                    }
                }, Bare: true),
            new("attach", "records", "Links records through a many to many relation's pivot table: `$post->tags()->attach([$a, $b])` or keys, `->attach([1, 2])`. Links already there are kept. Returns how many were added.", KType.Number,
                (q, c) => RelationOf(q, c).Attach(c, q.Parent, c.Arg(0))),
            new("detach", "records?", "Unlinks records from a many to many relation, or every record when none are given. Returns how many links were removed.", KType.Number,
                (q, c) => RelationOf(q, c).Detach(c, q.Parent, c.Arg(0), all: !c.Has(0))),
            new("sync", "records", "Links exactly these records through a many to many relation, unlinking the rest: `$post->tags()->sync($form.tag_ids)`. Returns { attached, detached }, the keys added and removed.", KType.Map,
                (q, c) => RelationOf(q, c).Sync(c, q.Parent, c.Arg(0))),
            new("toggle", "records", "Links the records given that aren't linked and unlinks the ones that are. Returns { attached, detached }.", KType.Map,
                (q, c) => RelationOf(q, c).Sync(c, q.Parent, c.Arg(0), toggle: true)),
        };

        private static string DefaultTimeColumn(Query q) =>
            q.Model == null ? "created_at" : q.Model.Timestamps ? ModelInfo.CreatedAt : q.Model.Key;

        private static IEnumerable<object> Flatten(IEnumerable<object> args) =>
            args.SelectMany(a => Values.Unwrap(a) is List<object> list ? (IEnumerable<object>)list : new[] { a }).Where(a => a != null);

        private static readonly QueryMethod[] ModelMethods =
        {
            new("create", "values...: Self", "Checks the values against the model, saves a new record and returns it: `User->create({ name: 'Joan', email: 'joan@example.com' })` or `User->create(name: 'Joan', ...)`. Guarded fields are left out.", "Self",
                (q, c) => Records.Create(c, q.Model, ValuesOf(c, "create", allowEmpty: true)), Bare: true),
            new("all", "", "Every record (leaving out soft-deleted ones).", "Self[]", (q, c) => q.Get(c)),
            new("first_or_create", "match: map, values?: map", "The first record that matches, or a new one made from both maps.", "Self",
                (q, c) =>
                {
                    Dictionary<string, object> match = c.Map(0);
                    if (match.Count > 0 && q.And(q.Equalities(match, "first_or_create")).First(c) is object found) return found;
                    return Records.Create(c, q.Model, Merged(match, c.Has(1) && c.Arg(1) != null ? c.Map(1) : null));
                }),
            new("first_or_new", "match: map, values?: map", "The first record that matches, or a new one made from both maps that isn't saved yet: call ->save() to keep it.", "Self",
                (q, c) =>
                {
                    Dictionary<string, object> match = c.Map(0);
                    if (match.Count > 0 && q.And(q.Equalities(match, "first_or_new")).First(c) is object found) return found;
                    return Records.Prepare(c, q.Model, Merged(match, c.Has(1) && c.Arg(1) != null ? c.Map(1) : null));
                }),
            new("update_or_create", "match: map, values?: map", "Updates the first record that matches with the values, or makes one from both maps. Returns the record: `Product->update_or_create({ sku: $item.sku }, { price: $item.price })`.", "Self",
                (q, c) =>
                {
                    Dictionary<string, object> match = c.Map(0);
                    Dictionary<string, object> values = c.Has(1) && c.Arg(1) != null ? c.Map(1) : new Dictionary<string, object>(StringComparer.Ordinal);
                    Database db = q.Database;
                    return db.InTransaction(c.Interpreter, () =>
                    {
                        if (match.Count > 0 && q.And(q.Equalities(match, "update_or_create")).First(c) is Record found)
                            return values.Count == 0 ? found : Records.Update(c, found, values);
                        return Records.Create(c, q.Model, Merged(match, values));
                    });
                }),
            new("query", "", "A query on the model with no conditions yet, to build on.", KType.Query, (q, c) => q),
            new("fake", "values...: Self", "Saves a record with made-up values for the fields that need one, and these values: `User->fake(role: 'admin')`. Optional fields and fields with defaults are left to the model, and a required relation gets a fake record too. For tests and seeders.", "Self",
                (q, c) => Fakes.Make(c, q.Model, ValuesOf(c, "fake", allowEmpty: true)), Bare: true),
            new("fake_many", "count: number, values...: Self", "Saves count fake records, each with these values, and returns them: `Post->fake_many(3, author: $joan)`.", "Self[]",
                (q, c) =>
                {
                    int count = Count(c.Arg(0, "count"), "->fake_many()'s count");
                    var values = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (object a in c.Args.Skip(1))
                    {
                        if (Values.Unwrap(a) is not Dictionary<string, object> map) throw new KScriptException($"->fake_many() takes a count, then a map of values or names and values, not {Values.Describe(a)}.", ErrorTypes.Argument);
                        foreach (KeyValuePair<string, object> kv in map) values[kv.Key] = kv.Value;
                    }
                    foreach (KeyValuePair<string, object> kv in c.Named.Where(kv => kv.Key != "count")) values[kv.Key] = kv.Value;
                    return Enumerable.Range(0, count).Select(_ => (object)Fakes.Make(c, q.Model, values)).ToList();
                }, Bare: true),
        };

        /// <summary>The values of a record made from a match and more values: both maps, the values winning.</summary>
        private static Dictionary<string, object> Merged(Dictionary<string, object> match, Dictionary<string, object> values)
        {
            var all = new Dictionary<string, object>(match, StringComparer.Ordinal);
            if (values != null) foreach (KeyValuePair<string, object> kv in values) all[kv.Key] = kv.Value;
            return all;
        }

        /// <summary>The totals of a query split by ->group_by(): maps keyed by each group's value.</summary>
        private static readonly QueryMethod[] GroupedMethods =
        {
            new("count", "", "How many rows each group has: `Order->group_by(status)->count()` gives { open: 3, paid: 5 }.", KType.Map, (q, c) => q.Grouped(c, "COUNT", null)),
            new("sum", "column: Self.fields", "The total of a column in each group (0 for a group with only empty values).", KType.Map, (q, c) => q.Grouped(c, "SUM", Word(c.Arg(0), "->sum()")), Bare: true),
            new("average", "column: Self.fields", "The average of a column in each group.", KType.Map, (q, c) => q.Grouped(c, "AVG", Word(c.Arg(0), "->average()")), Bare: true),
            new("min", "column: Self.fields", "The smallest value of a column in each group.", KType.Map, (q, c) => q.Grouped(c, "MIN", Word(c.Arg(0), "->min()")), Bare: true),
            new("max", "column: Self.fields", "The largest value of a column in each group.", KType.Map, (q, c) => q.Grouped(c, "MAX", Word(c.Arg(0), "->max()")), Bare: true),
        };

        private static void RegisterQueries(PackageBuilder p)
        {
            foreach (QueryMethod m in GroupedMethods)
            {
                p.Method(KType.GroupedQuery, m.Name, m.Params, m.Description, m.Returns, (t, c) => m.Run((Query)t, c)).Info.KeepsBareWords = m.Bare;
            }
            foreach (QueryMethod m in QueryMethods)
            {
                p.Method(KType.Query, m.Name, m.Params, m.Description, m.Returns, (t, c) => m.Run(QueryOf(t, c), c)).Info.KeepsBareWords = m.Bare;
                p.Method(KType.Model, m.Name, m.Params, m.Description, m.Returns, (t, c) => m.Run(QueryOf(t, c), c)).Info.KeepsBareWords = m.Bare;
            }
            foreach (QueryMethod m in RelationMethods)
            {
                p.Method(KType.Query, m.Name, m.Params, m.Description, m.Returns, (t, c) => m.Run(QueryOf(t, c), c)).Info.KeepsBareWords = m.Bare;
            }
            foreach (QueryMethod m in ModelMethods)
            {
                p.Method(KType.Model, m.Name, m.Params, m.Description, m.Returns, (t, c) => m.Run(QueryOf(t, c), c)).Info.KeepsBareWords = m.Bare;
            }
        }

        #endregion

        #region Records

        private static Record RecordOf(object target, CallContext call) =>
            target is Record r && r.Type.Tag is ModelInfo ? r : throw new KScriptException($"{call.Display} works on model records, not {Values.Describe(target)}.", ErrorTypes.Type);

        private static void RegisterRecords(PackageBuilder p)
        {
            p.Method(KType.Record, "save", "", "Saves the record: adds it when it is new, otherwise writes the fields that changed (and updated_at). Returns the record.", KType.Record,
                (t, c) => Records.Save(c, RecordOf(t, c)));
            p.Method(KType.Record, "update", "values...: Self", "Sets fields and saves: `$user->update(name: 'Joan')` or `->update($form)`. Each value is checked by its field's type; guarded fields are left out. Returns the record.", KType.Record,
                (t, c) => Records.Update(c, RecordOf(t, c), ValuesOf(c, "update"))).Info.KeepsBareWords = true;
            p.Method(KType.Record, "delete", "", "Deletes the record. For a model that extends SoftDeletes it is only marked deleted (->restore() brings it back). True when it was deleted.", KType.Bool,
                (t, c) => Records.Delete(c, RecordOf(t, c), force: false));
            p.Method(KType.Record, "force_delete", "", "Deletes the record from the table, even for a model that extends SoftDeletes.", KType.Bool,
                (t, c) => Records.Delete(c, RecordOf(t, c), force: true));
            p.Method(KType.Record, "restore", "", "Brings back a soft-deleted record. Returns the record.", KType.Record,
                (t, c) => Records.Restore(c, RecordOf(t, c)));
            p.Method(KType.Record, "fresh", "", "The record as the database has it now (a new record), or null if it was deleted.", KType.Record,
                (t, c) => Records.Fresh(c, RecordOf(t, c)));
            p.Method(KType.Record, "is_dirty", "field?: Self.fields", "True when the record has changes that aren't saved: any field, or the one named.", KType.Bool,
                (t, c) =>
                {
                    Record r = RecordOf(t, c);
                    List<string> dirty = Records.Dirty(ModelInfo.Of(r), r);
                    return c.Has(0) ? dirty.Contains(Word(c.Arg(0), "->is_dirty()")) : dirty.Count > 0;
                }).Info.KeepsBareWords = true;
            p.Method(KType.Record, "dirty", "", "The names of the fields with changes that aren't saved.", KType.List,
                (t, c) =>
                {
                    Record r = RecordOf(t, c);
                    return Records.Dirty(ModelInfo.Of(r), r).Cast<object>().ToList();
                });
            p.Method(KType.Record, "load", "relations...", "Loads relations onto the record now (again, if they were loaded): `$post->load(author, tags)`. Returns the record.", KType.Record,
                (t, c) =>
                {
                    Record r = RecordOf(t, c);
                    Data.Relation.LoadPaths(c, ModelInfo.Of(r), new[] { r }, Relations(c, "load"));
                    return r;
                }).Info.KeepsBareWords = true;
            p.Method(KType.Record, "is", "other", "True when the other record is the same row: a record of the same model with the same key, or that key itself. `$post.author->is(@user())`.", KType.Bool,
                (t, c) => Records.IsSame(RecordOf(t, c), c.Arg(0)));
            p.Method(KType.Record, "increment", "field: Self.fields, by?: number", "Adds to a number field in the database in one statement, so two requests at once both count, and sets the record's field to the new value (1 by default): `$post->increment(views)`. Returns the record.", KType.Record,
                (t, c) => Records.Increment(c, RecordOf(t, c), Word(c.Arg(0), "->increment()"), c.Num(1, 1), "increment")).Info.KeepsBareWords = true;
            p.Method(KType.Record, "decrement", "field: Self.fields, by?: number", "Takes away from a number field in the database in one statement and sets the record's field to the new value (1 by default). Returns the record.", KType.Record,
                (t, c) => Records.Increment(c, RecordOf(t, c), Word(c.Arg(0), "->decrement()"), -c.Num(1, 1), "decrement")).Info.KeepsBareWords = true;
            p.Method(KType.Record, "touch", "", "Sets updated_at to now and saves, for a model that extends Timestamps: a parent whose list changed shows it was updated. Returns the record.", KType.Record,
                (t, c) => Records.Touch(c, RecordOf(t, c)));
            p.Method(KType.Record, "replicate", "except?: Self.fields[]", "A copy of the record that isn't saved yet, without its key and timestamps (and the fields named in except): `$post->replicate(except: [slug])`. Call ->save() to keep it.", KType.Record,
                (t, c) => Records.Replicate(c, RecordOf(t, c), c.Arg(0, "except") is object except ? Flatten(new[] { except }).Select(e => Word(e, "->replicate()")).ToList() : new List<string>())).Info.KeepsBareWords = true;
            p.Method(KType.Record, "is_saved", "", "True when the record is in the database: it was read from it or has been saved.", KType.Bool,
                (t, c) => Records.State(RecordOf(t, c))?.Exists == true);

            p.Method(KType.PasswordHash, "verify", "password", "True when the password someone typed is the one this hash was made from: `$user.password->verify($form.password)`.", KType.Bool,
                (t, c) => ((PasswordHash)t).Verify(c.Arg(0)));
            p.Method(KType.PasswordHash, "needs_rehash", "algorithm?: argon2id|bcrypt", "True when the hash was made with weaker settings (or another algorithm) than ->hash() uses now, so it should be made again at the next sign-in.", KType.Bool,
                (t, c) => PasswordValue.NeedsRehash(((PasswordHash)t).Stored, c.Has(0) ? c.Str(0) : "argon2id"));
        }

        #endregion

        #region Databases, SQL and transactions

        private static Database DatabaseOf(object target, CallContext call) => target is DefaultDatabase d ? d.Resolve() : (Database)target;

        /// <summary>
        /// <c>@sql("select * from users where email = {$email}")</c>: each <c>{ }</c> is worked out and sent as a parameter,
        /// never pasted into the SQL. <c>{{</c> and <c>}}</c> are a brace.
        /// </summary>
        internal static SqlStatement Bind(CallContext call, string sql, Dialect dialect)
        {
            var w = new SqlWriter(dialect);
            var text = new System.Text.StringBuilder();
            for (int i = 0; i < sql.Length; i++)
            {
                char ch = sql[i];
                if (ch == '{' && i + 1 < sql.Length && sql[i + 1] == '{')
                {
                    text.Append('{');
                    i++;
                    continue;
                }
                if (ch == '}' && i + 1 < sql.Length && sql[i + 1] == '}')
                {
                    text.Append('}');
                    i++;
                    continue;
                }
                if (ch != '{')
                {
                    text.Append(ch);
                    continue;
                }
                int depth = 1;
                int j = i + 1;
                char quote = '\0';
                for (; j < sql.Length && depth > 0; j++)
                {
                    char x = sql[j];
                    if (quote != '\0')
                    {
                        if (x == quote) quote = '\0';
                        continue;
                    }
                    if (x is '\'' or '"') quote = x;
                    else if (x == '{') depth++;
                    else if (x == '}') depth--;
                }
                if (depth > 0) throw new KScriptException("This @sql has a { without its }. Write {{ for a brace.", ErrorTypes.Syntax);
                string expression = sql.Substring(i + 1, j - i - 2).Trim();
                if (expression.Length == 0) throw new KScriptException("This @sql has an empty { }. Write {{ }} for braces.", ErrorTypes.Syntax);
                object value = call.Interpreter.EvaluateText(DecodedText.Plain(expression, 0), call.Scope, call.Module);
                w.Append(text.ToString());
                text.Clear();
                if (Values.Unwrap(value) is List<object> list)
                {
                    // {$ids} in "where id in {$ids}" is a list of parameters.
                    w.Append("(");
                    for (int k = 0; k < list.Count; k++)
                    {
                        if (k > 0) w.Append(", ");
                        w.Value(Rows.ToDb(list[k], null, dialect));
                    }
                    if (list.Count == 0) w.Append("NULL");
                    w.Append(")");
                }
                else
                {
                    w.Value(Rows.ToDb(value, null, dialect));
                }
                i = j - 1;
            }
            w.Append(text.ToString());
            return w.Build();
        }

        private static object RunSql(CallContext call, Database db, string sql, object type)
        {
            object result = db.Run(call.Interpreter, Bind(call, sql, db.Dialect));
            if (result is not List<Dictionary<string, object>> rows) return result;
            List<object> maps = rows.Select(r => (object)Rows.Map(r)).ToList();
            return type == null ? maps : Shapes.MapAs(call.Interpreter, maps, type, "The rows", call.Scope, call.Module);
        }

        private static object Transaction(CallContext call, Database db, ICallable work, object retries)
        {
            int tries = retries == null ? 0 : Count(retries, "retries");
            return db.InTransaction(call.Interpreter, () => call.Call(work), tries);
        }

        private static void RegisterDatabase(PackageBuilder p)
        {
            p.Variable("db", KType.Database,
                "The default database connection: $db->table('users'), $db->tables(), $db->create_table(User). With no config it is SQLite in data/app.sqlite in the project folder; database.connections in your config sets others.",
                (i, m) => new DefaultDatabase(i.Host, m?.Directory ?? i.Host.WorkingDirectory));

            CallableInfo db = p.Command("db", "table?, connection?", "A query on a table with no model (`@db('users')->where(active: 1)->get()` gives maps), or with no table the database itself. connection names one from database.connections in your config.", KType.Any,
                c =>
                {
                    string connection = c.Has(1, "connection") && c.Arg(1, "connection") != null ? Word(c.Arg(1, "connection"), "connection") : null;
                    Database db = Database.For(c, connection);
                    if (!c.Has(0, "table") || c.Arg(0, "table") == null) return db;
                    string table = Word(c.Arg(0, "table"), "@db()");
                    if (!ModelInfo.IsName(table)) throw new KScriptException($"'{table}' isn't a table name: use letters, digits and _.", ErrorTypes.Argument);
                    return new Query(db, table, null);
                }).Info;
            db.KeepsBareWords = true;
            db.Role = CallableRole.Table;

            CallableInfo sql = p.Command("sql", "text, as?, connection?", "Runs SQL. Each { } in it is worked out and sent as a parameter, never pasted in: `@sql(\"select * from users where email = {$email}\")`. A query gives its rows as maps (or as: a type); anything else gives how many rows it changed.", KType.Any,
                c =>
                {
                    string connection = c.Arg(2, "connection") != null ? Word(c.Arg(2, "connection"), "connection") : null;
                    return RunSql(c, Database.For(c, connection), c.Str(0), c.Arg(1, "as"));
                }).Info;
            sql.KeepsBareWords = true;
            sql.Role = CallableRole.Sql;

            p.Command("queries", "", "The SQL statements this run has sent, oldest first (the last 1000), each as { sql, bindings, database }. In a test, only the test's own: `expect(@queries(), count_at_most: 4)` catches a page that makes a query per row.", KType.List,
                c => QueryLog.Of(c.Interpreter));

            p.Element(new ElementInfo("transaction", "Runs its statements in a transaction: what they save is kept when the block ends, and undone if anything in it fails (the error then carries on). A transaction inside another is a savepoint, so only its own changes are undone.",
                ContentKind.Statements,
                new A("retries", K.Expression, "Tries the block again this many times when the database is busy or a deadlock stops it."),
                new A("connection", K.Text, "The database connection, from database.connections in your config. Default: the default connection."))
            {
                Example = "<model name=\"Order\">\n  <field name=\"total\" type=\"number\" />\n</model>\n<do>$db->create_table(Order)</do>\n<transaction>\n  <do>Order->create(total: 10)</do>\n</transaction>\n<echo>{ Order->count() }</echo>",
            }, run =>
            {
                string connection = run.Raw("connection")?.Trim();
                Database db = Database.For(run.Host, run.Module.Directory, connection);
                int retries = run.Has("retries") ? Count(run.Eval("retries"), run.Module.ArgumentHint("transaction", "retries")) : 0;
                db.InTransaction<object>(run.Interpreter, () =>
                {
                    run.RunChildren();
                    return null;
                }, retries);
                return null;
            });

            p.Method(KType.Database, "table", "name", "A query on a table with no model: rows come back as maps.", KType.Query,
                (t, c) =>
                {
                    string table = Word(c.Arg(0), "->table()");
                    if (!ModelInfo.IsName(table)) throw new KScriptException($"'{table}' isn't a table name: use letters, digits and _.", ErrorTypes.Argument);
                    return new Query(DatabaseOf(t, c), table, null);
                }).Info.KeepsBareWords = true;
            p.Method(KType.Database, "sql", "text, as?", "Runs SQL, like @sql, on this connection.", KType.Any,
                (t, c) => RunSql(c, DatabaseOf(t, c), c.Str(0), c.Arg(1, "as"))).Info.KeepsBareWords = true;
            p.Method(KType.Database, "tables", "", "The names of the tables in the database.", KType.List,
                (t, c) => DatabaseOf(t, c).Tables(c.Interpreter).Cast<object>().ToList());
            p.Method(KType.Database, "describe_table", "table: " + ParameterInfo.ModelOrString, "Returns columns, indexes, and keys for the named table or model.", KType.Map,
                (t, c) => TableDescription.Read(DatabaseOf(t, c), c, ModelInfo.Of(c.Arg(0))?.Table ?? Word(c.Arg(0), "->describe_table()"))).Info.KeepsBareWords = true;
            p.Method(KType.Database, "has_table", "name: " + ParameterInfo.ModelOrString, "True when the database has a model's table or a table with the given name: $db->has_table(User) or $db->has_table('users').", KType.Bool,
                (t, c) =>
                {
                    string table = ModelInfo.Of(c.Arg(0))?.Table ?? Word(c.Arg(0), "->has_table()");
                    return DatabaseOf(t, c).Tables(c.Interpreter).Contains(table);
                }).Info.KeepsBareWords = true;
            p.Method(KType.Database, "create_table", "model: model", "Makes a model's table and indexes, if the database doesn't have them yet, and the pivot tables of its many to many relations whose other table is there. Make the tables a model links to first. Good for scripts and tests; projects use migrations.", KType.Bool,
                (t, c) =>
                {
                    ModelInfo model = ModelInfo.Of(c.Arg(0)) ?? throw new KScriptException($"->create_table() needs a model, such as User, but got {Values.Describe(c.Arg(0))}.", ErrorTypes.Argument);
                    Database db = DatabaseOf(t, c);
                    return db.CreateModelTable(c.Interpreter, model);
                });
            p.Method(KType.Database, "drop_table", "table", "Deletes a table and everything in it, if it is there: a name, or a model's table. True when there was one.", KType.Bool,
                (t, c) =>
                {
                    string table = ModelInfo.Of(c.Arg(0))?.Table ?? Word(c.Arg(0), "->drop_table()");
                    if (!ModelInfo.IsName(table)) throw new KScriptException($"'{table}' isn't a table name: use letters, digits and _.", ErrorTypes.Argument);
                    Database db = DatabaseOf(t, c);
                    bool existed = db.Tables(c.Interpreter).Contains(table);
                    db.Execute(c.Interpreter, new SqlStatement("DROP TABLE IF EXISTS " + db.Dialect.Quote(table), Array.Empty<object>()), table);
                    return existed;
                }).Info.KeepsBareWords = true;
            p.Method(KType.Database, "transaction", "work: fn, retries?: number", "Runs work in a transaction on this connection and returns what it returns: everything it saves is kept together, or (when it fails) not at all. retries tries again when the database is busy.", KType.Any,
                (t, c) => Transaction(c, DatabaseOf(t, c), c.Fn(0), c.Arg(1, "retries")));
            p.Field(KType.Database, "name", KType.String, "The connection's name in kscript.json.");
            p.Field(KType.Database, "driver", KType.String, "The kind of database: sqlite, postgres, mysql or sqlserver.");
            p.Field(KType.Database, "file", KType.String, "The database file, for SQLite, or null.");
            p.Field(KType.Database, "is_in_transaction", KType.Bool, "True while a transaction is open on this connection.",
                (t, i) => (t is DefaultDatabase d ? d.Resolve() : (Database)t).InTransaction(i));
        }

        #endregion
    }
}

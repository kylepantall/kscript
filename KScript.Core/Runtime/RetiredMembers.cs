using KScript.Metadata;

namespace KScript.Runtime
{
    /// <summary>
    /// Methods that were renamed so the standard packages follow one set of conventions (docs/contributing.md), with
    /// what to write instead. Nothing here still works: the runtime stops with the message, and the editor shows it
    /// with a quick fix where the change is a plain rename. Methods that became fields (<c>->status()</c> to
    /// <c>.status</c>) are not listed: the field itself is found and named in the error.
    /// </summary>
    public static class RetiredMembers
    {
        /// <summary>
        /// By "receiver:name", where receiver is the type's name as ->type() gives it. A rename that starts with a dot
        /// is a field: <c>->ok()</c> became <c>.is_ok</c>.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, RetiredInfo> Methods = Table(
            // Bool names are is_x or has_x.
            ("password", "strong", "Use ->is_strong().", "is_strong"),
            ("logger", "enabled", "Use ->is_enabled(level).", "is_enabled"),
            ("timezone", "dst", "Use ->is_dst().", "is_dst"),
            ("ip", "private", "Read the field .is_private (no brackets).", ".is_private"),
            ("ip", "loopback", "Read the field .is_loopback (no brackets).", ".is_loopback"),
            ("jwt", "expired", "Read the field .is_expired (no brackets).", ".is_expired"),
            ("response", "ok", "Read the field .is_ok (no brackets).", ".is_ok"),
            ("http_response", "ok", "Read the field .is_ok (no brackets).", ".is_ok"),
            ("database", "in_transaction", "Read the field .is_in_transaction (no brackets).", ".is_in_transaction"),
            // A name is a field or a method of a type, never both.
            ("storage", "path", "Use ->path_of(name) for a file in the folder, or read the field .path for the folder itself.", null),
            // Keyed things use get, set, has and remove; clear empties them.
            ("cache", "put", "Use ->set(key, value).", "set"),
            ("cache", "forget", "Use ->remove(key).", "remove"),
            ("cache", "flush", "Use ->clear().", "clear"),
            ("session", "put", "Use ->set(key, value).", "set"),
            ("session", "forget", "Use ->remove(key).", "remove"),
            // One name per thing: these were a second name for another method, or for an operator.
            ("list", "where", "Use ->filter(fn).", "filter"),
            ("list", "append", "Use ->push(items).", "push"),
            ("list", "length", "Use ->count().", "count"),
            ("map", "length", "Use ->count().", "count"),
            ("string", "length", "Use ->count().", "count"),
            ("json", "parse", "Use ->convert(from: json).", "convert(from: json"),
            // One method changes a value's format: ->convert(from:, to:), with ->from(type:) and ->to(type:) as shortcuts.
            ("any", "json", "Use ->convert(from: json), or ->convert(from: json, as: Repo) to check it against a type.", "convert(from: json"),
            ("any", "yaml", "Use ->convert(from: yaml).", "convert(from: yaml"),
            ("any", "csv", "Use ->convert(from: csv), or ->convert(from: csv, not header, as: Row).", "convert(from: csv"),
            ("any", "markdown", "Use ->convert(from: markdown, to: html).", "convert(from: markdown, to: html"),
            ("any", "to_json", "Use ->convert(to: json), or ->convert(to: json, indented).", "convert(to: json"),
            ("any", "to_yaml", "Use ->convert(to: yaml).", "convert(to: yaml"),
            ("any", "to_csv", "Use ->convert(to: csv), or ->convert(to: csv, headers: ['name']).", "convert(to: csv"),
            ("document", "markdown", "Use ->convert(to: markdown).", "convert(to: markdown"),
            // One method reads a csv's cells: every row, one row, one column, or one cell.
            ("csv", "rows", "Use ->cells(), or ->cells(row: 0) for one row.", "cells"),
            ("csv", "column", "Use ->cells(column: 'price'), or ->cells(column: 0) to count from 0.", "cells(column:"),
            // A list of lists, such as a ->grid(), is read the same way: ->cells(rows), ->cells(columns), row:, column:.
            ("list", "transpose", "Use ->cells(columns): it gives every column, which turns rows into columns.", "cells(columns"),
            ("document", "latex", "Use ->convert(to: latex).", "convert(to: latex"),
            ("document", "html", "Use ->convert(to: html).", "convert(to: html"),
            ("markdown", "latex", "Use ->convert(to: latex).", "convert(to: latex"),
            ("markdown", "html", "Use ->convert(to: html).", "convert(to: html"),
            ("latex", "markdown", "Use ->convert(to: markdown).", "convert(to: markdown"),
            ("latex", "html", "Use ->convert(to: html).", "convert(to: html"),
            ("number", "pow", "Use the ** operator: $n ** 2.", null),
            ("number", "between", "Write a chain of comparisons: 1 <= $n <= 10.", null),
            ("color", "contrast", "Use ->contrast_ratio(other).", "contrast_ratio"),
            // One word for the mean everywhere: $list->average(), @average() and a query's ->average(column).
            ("query", "avg", "Use ->average(column).", "average"),
            ("model", "avg", "Use ->average(column).", "average"),
            // One method takes the options: $url->with(path:, query:, fragment:) and $url->without(query, fragment).
            ("url", "with_query", "Use ->with(query: values).", null),
            // Dates move by whole calendar units with ->add(years:, months:, weeks:, days:) and ->subtract(...), and by a
            // length of time with + and -: $date + 2h30m.
            ("date", "add_years", "Use ->add(years: n), or ->subtract(years: n) to go back.", null),
            ("date", "add_months", "Use ->add(months: n), or ->subtract(months: n) to go back.", null),
            ("date", "add_days", "Use ->add(days: n), or ->subtract(days: n) to go back.", null),
            ("date", "add_hours", "Add a duration: $date + 3h (or $date - 3h to go back).", null),
            ("date", "add_minutes", "Add a duration: $date + 45m (or $date - 45m to go back).", null),
            // One word for adding and taking away on every value that has them: dates, durations and money.
            ("duration", "plus", "Use ->add(other), or +: 1h + 30m.", "add"),
            ("duration", "minus", "Use ->subtract(other), or -: 1h - 15m.", "subtract"),
            // The time between two dates is a duration from -; whole calendar units are ->since(other, in: unit).
            ("date", "duration_since", "Subtract the dates: $date - $other is a duration.", null),
            ("date", "months_since", "Use ->since(other, in: months).", null),
            ("date", "years_since", "Use ->since(other, in: years).", null),
            // Text: one method per action, with flags for where it applies.
            ("string", "trim_start", "Use ->trim(start), or ->trim(characters, start).", null),
            ("string", "trim_end", "Use ->trim(end), or ->trim(characters, end).", null),
            ("string", "pad_left", "Use ->pad(width, char?, start).", null),
            ("string", "pad_right", "Use ->pad(width, char?).", "pad"),
            ("string", "strip_prefix", "Use ->strip(prefix: text).", null),
            ("string", "strip_suffix", "Use ->strip(suffix: text).", null),
            ("string", "before_last", "Use ->before(text, last).", null),
            ("string", "after_last", "Use ->after(text, last).", null),
            ("string", "last_index_of", "Use ->index_of(text, last).", null),
            // Lists: by: and last are options of the method, not methods of their own.
            ("list", "find_last", "Use ->find(fn, last).", null),
            ("list", "find_index", "Use ->index_of(fn), which takes a value or a fn (and last).", "index_of"),
            ("list", "sort_by", "Use ->sort(by: fn, order?: desc).", null),
            ("map", "sort_by", "Use ->sort(by: fn, order?: desc).", null),
            ("list", "max_by", "Use ->max(by: fn).", null),
            ("list", "min_by", "Use ->min(by: fn).", null),
            ("list", "most_common", "Use ->common(count?), or ->common(count?, least) for the rarest first.", "common"),
            ("list", "unique_by", "Use ->unique(by: fn).", null),
            // One method for identifier styles.
            ("string", "snake_case", "Use ->case(snake).", null),
            ("string", "kebab_case", "Use ->case(kebab).", null),
            ("string", "camel_case", "Use ->case(camel).", null),
            ("string", "pascal_case", "Use ->case(pascal).", null),
            ("string", "replace_pattern", "Use ->replace(pattern, replacement): ->replace() takes a regex, /(\\d+)/, and $1 or ${name} in the replacement.", null));

        /// <summary>
        /// Named arguments that were removed from a call, by "call:name" where call is how errors name it
        /// (<c>->shapes()</c>), with what to write instead. The run and the editor both stop on them with this wording.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> Arguments = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // The mask goes first: ->shapes(Tree), as the built-in shapes do (->shapes(square, of: '#')).
            ["->shapes():like"] = KScript.Syntax.Markup.MaskContract.LikeRemoved,
        };

        /// <summary>What to write instead of the removed argument <paramref name="name"/> of <paramref name="call"/>, or null.</summary>
        public static string Argument(string call, string name) => Arguments.GetValueOrDefault(call + ":" + name);

        /// <summary>The retired methods called <paramref name="name"/>, on any type.</summary>
        public static IEnumerable<RetiredInfo> Named(string name) =>
            Methods.Where(m => m.Key.EndsWith(":" + name, StringComparison.Ordinal)).Select(m => m.Value);

        /// <summary>The retired method called <paramref name="name"/> on values of <paramref name="receiver"/>, or null.</summary>
        public static RetiredInfo Method(string receiver, string name) =>
            receiver != null && name != null && (Methods.TryGetValue(receiver + ":" + name, out RetiredInfo info) || Methods.TryGetValue("any:" + name, out info)) ? info : null;

        // A plain loop: every package load reads this table (Conventions), and LINQ over tuples is slow to start.
        private static IReadOnlyDictionary<string, RetiredInfo> Table(params (string Receiver, string Name, string Replacement, string Rename)[] rows)
        {
            var table = new Dictionary<string, RetiredInfo>(rows.Length, StringComparer.Ordinal);
            foreach (var r in rows) table.Add(r.Receiver + ":" + r.Name, new RetiredInfo(r.Name, r.Replacement, r.Rename));
            return table;
        }
    }
}

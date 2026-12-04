using System;
using System.Collections.Generic;
using System.Linq;

namespace KScript.Metadata
{
    /// <summary>The value types the analyzer can tell apart. Values of unknown type are <see cref="Any"/>.</summary>
    public static class KType
    {
        public const string Any = "any";
        public const string String = "string";
        public const string Number = "number";
        public const string Bool = "bool";
        public const string List = "list";
        public const string Map = "map";

        /// <summary>A set: items that each appear once, from <c>['a', 'b'] as set</c>. <c>set(of: string)</c> is a set of one type.</summary>
        public const string Set = "set";
        public const string Fn = "fn";
        public const string Null = "null";

        // Values returned by particular commands.
        public const string File = "file";
        public const string Date = "date";

        // Text with a meaning of its own: checked and normalised when it is converted.
        public const string Email = "email";
        public const string Password = "password";
        public const string Handle = "handle";
        public const string Uuid = "uuid";
        public const string Regex = "regex";

        public const string Response = "response";
        public const string LoopbackJsonConnection = "loopback_json_connection";
        public const string LoopbackJsonStream = "loopback_json_stream";
        public const string Chat = "chat";
        public const string FakeLlm = "fake_llm";
        public const string ProgressBar = "progress_bar";
        public const string Config = "config";
        public const string Logger = "logger";
        public const string Element = "element";
        public const string Error = "error";
        public const string Request = "request";
        public const string HttpResponse = "http_response";
        public const string Storage = "storage";
        public const string Cache = "cache";
        public const string RateLimit = "rate_limit";
        public const string RandomGenerator = "random_generator";
        public const string Session = "session";
        public const string Users = "users";
        public const string Document = "document";
        public const string Markdown = "markdown";
        public const string Latex = "latex";
        public const string FormattedFile = "formatted_file";

        /// <summary>Text that holds valid CSV: a <c>```csv</c> block or <c>data: csv = '...'</c>.</summary>
        public const string Csv = "csv";

        // KScript.Data: a model (<c>User</c>), one of its records, a query, and a database connection.
        public const string Model = "model";
        public const string Record = "record";
        public const string Query = "query";

        /// <summary>A query split into groups by <c>->group_by(status)</c>: its totals are maps keyed by each group's value.</summary>
        public const string GroupedQuery = "grouped_query";
        public const string Database = "database";
        public const string PasswordHash = "password_hash";

        // KScript.Queue: a job (SendWelcome(...)), its type, a chain of jobs, a queue and a fake queue for tests.
        public const string Job = "job";
        public const string JobType = "job_type";
        public const string Chain = "chain";
        public const string Queue = "queue";
        public const string FakeQueue = "fake_queue";

        /// <summary>KScript.Queue: jobs dispatched together by @batch(), whose progress is kept by the queue.</summary>
        public const string Batch = "batch";

        /// <summary>KScript.Queue: what runs around a job's handle, from @without_overlapping() or @rate_limited().</summary>
        public const string JobMiddleware = "job_middleware";

        /// <summary>KScript.Mail: the fake mailer @fake_mail() gives a test, which keeps what was sent.</summary>
        public const string FakeMail = "fake_mail";

        /// <summary>KScript.Web: a page rendered in a test by @visit('/'), to click through.</summary>
        public const string PageVisit = "page_visit";

        /// <summary>A &lt;type&gt; declared by a script: <c>Repo</c>.</summary>
        public const string Type = "type";

        /// <summary>An error type: <c>NotFound</c> from <c>error NotFound { id: int }</c>, or a built-in such as Validation.</summary>
        public const string ErrorType = "error_type";

        /// <summary>The basic built-in types a field, parameter or variable can be declared as, any aside (see <see cref="BasicTypes"/>).</summary>
        public static IReadOnlyList<string> BasicNames { get; } = BasicTypes.Names(t => t.Declarable && t.Name != Any).ToArray();

        /// <summary>
        /// True for a built-in type name, by each type's case rule: the plain types and the first native ones (email,
        /// handle, ...) ignore case; the newer types don't, so a script's own Color or Document type is never taken for
        /// color or document.
        /// </summary>
        public static bool IsBuiltInName(string name) =>
            name != null && (BasicTypes.Get(name)?.Declarable == true || NativeTypes.Find(name) != null);

        /// <summary>The types a parameter or variable can declare: the basic ones, then every native type.</summary>
        public static IReadOnlyList<string> Declarable => BasicNames.Concat(NativeTypes.Names).ToList();

        /// <summary>True for text with a meaning of its own (email, url, country, ...), which keeps some string methods.</summary>
        public static bool IsNativeText(string type) => NativeTypes.Get(type) is NativeTypeInfo info && info.StringMethods.Count > 0;

        /// <summary>
        /// True if <c>value-&gt;name()</c>, a method declared for <paramref name="receiver"/>, can be called on a value of
        /// type <paramref name="actual"/>: <paramref name="receiver"/> is one of <see cref="MethodReceivers.CandidatesFor"/>.
        /// Text with a meaning of its own (an email, a handle, a uuid, a regex) only keeps the string methods that make
        /// sense for it: a uuid has no <c>-&gt;to_date()</c>. Use <c>-&gt;to_string()</c> first for the rest.
        /// </summary>
        public static bool AcceptsMethod(string receiver, string name, string actual, ReceiverFacts facts = null) =>
            actual == null || actual == Any || MethodReceivers.CandidatesFor(actual, name, facts).Contains(receiver);

        /// <summary>The string methods each kind of text with a meaning of its own keeps (see <see cref="NativeTypes"/>).</summary>
        public static IReadOnlyDictionary<string, HashSet<string>> StringMethodsOf =>
            NativeTypes.All.Where(t => t.StringMethods.Count > 0).ToDictionary(t => t.Name, t => t.StringMethods);
    }

    /// <summary>
    /// What is known about a value beyond its type name, which decides where its methods are looked up: the record kind
    /// of a package's record (a model's), the native type all a list's items share, and whether text may hold a number.
    /// </summary>
    public sealed class ReceiverFacts
    {
        /// <summary>Nothing known beyond the type: text may hold a number, as the editor can't tell.</summary>
        public static readonly ReceiverFacts Unknown = new ReceiverFacts();

        /// <summary>The kind of a package's record, such as record for a model's (KScript.Data), or null.</summary>
        public string RecordKind { get; init; }

        /// <summary>The native type every item of a list is (semver for [1.0.0, 2.1.0]), or null.</summary>
        public string ListItem { get; init; }

        /// <summary>Text may hold a number, so number methods apply. False for text known not to be one ('abc').</summary>
        public bool MayBeNumber { get; init; } = true;

        /// <summary>The value is an error (a caught error or an error type's value).</summary>
        public bool IsError { get; init; }
    }

    /// <summary>
    /// Where a method is looked up for a value, in order: the runtime takes the first receiver that has the method, and
    /// the editor ranks methods by the same order, so the two can't disagree on which <c>-&gt;name()</c> a value has.
    /// </summary>
    public static class MethodReceivers
    {
        /// <summary>
        /// The receiver keys (<c>error</c>, a record kind, <c>semver[]</c>, the type, <c>map</c>, <c>number</c>,
        /// <c>string</c>, <c>any</c>) a value of <paramref name="typeName"/> looks <paramref name="methodName"/> up
        /// under, first to last. <c>X[]</c> is a list whose items are X. With no method name, text with a meaning of its
        /// own lists <c>string</c> as if it kept every string method.
        /// </summary>
        public static IEnumerable<string> CandidatesFor(string typeName, string methodName = null, ReceiverFacts facts = null)
        {
            facts ??= ReceiverFacts.Unknown;
            string type = typeName;
            string item = facts.ListItem;
            if (typeName != null && Syntax.Text.TypeText.ItemOf(typeName) is string written)
            {
                type = KType.List;
                item ??= written;
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            IEnumerable<string> Keys()
            {
                if (facts.IsError) yield return KType.Error;
                if (facts.RecordKind != null) yield return facts.RecordKind;
                if (type == KType.List && item != null && NativeTypes.IsNative(item)) yield return item + "[]";
                if (type != null) yield return type;
                // A record is a map with known fields, so it has the map methods too: ->pick([title]).
                if (facts.RecordKind != null || type == KType.Record) yield return KType.Map;
                // Values are typed on use: text that holds a number has the number methods.
                if (type == KType.String && facts.MayBeNumber) yield return KType.Number;
                // An email, handle, uuid or regex is text too, so the string methods that make sense for it work on it.
                if (type != null && NativeTypes.Get(type) is NativeTypeInfo native && native.StringMethods.Count > 0
                    && (methodName == null || native.StringMethods.Contains(methodName))) yield return KType.String;
                yield return KType.Any;
            }
            foreach (string key in Keys())
                if (seen.Add(key)) yield return key;
        }
    }
}
